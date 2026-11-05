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
/// The support assistant's numbers (section <c>Support</c>; <c>Support__AutoReplyAfterMinutes=0</c> stops the answers,
/// <c>Support__FollowUpAfterDays=0</c> the check-ins and closing). Both need Claude (<c>Anthropic__ApiKey</c>).
/// </summary>
public sealed class SupportAssistantSettings
{
    /// <summary>A customer message no admin has opened for this long is the assistant's to try.</summary>
    public int AutoReplyAfterMinutes { get; init; } = 10;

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
}

/// <summary>The follow-up email's facts: the problem in a few words, the day the conversation closes, and where the chat is.</summary>
public sealed record SupportFollowUpEmail(string Problem, DateOnly ClosesOn, bool HasAccount);

/// <summary>
/// The assistant answering while no one is in: a customer message no admin has opened for
/// <see cref="SupportAssistantSettings.AutoReplyAfterMinutes"/> is read by Claude with the thread and the account's facts
/// (support-writer.md, "When you answer by yourself"), and answered only when the product's facts fully answer it with no
/// decision a person must make (a refund, a payment to look up, a bug): the answer goes in the chat as the
/// "NoteFusion assistant" (<see cref="SupportMessage.Automatic"/>), the customer's phone and web app are told as an
/// admin's answer is, and the thread stays unread in the console. Each message is looked at once
/// (<see cref="SupportConversation.AutoReplyCheckedAtUtc"/>, claimed before Claude is asked), at most
/// <see cref="MaxPerDay"/> answers a thread a day, never a message older than <see cref="Lookback"/>.
/// </summary>
public sealed record AnswerSupportWhileAwayCommand : IRequest<int>
{
    public const int BatchSize = 10;

    public const int MaxPerDay = 3;

    /// <summary>A message older than this is left for a person: an answer days late from a machine helps no one.</summary>
    public static readonly TimeSpan Lookback = TimeSpan.FromDays(2);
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

    public AnswerSupportWhileAwayCommandHandler(
        IApplicationDbContext db, IDateTimeProvider clock, IClaude claude, SupportAssistantSettings settings,
        IJobEvents events, IPushSender push, IWebPushSender webPush)
    {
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
        if (!_claude.Ready || _settings.AutoReplyAfterMinutes <= 0)
            return 0;
        var now = _clock.UtcNow;
        var waited = now - TimeSpan.FromMinutes(_settings.AutoReplyAfterMinutes);
        var since = now - AnswerSupportWhileAwayCommand.Lookback;

        // The customer wrote last, no admin has opened it since, and the assistant has not looked at this message.
        var due = await _db.SupportConversations.AsNoTracking()
            .Where(c => c.LastCustomerMessageAtUtc != null && c.LastCustomerMessageAtUtc <= waited && c.LastCustomerMessageAtUtc >= since
                        && c.LastMessageAtUtc == c.LastCustomerMessageAtUtc
                        && (c.AdminReadAtUtc == null || c.AdminReadAtUtc < c.LastCustomerMessageAtUtc)
                        && (c.AutoReplyCheckedAtUtc == null || c.AutoReplyCheckedAtUtc < c.LastCustomerMessageAtUtc))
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

            var dayAgo = now.AddDays(-1);
            if (await _db.SupportMessages.CountAsync(m => m.ConversationId == c.Id && m.Automatic && m.CreatedAtUtc > dayAgo, ct)
                >= AnswerSupportWhileAwayCommand.MaxPerDay)
                continue;

            var thread = (await SupportRules.ThreadAsync(_db, c.Id, ct)).TakeLast(DraftSupportReplyCommandHandler.MessagesRead).ToList();
            if (thread.Count == 0 || thread[^1].FromAdmin)
                continue;
            var account = await SupportAccountFacts.ReadAsync(_db, _clock, c, ct);
            var question = DraftSupportReplyCommandHandler.Question(thread, account, c.Source, c.Path, SupportRules.AnswerAlone);
            var answer = await _claude.AskAsync(new ClaudeAsk(SupportWriterPrompt.System, question, Schema(), Effort: "low", MaxTokens: 4000), ct);
            if (answer.IsFailure || Read(answer.Value) is not { } reply)
                continue;

            // Read afresh: a person may have answered while Claude was thinking, and then the assistant stays quiet.
            var conversation = await _db.SupportConversations.FirstOrDefaultAsync(x => x.Id == c.Id, ct);
            if (conversation is null || conversation.LastMessageAtUtc != at || !conversation.UnreadByAdmin)
                continue;
            var message = SupportMessage.Assistant(conversation.Id, reply, _clock.UtcNow);
            if (message is null)
                continue;
            _db.SupportMessages.Add(message);
            conversation.AssistantWrote(message.CreatedAtUtc);
            await _db.SaveChangesAsync(ct);
            await SupportRules.TellCustomerAsync(_events, _push, _webPush, conversation, SupportRules.AssistantName, message.Body, ct);
            answered++;
        }
        return answered;
    }

    /// <summary>The answer to post: null unless Claude says the facts fully answer it.</summary>
    public static string? Read(string json)
    {
        try
        {
            var a = JsonSerializer.Deserialize<AutoAnswer>(json, Json);
            return a is { CanResolve: true } && !string.IsNullOrWhiteSpace(a.Reply) ? a.Reply.Trim() : null;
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

    private sealed record AutoAnswer(bool CanResolve, string? Reply, string? Notes);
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

    public FollowUpSupportCommandHandler(
        IApplicationDbContext db, IDateTimeProvider clock, IClaude claude, SupportAssistantSettings settings,
        IJobEvents events, IPushSender push, IWebPushSender webPush, IEmailSender email, IEmailQuota? quota = null,
        IProviderHealth? health = null)
    {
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
            .Where(c => c.ClosedAtUtc == null && c.FollowUpSentAtUtc == null && c.LastCustomerMessageAtUtc != null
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
                thread, await SupportAccountFacts.ReadAsync(_db, _clock, c, ct), c.Source, c.Path, SupportRules.StillOpen);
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
