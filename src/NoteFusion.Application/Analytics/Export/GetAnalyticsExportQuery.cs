using System.Globalization;
using System.Reflection;
using System.Text;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Activity.Queries;
using NoteFusion.Application.Admin.Advisor;
using NoteFusion.Application.Analytics.Dtos;
using NoteFusion.Application.Analytics.Queries;
using NoteFusion.Application.Analytics.Seo;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Tuning;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Analytics.Export;

/*
 * The console's "Export for AI" (GET /api/admin/analytics/export, web-admin /export): every analytics page's aggregates
 * for one window as one Markdown document, under a fixed preamble (export-preamble.md: what NoteFusion is, how to read
 * the numbers, and what we want from an LLM), so the owner can hand it to ChatGPT, Claude or Gemini.
 *
 * Privacy: aggregates only. Each section is written from fields chosen here (an allowlist), never a DTO dumped whole: no
 * name, email address, account or device id, address, token, payment reference, words a person typed or per-person row.
 * AnalyticsExportScrub masks anything shaped like an email address, an id or a token on the way out as a safety net.
 *
 * Each section reads its page's own query through MediatR and runs on its own: one that fails is a line saying so.
 */

/// <summary>Builds the export for the last <paramref name="Days"/> days (7, 28 or 90).</summary>
public sealed record GetAnalyticsExportQuery(int Days = GetAnalyticsExportQuery.DefaultDays) : IRequest<Result<AnalyticsExportDto>>
{
    public const int DefaultDays = 28;

    public static readonly IReadOnlyList<int> AllowedDays = [7, 28, 90];
}

/// <param name="Key">A stable name for the section ("overview", "seo"…).</param>
/// <param name="Ok">False when the section could not be read; <paramref name="Error"/> says why.</param>
public sealed record AnalyticsExportSectionDto(string Key, string Title, bool Ok, string? Error = null);

/// <param name="Markdown">The whole document: preamble, then a section per page.</param>
/// <param name="Bytes">Its size in UTF-8 bytes.</param>
public sealed record AnalyticsExportDto(
    string Markdown,
    DateTime GeneratedAtUtc,
    DateTime FromUtc,
    DateTime ToUtc,
    int Days,
    int Bytes,
    IReadOnlyList<AnalyticsExportSectionDto> Sections);

public static class AnalyticsExportErrors
{
    public static readonly Error DaysNotAllowed = Error.Validation(
        "ANALYTICS_EXPORT_DAYS", "The export covers the last 7, 28 or 90 days.");
}

/// <summary>The fixed preamble, embedded from <c>export-preamble.md</c>.</summary>
public static class AnalyticsExportPreamble
{
    private static readonly Lazy<string> Text = new(() =>
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("NoteFusion.AnalyticsExportPreamble.md")
                           ?? throw new InvalidOperationException("The embedded NoteFusion.AnalyticsExportPreamble.md is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n");
    });

    public static string Markdown => Text.Value;
}

public sealed class GetAnalyticsExportQueryHandler : IRequestHandler<GetAnalyticsExportQuery, Result<AnalyticsExportDto>>
{
    /// <summary>The document's ceiling: past it the tail is cut and the cut said, so a pasted export always fits a chat.</summary>
    public const int MaxBytes = 150 * 1024;

    /// <summary>Rows in a long list (pages, searches, posts); shorter lists show what they have.</summary>
    private const int Long = 30;

    /// <summary>The blog's own posts and queued topics are listed whole, so a suggested post is never one the blog has.</summary>
    private const int MaxPostsListed = 400;

    private readonly ISender _sender;
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IAuditLogger _audit;
    private readonly AdvisorDriversCache _drivers;
    private readonly ILogger<GetAnalyticsExportQueryHandler> _log;

    public GetAnalyticsExportQueryHandler(
        ISender sender, IApplicationDbContext db, IDateTimeProvider clock, IAuditLogger audit, AdvisorDriversCache drivers,
        ILogger<GetAnalyticsExportQueryHandler> log)
    {
        _sender = sender;
        _db = db;
        _clock = clock;
        _audit = audit;
        _drivers = drivers;
        _log = log;
    }

    private sealed record Window(int Days, DateTime From, DateTime To, DateTime FromUtc, DateTime ToUtc, DateOnly FirstDay, DateOnly LastDay)
    {
        public string Says => $"the last {Days} days ({Fmt.Date(FirstDay)} to {Fmt.Date(LastDay)}, West Africa Time)";
    }

    private sealed record Section(string Key, string Title, Func<Window, CancellationToken, Task<ExportMarkdown>> Write);

    /// <summary>A section's query answered with an error: shown as the reason the section is not available.</summary>
    private sealed class Unavailable(string reason) : Exception(reason);

    public async Task<Result<AnalyticsExportDto>> Handle(GetAnalyticsExportQuery request, CancellationToken ct)
    {
        if (!GetAnalyticsExportQuery.AllowedDays.Contains(request.Days))
            return AnalyticsExportErrors.DaysNotAllowed;

        var now = _clock.UtcNow;
        var lastDay = AnalyticsRange.LocalDateOf(now);
        var firstDay = lastDay.AddDays(-(request.Days - 1));
        var from = firstDay.ToDateTime(TimeOnly.MinValue);
        var to = lastDay.ToDateTime(TimeOnly.MinValue);
        var range = AnalyticsRange.Create(from, to, request.Days, now);
        if (range.IsFailure)
            return range.Error;
        var window = new Window(request.Days, from, to, range.Value.FromUtc, range.Value.ToUtc, firstDay, lastDay);

        var body = new StringBuilder();
        var sections = new List<AnalyticsExportSectionDto>();
        foreach (var section in Sections())
        {
            body.Append("\n## ").Append(section.Title).Append("\n\n");
            try
            {
                body.Append(await section.Write(window, ct));
                sections.Add(new AnalyticsExportSectionDto(section.Key, section.Title, true));
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                var reason = ex is Unavailable ? ex.Message : "it could not be read just now";
                if (ex is not Unavailable)
                    _log.LogWarning(ex, "Analytics export: the {Section} section failed", section.Key);
                body.Append("Not available: ").Append(reason).Append(".\n");
                sections.Add(new AnalyticsExportSectionDto(section.Key, section.Title, false, reason));
            }
        }

        var failed = sections.Count(s => !s.Ok);
        var head = new StringBuilder()
            .Append("# NoteFusion analytics export\n\n")
            .Append($"Generated {now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC. ")
            .Append($"Window: {window.Says}. ")
            .Append($"{sections.Count} sections, {sections.Count - failed} read")
            .Append(failed == 0 ? "" : $", {failed} not available")
            .Append(". Size: {SIZE}. Aggregates only: no personal data.\n\n")
            .Append(AnalyticsExportPreamble.Markdown.TrimEnd())
            .Append("\n\n---\n\n# The numbers\n\n")
            .Append("Sections: ").Append(string.Join(" · ", sections.Select(s => s.Ok ? s.Title : $"{s.Title} (not available)"))).Append(".\n");

        var text = AnalyticsExportScrub.Scrub(head.ToString() + body + "\n---\n\nEnd of export ({SIZE}).\n");
        text = Fit(text);
        var size = SizeLine(Encoding.UTF8.GetByteCount(text));
        text = text.Replace("{SIZE}", size);
        var bytes = Encoding.UTF8.GetByteCount(text);

        _audit.Record(AdminAuditAction.ExportAnalytics, null,
            $"Exported the analytics for AI: the last {request.Days} days, {bytes / 1024.0:0.#} KB, {failed} section(s) not available.");
        await _db.SaveChangesAsync(ct);

        return new AnalyticsExportDto(text, now, window.FromUtc, window.ToUtc, request.Days, bytes, sections);
    }

    private static string SizeLine(int bytes)
        => $"{(bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture)} KB, about {(bytes / 4).ToString("N0", CultureInfo.InvariantCulture)} tokens";

    /// <summary>Cuts the document at <see cref="MaxBytes"/> (at a line) and says so.</summary>
    private static string Fit(string text)
    {
        if (Encoding.UTF8.GetByteCount(text) <= MaxBytes)
            return text;
        var cut = text[..Math.Min(text.Length, MaxBytes - 512)];
        var line = cut.LastIndexOf('\n');
        return (line > 0 ? cut[..line] : cut) + "\n\n---\n\nThe export was cut here to stay under 150 KB ({SIZE}).\n";
    }

    private async Task<T> Read<T>(IRequest<Result<T>> query, CancellationToken ct)
    {
        var result = await _sender.Send(query, ct);
        return result.IsSuccess ? result.Value : throw new Unavailable(result.Error.Message.TrimEnd('.'));
    }

    private IEnumerable<Section> Sections() =>
    [
        new("overview", "Overview: accounts, transcriptions and membership", Overview),
        new("growth", "Growth: renewals, free to paid, the trial and checkouts", Growth),
        new("unpaid-checkouts", "Unpaid checkouts", UnpaidCheckouts),
        new("insights", "Insights: countries, the path to paying, retention", Insights),
        new("engagement", "Engagement", Engagement),
        new("traffic", "Website traffic", Traffic),
        new("blog", "Blog, hymn and tool pages", Blog),
        new("seo", "Google Search and AI assistants", Seo),
        new("hymns", "Hymns recognised", Hymns),
        new("practice", "Practice", Practice),
        new("listen", "Listen from anywhere (Android)", Listen),
        new("notes", "Notes, the chat assistant", Notes),
        new("drivers", "What drives paying and coming back", Drivers),
        new("engine", "Engine feedback: verdicts and corrections", Engine),
        new("failures", "Where transcriptions stop", Failures),
    ];

    // ── Overview ────────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<ExportMarkdown> Overview(Window w, CancellationToken ct)
    {
        var o = await Read(new GetAnalyticsOverviewQuery(w.From, w.To), ct);
        var u = o.Users;
        var t = o.Transcriptions;
        var m = o.Membership;
        var md = new ExportMarkdown()
            .Line($"Accounts, transcriptions and Pro over {w.Says}, against the {w.Days} days before. Customers only.")
            .Sub("Accounts")
            .Facts(
                ("Accounts, all time", Fmt.N(u.TotalUsers)),
                ("New accounts", Fmt.Change(u.NewUsers, u.NewUsersPrevious)),
                ("Accounts that signed in", Fmt.Change(u.ActiveUsers, u.ActiveUsersPrevious)),
                ("Seen today", Fmt.N(u.ActiveToday)),
                ("With Google sign-in", Fmt.N(u.GoogleVerifiedUsers)),
                ("Password only", Fmt.N(u.PasswordOnlyUsers)),
                ("Deactivated", Fmt.N(u.DeactivatedUsers)))
            .Sub("Transcriptions")
            .Facts(
                ("Transcriptions with a result", Fmt.Change(t.TotalTranscribed, t.TotalTranscribedPrevious)),
                ("Sheets saved", Fmt.Change(t.TotalSaved, t.TotalSavedPrevious)),
                ("Jobs succeeded (incl. website previews)", Fmt.N(t.SucceededCount)),
                ("Jobs failed", Fmt.N(t.FailedCount)),
                ("Jobs still running", Fmt.N(t.InFlightCount)),
                ("Success rate", Fmt.Pct(t.SuccessRate)),
                ("Average confidence", Fmt.Pct(t.AverageConfidence)),
                ("Hymn recognised and offered", Fmt.N(t.HymnMatchesOffered)),
                ("Saved as the hymnbook version", Fmt.N(t.HymnVersionsSaved)))
            .Sub("Membership (Pro and choirs)")
            .Facts(
                ("Pro now", Fmt.N(m.ActiveMembers)),
                ("Paid", Fmt.N(m.PaidMembers)),
                ("Gifted", Fmt.N(m.GiftedMembers)),
                ("Lifetime", Fmt.N(m.LifetimeMembers)),
                ("New members in the window", Fmt.N(m.NewMembers)),
                ("Lapsed in the window", Fmt.N(m.LapsedMembers)),
                ("Choirs running", Fmt.N(m.ActiveChoirs)),
                ("Choir singers (seats)", Fmt.N(m.ChoirSingers)),
                ("Revenue collected in the window", Fmt.Money(m.Revenue)),
                ("Monthly run rate of running memberships", Fmt.Money(m.MonthlyRunRate)),
                ("Song credits used this month", Fmt.N(m.SongsUsedThisMonth)),
                ("Members out of songs this month", Fmt.N(m.MembersOutOfSongs)))
            .Line().Line("Members by plan:").Line()
            .Counts("Plan", m.MembersByPlan)
            .Sub("Where accounts come from (all time)")
            .Counts("Signed up on", o.SignupSources)
            .Line()
            .Counts("Sign-up method", o.SignupMethods)
            .Line()
            .Counts("Phones registered for push, by platform", o.DevicePlatforms)
            .Sub("Website funnel")
            .Facts(
                ("Website previews (try box)", Fmt.Change(o.WebFunnel.Previews, o.WebFunnel.PreviewsPrevious)),
                ("Browsers that previewed", Fmt.N(o.WebFunnel.PreviewDevices)),
                ("Previews that worked", Fmt.N(o.WebFunnel.PreviewsSucceeded)),
                ("Web sign-ups", Fmt.Change(o.WebFunnel.WebSignups, o.WebFunnel.WebSignupsPrevious)),
                ("Web sign-ups that came from a preview", Fmt.N(o.WebFunnel.SignupsFromPreview)),
                ("Web sign-ups that saved a sheet", Fmt.N(o.WebFunnel.WebSignupsWhoSaved)),
                ("Sheets shared by link", Fmt.N(o.WebFunnel.SharesCreated)),
                ("Shared-link opens, all time", Fmt.N(o.WebFunnel.ShareViews)),
                ("Pro started by web sign-ups", Fmt.N(o.WebFunnel.WebProConversions)))
            .Sub("Most common keys of saved sheets")
            .Counts("Key", o.TopKeys, 12)
            .Sub("Weekly sign-up cohorts: came back after the day they joined")
            .Table(["Week from", "Joined", "Came back", "Rate"],
                o.Retention.Select(r => new[] { Fmt.Date(r.CohortStart), Fmt.N(r.CohortSize), Fmt.N(r.ReturnedCount), Fmt.Pct(r.RetentionRate) }), 16)
            .Sub("Per day");
        var saved = o.TranscriptionsPerDay.ToDictionary(d => d.Date, d => d.Count);
        return md.Table(["Date", "Sign-ups", "Sheets saved"],
            o.SignupsPerDay.Select(d => new[] { Fmt.Date(d.Date), Fmt.N(d.Count), Fmt.N(saved.GetValueOrDefault(d.Date)) }), 100);
    }

    // ── Growth ──────────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<ExportMarkdown> Growth(Window w, CancellationToken ct)
    {
        var g = await Read(new GetGrowthQuery(w.From, w.To), ct);
        var r = g.Renewals;
        var md = new ExportMarkdown()
            .Line($"Renewals, free to paid by price set, the first-transcription trial, failures by kind, phones and why checkouts end unpaid, over {w.Says}. Customers only.")
            .Sub("Renewals (memberships due to end in the window)")
            .Facts(
                ("Due in the window", Fmt.N(r.DueInWindow)),
                ("Renewed early", Fmt.N(r.RenewedEarly)),
                ($"Renewed late (within {r.GraceDays} days)", Fmt.N(r.RenewedLate)),
                ("Lapsed", Fmt.N(r.Lapsed)),
                ("Still deciding", Fmt.N(r.Deciding)),
                ("Renewal rate", Fmt.Pct(r.RenewalRate)),
                ("Ending in the next 7 days", Fmt.N(r.EndingIn7Days)),
                ("Ending in the next 30 days", Fmt.N(r.EndingIn30Days)))
            .Line()
            .Counts("Ending in 30 days, by kind", r.EndingIn30DaysByKind)
            .Sub("Free to paid, by price set (accounts that joined in the window)")
            .Table(["Price set", "Signed up", "Transcribed", "Reached free limit", "Opened checkout", "Paid", "Paid rate", "Median days to pay"],
                g.FreeToPaid.Select(s => new[]
                {
                    s.Set, Fmt.N(s.SignedUp), Fmt.N(s.Transcribed), Fmt.N(s.ReachedFreeLimit), Fmt.N(s.StartedCheckout),
                    Fmt.N(s.Paid), Fmt.Pct(s.PaidRate), Fmt.D(s.MedianDaysToPay)
                }));

        var tr = g.Trial;
        md.Sub("The first-transcription trial")
            .Line($"The trial is {Fmt.N(tr.TrialTranscriptions)} transcription with everything Pro has; a result under the accuracy floor is handed back free up to {Fmt.N(tr.LowAccuracyPasses)} times an account. "
                  + "The funnel follows the accounts whose trial started in the window, however far each got since.")
            .Line()
            .Facts(
                ("Accounts created in the window", Fmt.N(tr.SignedUp)),
                ("… that have started a trial", Fmt.N(tr.SignedUpStartedTrial)),
                ("Trials started in the window (funnel top)", Fmt.N(tr.Started)),
                ("A trial transcription counted (came out well)", Fmt.N(tr.CountedOne)),
                ("Trial spent", Fmt.N(tr.UsedBoth)),
                ("Transcribed again after the trial", Fmt.N(tr.CameBack)),
                ("Tapped locked playback or Learn my part", Fmt.N(tr.TappedLocked)),
                ("Opened a checkout", Fmt.N(tr.OpenedCheckout)),
                ("Paid", Fmt.N(tr.Paid)),
                ("… for Pro or a choir", Fmt.N(tr.PaidMembership)),
                ("… for one song", Fmt.N(tr.PaidSong)),
                ("Paid rate (of trials started)", Fmt.Pct(tr.PaidRate)),
                ("Median days from trial to paying", Fmt.D(tr.MedianDaysToPay)),
                ("Low-accuracy results handed back free", Fmt.N(tr.WaivedJobs)),
                ("Accounts given one", Fmt.N(tr.WaivedAccounts)),
                ("Accounts that used every pass", Fmt.N(tr.WaivedAtCap)),
                ("Trial transcriptions that failed", Fmt.N(tr.FailedTrialJobs)));

        var h = g.Transcriptions;
        md.Sub("Transcriptions by kind")
            .Table(["Kind", "Started", "Succeeded", "Failed", "Running", "Failure rate"],
                h.ByKind.Select(k => new[] { k.Kind, Fmt.N(k.Started), Fmt.N(k.Succeeded), Fmt.N(k.Failed), Fmt.N(k.Running), Fmt.Pct(k.FailureRate) }))
            .Line()
            .Facts(("Song links tried", Fmt.N(h.LinkAttempts)), ("Links refused", Fmt.N(h.LinkRefused)), ("Links failed", Fmt.N(h.LinkFailed)))
            .Line()
            .Counts("Why links failed (worker's words)", h.LinkProblems, 15);

        var a = g.AppVersions;
        md.Sub("Android app builds on customers' phones (now)")
            .Facts(("Latest build", a.LatestBuild.ToString(CultureInfo.InvariantCulture)), ("Phones", Fmt.N(a.Phones)),
                ("Seen in 30 days", Fmt.N(a.Recent)), ("On the latest build", Fmt.N(a.OnLatestBuild)))
            .Line()
            .Table(["Build", "Phones", "Seen in 30 days", "Android", "iOS"],
                a.Builds.Select(b => new[] { b.Build.ToString(CultureInfo.InvariantCulture), Fmt.N(b.Phones), Fmt.N(b.Recent), Fmt.N(b.Android), Fmt.N(b.Ios) }), 12);

        var x = g.CheckoutExits;
        md.Sub("Why checkouts end unpaid (by payment provider)")
            .Table(["Provider", "Opened", "Came back unpaid", "Answered why", "Paid", "Confirming", $"Closed within {x.QuickSeconds}s", "Declined", "Left after looking", "Transfer started"],
                x.Providers.Select(p => new[]
                {
                    p.Provider, Fmt.N(p.Opened), Fmt.N(p.CameBackUnpaid), Fmt.N(p.Answered), Fmt.N(p.Paid), Fmt.N(p.Confirming),
                    Fmt.N(p.ClosedQuickly), Fmt.N(p.Declined), Fmt.N(p.LeftAfterLooking), Fmt.N(p.TransferStarted)
                }))
            .Line()
            .Line("\"What stopped you?\" answers, by provider:")
            .Line()
            .Table(["Answer", .. x.Providers.Select(p => p.Provider)],
                x.Providers.SelectMany(p => p.Reasons.Select(reason => reason.Reason)).Distinct().Select(reason => (IReadOnlyList<string>)
                    [reason.ToString(), .. x.Providers.Select(p => Fmt.N(p.Reasons.Where(c => c.Reason == reason).Sum(c => c.Count)))]));

        var ads = g.Ads;
        return md.Sub("Banner ads (phone, free accounts after the trial)")
            .Facts(("Ads on", Fmt.YesNo(ads.Enabled)))
            .Line()
            .Table(["Group", "Signed up", "Spent trial", "Active in 7 days", "Paid", "Paid membership", "Paid rate", "Saw ads", "Ad impressions"],
                new[] { ("Shown ads", ads.Shown), ("Not shown", ads.NotShown) }.Select(group => new[]
                {
                    group.Item1, Fmt.N(group.Item2.SignedUp), Fmt.N(group.Item2.SpentTrial), Fmt.N(group.Item2.ActiveLast7Days),
                    Fmt.N(group.Item2.Paid), Fmt.N(group.Item2.PaidMembership), Fmt.Pct(group.Item2.PaidRate), Fmt.N(group.Item2.SawAds),
                    Fmt.N(group.Item2.Impressions)
                }));
    }

    // ── Unpaid checkouts (counts only: never who) ─────────────────────────────────────────────────────────────────

    private async Task<ExportMarkdown> UnpaidCheckouts(Window w, CancellationToken ct)
    {
        var d = await Read(new GetUnpaidCheckoutsQuery(w.From, w.To), ct);
        var rows = d.Rows;
        var seconds = rows.Where(r => r.SecondsOpen is not null).Select(r => r.SecondsOpen!.Value).OrderBy(s => s).ToList();
        var median = seconds.Count == 0 ? (double?)null : seconds.Count % 2 == 1
            ? seconds[seconds.Count / 2]
            : (seconds[seconds.Count / 2 - 1] + seconds[seconds.Count / 2]) / 2.0;

        IEnumerable<IReadOnlyList<string>> By(Func<UnpaidCheckoutDto, string> key)
            => rows.GroupBy(key).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => (IReadOnlyList<string>)[g.Key, Fmt.N(g.Count()), Fmt.N(g.Count(r => r.PaidLaterAtUtc is not null))]);

        return new ExportMarkdown()
            .Line($"Every checkout opened and not paid in {w.Says}, as counts. Customers only; no person, amount or payment reference.")
            .Line()
            .Facts(
                ("Checkouts opened and not paid", Fmt.N(d.Total)),
                ("Counted below", Fmt.N(rows.Count)),
                ("Came back to the app or site unpaid", Fmt.N(rows.Count(r => r.CameBack))),
                ("Answered \"What stopped you?\"", Fmt.N(rows.Count(r => r.Reason is not null))),
                ($"Closed within {d.QuickSeconds} s", Fmt.N(rows.Count(r => r.SecondsOpen is { } s && s <= d.QuickSeconds))),
                ("Median seconds the checkout was open", Fmt.D(median, 0)),
                ("Paid later anyway", Fmt.N(rows.Count(r => r.PaidLaterAtUtc is not null))))
            .Sub("By provider").Table(["Provider", "Unpaid", "Paid later"], By(r => r.Provider))
            .Sub("By plan").Table(["Plan", "Unpaid", "Paid later"], By(r => r.PlanName ?? "unknown"))
            .Sub("By currency").Table(["Currency", "Unpaid", "Paid later"], By(r => r.Currency))
            .Sub("By client").Table(["Client", "Unpaid", "Paid later"], By(r => r.Client.ToString()))
            .Sub("What the payment page saw last").Table(["Signal", "Unpaid", "Paid later"], By(r => r.Attempt?.ToString() ?? "nothing recorded"))
            .Sub("The answer they gave").Table(["Answer", "Unpaid", "Paid later"], By(r => r.Reason?.ToString() ?? "no answer"));
    }

    // ── Insights ────────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<ExportMarkdown> Insights(Window w, CancellationToken ct)
    {
        var i = await Read(new GetInsightsQuery(w.From, w.To), ct);
        var k = i.Kpis;
        var md = new ExportMarkdown()
            .Line($"Who comes, from where, what they do and where they drop out on the way to paying, over {w.Says}. Customers only.")
            .Line()
            .Facts(
                ("Accounts", Fmt.N(k.Accounts)),
                ("New accounts", Fmt.N(k.NewAccounts)),
                ("Active accounts", Fmt.N(k.ActiveAccounts)),
                ("Transcriptions", Fmt.N(k.Transcriptions)),
                ("Paid conversions", Fmt.N(k.PaidConversions)),
                ("Median session (minutes)", Fmt.D(k.MedianSessionMinutes)),
                ("Median minutes from sign-up to first transcription", Fmt.D(k.MedianMinutesToFirstTranscription)),
                ("Transcription success rate", Fmt.Pct(k.SuccessRate)))
            .Sub("Countries")
            .Table(["Country", "Accounts", "Active", "Transcriptions", "Pro"],
                i.Countries.Select(c => new[] { c.Country, Fmt.N(c.Accounts), Fmt.N(c.Active), Fmt.N(c.Transcriptions), Fmt.N(c.Pro) }))
            .Sub("The path to paying (accounts at each step)")
            .Table(["Step", "Accounts"], i.Funnel.Select(f => new[] { f.Step, Fmt.N(f.Count) }))
            .Sub("Session length").Counts("Length", i.SessionLengths)
            .Sub("Time from sign-up to first transcription").Counts("Time", i.TimeToFirstTranscription)
            .Sub("How long jobs take")
            .Table(["Kind", "Jobs", "Median seconds", "90th percentile seconds"],
                i.JobDurations.Select(j => new[] { j.Kind, Fmt.N(j.Count), Fmt.D(j.MedianSeconds, 0), Fmt.D(j.P90Seconds, 0) }))
            .Sub("Weekly cohorts: share active in each week after joining");
        var weeks = i.Retention.Count == 0 ? 0 : i.Retention.Max(r => r.Weeks.Count);
        md.Table(["Week from", "Joined", .. Enumerable.Range(0, weeks).Select(n => $"W{n}")],
            i.Retention.Select(r => (IReadOnlyList<string>)[Fmt.Date(r.CohortStart), Fmt.N(r.Size), .. r.Weeks.Select(Fmt.Pct)]), 12);

        var signups = i.DailySignups.ToDictionary(d => d.Date);
        var jobs = i.DailyTranscriptions.ToDictionary(d => d.Date);
        return md.Sub("Per day")
            .Table(["Date", "Active new", "Active returning", "Sign-ups web", "Sign-ups app", "Recordings", "Song links", "Song uploads", "Website previews", "Failed"],
                i.DailyActive.Select(d =>
                {
                    var s = signups.GetValueOrDefault(d.Date);
                    var j = jobs.GetValueOrDefault(d.Date);
                    return new[]
                    {
                        Fmt.Date(d.Date), Fmt.N(d.New), Fmt.N(d.Returning), Fmt.N(s?.Web ?? 0), Fmt.N(s?.App ?? 0),
                        Fmt.N(j?.Recording ?? 0), Fmt.N(j?.SongLink ?? 0), Fmt.N(j?.SongUpload ?? 0), Fmt.N(j?.Preview ?? 0), Fmt.N(j?.Failed ?? 0)
                    };
                }), 100);
    }

    // ── Engagement ──────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<ExportMarkdown> Engagement(Window w, CancellationToken ct)
    {
        var e = await Read(new GetEngagementQuery(w.From, w.To, Top: 0), ct);
        return new ExportMarkdown()
            .Line($"How often accounts come and what they do, over {w.Says}. An account is active on a day it transcribed, saved, acted in the web app or signed in. Customers only.")
            .Line()
            .Facts(
                ("Active accounts", Fmt.N(e.ActiveUsers)),
                ("… new in the window", Fmt.N(e.NewActiveUsers)),
                ("… returning", Fmt.N(e.ReturningActiveUsers)),
                ("Active today (DAU)", Fmt.N(e.Dau)),
                ("Active in 7 days (WAU)", Fmt.N(e.Wau)),
                ("Active in 30 days (MAU)", Fmt.N(e.Mau)),
                ("Average daily active", Fmt.D(e.AverageDau)),
                ("Stickiness (average DAU / MAU)", Fmt.Pct(e.Stickiness)))
            .Sub("Accounts by transcriptions in the window").Counts("Transcriptions", e.UsersByTranscriptions)
            .Sub("Transcriptions by client").Counts("Client", e.TranscriptionsByClient)
            .Sub("Transcriptions by kind").Counts("Kind", e.TranscriptionsByKind)
            .Sub("Transcriptions by weekday (West Africa Time)").Counts("Weekday", e.TranscriptionsByWeekday)
            .Sub("Transcriptions by hour (West Africa Time)").Counts("Hour", e.TranscriptionsByHour);
    }

    // ── Traffic ─────────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<ExportMarkdown> Traffic(Window w, CancellationToken ct)
    {
        var t = await Read(new GetTrafficQuery(w.From, w.To), ct);
        var s = t.Summary;
        static IEnumerable<IReadOnlyList<string>> Rows(IEnumerable<TrafficRowDto> rows)
            => rows.Select(r => (IReadOnlyList<string>)[r.Label, Fmt.N(r.Visitors), Fmt.N(r.Count)]);

        var md = new ExportMarkdown()
            .Line($"The website and web app's visits from the site's own tracker, over {w.Says}. Only browsers that accepted cookies are counted; the phone app is not in these figures.")
            .Line()
            .Facts(
                ("Visitors", Fmt.Change(s.Visitors, s.VisitorsPrevious)),
                ("Visits", Fmt.Change(s.Visits, s.VisitsPrevious)),
                ("Page views", Fmt.Change(s.Pageviews, s.PageviewsPrevious)),
                ("Views per visit", $"{Fmt.D(s.ViewsPerVisit, 2)} (previous {Fmt.D(s.ViewsPerVisitPrevious, 2)})"),
                ("Bounce rate", Fmt.PctChange(s.BounceRate, s.BounceRatePrevious)),
                ("Average visit (seconds)", $"{Fmt.D(s.AvgVisitSeconds, 0)} (previous {Fmt.D(s.AvgVisitSecondsPrevious, 0)})"));
        if (t.Truncated)
            md.Line().Line("The window held more events than the page reads; the newest were counted.");

        md.Sub("Sources").Table(["Source", "Visitors", "Visits"], Rows(t.Sources))
            .Sub("Campaign tags: utm_source").Table(["utm_source", "Visitors", "Visits"], Rows(t.UtmSources), 15)
            .Sub("Campaign tags: utm_medium").Table(["utm_medium", "Visitors", "Visits"], Rows(t.UtmMediums), 15)
            .Sub("Campaign tags: utm_campaign").Table(["utm_campaign", "Visitors", "Visits"], Rows(t.UtmCampaigns), 15)
            .Sub("Link tags (?ref= / ?via=)").Table(["ref", "Visitors", "Visits"], Rows(t.RefLinks), 15)
            .Sub("Pages").Table(["Page", "Visitors", "Views"], Rows(t.Pages), Long)
            .Sub("Entry pages").Table(["Page", "Visitors", "Visits"], Rows(t.EntryPages), 20)
            .Sub("Exit pages").Table(["Page", "Visitors", "Visits"], Rows(t.ExitPages), 20)
            .Sub("Countries").Table(["Country", "Visitors", "Visits"], Rows(t.Countries))
            .Sub("Devices").Table(["Device", "Visitors", "Visits"], Rows(t.Devices))
            .Sub("Browsers").Table(["Browser", "Visitors", "Visits"], Rows(t.Browsers), 10)
            .Sub("Systems").Table(["System", "Visitors", "Visits"], Rows(t.Systems), 10)
            .Sub("Goals (actions and clicks that matter)")
            .Table(["Kind", "Goal", "Visitors", "Times", "Share of visitors"],
                t.Goals.Select(g => new[] { g.Kind, g.Name, Fmt.N(g.Visitors), Fmt.N(g.Count), Fmt.Pct(g.Rate) }), Long);
        if (!t.Hourly)
            md.Sub("Per day").Table(["Date", "Visitors", "Page views"],
                t.Series.Select(p => new[] { Fmt.Date(p.At), Fmt.N(p.Visitors), Fmt.N(p.Pageviews) }), 100);
        return md;
    }

    // ── Blog ────────────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<ExportMarkdown> Blog(Window w, CancellationToken ct)
    {
        var b = await Read(new GetBlogAnalyticsQuery(w.From, w.To), ct);
        var k = b.Kpis;
        // What the blog already has and has queued, so a suggested post is never one we have (titles are our own, public words).
        var posts = await _db.BlogPosts.AsNoTracking()
            .Where(p => p.Status != BlogPostStatus.Archived)
            .Select(p => new { p.Slug, p.Title, p.Status })
            .ToListAsync(ct);
        var topics = await _db.BlogTopics.AsNoTracking()
            .Where(t => t.Status == BlogTopicStatus.Unused)
            .OrderBy(t => t.Position)
            .Select(t => new { t.Slug, t.Keyword })
            .ToListAsync(ct);
        return new ExportMarkdown()
            .Line($"The blog, hymn pages, free tools and comparison pages over {w.Says}. Sign-ups, transcribers and payers are first touch over {b.AttributionWindowDays} days and are floors (only browsers that signed in or previewed on the web are tied to an account).")
            .Line()
            .Facts(
                ("Page views", Fmt.N(k.Views)),
                ("Visitors", Fmt.N(k.Visitors)),
                ("New visitors", Fmt.N(k.NewVisitors)),
                ("Readers (half the page and 30 s)", Fmt.N(k.Readers)),
                ("Read rate", Fmt.Pct(k.ReadRate)),
                ("Read to the end", Fmt.N(k.CompleteReads)),
                ("Average active seconds", Fmt.D(k.AvgActiveSeconds, 0)),
                ("Call-to-action clicks", Fmt.N(k.CtaClicks)),
                ("Converter tries on tool pages", Fmt.N(k.ConverterTries)),
                ("Sign-ups (first touch)", Fmt.N(k.SignupsFromBlog)),
                ("Transcribers (first touch)", Fmt.N(k.TranscribersFromBlog)),
                ("Payers (first touch)", Fmt.N(k.PayersFromBlog)),
                ("Sign-ups assisted", Fmt.N(k.AssistedSignups)),
                ("Transcribers assisted", Fmt.N(k.AssistedTranscribers)),
                ("Payers assisted", Fmt.N(k.AssistedPayers)))
            .Sub("Funnel")
            .Table(["Stage", "Count", "Approximate"], b.Funnel.Select(f => new[] { f.Label, Fmt.N(f.Count), Fmt.YesNo(f.Approximate) }))
            .Sub("Pages (most viewed first)")
            .Table(["Page", "Kind", "Views", "Visitors", "Readers", "Read rate", "Avg active s", "CTA clicks", "Hymn plays", "Entry visitors", "Sign-ups", "Transcribers", "Payers", "Converter tries"],
                b.Posts.OrderByDescending(p => p.Views).ThenBy(p => p.Path, StringComparer.Ordinal).Select(p => new[]
                {
                    p.Path, p.Kind, Fmt.N(p.Views), Fmt.N(p.Visitors), Fmt.N(p.Readers), Fmt.Pct(p.ReadRate), Fmt.D(p.AvgActiveSeconds, 0),
                    Fmt.N(p.CtaClicks), Fmt.N(p.HymnPlays), Fmt.N(p.EntryVisitors), Fmt.N(p.Signups), Fmt.N(p.Transcribers), Fmt.N(p.Payers),
                    Fmt.N(p.ConverterTries)
                }), Long)
            .Sub("Where blog visitors came from")
            .Table(["Source", "Visitors", "Readers", "Sign-ups", "Transcribers"],
                b.Sources.Select(s => new[] { s.Source, Fmt.N(s.Visitors), Fmt.N(s.Readers), Fmt.N(s.Signups), Fmt.N(s.Transcribers) }))
            .Sub("The first page of a visit that led somewhere")
            .Table(["Entry page", "Visitors", "Sign-ups", "Transcribers", "Payers"],
                b.TopEntries.Select(e => new[] { e.Path, Fmt.N(e.Visitors), Fmt.N(e.Signups), Fmt.N(e.Transcribers), Fmt.N(e.Payers) }), 20)
            .Sub("Campaigns")
            .Table(["Campaign", "Visitors", "Sign-ups"], b.Campaigns.Select(c => new[] { c.Campaign, Fmt.N(c.Visitors), Fmt.N(c.Signups) }), 15)
            .Sub("Shares by network")
            .Table(["Network", "Shares"], b.Shares.Select(s => new[] { s.Network, Fmt.N(s.Count) }))
            .Sub("Posts the blog already has (live, scheduled or in draft)")
            .Table(["Page", "Title", "Status"],
                posts.OrderBy(p => p.Slug, StringComparer.Ordinal)
                    .Select(p => new[] { "/blog/" + p.Slug, p.Title, p.Status.ToString() }), MaxPostsListed)
            .Sub("Topics waiting in the writer's queue (next first)")
            .Table(["Page", "Search"], topics.Select(t => new[] { "/blog/" + t.Slug, t.Keyword }), MaxPostsListed);
    }

    // ── Search Console and AI assistants ───────────────────────────────────────────────────────────────────────────

    private async Task<ExportMarkdown> Seo(Window w, CancellationToken ct)
    {
        // Never fresh: the copy kept six hours is used, so building the export does not spend a Search Console read.
        var d = await Read(new GetSeoInsightsQuery(Fresh: false), ct);
        var s = d.Search;
        var md = new ExportMarkdown();
        const string site = "https://notefusion.studio";
        static string PathOf(string? page) => page is null ? "–" : page.StartsWith(site, StringComparison.Ordinal) ? page[site.Length..] is { Length: > 0 } p ? p : "/" : page;
        static IEnumerable<IReadOnlyList<string>> Queries(IEnumerable<SeoQueryDto> rows) => rows.Select(q => (IReadOnlyList<string>)
            [q.Query, PathOf(q.Page), Fmt.N(q.Clicks), Fmt.N(q.ClicksBefore), Fmt.N(q.Impressions), Fmt.D(q.Position), Fmt.D(q.PositionBefore)]);
        static IEnumerable<IReadOnlyList<string>> Pages(IEnumerable<SeoPageDto> rows) => rows.Select(p => (IReadOnlyList<string>)
            [PathOf(p.Page), Fmt.N(p.Clicks), Fmt.N(p.ClicksBefore), Fmt.N(p.Impressions), Fmt.D(p.Position), Fmt.D(p.PositionBefore)]);
        string[] queryHeads = ["Search", "Page shown", "Clicks", "Clicks before", "Impressions", "Position", "Position before"];
        string[] pageHeads = ["Page", "Clicks", "Clicks before", "Impressions", "Position", "Position before"];

        if (!s.Connected)
            md.Line($"Google Search Console is not connected, so Google's numbers are missing: {(s.Problem ?? "no reason given").TrimEnd('.')}.");
        else
        {
            md.Line($"Google Search for notefusion.studio, {Fmt.Date(s.From)} to {Fmt.Date(s.To)} (Search Console's last 28 complete days, its own window), against {Fmt.Date(s.BeforeFrom)} to {Fmt.Date(s.BeforeTo)}. The site's own name is left out of the searches.")
                .Line()
                .Table(["Measure", "Now", "Before"],
                [
                    ["Clicks", Fmt.N(s.Now?.Clicks ?? 0), Fmt.N(s.Before?.Clicks ?? 0)],
                    ["Impressions", Fmt.N(s.Now?.Impressions ?? 0), Fmt.N(s.Before?.Impressions ?? 0)],
                    ["Click-through rate", Fmt.Pct(s.Now?.Ctr), Fmt.Pct(s.Before?.Ctr)],
                    ["Average position", Fmt.D(s.Now?.Position), Fmt.D(s.Before?.Position)],
                ])
                .Sub("Top searches").Table(queryHeads, Queries(s.TopQueries), Long)
                .Sub("Searches close to page one (positions 8 to 20, 10+ impressions)").Table(queryHeads, Queries(s.NearPageOne), Long)
                .Sub("Pages losing clicks").Table(pageHeads, Pages(s.Losing), 15)
                .Sub("Pages gaining clicks").Table(pageHeads, Pages(s.Gaining), 15);
        }

        var ai = d.Ai;
        return md.Sub("Visits from AI assistants")
            .Line($"Our own visit records, {Fmt.Date(ai.From)} to {Fmt.Date(ai.To)}, by the referring site or ChatGPT's utm_source: {Fmt.N(ai.Visits)} visits (before: {Fmt.N(ai.VisitsBefore)}) from {Fmt.N(ai.Visitors)} visitors.")
            .Line().Line("By assistant:").Line()
            .Table(["Assistant", "Visits", "Visits before"], ai.Assistants.Select(a => new[] { a.Assistant, Fmt.N(a.Visits), Fmt.N(a.VisitsBefore) }))
            .Line().Line("Where they landed:").Line()
            .Table(["Landing page", "Visits"], ai.Landing.Select(p => new[] { p.Path, Fmt.N(p.Visits) }), 15);
    }

    // ── Hymns recognised ────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<ExportMarkdown> Hymns(Window w, CancellationToken ct)
    {
        var h = await Read(new GetRecognisedHymnsQuery(w.From, w.To, IncludeInternal: false), ct);
        return new ExportMarkdown()
            .Line($"The hymns and famous pieces the engine recognised in people's transcriptions over {w.Says}: what people sing. Customers only.")
            .Line()
            .Facts(
                ("Finished transcriptions", Fmt.N(h.Finished)),
                ("A hymn or piece recognised", Fmt.N(h.Recognised)),
                ("Accounts behind them", Fmt.N(h.Accounts)),
                ("Kept as the published version", Fmt.N(h.Kept)))
            .Line()
            .Table(["Hymn or piece", "Kind", "Page", "Times", "Accounts", "Kept"],
                h.Hymns.Select(r => new[] { r.Title, r.Kind, r.Url, Fmt.N(r.Times), Fmt.N(r.Accounts), Fmt.N(r.Kept) }), Long);
    }

    // ── Practice ────────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<ExportMarkdown> Practice(Window w, CancellationToken ct)
    {
        var p = await Read(new GetPracticeAnalyticsQuery(w.From, w.To), ct);
        var h = p.Headline;
        var r = p.Retention;
        var md = new ExportMarkdown()
            .Line($"The singing practice path, games and reminders over {w.Says} (each take on the singer's own day). Customers only.")
            .Line()
            .Facts(
                ("People who practised", Fmt.Change(h.Practisers, h.PractisersPrevious)),
                ("… practising for the first time", Fmt.N(h.NewPractisers)),
                ("Practised today / in 7 days / in 30 days", $"{Fmt.N(h.Dau)} / {Fmt.N(h.Wau)} / {Fmt.N(h.Mau)}"),
                ("Average practisers a day", Fmt.D(h.AverageDau)),
                ("Marked takes", Fmt.Change(h.Takes, h.TakesPrevious)),
                ("… drills", Fmt.N(h.Drills)),
                ("… parts", Fmt.N(h.Parts)),
                ("Takes per practiser-day", Fmt.D(h.TakesPerPractiserDay)),
                ("Average mark (0–100)", Fmt.D(h.AverageScore)),
                ("XP earned", Fmt.N(h.XpEarned)))
            .Line()
            .Counts("Practisers by track", h.PractisersByTrack)
            .Sub("Do practisers come back more?")
            .Facts(
                ("Practiser-weeks followed by another active week", $"{Fmt.N(r.PractiserWeeksBack)} of {Fmt.N(r.PractiserWeeks)} ({Fmt.Pct(r.PractiserRate)})"),
                ("Other accounts' weeks followed by another", $"{Fmt.N(r.OtherWeeksBack)} of {Fmt.N(r.OtherWeeks)} ({Fmt.Pct(r.OtherRate)})"))
            .Line()
            .Table(["First practised week", "Singers", "Day 1", "Day 7", "Day 30"],
                r.Cohorts.Select(c => new[] { Fmt.Date(c.WeekStart), Fmt.N(c.Singers), Fmt.Pct(c.D1), Fmt.Pct(c.D7), Fmt.Pct(c.D30) }), 14)
            .Sub("Streaks")
            .Facts(("Freezes used", Fmt.N(p.Streaks.FreezesUsed)), ("Streaks broken", Fmt.N(p.Streaks.StreaksBroken)))
            .Line()
            .Counts("Current streak", p.Streaks.Current)
            .Sub("The path, by grade")
            .Table(["Track", "Grade", "Reached", "Completed", "Takes", "Average mark"],
                p.Path.SelectMany(t => t.Grades.Select(g => new[] { t.Track, g.Label, Fmt.N(g.Reached), Fmt.N(g.Completed), Fmt.N(g.Takes), Fmt.D(g.AverageScore) })), 40);

        var hard = p.Path.SelectMany(t => t.Grades.SelectMany(g => g.Units.Select(u => (t.Track, g.Label, Unit: u))))
            .Where(x => x.Unit.Takes >= 5)
            .OrderBy(x => x.Unit.PassRate ?? 1)
            .ThenByDescending(x => x.Unit.Takes)
            .ToList();
        md.Sub("The hardest units (5+ takes, lowest pass rate first)")
            .Table(["Track", "Grade", "Unit", "Reached", "Completed", "Takes", "Pass rate", "Retry rate", "Step-back rate", "Average mark"],
                hard.Select(x => new[]
                {
                    x.Track, x.Label, x.Unit.Title, Fmt.N(x.Unit.Reached), Fmt.N(x.Unit.Completed), Fmt.N(x.Unit.Takes),
                    Fmt.Pct(x.Unit.PassRate), Fmt.Pct(x.Unit.RetryRate), Fmt.Pct(x.Unit.StepBackRate), Fmt.D(x.Unit.AverageScore)
                }), 10);

        var a = p.Allowance;
        md.Sub("The daily allowance of marked takes")
            .Facts(
                ("Free / Pro limit a day", $"{a.FreeLimit} / {a.ProLimit}"),
                ("Singers of drills", Fmt.N(a.DrillSingers)),
                ("Hit the limit (free / Pro)", $"{Fmt.N(a.HitLimit)} ({Fmt.N(a.HitFreeLimit)} / {Fmt.N(a.HitProLimit)})"),
                ("Days a limit was hit", Fmt.N(a.LimitDays)),
                ("Free accounts that hit it", Fmt.N(a.FreeHitters)),
                ("… then bought (membership / one song)", $"{Fmt.N(a.Bought)} ({Fmt.N(a.BoughtMembership)} / {Fmt.N(a.BoughtSingle)})"),
                ("Conversion after the limit", Fmt.Pct(a.ConversionRate)));

        var rem = p.Reminders;
        return md.Sub("Practice reminders (phone pushes)")
            .Facts(
                ("Sent", Fmt.N(rem.Sent)),
                ("Failed", Fmt.N(rem.Failed)),
                ("Accounts reminded", Fmt.N(rem.AccountsReminded)),
                ("Practised within 2 hours", Fmt.N(rem.PractisedWithin2h)),
                ("Practised the same day", Fmt.N(rem.PractisedSameDay)),
                ("Reminders off / could have them", $"{Fmt.N(rem.RemindersOff)} / {Fmt.N(rem.RemindersApplicable)}"),
                ("Last \"we'll stop\" reminders sent / came back", $"{Fmt.N(rem.FinalSent)} / {Fmt.N(rem.FinalCameBack)}"))
            .Line()
            .Table(["Reminder", "Sent", "Failed", "Practised within 2 h", "Same day"],
                rem.Kinds.Select(k => new[] { k.Kind.ToString(), Fmt.N(k.Sent), Fmt.N(k.Failed), Fmt.Pct(k.Within2hRate), Fmt.Pct(k.SameDayRate) }))
            .Sub("Badges")
            .Table(["Badge", "Earned in the window", "Earned all time"],
                p.Badges.OrderByDescending(b => b.EarnedInWindow).ThenByDescending(b => b.EarnedAllTime)
                    .Select(b => new[] { b.Title, Fmt.N(b.EarnedInWindow), Fmt.N(b.EarnedAllTime) }), 20)
            .Sub("Prizes granted in the window")
            .Facts(("Accounts that collected a prize", Fmt.N(p.PrizeAccounts)))
            .Line()
            .Table(["Prize", "Granted"], p.Prizes.Select(z => new[] { z.Key, Fmt.N(z.Granted) }));
    }

    // ── Listen from anywhere ────────────────────────────────────────────────────────────────────────────────────────

    private async Task<ExportMarkdown> Listen(Window w, CancellationToken ct)
    {
        var l = await Read(new GetListenAnalyticsQuery(w.From, w.To), ct);
        var s = l.Summary;
        static IEnumerable<IReadOnlyList<string>> Ways(IEnumerable<ListenBreakdownDto> rows)
            => rows.Select(r => (IReadOnlyList<string>)[r.Key, Fmt.N(r.Started), Fmt.N(r.Sent), Fmt.N(r.People)]);
        static IEnumerable<IReadOnlyList<string>> Counted(IEnumerable<ListenCountDto> rows)
            => rows.Select(r => (IReadOnlyList<string>)[r.Key, Fmt.N(r.Count), Fmt.N(r.Sent)]);

        return new ExportMarkdown()
            .Line($"Takes recorded over any other app on Android (the floating button, the notification, the Quick Settings tile), over {w.Says}.")
            .Line()
            .Facts(
                ("People", Fmt.N(s.People)),
                ("… on Pro", Fmt.N(s.ProPeople)),
                ("Takes started", Fmt.N(s.TakesStarted)),
                ("Takes sent", Fmt.N(s.TakesSent)),
                ("Takes not sent", Fmt.N(s.TakesUnsent)),
                ("Transcriptions made", Fmt.N(s.Transcriptions)),
                ("… failed", Fmt.N(s.TranscriptionsFailed)),
                ("Average seconds sent", Fmt.N(s.AverageSentSeconds)),
                ("Reminders shown / stopped from one", $"{Fmt.N(s.Reminders)} / {Fmt.N(s.StoppedFromReminder)}"),
                ("Ended by themselves", Fmt.N(s.EndedByThemselves)),
                ("Capture blocked", Fmt.N(s.CaptureBlocked)),
                ("Button hidden", Fmt.N(s.ButtonHidden)),
                ("Notification dismissed / hidden", $"{Fmt.N(s.NoticeDismissed)} / {Fmt.N(s.NoticeHidden)}"),
                ("\"Buy one song\" taps", Fmt.N(s.BuySongTaps)))
            .Sub("By way in").Table(["Way in", "Started", "Sent", "People"], Ways(l.ByEntry))
            .Sub("By source").Table(["Source", "Started", "Sent", "People"], Ways(l.BySource))
            .Sub("By what it listened for").Table(["Listen for", "Started", "Sent", "People"], Ways(l.ByKind))
            .Sub("How takes ended").Table(["Ending", "Count", "Sent"], Counted(l.Endings))
            .Sub("Refusals").Table(["Refusal", "Count", "Sent"], Counted(l.Refusals))
            .Sub("Settings as last left")
            .Facts(
                ("Floating button on", Fmt.N(l.Settings.ButtonOn)),
                ("Notification on", Fmt.N(l.Settings.NotificationOn)),
                ("Tile added", Fmt.N(l.Settings.TileAdded)),
                ("Pro-lock taps (people)", $"{Fmt.N(l.Settings.ProLockTaps)} ({Fmt.N(l.Settings.ProLockPeople)})"),
                ("Upgraded after a Pro-lock tap", Fmt.N(l.Settings.UpgradedAfterLock)));
    }

    // ── Notes ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<ExportMarkdown> Notes(Window w, CancellationToken ct)
    {
        var n = await Read(new GetAssistantAnalyticsQuery(w.From, w.To), ct);
        var free = n.Days.Sum(d => d.FreeCredits);
        var pro = n.Days.Sum(d => d.ProCredits);
        var bought = n.Days.Sum(d => d.BoughtCredits);
        return new ExportMarkdown()
            .Line($"The chat assistant's use over {w.Says}: numbers only, nothing anyone said.")
            .Line()
            .Facts(
                ("Conversations", Fmt.N(n.Conversations)),
                ("Messages answered", Fmt.N(n.TurnsAnswered)),
                ("Messages failed", Fmt.N(n.TurnsFailed)),
                ("Credits charged", Fmt.N(n.CreditsCharged)),
                ("… from free / Pro / bought credits", $"{Fmt.N(free)} / {Fmt.N(pro)} / {Fmt.N(bought)}"),
                ("Credit packs bought", Fmt.N(n.PacksBought)),
                ("Claude's cost (USD)", n.CostUsd.ToString("0.00", CultureInfo.InvariantCulture)),
                ("Cost per credit (USD)", n.CostPerCreditUsd?.ToString("0.000", CultureInfo.InvariantCulture) ?? "–"),
                ("Fixes offered / applied / dismissed", $"{Fmt.N(n.Proposals.Offered)} / {Fmt.N(n.Proposals.Applied)} / {Fmt.N(n.Proposals.Dismissed)}"))
            .Sub("Why messages failed").Table(["Reason", "Count"], n.Failures.Select(f => new[] { f.Key, Fmt.N(f.Count) }), 15)
            .Sub("Tools Notes used").Table(["Tool", "Calls"], n.Tools.Select(f => new[] { f.Key, Fmt.N(f.Count) }), 15);
    }

    // ── The Advisor's drivers (code, never Claude) ──────────────────────────────────────────────────────────────────

    private async Task<ExportMarkdown> Drivers(Window w, CancellationToken ct)
    {
        // The cached table when the Advisor has read it in the last six hours, else one read in code; Claude is never asked.
        var d = await _drivers.ReadAsync(_db, _clock.UtcNow, ct);
        var md = new ExportMarkdown()
            .Line($"Its own window: the {Fmt.N(d.People)} customers who joined {Fmt.Date(d.FromUtc)} to {Fmt.Date(d.ToUtc)} (30 to 120 days ago), each given the same 30 days. "
                  + "What they did in their first 7 days, against two outcomes. Strength: clear p < 0.01, likely p < 0.05, hint p < 0.15, few = too small a group to say. "
                  + "Extra = how many more would have reached the outcome at the doers' rate.");
        foreach (var o in d.Outcomes)
        {
            md.Sub($"{o.Label}: {Fmt.N(o.Got)} of {Fmt.N(o.People)} ({Fmt.Pct(o.BaseRate)})")
                .Table(["First-week behaviour", "Did it", "Share who did", "Rate if did", "Rate if not", "Lift", "p", "Strength", "Direction", "Extra"],
                    o.Drivers.Select(x => new[]
                    {
                        x.Label, Fmt.N(x.Did), Fmt.Pct(x.Reach), Fmt.Pct(x.RateWith), Fmt.Pct(x.RateWithout), Fmt.D(x.Lift, 2),
                        x.PValue.ToString("0.###", CultureInfo.InvariantCulture), x.Strength, x.Direction, Fmt.D(x.Extra)
                    }), 30);
        }
        return md;
    }

    // ── Engine feedback ─────────────────────────────────────────────────────────────────────────────────────────────

    private async Task<ExportMarkdown> Engine(Window w, CancellationToken ct)
    {
        var e = await Read(new GetEngineFeedbackQuery(w.Days), ct);
        var v = e.Verdicts;
        var c = e.Corrections;
        return new ExportMarkdown()
            .Line($"What owners said of their results (\"How did this transcription come out?\") and what they corrected on saved sheets, over the last {e.Days} days; and the engine's self-tuned settings.")
            .Line()
            .Facts(
                ("Verdicts given", Fmt.N(v.Total)),
                ("Spot on", $"{Fmt.N(v.SpotOn)} ({Fmt.Share(v.SpotOn, v.Total)})"),
                ("Close", $"{Fmt.N(v.Close)} ({Fmt.Share(v.Close, v.Total)})"),
                ("Off", $"{Fmt.N(v.Off)} ({Fmt.Share(v.Off, v.Total)})"))
            .Line()
            .Table(["What was wrong (close or off)", "Count"], v.Issues.OrderByDescending(i => i.Value).Select(i => new[] { i.Key, Fmt.N(i.Value) }))
            .Sub("Corrections on opened sheets")
            .Facts(
                ("Sheets looked at", Fmt.N(c.Looked)),
                ("Doh changed", Fmt.N(c.DohChanged)),
                ("… to one the engine offered", Fmt.N(c.DohChangedToOffered)),
                ("Asked \"which doh is it?\"", Fmt.N(c.DohAsked)),
                ("Time signature changed", Fmt.N(c.MeterChanged)),
                ("Bar line moved", Fmt.N(c.BarLineMoved)),
                ("Tempo changed", Fmt.N(c.TempoChanged)),
                ("Notes edited", Fmt.N(c.NotesEdited)),
                ("Hymnbook version taken", Fmt.N(c.HymnTaken)))
            .Sub("Self-tuned settings")
            .Table(["Setting", "Value", "Previous", "Default", "Range", "Samples", "Why"],
                e.Settings.Select(s => new[]
                {
                    s.Label, Fmt.D(s.Value, 3), Fmt.D(s.Previous, 3), Fmt.D(s.Default, 3), $"{Fmt.D(s.Min, 3)}–{Fmt.D(s.Max, 3)}",
                    Fmt.N(s.Samples), s.Reason ?? "–"
                }));
    }

    // ── Where transcriptions stop ───────────────────────────────────────────────────────────────────────────────────

    private async Task<ExportMarkdown> Failures(Window w, CancellationToken ct)
    {
        // The activity log's summary only: the one row the page asks for is never read here.
        var log = await Read(new GetTranscriptionLogQuery(Page: 1, PageSize: 1, From: w.FromUtc, To: w.ToUtc), ct);
        var s = log.Summary;
        return new ExportMarkdown()
            .Line($"Every transcription asked for in {w.Says} (the team's own included), and the step and reason the failed and refused ones stopped at. Steps: parse, gate, request, worker, resolve, metadata, search, download, decode, separation, transcription.")
            .Line()
            .Facts(
                ("Asked for", Fmt.N(s.Total)),
                ("Done", Fmt.N(s.Done)),
                ("Failed", $"{Fmt.N(s.Failed)} ({Fmt.Share(s.Failed, s.Total)})"),
                ("Refused", $"{Fmt.N(s.Refused)} ({Fmt.Share(s.Refused, s.Total)})"),
                ("Running", Fmt.N(s.Running)),
                ("Saved to a library", Fmt.N(s.Saved)),
                ("Song links answered with the store's 30 s preview", Fmt.N(s.StorePreviews)))
            .Line()
            .Table(["Step", "Reason code", "Count"], (s.Stops ?? []).Select(x => new[] { x.Stage, x.Code, Fmt.N(x.Count) }), Long);
    }
}
