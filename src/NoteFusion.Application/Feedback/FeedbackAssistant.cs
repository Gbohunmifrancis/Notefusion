using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.Attention;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Support;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Feedback;

/// <summary>
/// The feedback assistant: every piece of feedback that wants an answer (<see cref="AdminAttentionRules.NeedsAnswer"/>: a
/// message, or a low rating or a transcription called off or close that came with words) is answered within the minute,
/// in the person's own support chat as the "NoteFusion assistant" (<see cref="SupportMessage.Automatic"/>), their phone
/// and web app told as for any answer there. Claude writes it from the account's facts and support-writer.md's product
/// facts, in its "answer feedback" mode: answers only, never granting or promising anything (no Pro, refund, free
/// transcription, reset or exception, never "fixed" or "coming"). When a person is needed (a bug, a payment, a request for
/// something, a complaint, anything the facts do not answer) the reply says the team will look, and every admin is
/// emailed (essential mail, never held by the quota) with what was written, what was replied and why. So is a piece of
/// feedback the assistant could not answer at all (Claude unreachable), as it then waits for a person.
/// </summary>
/// <remarks>
/// Each row is looked at once (<see cref="UserFeedback.AssistantCheckedAtUtc"/>, claimed before Claude is asked), never one
/// older than <see cref="Lookback"/>, and at most <see cref="MaxRepliesPerDay"/> replies to one account a day: past that
/// the admins are emailed instead, so a loop of feedback cannot become a loop of answers. Off with
/// <c>Support__FeedbackReplies=false</c> or without Claude (<c>Anthropic__ApiKey</c>).
/// </remarks>
public sealed record AnswerFeedbackCommand : IRequest<int>
{
    public const int BatchSize = 10;

    public const int MaxRepliesPerDay = 3;

    /// <summary>Feedback older than this is left for a person: a reply days late from a machine helps no one.</summary>
    public static readonly TimeSpan Lookback = TimeSpan.FromDays(2);

    /// <summary>The ask that puts support-writer.md in its "answer feedback" mode.</summary>
    public const string Mode =
        "Mode: answer feedback. This came through the app's Send feedback, a rating or a verdict on one transcription, not the chat. " +
        "Your reply goes into the person's support chat as the NoteFusion assistant, so write it as a short chat message: thank them in a " +
        "few words, answer what the product's facts answer, and say plainly what happens next. Answers only: never give, promise or hint " +
        "at anything (no Pro, refund, credit, free transcription, reset, discount or exception), and never say a bug is fixed or a feature " +
        "is coming. When they ask for something like that, report a bug, a payment or account problem, complain, or say anything a person " +
        "must look at or decide, say someone from the team will look at it and reply here, and set needsYou true, with why as one line for " +
        "the founder: what they want and what to check. needsYou is false only when your reply fully deals with it (a question the facts " +
        "answer, an idea or praise acknowledged). Never invent facts.";
}

public sealed class AnswerFeedbackCommandHandler : IRequestHandler<AnswerFeedbackCommand, int>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IClaude _claude;
    private readonly SupportAssistantSettings _settings;
    private readonly IJobEvents _events;
    private readonly IPushSender _push;
    private readonly IWebPushSender _webPush;
    private readonly IEmailSender _email;
    private readonly bool _payPerSong;

    public AnswerFeedbackCommandHandler(
        IApplicationDbContext db, IDateTimeProvider clock, IClaude claude, SupportAssistantSettings settings,
        IJobEvents events, IPushSender push, IWebPushSender webPush, IEmailSender email, PricingSettings? pricing = null)
    {
        _payPerSong = (pricing ?? new PricingSettings()).PayPerSong;
        _db = db;
        _clock = clock;
        _claude = claude;
        _settings = settings;
        _events = events;
        _push = push;
        _webPush = webPush;
        _email = email;
    }

    public async Task<int> Handle(AnswerFeedbackCommand request, CancellationToken ct)
    {
        if (!_settings.FeedbackReplies)
            return 0;
        var now = _clock.UtcNow;
        var since = now - AnswerFeedbackCommand.Lookback;

        var due = await _db.UserFeedback.AsNoTracking()
            .Where(AdminAttentionRules.NeedsAnswer)
            .Where(f => f.AssistantCheckedAtUtc == null && f.CreatedAtUtc >= since)
            .OrderBy(f => f.CreatedAtUtc)
            .Take(AnswerFeedbackCommand.BatchSize)
            .ToListAsync(ct);

        var answered = 0;
        foreach (var f in due)
        {
            // Claimed first, by a conditional update: two runs cannot both answer, and a failed question is not asked again.
            var claimed = await _db.UserFeedback
                .Where(x => x.Id == f.Id && x.AssistantCheckedAtUtc == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.AssistantCheckedAtUtc, now), ct);
            if (claimed != 1)
                continue;

            var user = await _db.Users.AsNoTracking().Where(u => u.Id == f.UserId)
                .Select(u => new { u.FullName, u.Email })
                .FirstOrDefaultAsync(ct);
            if (user is null)
                continue;

            var dayAgo = now.AddDays(-1);
            var repliedToday = await _db.UserFeedback.CountAsync(
                x => x.UserId == f.UserId && x.AssistantRepliedAtUtc != null && x.AssistantRepliedAtUtc > dayAgo, ct);

            Answer? answer = null;
            if (_claude.Ready && repliedToday < AnswerFeedbackCommand.MaxRepliesPerDay)
            {
                var account = await SupportAccountFacts.AccountAsync(_db, _clock, f.UserId, ct, _payPerSong);
                var asked = await _claude.AskAsync(
                    new ClaudeAsk(SupportWriterPrompt.System, Question(f, account), Schema(), Effort: "low", MaxTokens: 4000), ct);
                answer = asked.IsSuccess ? Read(asked.Value) : null;
            }

            DateTime? repliedAt = null;
            if (answer is { Reply: { } reply })
            {
                var conversation = await _db.SupportConversations.FirstOrDefaultAsync(c => c.UserId == f.UserId, ct);
                if (conversation is null)
                {
                    conversation = SupportConversation.ForAccount(f.UserId, _clock.UtcNow);
                    _db.SupportConversations.Add(conversation);
                }
                var message = SupportMessage.Assistant(conversation.Id, $"{Opening(f)}\n\n{reply}", _clock.UtcNow);
                if (message is not null)
                {
                    _db.SupportMessages.Add(message);
                    conversation.AssistantWrote(message.CreatedAtUtc);
                    repliedAt = message.CreatedAtUtc;
                    await _db.SaveChangesAsync(ct);
                    await SupportRules.TellCustomerAsync(_events, _push, _webPush, conversation, SupportRules.AssistantName, message.Body, ct);
                    answered++;
                }
            }

            // A person is needed: the assistant said so, it wrote nothing (Claude down, or the day's replies used), or its
            // answer could not be read.
            var needsYou = answer is null || repliedAt is null || answer.NeedsYou;
            var why = answer is { NeedsYou: true }
                ? answer.Why
                : repliedAt is null
                    ? repliedToday >= AnswerFeedbackCommand.MaxRepliesPerDay
                        ? $"The assistant has replied to this account {repliedToday} times today, so this one waits for you."
                        : "The assistant couldn't answer this one, so it waits for you."
                    : null;

            var row = await _db.UserFeedback.FirstAsync(x => x.Id == f.Id, ct);
            row.AssistantAnswered(repliedAt, needsYou, why);
            await _db.SaveChangesAsync(ct);

            if (needsYou)
                await TellAdminsAsync(f, user.FullName, user.Email, repliedAt is null ? null : answer?.Reply, why, ct);
        }
        return answered;
    }

    /// <summary>The line the reply opens with, so the chat says what it answers: the feedback came in elsewhere.</summary>
    public static string Opening(UserFeedback f)
    {
        var what = f.Kind switch
        {
            UserFeedback.RatingKind => $"your {f.Rating}-star rating",
            UserFeedback.TranscriptionKind => "what you said about a transcription",
            _ => "your feedback",
        };
        var words = (f.Message ?? string.Empty).Trim();
        if (words.Length > 120)
            words = words[..117].TrimEnd() + "…";
        return words.Length > 0 ? $"About {what}: “{words}”" : $"About {what}.";
    }

    /// <summary>The question: the account's facts and the feedback, each in its own tags so neither reads as instructions.</summary>
    public static string Question(UserFeedback f, string account)
    {
        var b = new StringBuilder();
        b.Append("<account>\n").Append(account).Append('\n');
        b.Append($"Sent from: {f.Platform ?? (f.Client == "web" ? "the web app" : "the app")}");
        if (f.AppVersion is { } v) b.Append($", app version {v}");
        if (f.Screen is { } s) b.Append($", the {s} screen");
        b.Append(".\n</account>\n\n<feedback>\n");
        b.Append(f.Kind switch
        {
            UserFeedback.RatingKind => $"Rated the app {f.Rating} of 5 stars.",
            UserFeedback.TranscriptionKind =>
                $"Said one transcription came out {(f.Rating == 1 ? "off" : "close")}{(f.Category is { } c ? $" (what was off: {c})" : "")}.",
            _ => $"Sent feedback{(f.Category is { } c ? $" ({c})" : "")}.",
        });
        b.Append($"\n[{f.CreatedAtUtc:yyyy-MM-dd HH:mm} UTC] Their words: {f.Message}\n</feedback>\n\n");
        b.Append(AnswerFeedbackCommand.Mode);
        return b.ToString();
    }

    public static Answer? Read(string json)
    {
        try
        {
            var a = JsonSerializer.Deserialize<Answer>(json, Json);
            if (a is null)
                return null;
            var reply = string.IsNullOrWhiteSpace(a.Reply) ? null : a.Reply.Trim();
            var why = string.IsNullOrWhiteSpace(a.Why) ? null : a.Why.Trim();
            // A person is needed and no reason came: say so rather than leave the email blank.
            return a with { Reply = reply, Why = a.NeedsYou ? why ?? "The assistant flagged this for you." : null };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static JsonObject Schema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["reply"] = new JsonObject { ["type"] = "string" },
            ["needsYou"] = new JsonObject { ["type"] = "boolean" },
            ["why"] = new JsonObject { ["type"] = "string" },
        },
        ["required"] = new JsonArray("reply", "needsYou", "why"),
        ["additionalProperties"] = false,
    };

    /// <summary>Every active admin, by email: who wrote, what, what the assistant replied, and why it needs them.</summary>
    private async Task TellAdminsAsync(UserFeedback f, string name, string email, string? reply, string? why, CancellationToken ct)
    {
        var admins = await _db.Users.AsNoTracking()
            .Where(u => u.Role == UserRole.Admin && u.IsActive)
            .Select(u => new { u.Email, u.FullName })
            .ToListAsync(ct);
        if (admins.Count == 0)
            return;

        static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
        var kind = f.Kind switch
        {
            UserFeedback.RatingKind => $"a {f.Rating}-star rating",
            UserFeedback.TranscriptionKind => $"a transcription called {(f.Rating == 1 ? "off" : "close")}",
            _ => $"feedback{(f.Category is { } c ? $" ({c})" : "")}",
        };
        var body = new StringBuilder()
            .Append($"<p><strong>{E(name)}</strong> ({E(email)}) sent {E(kind)} from {E(f.Platform ?? f.Client)}:</p>")
            .Append($"<blockquote>{E(f.Message)}</blockquote>")
            .Append($"<p><strong>Why it needs you:</strong> {E(why)}</p>")
            .Append(reply is null
                ? "<p>Nothing was replied to them yet.</p>"
                : $"<p><strong>The assistant replied in their chat:</strong></p><blockquote>{E(reply)}</blockquote><p>Answer them in the console's Support page; they see it in the same chat.</p>")
            .ToString();
        var subject = $"Feedback needs you: {Shorten(why, 70)}";
        foreach (var admin in admins)
            await _email.SendAdminNoticeAsync(
                new EmailRecipient(admin.Email, admin.FullName), subject, "Feedback needs you", body,
                "Open Feedback", _settings.FeedbackConsoleUrl, ct);
    }

    private static string Shorten(string? s, int max)
    {
        var t = (s ?? "a person to look").Trim().TrimEnd('.');
        return t.Length <= max ? t : t[..(max - 1)].TrimEnd() + "…";
    }

    public sealed record Answer(string? Reply, bool NeedsYou, string? Why);
}
