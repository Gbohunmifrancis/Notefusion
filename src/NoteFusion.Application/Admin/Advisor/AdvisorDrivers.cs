using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Analytics.Queries;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Admin.Advisor;

/// <summary>
/// One thing people did (or were) in their first week, against one outcome: how many did it, how many of each group got
/// the outcome, and how sure the difference is (<see cref="AdvisorDriverMath"/>).
/// </summary>
/// <param name="Reach">The share of the people who did it.</param>
/// <param name="Lift">The outcome's rate among those who did it over the rate among those who did not; null when either is unknown or the second is zero.</param>
/// <param name="PValue">Fisher's exact test, two-sided: the chance of a split at least this uneven if doing it made no difference.</param>
/// <param name="Strength">"clear" (p under 0.01), "likely" (under 0.05), "hint" (under 0.15), "none", or "few" when a group is too small to say.</param>
/// <param name="Direction">"more" when those who did it got the outcome more often, "less" when less often, "same".</param>
/// <param name="Extra">
/// How many more of the people who did not do it would have got the outcome at the rate of those who did: the size of
/// the lever if the link were cause, which this cannot show. Zero unless the direction is "more".
/// </param>
public sealed record AdvisorDriverDto(
    string Key,
    string Label,
    int Did,
    int DidGot,
    int DidNot,
    int DidNotGot,
    double Reach,
    double? RateWith,
    double? RateWithout,
    double? Lift,
    double PValue,
    string Strength,
    string Direction,
    double Extra);

/// <summary>One outcome ("paid", "stayed") over the people read, with every behaviour against it, the surest first.</summary>
public sealed record AdvisorOutcomeDto(string Key, string Label, int People, int Got, double? BaseRate, IReadOnlyList<AdvisorDriverDto> Drivers);

/// <summary>
/// <c>GET /api/admin/advisor/drivers</c>: what the people who pay, and the people who come back, did in their first week
/// that the others did not. Measured in code over everyone who joined in the window; Claude's decisions on it, when
/// written, ride along.
/// </summary>
public sealed record AdvisorDriversDto(
    DateTime FromUtc,
    DateTime ToUtc,
    int People,
    IReadOnlyList<AdvisorOutcomeDto> Outcomes,
    AdvisorDecisionsDto? Decisions = null,
    DateTime? DecisionsAtUtc = null);

/// <summary>One person of the cohort: what they did in their first week (all of it, and only what came before they paid) and what became of them.</summary>
public sealed record DriverPerson(IReadOnlySet<string> DidInWeek, IReadOnlySet<string> DidBeforePaying, bool Paid, bool Stayed);

/// <summary>The counting and the test, apart from the database so it can be checked on made-up people.</summary>
public static class AdvisorDriverMath
{
    /// <summary>A group smaller than this says nothing either way.</summary>
    public const int MinGroup = 8;

    public const double Clear = 0.01;
    public const double Likely = 0.05;
    public const double Hint = 0.15;

    public const string Paid = "paid";
    public const string Stayed = "stayed";

    /// <summary>Each outcome with every behaviour against it: the surest differences first, then the bigger levers.</summary>
    public static IReadOnlyList<AdvisorOutcomeDto> Outcomes(IReadOnlyList<DriverPerson> people, IReadOnlyList<(string Key, string Label)> behaviours)
        =>
        [
            Outcome(Paid, "Paid within 30 days", people, behaviours, p => p.Paid, p => p.DidBeforePaying),
            Outcome(Stayed, "Came back after the first week", people, behaviours, p => p.Stayed, p => p.DidInWeek),
        ];

    private static AdvisorOutcomeDto Outcome(
        string key, string label, IReadOnlyList<DriverPerson> people, IReadOnlyList<(string Key, string Label)> behaviours,
        Func<DriverPerson, bool> got, Func<DriverPerson, IReadOnlySet<string>> did)
    {
        var total = people.Count(got);
        var rows = behaviours.Select(b =>
        {
            int a = 0, bb = 0, c = 0, d = 0;
            foreach (var p in people)
            {
                var didIt = did(p).Contains(b.Key);
                var gotIt = got(p);
                if (didIt && gotIt) a++;
                else if (didIt) bb++;
                else if (gotIt) c++;
                else d++;
            }
            return Row(b.Key, b.Label, a, bb, c, d);
        }).ToList();
        return new AdvisorOutcomeDto(key, label, people.Count, total, people.Count == 0 ? null : (double)total / people.Count,
            rows.OrderBy(r => Rank(r.Strength)).ThenByDescending(r => r.Extra).ThenBy(r => r.PValue).ToList());
    }

    /// <summary>One behaviour's row from its 2×2 table: did and got, did and did not get, did not and got, neither.</summary>
    public static AdvisorDriverDto Row(string key, string label, int didGot, int didMissed, int didNotGot, int didNotMissed)
    {
        var did = didGot + didMissed;
        var didNot = didNotGot + didNotMissed;
        var all = did + didNot;
        double? with = did == 0 ? null : (double)didGot / did;
        double? without = didNot == 0 ? null : (double)didNotGot / didNot;
        var p = Fisher(didGot, didMissed, didNotGot, didNotMissed);
        var strength = did < MinGroup || didNot < MinGroup ? "few"
            : p < Clear ? "clear"
            : p < Likely ? "likely"
            : p < Hint ? "hint"
            : "none";
        var direction = with is null || without is null || Math.Abs(with.Value - without.Value) < 1e-9 ? "same"
            : with > without ? "more" : "less";
        return new AdvisorDriverDto(
            key, label, did, didGot, didNot, didNotGot,
            all == 0 ? 0 : (double)did / all,
            with, without,
            with is { } w && without is > 0 and var wo ? w / wo : null,
            p, strength, direction,
            direction == "more" ? Math.Round((with!.Value - without!.Value) * didNot, 1) : 0);
    }

    private static int Rank(string strength) => strength switch { "clear" => 0, "likely" => 1, "hint" => 2, "none" => 3, _ => 4 };

    /// <summary>
    /// Fisher's exact test, two-sided, on the table [[a, b], [c, d]]: the summed chance of every table with the same
    /// margins that is no likelier than the one seen. Exact, so it holds for the handful of payers a young product has.
    /// </summary>
    public static double Fisher(int a, int b, int c, int d)
    {
        var n = a + b + c + d;
        if (n == 0)
            return 1;
        var row1 = a + b;
        var col1 = a + c;
        var logs = new double[n + 1];
        for (var i = 1; i <= n; i++)
            logs[i] = logs[i - 1] + Math.Log(i);
        double LogChoose(int from, int take) => logs[from] - logs[take] - logs[from - take];
        var denominator = LogChoose(n, col1);
        double LogP(int x) => LogChoose(row1, x) + LogChoose(n - row1, col1 - x) - denominator;

        var seen = LogP(a);
        var low = Math.Max(0, col1 - (n - row1));
        var high = Math.Min(row1, col1);
        double sum = 0;
        for (var x = low; x <= high; x++)
        {
            var lp = LogP(x);
            if (lp <= seen + 1e-7)
                sum += Math.Exp(lp);
        }
        return Math.Min(1, sum);
    }
}

/// <summary>
/// Reads the cohort: customers (never the team) who joined between <see cref="OutcomeDays"/> + <see cref="CohortDays"/>
/// and <see cref="OutcomeDays"/> days ago, so each has had the same 30 days to pay or come back; what each did in the
/// <see cref="FirstDays"/> days after joining; whether they paid within the 30 (the checkout that was paid opened in them)
/// and whether they did anything from day 8 to day 30. For "paid", only what came before that checkout opened counts, so
/// what Pro unlocks is never read as a reason for buying it.
/// </summary>
public static class AdvisorDriversReader
{
    public const int CohortDays = 90;
    public const int OutcomeDays = 30;
    public const int FirstDays = 7;
    public const int MaxPeople = 5000;

    public static readonly IReadOnlyList<(string Key, string Label)> Behaviours =
    [
        ("day1", "Transcribed on the first day"),
        ("first_ok", "Their first transcription came out"),
        ("first_failed", "Their first transcription failed"),
        ("two_jobs", "Transcribed twice or more"),
        ("link", "Sent a song link"),
        ("kept", "Opened or named a saved sheet"),
        ("played", "Pressed play on a result"),
        ("locked", "Tapped locked playback"),
        ("parts", "Asked for four parts"),
        ("learn_part", "Opened Learn my part"),
        ("practised", "Sang a practice drill or exercise"),
        ("shared", "Shared a sheet or folder"),
        ("exported", "Exported or downloaded a sheet"),
        ("two_days", "Came on two or more days"),
        ("limit", "Met the free limit"),
        ("spot_on", "Called a transcription spot on"),
        ("off", "Called a transcription off or close"),
        ("support", "Wrote to support"),
        ("phone", "Signed up in the phone app"),
        ("preview", "Kept a website preview"),
        ("ad", "Came from a Meta ad"),
    ];

    private static readonly Dictionary<string, string> ActivityKeys = new()
    {
        ["library.share"] = "shared",
        ["library.sharefolder"] = "shared",
        ["choirs.share"] = "shared",
        ["transcriptions.harmonise"] = "parts",
        ["preview.claim"] = "preview",
    };

    private static readonly Dictionary<string, string> AppKeys = new()
    {
        ["result_play"] = "played",
        [TrialFunnelReport.LockedTapAppEvent] = "locked",
        ["practice_started"] = "learn_part",
        ["score_exported"] = "exported",
        ["sheet_shared"] = "shared",
        ["folder_shared"] = "shared",
    };

    private static readonly Dictionary<string, string> WebKeys = new()
    {
        ["Played sheet"] = "played",
        [TrialFunnelReport.LockedTapWebAction] = "locked",
        ["Practice started"] = "learn_part",
        ["Shared sheet"] = "shared",
        ["Shared folder"] = "shared",
        ["Asked for harmony"] = "parts",
        ["Downloaded PDF"] = "exported",
        ["Downloaded MIDI"] = "exported",
        ["Downloaded MusicXML"] = "exported",
        ["Downloaded solfa"] = "exported",
        ["Downloaded SATB parts"] = "exported",
    };

    public static async Task<AdvisorDriversDto> ReadAsync(IApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var to = now.AddDays(-OutcomeDays);
        var from = to.AddDays(-CohortDays);
        var users = await db.RealUsers().AsNoTracking()
            .Where(u => u.CreatedAt >= from && u.CreatedAt < to)
            .OrderByDescending(u => u.CreatedAt).Take(MaxPeople)
            .Select(u => new { u.Id, u.CreatedAt, u.SignupSource })
            .ToListAsync(ct);
        if (users.Count == 0)
            return new AdvisorDriversDto(from, to, 0, AdvisorDriverMath.Outcomes([], Behaviours));
        var ids = users.Select(u => u.Id).ToList();
        var weekEnd = to.AddDays(FirstDays);

        // What happened, each as (who, what, when); the per-person windows are applied below.
        var marks = new List<(Guid UserId, string Key, DateTime At)>();
        var seen = new List<(Guid UserId, DateTime At)>();

        var jobs = await db.TranscriptionJobs.AsNoTracking()
            .Where(j => ids.Contains(j.UserId) && j.CreatedAtUtc >= from && j.CreatedAtUtc < now)
            // Settled without a result is a failure, whatever the reason: the row keeps a code only for a lost job or a refused link.
            .Select(j => new { j.UserId, j.CreatedAtUtc, j.Kind, Failed = j.SettledAtUtc != null && j.ResultJson == null, Done = j.ResultJson != null })
            .ToListAsync(ct);
        seen.AddRange(jobs.Select(j => (j.UserId, j.CreatedAtUtc)));
        marks.AddRange(jobs.Where(j => j.Kind == TranscriptionJobKind.Link).Select(j => (j.UserId, "link", j.CreatedAtUtc)));

        var practice = await db.PracticeSessions.AsNoTracking()
            .Where(p => ids.Contains(p.UserId) && p.CreatedAtUtc >= from && p.CreatedAtUtc < now)
            .Select(p => new { p.UserId, p.CreatedAtUtc }).ToListAsync(ct);
        seen.AddRange(practice.Select(p => (p.UserId, p.CreatedAtUtc)));
        marks.AddRange(practice.Select(p => (p.UserId, "practised", p.CreatedAtUtc)));

        var activity = await db.UserActivities.AsNoTracking()
            .Where(a => ids.Contains(a.UserId) && a.OccurredAtUtc >= from && a.OccurredAtUtc < now)
            .Select(a => new { a.UserId, a.Name, a.OccurredAtUtc }).ToListAsync(ct);
        seen.AddRange(activity.Select(a => (a.UserId, a.OccurredAtUtc)));
        marks.AddRange(activity.Where(a => ActivityKeys.ContainsKey(a.Name)).Select(a => (a.UserId, ActivityKeys[a.Name], a.OccurredAtUtc)));

        var appNames = AppKeys.Keys.ToList();
        var app = await db.AppEvents.AsNoTracking()
            .Where(e => ids.Contains(e.UserId) && e.OccurredAtUtc >= from && e.OccurredAtUtc < weekEnd && appNames.Contains(e.Name))
            .Select(e => new { e.UserId, e.Name, e.OccurredAtUtc }).ToListAsync(ct);
        marks.AddRange(app.Select(e => (e.UserId, AppKeys[e.Name], e.OccurredAtUtc)));

        var webNames = WebKeys.Keys.ToList();
        var web = await db.WebEvents.AsNoTracking()
            .Where(e => e.UserId != null && ids.Contains(e.UserId.Value) && e.Kind == WebEvent.Action
                        && e.OccurredAtUtc >= from && e.OccurredAtUtc < weekEnd && e.Name != null && webNames.Contains(e.Name))
            .Select(e => new { UserId = e.UserId!.Value, Name = e.Name!, e.OccurredAtUtc }).ToListAsync(ct);
        marks.AddRange(web.Select(e => (e.UserId, WebKeys[e.Name], e.OccurredAtUtc)));

        var kept = await db.Transcriptions.AsNoTracking()
            .Where(t => ids.Contains(t.UserId) && t.CreatedAtUtc >= from && t.CreatedAtUtc < weekEnd && (!t.SavedAutomatically || t.OpenedAtUtc != null))
            .Select(t => new { t.UserId, At = t.OpenedAtUtc ?? t.CreatedAtUtc }).ToListAsync(ct);
        marks.AddRange(kept.Select(t => (t.UserId, "kept", t.At)));

        var refused = await db.TranscriptionLogs.AsNoTracking()
            .Where(l => l.UserId != null && ids.Contains(l.UserId.Value) && l.CreatedAtUtc >= from && l.CreatedAtUtc < weekEnd
                        && l.Status == TranscriptionLog.Refused
                        && (l.FailureCode == "BILLING_FREE_TIER_LIMIT" || l.FailureCode == "BILLING_SONG_NOT_FREE"))
            .Select(l => new { UserId = l.UserId!.Value, l.CreatedAtUtc }).ToListAsync(ct);
        marks.AddRange(refused.Select(l => (l.UserId, "limit", l.CreatedAtUtc)));

        var verdicts = await db.UserFeedback.AsNoTracking()
            .Where(f => ids.Contains(f.UserId) && f.Kind == UserFeedback.TranscriptionKind && f.CreatedAtUtc >= from && f.CreatedAtUtc < weekEnd)
            .Select(f => new { f.UserId, f.Rating, f.CreatedAtUtc }).ToListAsync(ct);
        marks.AddRange(verdicts.Where(v => v.Rating == 5).Select(v => (v.UserId, "spot_on", v.CreatedAtUtc)));
        marks.AddRange(verdicts.Where(v => v.Rating is 1 or 3).Select(v => (v.UserId, "off", v.CreatedAtUtc)));

        var support = await db.SupportMessages.AsNoTracking()
            .Where(m => m.AdminId == null && !m.Automatic && m.CreatedAtUtc >= from && m.CreatedAtUtc < weekEnd)
            .Join(db.SupportConversations.Where(c => c.UserId != null && ids.Contains(c.UserId.Value)),
                m => m.ConversationId, c => c.Id, (m, c) => new { UserId = c.UserId!.Value, m.CreatedAtUtc })
            .ToListAsync(ct);
        marks.AddRange(support.Select(m => (m.UserId, "support", m.CreatedAtUtc)));

        var fromAd = (await db.MetaAdClicks.AsNoTracking()
            .Where(c => c.UserId != null && ids.Contains(c.UserId.Value))
            .Select(c => c.UserId!.Value).Distinct().ToListAsync(ct)).ToHashSet();

        var paidAt = (await db.PaymentTransactions.AsNoTracking()
                .Where(p => ids.Contains(p.UserId) && (p.Status == PaymentStatus.Verified || p.Status == PaymentStatus.Completed))
                .Select(p => new { p.UserId, p.CreatedAtUtc }).ToListAsync(ct))
            .GroupBy(p => p.UserId).ToDictionary(g => g.Key, g => g.Min(p => p.CreatedAtUtc));

        var marksBy = marks.ToLookup(m => m.UserId);
        var seenBy = seen.ToLookup(s => s.UserId, s => s.At);
        var jobsBy = jobs.ToLookup(j => j.UserId);

        var people = new List<DriverPerson>(users.Count);
        foreach (var u in users)
        {
            var end = u.CreatedAt.AddDays(FirstDays);
            var paid = paidAt.TryGetValue(u.Id, out var at) && at < u.CreatedAt.AddDays(OutcomeDays) ? at : (DateTime?)null;
            var stayed = seenBy[u.Id].Any(s => s >= u.CreatedAt.AddDays(FirstDays + 1) && s < u.CreatedAt.AddDays(OutcomeDays));

            HashSet<string> Did(DateTime until)
            {
                var did = marksBy[u.Id].Where(m => m.At >= u.CreatedAt && m.At < until).Select(m => m.Key).ToHashSet();
                var own = jobsBy[u.Id].Where(j => j.CreatedAtUtc < until).OrderBy(j => j.CreatedAtUtc).ToList();
                if (own.Count > 0)
                {
                    if (own[0].CreatedAtUtc < u.CreatedAt.AddDays(1))
                        did.Add("day1");
                    if (own[0].Failed)
                        did.Add("first_failed");
                    else if (own[0].Done)
                        did.Add("first_ok");
                    if (own.Count >= 2)
                        did.Add("two_jobs");
                }
                if (seenBy[u.Id].Where(s => s >= u.CreatedAt && s < until).Select(s => s.Date).Distinct().Count() >= 2)
                    did.Add("two_days");
                // What they were rather than did holds whenever it is read.
                if (u.SignupSource == "mobile")
                    did.Add("phone");
                if (fromAd.Contains(u.Id))
                    did.Add("ad");
                return did;
            }

            var inWeek = Did(end);
            var beforePaying = paid is { } p && p < end ? Did(p) : inWeek;
            people.Add(new DriverPerson(inWeek, beforePaying, paid is not null, stayed));
        }

        return new AdvisorDriversDto(from, to, people.Count, AdvisorDriverMath.Outcomes(people, Behaviours));
    }
}

/// <summary>The cohort moves by the day and reads three months of rows, so it is kept for <see cref="Keep"/>. Single instance.</summary>
public sealed class AdvisorDriversCache
{
    public static readonly TimeSpan Keep = TimeSpan.FromHours(6);

    private readonly object _gate = new();
    private (AdvisorDriversDto Drivers, DateTime At)? _kept;

    public AdvisorDriversDto? Get(DateTime now)
    {
        lock (_gate)
            return _kept is { } k && now - k.At < Keep && now >= k.At ? k.Drivers : null;
    }

    public void Set(AdvisorDriversDto drivers, DateTime now)
    {
        lock (_gate)
            _kept = (drivers, now);
    }

    public async Task<AdvisorDriversDto> ReadAsync(IApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        if (Get(now) is { } kept)
            return kept;
        var read = await AdvisorDriversReader.ReadAsync(db, now, ct);
        Set(read, now);
        return read;
    }
}
