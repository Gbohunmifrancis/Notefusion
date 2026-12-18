using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Support;

/// <summary>A drafted answer for the console: the reply to send, and anything the admin should check first.</summary>
public sealed record SupportDraftDto(string Reply, string Notes);

/// <summary>
/// <c>POST /api/admin/support/{id}/draft</c>: Claude drafts the next reply in a thread from its messages and what the app
/// knows of the account (plan, free ones left, recent transcriptions and checkouts). Nothing is sent or saved: the admin
/// edits the draft in the reply box and sends it as their own.
/// </summary>
public sealed record DraftSupportReplyCommand(Guid Id) : IRequest<Result<SupportDraftDto>>;

public sealed class DraftSupportReplyCommandHandler : IRequestHandler<DraftSupportReplyCommand, Result<SupportDraftDto>>
{
    /// <summary>The newest messages Claude reads: enough for a conversation's context, a bounded question.</summary>
    public const int MessagesRead = 30;

    /// <summary>The recent transcriptions and checkouts it is told of.</summary>
    public const int RecentRows = 5;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IClaude _claude;
    private readonly bool _payPerSong;

    public DraftSupportReplyCommandHandler(IApplicationDbContext db, IDateTimeProvider clock, IClaude claude, PricingSettings? pricing = null)
    {
        _payPerSong = (pricing ?? new PricingSettings()).PayPerSong;
        _db = db;
        _clock = clock;
        _claude = claude;
    }

    public async Task<Result<SupportDraftDto>> Handle(DraftSupportReplyCommand request, CancellationToken ct)
    {
        if (!_claude.Ready)
            return AiErrors.Off;
        var c = await _db.SupportConversations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == request.Id, ct);
        if (c is null)
            return SupportErrors.NotFound;
        var thread = (await SupportRules.ThreadAsync(_db, c.Id, ct)).TakeLast(MessagesRead).ToList();
        if (thread.Count == 0 || thread[^1].FromAdmin)
            return SupportDraftErrors.NothingToAnswer;

        var account = await SupportAccountFacts.ReadAsync(_db, _clock, c, ct, _payPerSong);
        var text = Question(thread, account, c.Source, c.Path);
        var answer = await _claude.AskAsync(new ClaudeAsk(SupportWriterPrompt.System, text, Schema(), Effort: "low", MaxTokens: 4000), ct);
        if (answer.IsFailure)
            return answer.Error;
        try
        {
            var draft = JsonSerializer.Deserialize<SupportDraftDto>(answer.Value, Json);
            return draft is { Reply.Length: > 0 }
                ? new SupportDraftDto(draft.Reply.Trim(), (draft.Notes ?? string.Empty).Trim())
                : AiErrors.Failed("no draft came back.");
        }
        catch (JsonException)
        {
            return AiErrors.Failed("the draft couldn't be read.");
        }
    }

    /// <summary>The question: the account's facts and the thread, each in its own tags so neither reads as instructions.</summary>
    public static string Question(
        IReadOnlyList<SupportMessageDto> thread, string account, string source, string? path, string ask = "Draft the next reply to the customer.")
    {
        var b = new StringBuilder();
        b.Append("<account>\n").Append(account).Append($"\nWrote from: {source}{(string.IsNullOrWhiteSpace(path) ? "" : $" ({path})")}.\n</account>\n\n");
        b.Append("<thread>\n");
        foreach (var m in thread)
        {
            var who = m.Automatic ? $"NoteFusion ({SupportRules.AssistantName}, written automatically)" : m.FromAdmin ? $"NoteFusion ({m.AdminName ?? "team"})" : "Customer";
            b.Append($"[{m.CreatedAtUtc:yyyy-MM-dd HH:mm} UTC] {who}: {m.Said}\n");
        }
        b.Append("</thread>\n\n").Append(ask);
        return b.ToString();
    }

    public static JsonObject Schema() => new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["reply"] = new JsonObject { ["type"] = "string" },
            ["notes"] = new JsonObject { ["type"] = "string" },
        },
        ["required"] = new JsonArray("reply", "notes"),
        ["additionalProperties"] = false,
    };
}

/// <summary>What Claude is told of the person writing, for a draft and for the assistant's own answers.</summary>
public static class SupportAccountFacts
{
    /// <param name="payPerSong">Pay per song is on (<see cref="PricingSettings"/>): the facts say the month's free take and song
    /// credits, never the trial or the week's free one.</param>
    public static Task<string> ReadAsync(
        IApplicationDbContext db, IDateTimeProvider clock, Core.Entities.SupportConversation c, CancellationToken ct, bool payPerSong = false)
        => c.UserId is { } userId
            ? AccountAsync(db, clock, userId, ct, payPerSong)
            : Task.FromResult($"A website visitor without an account{(c.Name is { } n ? $", who gave the name {n}" : "")}."
                              + (payPerSong ? "\n" + PayPerSongLine : ""));

    /// <summary>The line that tells the writer which rules hold (support-writer.md keys on it).</summary>
    public static readonly string PayPerSongLine =
        $"Pay per song is on: a free account's take shows its first {PayPerSong.FreeSeconds} seconds once a month; the rest opens with Unlock this song, which spends a song credit.";

    /// <summary>What the app knows that bears on support, as plain lines: never a password, token or payment detail.</summary>
    public static async Task<string> AccountAsync(
        IApplicationDbContext db, IDateTimeProvider clock, Guid userId, CancellationToken ct, bool payPerSong = false)
    {
        var now = clock.UtcNow;
        var user = await db.Users.AsNoTracking().Where(u => u.Id == userId)
            .Select(u => new { u.FullName, u.Country, u.CreatedAt, u.SignupSource, u.TimeZone })
            .FirstOrDefaultAsync(ct);
        if (user is null)
            return "An account that has since been deleted.";
        var lines = new List<string>
        {
            $"First name: {user.FullName.Split(' ')[0]}.",
            $"Joined {user.CreatedAt:d MMM yyyy} on {user.SignupSource ?? "the website"}; country {user.Country ?? "unknown"}; time zone {user.TimeZone ?? "unknown (Lagos assumed)"}.",
        };
        if (payPerSong)
            lines.Add(PayPerSongLine);

        var pro = await ProStatus.ReadAsync(db, clock, userId, ct);
        var sub = await db.Subscriptions.AsNoTracking().Where(s => s.UserId == userId)
            .OrderByDescending(s => s.CurrentPeriodEndUtc)
            .Select(s => new { s.CurrentPeriodEndUtc, s.Provider, Plan = db.Plans.Where(p => p.Id == s.PlanId).Select(p => p.Name).FirstOrDefault() })
            .FirstOrDefaultAsync(ct);
        if (pro.IsPro)
            lines.Add(pro.OwnPro && sub is not null
                ? $"Pro ({sub.Plan}) until {sub.CurrentPeriodEndUtc:d MMM yyyy}{(sub.Provider == PaymentProvider.GooglePlay ? ", through Google Play" : "")}."
                : "Pro through a choir plan.");
        else
        {
            lines.Add(sub is null ? "Free account, never Pro." : $"Free account; Pro ({sub.Plan}) ended {sub.CurrentPeriodEndUtc:d MMM yyyy}.");
            if (payPerSong)
            {
                // Counted on the account and its inbox here (no device in a support thread).
                var take = await TrialUsage.ReadFreeTakeAsync(db, userId, null, now, ct);
                var credits = await TrialUsage.CountSongCreditsAsync(db, userId, now, ct);
                lines.Add($"This month's free take: {(take.Available ? "still to be had" : "used")}, back {take.ResetsAtUtc:ddd d MMM HH:mm} UTC.");
                lines.Add($"Song credits left: {credits.Remaining} of {credits.Bought} bought or earned in Practice (they never expire).");
                lines.Add($"Locked takes in the last day: {take.LockedToday} of {PayPerSong.LockedPerDay}"
                          + (take.NextLockedAtUtc is { } next ? $", the next allowed {next:ddd d MMM HH:mm} UTC." : "."));
            }
            else
            {
                var trial = await TrialUsage.ReadAsync(db, userId, null, user.Country, now, ct);
                // The trial (FreeTrial), counted on the account and its inbox here (no device in a support thread).
                var trialUsed = await FreeTrial.CountUsedAsync(db, await TrialUsage.MailboxAccountsAsync(db, userId, ct), null, now, ct);
                lines.Add($"Trial transcriptions (everything Pro has) used: {Math.Min(trialUsed, FreeTrial.Transcriptions)} of {FreeTrial.Transcriptions}.");
                lines.Add($"Free transcriptions this week: {Math.Max(0, trial.Free - trial.FreeUsed)} of {trial.Free} left, back {trial.FreeResetsAtUtc:ddd d MMM HH:mm} UTC. Extra transcriptions (bought or earned in Practice) left: {Math.Max(0, trial.Bought - trial.BoughtUsed)}.");
            }
        }

        var jobs = await db.TranscriptionJobs.AsNoTracking().Where(j => j.UserId == userId)
            .OrderByDescending(j => j.CreatedAtUtc).Take(DraftSupportReplyCommandHandler.RecentRows)
            .Select(j => new { j.CreatedAtUtc, j.Kind, j.SettledAtUtc, j.FailureCode, Done = j.ResultJson != null, j.Access, Unlocked = j.CreditUnlockedAtUtc != null })
            .ToListAsync(ct);
        lines.Add(jobs.Count == 0 ? "No transcriptions yet." : "Latest transcriptions, newest first:");
        foreach (var j in jobs)
        {
            var state = j.FailureCode is { } code ? $"failed ({code})" : j.Done ? "finished" : j.SettledAtUtc is null ? "still running" : "closed";
            // Pay per song: how much of the sheet the account sees (a job from before the switch keeps the old rules).
            var shown = j.Access switch
            {
                SongAccess.FreePart => j.Unlocked ? ", unlocked with a song credit" : $", its first {PayPerSong.FreeSeconds} seconds shown",
                SongAccess.Locked => j.Unlocked ? ", unlocked with a song credit" : ", locked until a song credit opens it",
                _ => "",
            };
            lines.Add($"- {j.CreatedAtUtc:d MMM HH:mm} UTC, {(j.Kind == TranscriptionJobKind.Song ? "a song (link or voice taken out of a band)" : "a recording or upload")}: {state}{shown}.");
        }

        var payments = await db.PaymentTransactions.AsNoTracking().Where(p => p.UserId == userId)
            .OrderByDescending(p => p.CreatedAtUtc).Take(DraftSupportReplyCommandHandler.RecentRows)
            .Select(p => new { p.CreatedAtUtc, p.Status, p.Provider, p.AmountMinor, p.Currency, Plan = db.Plans.Where(x => x.Id == p.PlanId).Select(x => x.Name).FirstOrDefault() })
            .ToListAsync(ct);
        if (payments.Count > 0)
        {
            lines.Add("Latest checkouts, newest first:");
            foreach (var p in payments)
                lines.Add($"- {p.CreatedAtUtc:d MMM HH:mm} UTC, {p.Plan}, {(p.AmountMinor / 100m).ToString("0.00", CultureInfo.InvariantCulture)} {p.Currency} via {p.Provider}: {p.Status}.");
        }
        return string.Join('\n', lines);
    }
}

public static class SupportDraftErrors
{
    public static readonly Error NothingToAnswer = Error.Validation(
        "SUPPORT_NOTHING_TO_ANSWER", "The customer hasn't written since the last reply.");
}

/// <summary>The drafter's rules and the product's facts (support-writer.md), embedded: the same bytes every call, so Claude caches them.</summary>
public static class SupportWriterPrompt
{
    private static readonly Lazy<string> Text = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("NoteFusion.SupportWriter.md")
                           ?? throw new InvalidOperationException("The embedded NoteFusion.SupportWriter.md is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static string System => Text.Value;
}
