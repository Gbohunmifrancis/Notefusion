using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Analytics;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Support;

/// <summary>
/// The support assistant's numbers (section <c>Support</c>; <c>Support__AutoReplyAfterSeconds=0</c> stops the answers,
/// <c>Support__FollowUpAfterDays=0</c> the check-ins and closing). Both need Claude (<c>Anthropic__ApiKey</c>).
/// </summary>
public sealed class SupportAssistantSettings
{
    /// <summary>
    /// How long a customer's message is left before the assistant answers: long enough for a second line typed straight
    /// after the first to be answered with it. The worker is woken as the message is saved.
    /// </summary>
    public int AutoReplyAfterSeconds { get; init; } = 20;

    /// <summary>How long after our answer to a complaint, with nothing back, the customer is asked whether it sorted it out.</summary>
    public int FollowUpAfterDays { get; init; } = 2;

    /// <summary>How long after that check-in, with nothing back, the conversation closes.</summary>
    public int CloseAfterDays { get; init; } = 3;

    /// <summary>
    /// Feedback is answered at once in the person's chat (<c>Feedback.AnswerFeedbackCommand</c>), and the admins emailed when
    /// it needs a person. <c>Support__FeedbackReplies=false</c> turns it off.
    /// </summary>
    public bool FeedbackReplies { get; init; } = true;

    /// <summary>Where the "feedback needs you" email's button goes.</summary>
    public string FeedbackConsoleUrl { get; init; } = "https://admin.notefusion.studio/feedback";

    /// <summary>Where the "support needs you" email's button goes.</summary>
    public string SupportConsoleUrl { get; init; } = "https://admin.notefusion.studio/support";
}

/// <summary>The follow-up email's facts: the problem in a few words, the day the conversation closes, and where the chat is.</summary>
public sealed record SupportFollowUpEmail(string Problem, DateOnly ClosesOn, bool HasAccount);

/// <summary>
/// The assistant answering at once: a customer message <see cref="SupportAssistantSettings.AutoReplyAfterSeconds"/> old
/// (the worker is woken as it is saved) is read by Claude with the thread and the account's facts (support-writer.md,
/// "When you answer by yourself") whether or not an admin has the thread open; only a person's own answer in the last
/// <see cref="PersonIn"/> keeps it quiet. When the facts fully answer it, the answer goes in the chat as the "NoteFusion
/// assistant" (<see cref="SupportMessage.Automatic"/>). When it needs a person (a refund, a payment to look up, a bug, or
/// Claude unsure), the customer is told a person will reply and every admin is emailed why, once until an admin answers
/// (<see cref="SupportConversation.NeedsPersonSinceUtc"/>); Claude failing, or the day's <see cref="MaxPerDay"/> answers
/// used, emails the admins without a word to the customer. Either way the customer's phone and web app are told as for an
/// admin's answer, and the thread stays unread in the console. Each message is looked at once
/// (<see cref="SupportConversation.AutoReplyCheckedAtUtc"/>, claimed before Claude is asked), never one older than
/// <see cref="Lookback"/>.
/// </summary>
public sealed record AnswerSupportWhileAwayCommand : IRequest<int>
{
    public const int BatchSize = 10;

    public const int MaxPerDay = 3;

    /// <summary>A message older than this is left for a person: an answer days late from a machine helps no one.</summary>
    public static readonly TimeSpan Lookback = TimeSpan.FromDays(2);

    /// <summary>A person answered in the thread this recently: they are in, and the assistant leaves it to them.</summary>
    public static readonly TimeSpan PersonIn = TimeSpan.FromHours(12);
}

public sealed class AnswerSupportWhileAwayCommandHandler : IRequestHandler<AnswerSupportWhileAwayCommand, int>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IClaude _claude;
    private readonly SupportAssistantSettings _settings;
    private readonly IJobEvents _events;
    private readonly IPushSender _push;
    private readonly IWebPushSender _webPush;
    private readonly IEmailSender? _email;
    private readonly bool _payPerSong;

    public AnswerSupportWhileAwayCommandHandler(
        IApplicationDbContext db, IDateTimeProvider clock, IClaude claude, SupportAssistantSettings settings,
        IJobEvents events, IPushSender push, IWebPushSender webPush, IEmailSender? email = null, PricingSettings? pricing = null)
    {
        _payPerSong = (pricing ?? new PricingSettings()).PayPerSong;
        _email = email;
        _db = db;
        _clock = clock;
        _claude = claude;
        _settings = settings;
        _events = events;
        _push = push;
        _webPush = webPush;
    }

    public async Task<int> Handle(AnswerSupportWhileAwayCommand request, CancellationToken ct)
    {
        if (!_claude.Ready || _settings.AutoReplyAfterSeconds <= 0)
            return 0;
        var now = _clock.UtcNow;
        var waited = now - TimeSpan.FromSeconds(_settings.AutoReplyAfterSeconds);
        var since = now - AnswerSupportWhileAwayCommand.Lookback;
        var personIn = now - AnswerSupportWhileAwayCommand.PersonIn;

        // The customer wrote last, no person has answered in the thread lately, and the assistant has not looked at this message.
        var due = await _db.SupportConversations.AsNoTracking()
            .Where(c => c.LastCustomerMessageAtUtc != null && c.LastCustomerMessageAtUtc <= waited && c.LastCustomerMessageAtUtc >= since
                        && c.LastMessageAtUtc == c.LastCustomerMessageAtUtc
                        && (c.AutoReplyCheckedAtUtc == null || c.AutoReplyCheckedAtUtc < c.LastCustomerMessageAtUtc)
                        && !_db.SupportMessages.Any(m => m.ConversationId == c.Id && m.AdminId != null && !m.Automatic && m.CreatedAtUtc > personIn))
            .OrderBy(c => c.LastCustomerMessageAtUtc)
            .Take(AnswerSupportWhileAwayCommand.BatchSize)
            .ToListAsync(ct);

        var answered = 0;
        foreach (var c in due)
        {
            var at = c.LastCustomerMessageAtUtc!.Value;
            // Claimed first, by a conditional update: two runs cannot both answer, and a failed question is not asked again.
            var claimed = await _db.SupportConversations
                .Where(x => x.Id == c.Id && x.LastCustomerMessageAtUtc == at && (x.AutoReplyCheckedAtUtc == null || x.AutoReplyCheckedAtUtc < at))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.AutoReplyCheckedAtUtc, at), ct);
            if (claimed != 1)
                continue;

            var thread = (await SupportRules.ThreadAsync(_db, c.Id, ct)).TakeLast(DraftSupportReplyCommandHandler.MessagesRead).ToList();
            if (thread.Count == 0 || thread[^1].FromAdmin)
                continue;

            var dayAgo = now.AddDays(-1);
            if (await _db.SupportMessages.CountAsync(m => m.ConversationId == c.Id && m.Automatic && m.CreatedAtUtc > dayAgo, ct)
                >= AnswerSupportWhileAwayCommand.MaxPerDay)
            {
                await HandOverAsync(c.Id, thread, null, "They have had the assistant's answers for today; the conversation waits for you.", ct);
                continue;
            }

            var account = await SupportAccountFacts.ReadAsync(_db, _clock, c, ct, _payPerSong);
            var question = DraftSupportReplyCommandHandler.Question(thread, account, c.Source, c.Path, SupportRules.AnswerAlone);
            // The customer's open chat shows the assistant typing while it writes.
            SupportTyping.TellCustomer(_events, c.Id, SupportRules.AssistantName);
            var answer = await _claude.AskAsync(new ClaudeAsk(SupportWriterPrompt.System, question, Schema(), Effort: "low", MaxTokens: 4000), ct);
            var reply = answer.IsSuccess ? Parse(answer.Value) : null;
            if (reply is null)
            {
                await HandOverAsync(c.Id, thread, null, "The assistant couldn't answer this one; nothing was replied.", ct);
                continue;
            }

            // Read afresh: a person may have answered (or the customer written again) while Claude was thinking.
            var conversation = await _db.SupportConversations.FirstOrDefaultAsync(x => x.Id == c.Id, ct);
            if (conversation is null || conversation.LastMessageAtUtc != at)
                continue;
            // Already handed to a person and still not answerable: no second "someone will reply", no second email.
            if (!reply.CanResolve && conversation.NeedsPersonSinceUtc is not null)
                continue;

            var message = SupportMessage.Assistant(conversation.Id, reply.Reply is { Length: > 0 } words ? words : SupportRules.PersonWillReply, _clock.UtcNow);
            if (message is null)
                continue;
            _db.SupportMessages.Add(message);
            conversation.AssistantWrote(message.CreatedAtUtc);
            await _db.SaveChangesAsync(ct);
            await SupportRules.TellCustomerAsync(_events, _push, _webPush, conversation, SupportRules.AssistantName, message.Body, ct);
            answered++;

            if (!reply.CanResolve)
                await HandOverAsync(conversation.Id, thread, message.Body, reply.Notes is { Length: > 0 } why ? why : "The assistant wasn't sure it could answer.", ct);
        }
        return answered;
    }

    /// <summary>
    /// Hands the thread to a person: every active admin is emailed what the customer wrote, what the assistant replied and
    /// why it needs them, once until an admin answers (<see cref="SupportConversation.NeedsPersonSinceUtc"/>).
    /// </summary>
    private async Task HandOverAsync(Guid conversationId, IReadOnlyList<SupportMessageDto> thread, string? replied, string why, CancellationToken ct)
    {
        var conversation = await _db.SupportConversations.FirstOrDefaultAsync(x => x.Id == conversationId, ct);
        if (conversation is null || conversation.NeedsPersonSinceUtc is not null)
            return;
        conversation.NeedsPerson(_clock.UtcNow);
        await _db.SaveChangesAsync(ct);
        if (_email is null)
            return;

        var admins = await _db.Users.AsNoTracking()
            .Where(u => u.Role == UserRole.Admin && u.IsActive)
            .Select(u => new { u.Email, u.FullName })
            .ToListAsync(ct);
        if (admins.Count == 0)
            return;
        var who = conversation.UserId is { } userId
            ? await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.FullName + " (" + u.Email + ")").FirstOrDefaultAsync(ct)
            : $"{conversation.Name ?? "A website visitor"}{(conversation.Email is { } e ? $" ({e})" : "")}";

        static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
        var wrote = thread.Reverse().TakeWhile(m => !m.FromAdmin).Reverse().Select(m => m.Said).ToList();
        var body = new StringBuilder()
            .Append($"<p><strong>{E(who)}</strong> wrote in the support chat:</p>")
            .Append(string.Concat(wrote.Select(w => $"<blockquote>{E(w)}</blockquote>")))
            .Append($"<p><strong>Why it needs you:</strong> {E(why)}</p>")
            .Append(replied is null
                ? "<p>Nothing was replied to them yet.</p>"
                : $"<p><strong>The assistant replied:</strong></p><blockquote>{E(replied)}</blockquote>")
            .Append("<p>Answer them in the console's Support page; they see it in the same chat.</p>")
            .ToString();
        var subject = $"Support needs you: {Shorten(why, 70)}";
        foreach (var admin in admins)
            await _email.SendAdminNoticeAsync(
                new EmailRecipient(admin.Email, admin.FullName), subject, "Support needs you", body,
                "Open Support", _settings.SupportConsoleUrl, ct);
    }

    private static string Shorten(string s, int max)
    {
        var t = s.Trim().TrimEnd('.');
        return t.Length <= max ? t : t[..(max - 1)].TrimEnd() + "…";
    }

    /// <summary>What Claude answered, or null when it cannot be read.</summary>
    public static AutoAnswer? Parse(string json)
    {
        try
        {
            var a = JsonSerializer.Deserialize<AutoAnswer>(json, Json);
            if (a is null)
                return null;
            var reply = a.Reply?.Trim();
            // "Answered" with nothing to say is not an answer: it goes to a person.
            return a with { CanResolve = a.CanResolve && !string.IsNullOrEmpty(reply), Reply = reply, Notes = a.Notes?.Trim() };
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
            ["canResolve"] = new JsonObject { ["type"] = "boolean" },
            ["reply"] = new JsonObject { ["type"] = "string" },
            ["notes"] = new JsonObject { ["type"] = "string" },
        },
        ["required"] = new JsonArray("canResolve", "reply", "notes"),
        ["additionalProperties"] = false,
    };

    public sealed record AutoAnswer(bool CanResolve, string? Reply, string? Notes);
}

/// <summary>
/// Checks in on a complaint that went quiet, and closes what stays quiet. A thread whose last message is our answer
/// (an admin's or the assistant's), <see cref="SupportAssistantSettings.FollowUpAfterDays"/> old, is read by Claude: a
/// problem the customer raised and has not said is sorted gets a note in the chat ("did that sort it out? we'll close
/// this on …"), the customer's phone and web app told, and an email when we have an address (optional mail, held by the
/// quota: while it holds, nothing is claimed and the next run tries again); anything else (a question answered, thanks)
/// is closed quietly. <see cref="SupportAssistantSettings.CloseAfterDays"/> after a check-in with no answer, the thread
/// closes; the customer writing opens it again, and an admin's answer starts the wait afresh.
/// </summary>
public sealed record FollowUpSupportCommand : IRequest<FollowUpSupportResult>
{
    public const int BatchSize = 10;

    /// <summary>Threads answered longer ago than the wait plus this are left alone (none of the old ones on the first run).</summary>
    public static readonly TimeSpan Lookback = TimeSpan.FromDays(7);
}

public sealed record FollowUpSupportResult(int FollowedUp, int Closed);

public sealed class FollowUpSupportCommandHandler : IRequestHandler<FollowUpSupportCommand, FollowUpSupportResult>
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
    private readonly IEmailQuota _quota;
    private readonly IProviderHealth _health;
    private readonly bool _payPerSong;

    public FollowUpSupportCommandHandler(
        IApplicationDbContext db, IDateTimeProvider clock, IClaude claude, SupportAssistantSettings settings,
        IJobEvents events, IPushSender push, IWebPushSender webPush, IEmailSender email, IEmailQuota? quota = null,
        IProviderHealth? health = null, PricingSettings? pricing = null)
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
        _quota = quota ?? EmailBudget.Unlimited;
        _health = health ?? ProviderHealth.AlwaysAvailable;
    }

    public async Task<FollowUpSupportResult> Handle(FollowUpSupportCommand request, CancellationToken ct)
    {
        if (!_claude.Ready || _settings.FollowUpAfterDays <= 0)
            return new FollowUpSupportResult(0, 0);
        var now = _clock.UtcNow;
        var closed = await CloseQuietAsync(now, ct);

        var answeredBy = now.AddDays(-_settings.FollowUpAfterDays);
        var notBefore = answeredBy - FollowUpSupportCommand.Lookback;
        var due = await _db.SupportConversations.AsNoTracking()
            // Never a thread handed to a person: "someone will reply" is not our answer, and they are still waiting.
            .Where(c => c.ClosedAtUtc == null && c.FollowUpSentAtUtc == null && c.NeedsPersonSinceUtc == null && c.LastCustomerMessageAtUtc != null
                        && c.LastMessageAtUtc > c.LastCustomerMessageAtUtc
                        && c.LastMessageAtUtc <= answeredBy && c.LastMessageAtUtc >= notBefore)
            .OrderBy(c => c.LastMessageAtUtc)
            .Take(FollowUpSupportCommand.BatchSize)
            .ToListAsync(ct);

        var followed = 0;
        foreach (var c in due)
        {
            var to = await RecipientAsync(c, ct);
            // The email waits for room (the provider refusing calls, or the quota keeping room for essential mail):
            // nothing is claimed, so the next run tries again.
            if (to is not null && (_health.IsUnavailable(OutboundProviders.Email) || !await _quota.AllowsOptionalAsync(EmailKind.SupportFollowUp, ct)))
                break;

            var thread = (await SupportRules.ThreadAsync(_db, c.Id, ct)).TakeLast(DraftSupportReplyCommandHandler.MessagesRead).ToList();
            var question = DraftSupportReplyCommandHandler.Question(
                thread, await SupportAccountFacts.ReadAsync(_db, _clock, c, ct, _payPerSong), c.Source, c.Path, SupportRules.StillOpen);
            var answer = await _claude.AskAsync(new ClaudeAsk(SupportWriterPrompt.System, question, Schema(), Effort: "low", MaxTokens: 2000), ct);
            if (answer.IsFailure || Read(answer.Value) is not { } verdict)
                continue;

            var conversation = await _db.SupportConversations.FirstOrDefaultAsync(x => x.Id == c.Id, ct);
            if (conversation is null || conversation.LastMessageAtUtc != c.LastMessageAtUtc || conversation.IsClosed || conversation.FollowUpSentAtUtc is not null)
                continue;
            if (!verdict.Complaint)
            {
                conversation.Close(now);
                await _db.SaveChangesAsync(ct);
                AdminLiveFeed.Tell(_events, SupportEvents.ConsoleFeed);
                closed++;
                continue;
            }

            var closesOn = DateOnly.FromDateTime(now.AddDays(_settings.CloseAfterDays));
            var problem = string.IsNullOrWhiteSpace(verdict.Problem) ? "your problem" : verdict.Problem.Trim().TrimEnd('.');
            var note = SupportMessage.Assistant(conversation.Id, Note(problem, closesOn), now)!;
            _db.SupportMessages.Add(note);
            conversation.AssistantWrote(now);
            conversation.FollowedUp(now);
            await _db.SaveChangesAsync(ct);
            await SupportRules.TellCustomerAsync(_events, _push, _webPush, conversation, SupportRules.AssistantName, note.Body, ct);
            if (to is not null)
                await _email.SendSupportFollowUpAsync(to, new SupportFollowUpEmail(problem, closesOn, conversation.UserId is not null), ct);
            followed++;
        }
        return new FollowUpSupportResult(followed, closed);
    }

    /// <summary>The note in the chat: the check-in, and when it closes.</summary>
    public static string Note(string problem, DateOnly closesOn)
        => $"Just checking in about {problem}: did that sort it out? If anything is still not right, reply here and we'll pick it up. "
           + $"If we don't hear back by {closesOn.ToString("dddd d MMMM", System.Globalization.CultureInfo.InvariantCulture)}, we'll close this conversation; writing again opens it.";

    /// <summary>Checked in on, then quiet for <see cref="SupportAssistantSettings.CloseAfterDays"/>: closed.</summary>
    private async Task<int> CloseQuietAsync(DateTime now, CancellationToken ct)
    {
        var by = now.AddDays(-Math.Max(0, _settings.CloseAfterDays));
        var quiet = await _db.SupportConversations
            .Where(c => c.ClosedAtUtc == null && c.FollowUpSentAtUtc != null && c.FollowUpSentAtUtc <= by)
            .ToListAsync(ct);
        foreach (var c in quiet)
            c.Close(now);
        if (quiet.Count > 0)
        {
            await _db.SaveChangesAsync(ct);
            AdminLiveFeed.Tell(_events, SupportEvents.ConsoleFeed);
        }
        return quiet.Count;
    }

    /// <summary>Where the email goes: the account's address (an active account), or the one a visitor left; null for none.</summary>
    private async Task<EmailRecipient?> RecipientAsync(SupportConversation c, CancellationToken ct)
    {
        if (c.UserId is { } userId)
            return await _db.Users.AsNoTracking().Where(u => u.Id == userId && u.IsActive)
                .Select(u => new EmailRecipient(u.Email, u.FullName)).FirstOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(c.Email) ? null : new EmailRecipient(c.Email, c.Name);
    }

    public static Verdict? Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Verdict>(json, Json);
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
            ["complaint"] = new JsonObject { ["type"] = "boolean" },
            ["problem"] = new JsonObject { ["type"] = "string" },
        },
        ["required"] = new JsonArray("complaint", "problem"),
        ["additionalProperties"] = false,
    };

    public sealed record Verdict(bool Complaint, string? Problem);
}
