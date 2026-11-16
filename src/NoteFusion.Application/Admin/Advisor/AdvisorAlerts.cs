using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Admin.Attention;
using NoteFusion.Application.Admin.ConsoleAlerts;
using NoteFusion.Application.Admin.PaymentAlerts;
using NoteFusion.Application.Analytics;
using NoteFusion.Application.Analytics.Dtos;
using NoteFusion.Application.Analytics.Queries;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Advisor;

/*
 * The Advisor on watch: every few minutes it looks for the things worth an admin's attention now, tells their consoles
 * and phones, and has the next step ready. What it notices is worked out in code (AdvisorSignals) from the app's own
 * rows; Claude only drafts the note a person's alert opens on.
 */

/// <summary>An alert on the Advisor page. <paramref name="Drafted"/>: Claude's note for the person is ready to send.</summary>
public sealed record AdvisorAlertDto(
    Guid Id,
    string Kind,
    Guid? UserId,
    string Title,
    string Detail,
    string NextStep,
    string Url,
    DateTime CreatedAtUtc,
    bool Drafted);

/// <summary>An alert the rules would raise, before it is checked against what was already told.</summary>
public sealed record AlertDraft(string Kind, string Key, Guid? UserId, string Title, string Detail, string NextStep, string Url);

/// <summary>Something an account just did that says "now": a checkout left, the free limit met, locked playback tapped.</summary>
/// <param name="Kind"><see cref="AdvisorSignals.Checkout"/>, <see cref="AdvisorSignals.Limit"/> or <see cref="AdvisorSignals.Locked"/>.</param>
public sealed record AdvisorMoment(Guid UserId, string Kind, DateTime AtUtc, string? Plan = null, int Count = 1);

/// <summary>
/// What the Advisor raises an alert for, and in what words. Pure: the watch reads the rows, these decide. Each alert has
/// a key that says how often the same thing may be told.
/// </summary>
public static class AdvisorSignals
{
    public const string Checkout = "checkout";
    public const string Limit = "limit";
    public const string Locked = "locked";

    /// <summary>A checkout opened this long ago and not paid was left, not still open.</summary>
    public static readonly TimeSpan CheckoutLeftAfter = TimeSpan.FromMinutes(20);

    /// <summary>A moment is worth acting on for this long.</summary>
    public static readonly TimeSpan MomentFresh = TimeSpan.FromHours(6);

    /// <summary>Meeting the paywall counts from this chance of paying within the month (a left checkout always counts).</summary>
    public const double ReadyChance = 0.10;

    /// <summary>Taps on locked playback within <see cref="MomentFresh"/> that say someone wants it.</summary>
    public const int LockedTaps = 2;

    /// <summary>The same person is "ready to pay" at most once in this many days.</summary>
    public const int ReadyEveryDays = 3;

    /// <summary>A member is going quiet when their period ends within this many days...</summary>
    public const int QuietWithinDays = 14;

    /// <summary>...they have not been seen for this many...</summary>
    public const int QuietAfterDays = 7;

    /// <summary>...and are less likely than this to buy again.</summary>
    public const double QuietBelowChance = 0.5;

    /// <summary>Transcriptions are failing when at least this many failed in the hour...</summary>
    public const int SpikeFailures = 4;

    /// <summary>...making at least this share of those that ended...</summary>
    public const double SpikeShare = 0.5;

    /// <summary>...and twice the week's share, unless the week's is already under this (then the hour's alone counts).</summary>
    public const double SpikeCalmWeek = 0.25;

    /// <summary>A failure alert at most once in this many hours.</summary>
    public const int SpikeEveryHours = 3;

    /// <summary>A source is read once it has this many sign-ups (and the product this many in all)...</summary>
    public const int SourceSignups = 10;
    public const int SourceSignupsOverall = 30;

    /// <summary>...of which this many paid, at twice the overall rate and this much above it.</summary>
    public const int SourcePaid = 2;
    public const double SourceLead = 0.05;

    /// <summary>The same source at most once in this many days.</summary>
    public const int SourceEveryDays = 14;

    /// <summary>
    /// A person without a membership who is at the point of paying: left a checkout, or met the paywall (the free limit,
    /// locked playback) with a real chance of paying. Not for someone who asked for no email: the next step is a note.
    /// </summary>
    public static AlertDraft? ReadyToPay(ScoredPerson p, IReadOnlyCollection<AdvisorMoment> moments, DateTime now)
    {
        var f = p.Facts;
        if (p.PayChance is not { } chance || f.EmailOptedOut)
            return null;
        var fresh = moments.Where(m => m.UserId == f.UserId && now - m.AtUtc <= MomentFresh).OrderByDescending(m => m.AtUtc).ToList();
        var checkout = fresh.FirstOrDefault(m => m.Kind == Checkout && now - m.AtUtc >= CheckoutLeftAfter);
        var limit = fresh.FirstOrDefault(m => m.Kind == Limit);
        var locked = fresh.Where(m => m.Kind == Locked).Sum(m => m.Count);

        string title, saw;
        if (checkout is not null)
        {
            title = $"{f.FirstName} may pay now";
            var why = f.ExitReasons.Count > 0 ? $" ({ExitWords(f.ExitReasons[^1])})" : "";
            saw = $"Opened a checkout{(checkout.Plan is { } plan ? $" for {plan}" : "")} {Ago(now - checkout.AtUtc)} and left without paying{why}.";
        }
        else if (chance >= ReadyChance && limit is not null)
        {
            title = $"{f.FirstName} hit the free limit";
            saw = $"Ran out of free transcriptions and tried again {Ago(now - limit.AtUtc)}.";
        }
        else if (chance >= ReadyChance && locked >= LockedTaps)
        {
            title = $"{f.FirstName} wants playback";
            saw = $"Tapped locked playback {locked} times in the last few hours.";
        }
        else
            return null;

        return new AlertDraft(
            AdvisorAlert.ReadyToPay,
            $"ready:{f.UserId:N}:{(int)(now - DateTime.UnixEpoch).TotalDays / ReadyEveryDays}",
            f.UserId,
            title,
            $"{saw} {AdvisorModel.Pct(chance)} chance of paying this month.",
            "Write to them while it is fresh: a short note from you, with the one thing in their way answered.",
            PersonUrl(f.UserId));
    }

    /// <summary>A paying member (not one Google Play renews) whose period is ending while they have stopped coming.</summary>
    public static AlertDraft? GoingQuiet(ScoredPerson p, DateTime now)
    {
        var f = p.Facts;
        if (p.RenewChance is not { } renew || f.Membership is not { Paid: true, ViaGooglePlay: false } m || f.EmailOptedOut)
            return null;
        if (f.DaysToEnd(now) is not { } days || days < 0 || days > QuietWithinDays || renew >= QuietBelowChance)
            return null;
        if (f.DaysSinceActive is { } since && since < QuietAfterDays)
            return null;
        var seen = f.DaysSinceActive is { } d ? $"Not seen for {d} days" : "Not seen lately";
        return new AlertDraft(
            AdvisorAlert.GoingQuiet,
            $"quiet:{f.UserId:N}:{m.EndsUtc:yyyyMMdd}",
            f.UserId,
            $"{f.FirstName}’s {m.Plan} ends in {days} day{(days == 1 ? "" : "s")}",
            $"{seen}; {AdvisorModel.Pct(renew)} chance they buy again.",
            "Write before it ends: remind them what they made with it, and ask what would bring them back.",
            PersonUrl(f.UserId));
    }

    /// <summary>
    /// Far more transcriptions failing in the last hour than this week: <paramref name="codes"/> are the hour's failure
    /// codes, most frequent first.
    /// </summary>
    public static AlertDraft? FailureSpike(
        int failedHour, int endedHour, int failedWeek, int endedWeek, IReadOnlyList<(string Code, int Count)> codes, DateTime now)
    {
        if (failedHour < SpikeFailures || endedHour <= 0)
            return null;
        var share = (double)failedHour / endedHour;
        var week = endedWeek > 0 ? (double)failedWeek / endedWeek : 0;
        if (share < SpikeShare || (week >= SpikeCalmWeek && share < 2 * week))
            return null;
        var top = codes.Count > 0 ? codes[0] : (Code: "", Count: 0);
        var most = top.Count > 0 ? $" Most: {FailureWords(top.Code)} ({top.Count})." : "";
        return new AlertDraft(
            AdvisorAlert.FailureSpike,
            $"failures:{now:yyyyMMdd}:{now.Hour / SpikeEveryHours}",
            null,
            "Transcriptions are failing",
            $"{failedHour} of {endedHour} in the last hour failed ({AdvisorModel.Pct(share)}), against {AdvisorModel.Pct(week)} this week.{most}",
            FailureNextStep(top.Code),
            "/transcriptions");
    }

    /// <summary>Traffic sources whose sign-ups pay far more often than the rest: worth more of the same.</summary>
    public static IReadOnlyList<AlertDraft> SourcesThatConvert(IReadOnlyList<AdvisorSourceDto> sources, DateTime now)
    {
        var known = sources.Where(s => s.Signups > 0 && s.Source != "Unknown").ToList();
        var signups = known.Sum(s => s.Signups);
        if (signups < SourceSignupsOverall)
            return [];
        var overall = (double)known.Sum(s => s.Paid) / signups;
        return known
            .Where(s => s.Signups >= SourceSignups && s.Paid >= SourcePaid)
            .Select(s => (Source: s, Rate: (double)s.Paid / s.Signups))
            .Where(x => x.Rate >= 2 * overall && x.Rate >= overall + SourceLead)
            .OrderByDescending(x => x.Rate)
            .Select(x => new AlertDraft(
                AdvisorAlert.SourceConverts,
                $"source:{x.Source.Source.ToLowerInvariant()}:{now.Year}:{now.DayOfYear / SourceEveryDays}",
                null,
                $"{x.Source.Source} brings paying customers",
                $"{x.Source.Paid} of {x.Source.Signups} sign-ups from {x.Source.Source} paid ({AdvisorModel.Pct(x.Rate)}), against {AdvisorModel.Pct(overall)} overall in the last {GetAdvisorQueryHandler.SourceDays} days.",
                "Put more there: post again where they came from, or raise that ad’s budget.",
                "/traffic"))
            .ToList();
    }

    public static string PersonUrl(Guid userId) => $"/advisor?person={userId}";

    /// <summary>"25 minutes ago", "3 hours ago".</summary>
    public static string Ago(TimeSpan span)
        => span.TotalMinutes < 90
            ? $"{Math.Max(1, (int)Math.Round(span.TotalMinutes))} minutes ago"
            : $"{(int)Math.Round(span.TotalHours)} hours ago";

    private static string ExitWords(CheckoutExitReason reason) => reason switch
    {
        CheckoutExitReason.Currency => "the price was not in their currency",
        CheckoutExitReason.CardDeclined => "their card was declined",
        CheckoutExitReason.Slow => "the page was slow",
        CheckoutExitReason.TooExpensive => "they said it costs too much",
        CheckoutExitReason.JustLooking => "they said they were just looking",
        _ => "they gave another reason",
    };

    private static string FailureWords(string code) => code switch
    {
        "TRANS_LINK_REFUSED" or "refused" or "blocked" => "YouTube refused the song",
        "TRANS_LINK_POST_REFUSED" or "post_refused" => "a post behind a sign-in wall",
        "JOB_LOST" => "jobs lost in a restart",
        "" => "no reason recorded",
        _ => code,
    };

    private static string FailureNextStep(string code) => code switch
    {
        "TRANS_LINK_REFUSED" or "refused" or "blocked"
            => "YouTube is refusing songs: check System Health for the sign-in cookies, then Activity › Transcriptions.",
        "JOB_LOST" => "The transcriber restarted mid-job: check System Health, then Activity › Transcriptions.",
        _ => "Open Activity › Transcriptions and read “Where they stop”.",
    };
}

/// <summary>The alerts' words as a notification: the title, and what was seen (≤ 60 / 160, as the brief's push).</summary>
public static class AdvisorAlertCopy
{
    public static WebPushNotification One(AdvisorAlert alert)
        => new(Clip(alert.Title, AdvisorPushCopy.TitleMax), Clip(alert.Detail, AdvisorPushCopy.BodyMax),
            $"nf-advisor-alert-{alert.Id:N}", alert.Url, "advisor");

    public static WebPushNotification Several(IReadOnlyList<AdvisorAlert> alerts)
        => new($"{alerts.Count} things need you",
            Clip(string.Join(" · ", alerts.Select(a => a.Title)), AdvisorPushCopy.BodyMax),
            "nf-advisor-alerts", "/advisor", "advisor");

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}

/// <summary>What one look found and did.</summary>
public sealed record AdvisorWatchRun(int Raised, int Drafted, int Pushed)
{
    public static readonly AdvisorWatchRun Nothing = new(0, 0, 0);
}

/// <summary>
/// One look (<c>AdvisorWatchWorker</c>): raises the alerts the rules find that were not already told, has Claude draft
/// the note for the people among them (up to the day's cap), and tells the admins' consoles and phones of what waits.
/// <paramref name="Daily"/> adds the once-a-day reading of traffic sources and the week's decisions when none is written yet.
/// </summary>
public sealed record WatchAdvisorCommand(bool Daily = false) : IRequest<Result<AdvisorWatchRun>>;

/// <summary>An admin put an alert away.</summary>
public sealed record DismissAdvisorAlertCommand(Guid Id) : IRequest<Result>;

public sealed class AdvisorWatchHandlers :
    IRequestHandler<WatchAdvisorCommand, Result<AdvisorWatchRun>>,
    IRequestHandler<DismissAdvisorAlertCommand, Result>
{
    /// <summary>No notification between these hours in Lagos: what is raised then waits for the morning.</summary>
    public const int QuietFromHour = 22;
    public const int QuietUntilHour = 7;

    /// <summary>An alert not told within this long is no longer news: it stays on the page, without a notification.</summary>
    public static readonly TimeSpan PushWithin = TimeSpan.FromHours(12);

    /// <summary>A transcription that ended in the last hour was sent within this long (the queue's longest hold): the rows the failure look reads.</summary>
    public static readonly TimeSpan SentWithin = TimeSpan.FromHours(6);

    /// <summary>Up to this many waiting alerts are told one by one; more are one summary.</summary>
    public const int EachUpTo = 2;

    /// <summary>The page lists alerts this long.</summary>
    public static readonly TimeSpan Shown = TimeSpan.FromDays(7);
    public const int ShownAtMost = 20;

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IClaude _claude;
    private readonly AdvisorSettings _settings;
    private readonly AdvisorBacktestCache _backtest;
    private readonly ISender _sender;
    private readonly IJobEvents _events;
    private readonly IWebPushSender _webPush;
    private readonly IPushSender _push;
    private readonly ILogger<AdvisorWatchHandlers> _logger;
    private readonly AdvisorDriversCache? _drivers;

    public AdvisorWatchHandlers(
        IApplicationDbContext db, IDateTimeProvider clock, IClaude claude, AdvisorSettings settings, AdvisorBacktestCache backtest,
        ISender sender, IJobEvents events, IWebPushSender webPush, IPushSender push, ILogger<AdvisorWatchHandlers> logger,
        AdvisorDriversCache? drivers = null)
    {
        _drivers = drivers;
        _db = db;
        _clock = clock;
        _claude = claude;
        _settings = settings;
        _backtest = backtest;
        _sender = sender;
        _events = events;
        _webPush = webPush;
        _push = push;
        _logger = logger;
    }

    public async Task<Result<AdvisorWatchRun>> Handle(WatchAdvisorCommand request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        // Keeps the first-week measurement in hand (read again when its six hours are up): people's Home tips quote it
        // and never read it themselves.
        if (_drivers is not null)
            await _drivers.ReadAsync(_db, now, ct);
        var drafts = new List<AlertDraft>();
        drafts.AddRange(await PeopleAsync(now, ct));
        if (await FailuresAsync(now, ct) is { } failing)
            drafts.Add(failing);
        if (request.Daily)
        {
            var page = await _sender.Send(new GetAdvisorQuery(), ct);
            if (page.IsSuccess)
                drafts.AddRange(AdvisorSignals.SourcesThatConvert(page.Value.Sources, now));
            await WeeklyDecisionsAsync(ct);
        }

        // Only what was not already told (the key is the claim; one API instance looks).
        var keys = drafts.Select(d => d.Key).Distinct().ToList();
        var told = keys.Count == 0
            ? []
            : (await _db.AdvisorAlerts.AsNoTracking().Where(a => keys.Contains(a.Key)).Select(a => a.Key).ToListAsync(ct)).ToHashSet();
        var raised = drafts.Where(d => !told.Contains(d.Key)).DistinctBy(d => d.Key)
            .Select(d => AdvisorAlert.Create(d.Kind, d.Key, d.UserId, d.Title, d.Detail, d.NextStep, d.Url, now))
            .ToList();
        if (raised.Count > 0)
        {
            _db.AdvisorAlerts.AddRange(raised);
            await _db.SaveChangesAsync(ct);
        }

        var drafted = await DraftAsync(raised, now, ct);
        var pushed = await TellAsync(now, ct);
        if (raised.Count > 0)
            AdminLiveFeed.Tell(_events, AdminAttentionRules.FeedEvent);
        return new AdvisorWatchRun(raised.Count, drafted, pushed);
    }

    /// <summary>The week's decisions, when none is written this week yet: a refusal (written, too few people, Claude off) is no failure of the look.</summary>
    private async Task WeeklyDecisionsAsync(CancellationToken ct)
    {
        if (!_settings.WeeklyDecisions || !_claude.Ready)
            return;
        try
        {
            await _sender.Send(new WriteAdvisorDecisionsCommand(Automatic: true), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The Advisor could not write the week's decisions.");
        }
    }

    public async Task<Result> Handle(DismissAdvisorAlertCommand request, CancellationToken ct)
    {
        var alert = await _db.AdvisorAlerts.FirstOrDefaultAsync(a => a.Id == request.Id, ct);
        if (alert is null)
            return Error.NotFound("ADVISOR_ALERT_NOT_FOUND", "That alert is gone.");
        alert.Dismiss(_clock.UtcNow);
        await _db.SaveChangesAsync(ct);
        AdminLiveFeed.Tell(_events, AdminAttentionRules.FeedEvent);
        return Result.Success();
    }

    /// <summary>
    /// The alerts the page shows: not put away, of the last week, without the people who have paid since. A Notes pack is
    /// not paying here (it buys credits, not time), so it never puts away a member going quiet.
    /// </summary>
    public static async Task<IReadOnlyList<AdvisorAlertDto>> OpenAsync(IApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var since = now - Shown;
        var alerts = await db.AdvisorAlerts.AsNoTracking()
            .Where(a => a.DismissedAtUtc == null && a.CreatedAtUtc > since)
            .OrderByDescending(a => a.CreatedAtUtc).Take(ShownAtMost * 2).ToListAsync(ct);
        var people = alerts.Where(a => a.UserId != null).Select(a => a.UserId!.Value).Distinct().ToList();
        var paid = people.Count == 0
            ? []
            : await db.PaymentTransactions.AsNoTracking()
                .Where(p => people.Contains(p.UserId) && p.UpdatedAtUtc > since
                            && (p.Status == PaymentStatus.Verified || p.Status == PaymentStatus.Completed)
                            && !db.Plans.Any(plan => plan.Id == p.PlanId && (plan.Interval == BillingInterval.NotesPack || plan.Interval == BillingInterval.CarolPack)))
                .Select(p => new { p.UserId, PaidAtUtc = p.UpdatedAtUtc }).ToListAsync(ct);
        return alerts
            .Where(a => a.UserId is null || !paid.Any(p => p.UserId == a.UserId && p.PaidAtUtc > a.CreatedAtUtc))
            .Take(ShownAtMost)
            .Select(a => new AdvisorAlertDto(a.Id, a.Kind, a.UserId, a.Title, a.Detail, a.NextStep, a.Url, a.CreatedAtUtc, a.DraftedAtUtc != null))
            .ToList();
    }

    /// <summary>How many of those alerts came after <paramref name="since"/>: the Advisor's badge.</summary>
    public static async Task<int> NewSinceAsync(IApplicationDbContext db, DateTime since, DateTime now, CancellationToken ct)
        => (await OpenAsync(db, now, ct)).Count(a => a.CreatedAtUtc > since);

    private async Task<IReadOnlyList<AlertDraft>> PeopleAsync(DateTime now, CancellationToken ct)
    {
        var from = now - AdvisorSignals.MomentFresh;
        var moments = new List<AdvisorMoment>();

        var plans = await _db.Plans.AsNoTracking().Select(p => new { p.Id, p.Name }).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var checkouts = await _db.RealPayments().AsNoTracking()
            .Where(p => p.CreatedAtUtc >= from && p.Provider != PaymentProvider.GooglePlay
                        && p.Status != PaymentStatus.Verified && p.Status != PaymentStatus.Completed)
            .Select(p => new { p.UserId, p.CreatedAtUtc, p.PlanId }).ToListAsync(ct);
        // A checkout someone paid after (the same plan again, or one song instead) was not left.
        var paidSince = await _db.RealPayments().AsNoTracking()
            .Where(p => p.CreatedAtUtc >= from && (p.Status == PaymentStatus.Verified || p.Status == PaymentStatus.Completed))
            .Select(p => new { p.UserId, p.CreatedAtUtc }).ToListAsync(ct);
        moments.AddRange(checkouts
            .Where(c => !paidSince.Any(p => p.UserId == c.UserId && p.CreatedAtUtc >= c.CreatedAtUtc))
            .Select(c => new AdvisorMoment(c.UserId, AdvisorSignals.Checkout, c.CreatedAtUtc, plans.GetValueOrDefault(c.PlanId))));

        var refusals = await _db.RealLogs().AsNoTracking()
            .Where(l => l.CreatedAtUtc >= from && l.UserId != null && l.Status == TranscriptionLog.Refused
                        && (l.FailureCode == "BILLING_FREE_TIER_LIMIT" || l.FailureCode == "BILLING_SONG_NOT_FREE"))
            .Select(l => new { UserId = l.UserId!.Value, l.CreatedAtUtc }).ToListAsync(ct);
        moments.AddRange(refusals.Select(r => new AdvisorMoment(r.UserId, AdvisorSignals.Limit, r.CreatedAtUtc)));

        var appTaps = await _db.RealAppEvents().AsNoTracking()
            .Where(e => e.OccurredAtUtc >= from && e.Name == TrialFunnelReport.LockedTapAppEvent)
            .Select(e => new { e.UserId, At = e.OccurredAtUtc }).ToListAsync(ct);
        var webTaps = await _db.RealWebEvents().AsNoTracking()
            .Where(e => e.OccurredAtUtc >= from && e.Kind == WebEvent.Action && e.Name == TrialFunnelReport.LockedTapWebAction && e.UserId != null)
            .Select(e => new { UserId = e.UserId!.Value, At = e.OccurredAtUtc }).ToListAsync(ct);
        moments.AddRange(appTaps.Concat(webTaps).GroupBy(t => t.UserId)
            .Select(g => new AdvisorMoment(g.Key, AdvisorSignals.Locked, g.Max(t => t.At), Count: g.Count())));

        // Members whose period ends soon, whatever they did lately.
        var endsBy = now.AddDays(AdvisorSignals.QuietWithinDays);
        var ending = await _db.RealSubscriptions().AsNoTracking()
            .Where(s => s.CurrentPeriodEndUtc >= now && s.CurrentPeriodEndUtc <= endsBy).Select(s => s.UserId)
            .Concat(_db.RealChoirs().Where(c => c.CurrentPeriodEndUtc >= now && c.CurrentPeriodEndUtc <= endsBy).Select(c => c.OwnerId))
            .ToListAsync(ct);

        var ids = moments.Select(m => m.UserId).Concat(ending).Distinct().ToList();
        if (ids.Count == 0)
            return [];
        var people = await AdvisorModel.ScoreManyAsync(_db, now, ids, _backtest, ct);

        // Someone just written to is being looked after already.
        var handledSince = now.AddDays(-AdvisorSignals.ReadyEveryDays);
        var handled = (await _db.AdvisorNotes.AsNoTracking()
            .Where(n => n.Kind == AdvisorNoteKind.FollowUp && n.UserId != null && ids.Contains(n.UserId.Value) && n.CreatedAtUtc > handledSince)
            .Select(n => n.UserId!.Value).ToListAsync(ct)).ToHashSet();

        var drafts = new List<AlertDraft>();
        foreach (var p in people.Where(p => !handled.Contains(p.Facts.UserId)))
        {
            if (AdvisorSignals.ReadyToPay(p, moments, now) is { } ready)
                drafts.Add(ready);
            if (AdvisorSignals.GoingQuiet(p, now) is { } quiet)
                drafts.Add(quiet);
        }
        return drafts;
    }

    private async Task<AlertDraft?> FailuresAsync(DateTime now, CancellationToken ct)
    {
        // The log knows every ending and why (a job's own row carries a code only when it was lost or its link refused).
        // Only the hour's rows are read (sent up to SentWithin ago, ended in the hour); the week is two counts.
        var hour = now.AddHours(-1);
        var sentSince = now - SentWithin;
        var lastHour = (await _db.RealLogs().AsNoTracking()
                .Where(l => l.CreatedAtUtc >= sentSince && (l.Status == TranscriptionLog.Done || l.Status == TranscriptionLog.Failed))
                .Select(l => new { l.CreatedAtUtc, l.FinishedAtUtc, l.Status, l.FailureCode, l.FailureStage }).ToListAsync(ct))
            .Select(l => new { At = l.FinishedAtUtc ?? l.CreatedAtUtc, Failed = l.Status == TranscriptionLog.Failed, Code = l.FailureCode ?? l.FailureStage ?? "" })
            .Where(l => l.At >= hour)
            .ToList();
        var failedHour = lastHour.Count(l => l.Failed);
        // Too few failures to be a spike: the week is not asked for at all.
        if (failedHour < AdvisorSignals.SpikeFailures)
            return null;
        var week = now.AddDays(-7);
        var failedWeek = await _db.RealLogs().CountAsync(l => l.CreatedAtUtc >= week && l.Status == TranscriptionLog.Failed, ct);
        var endedWeek = failedWeek + await _db.RealLogs().CountAsync(l => l.CreatedAtUtc >= week && l.Status == TranscriptionLog.Done, ct);
        var codes = lastHour.Where(l => l.Failed && l.Code.Length > 0).GroupBy(l => l.Code)
            .Select(g => (Code: g.Key, Count: g.Count())).OrderByDescending(x => x.Count).ToList();
        return AdvisorSignals.FailureSpike(failedHour, lastHour.Count, failedWeek, endedWeek, codes, now);
    }

    /// <summary>Claude's note for the people just raised, so their alert opens on it: up to the day's cap, and never past the day's asks.</summary>
    private async Task<int> DraftAsync(IReadOnlyList<AdvisorAlert> raised, DateTime now, CancellationToken ct)
    {
        var people = raised.Where(a => a.UserId != null).ToList();
        if (people.Count == 0 || !_claude.Ready || _settings.AlertDraftsPerDay <= 0)
            return 0;
        var day = GetAdvisorQueryHandler.ReportingDayStart(now);
        var left = _settings.AlertDraftsPerDay - await _db.AdvisorAlerts.CountAsync(a => a.DraftedAtUtc >= day, ct);
        var drafted = 0;
        foreach (var alert in people.Take(Math.Max(0, left)))
        {
            try
            {
                var reading = await _sender.Send(new DraftAdvisorReadingCommand(alert.UserId!.Value), ct);
                if (reading.IsFailure)
                {
                    if (reading.Error.Code == AdvisorAiErrors.AsksSpent.Code)
                        break;
                    continue;
                }
                alert.MarkDrafted(now);
                drafted++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "The Advisor could not draft the note for an alert.");
            }
        }
        if (drafted > 0)
            await _db.SaveChangesAsync(ct);
        return drafted;
    }

    /// <summary>
    /// Tells the admins of the alerts still waiting to be told: by day only, at most the day's cap, a few one by one and
    /// more as one summary. An alert counts as told once sent, whoever was there to receive it.
    /// </summary>
    private async Task<int> TellAsync(DateTime now, CancellationToken ct)
    {
        var lagosHour = (now + FreeTier.WestAfricaOffset).Hour;
        if (lagosHour >= QuietFromHour || lagosHour < QuietUntilHour || _settings.AlertPushesPerDay <= 0)
            return 0;
        var day = GetAdvisorQueryHandler.ReportingDayStart(now);
        var left = _settings.AlertPushesPerDay - await _db.AdvisorAlerts.CountAsync(a => a.PushedAtUtc >= day, ct);
        if (left <= 0)
            return 0;
        var since = now - PushWithin;
        var waiting = await _db.AdvisorAlerts
            .Where(a => a.PushedAtUtc == null && a.DismissedAtUtc == null && a.CreatedAtUtc > since)
            .OrderBy(a => a.CreatedAtUtc).ToListAsync(ct);
        if (waiting.Count == 0)
            return 0;

        var notifications = waiting.Count <= Math.Min(EachUpTo, left)
            ? waiting.Select(AdvisorAlertCopy.One).ToList()
            : [AdvisorAlertCopy.Several(waiting)];
        var phones = await AdminAlertDevices.ReadAsync(AdminAlertDevices.Query(_db), _db, ct);
        foreach (var notification in notifications)
        {
            await AdminConsolePush.SendToAdminsAsync(_db, _webPush, notification, ct);
            if (phones.Count > 0)
                await _push.SendToDevicesAsync(phones.Select(p => p.Token).ToList(), new PushMessage(
                    notification.Title, notification.Body, new Dictionary<string, string> { ["kind"] = "advisor" },
                    Sound: "default", ChannelId: "admin-activity", TimeToLiveSeconds: 3600), ct);
        }
        foreach (var alert in waiting)
            alert.MarkPushed(now);
        await _db.SaveChangesAsync(ct);
        return waiting.Count;
    }
}
