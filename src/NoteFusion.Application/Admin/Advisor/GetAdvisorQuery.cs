using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Activity;
using NoteFusion.Application.Analytics.Dtos;
using NoteFusion.Application.Analytics.Queries;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Advisor;

/// <summary>The Advisor page: everything but a person's detail (<see cref="GetAdvisorPersonQuery"/>).</summary>
public sealed record GetAdvisorQuery : IRequest<Result<AdvisorDto>>;

/// <summary>One account in full, for its sheet on the page.</summary>
public sealed record GetAdvisorPersonQuery(Guid UserId) : IRequest<Result<AdvisorPersonDto>>;

public static class AdvisorErrors
{
    public static readonly Error PersonNotFound = Error.NotFound("ADVISOR_PERSON_NOT_FOUND", "That account isn't one the Advisor reads.");
}

public sealed class GetAdvisorQueryHandler :
    IRequestHandler<GetAdvisorQuery, Result<AdvisorDto>>,
    IRequestHandler<GetAdvisorPersonQuery, Result<AdvisorPersonDto>>
{
    public const int ListSize = 15;
    public const int SourcesShown = 10;
    public const int SourceDays = 60;
    public const int FollowUpQuietDays = 14;
    public const int OutreachQuietDays = 7;
    public const int TimelineRows = 20;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IClaude _claude;
    private readonly AdvisorSettings _settings;
    private readonly AdvisorBacktestCache _backtest;
    private readonly ISender _sender;
    private readonly AdvisorPageCache? _page;

    public GetAdvisorQueryHandler(
        IApplicationDbContext db, IDateTimeProvider clock, IClaude claude, AdvisorSettings settings, AdvisorBacktestCache backtest, ISender sender,
        AdvisorPageCache? page = null)
    {
        _page = page;
        _db = db;
        _clock = clock;
        _claude = claude;
        _settings = settings;
        _backtest = backtest;
        _sender = sender;
    }

    public async Task<Result<AdvisorDto>> Handle(GetAdvisorQuery request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        // The lists, the forecast and the sources score every account from two months of rows: read once a minute at
        // most, however often the page asks (it asks on every sign-up, job and payment). What moves by the second, the
        // live numbers, the brief, the day's asks and the alerts, is read every time.
        var scored = _page?.Get(now);
        if (scored is null)
        {
            scored = await ScoredAsync(now, ct);
            _page?.Set(scored, now);
        }
        var brief = await _db.AdvisorNotes.AsNoTracking().Where(n => n.Kind == AdvisorNoteKind.Brief)
            .OrderByDescending(n => n.CreatedAtUtc).Select(n => new { n.Json, n.CreatedAtUtc }).FirstOrDefaultAsync(ct);

        return new AdvisorDto(
            now,
            await PulseAsync(now, ct),
            scored.Forecast,
            scored.FollowUps,
            scored.LikelyToPay,
            scored.AtRisk,
            scored.Sources,
            scored.Backtest,
            brief is null ? null : Read<AdvisorBriefDto>(brief.Json),
            brief?.CreatedAtUtc,
            new AdvisorAiDto(_claude.Ready, await AdvisorAsks.TodayAsync(_db, now, ct), _settings.AsksPerDay),
            scored.Sent,
            await AdvisorWatchHandlers.OpenAsync(_db, now, ct));
    }

    /// <summary>The page's heavy half: every account scored, the lists cut from them, the forecast, the sources and what was sent.</summary>
    private async Task<AdvisorScored> ScoredAsync(DateTime now, CancellationToken ct)
    {
        var run = await AdvisorModel.RunAsync(_db, now, _backtest, ct);
        var people = run.People.Values.ToList();
        var notes = await NotesAsync(people.Select(p => p.Facts.UserId).ToList(), now, ct);
        var outreachSince = now.AddDays(-OutreachQuietDays);
        var outreached = (await _db.OutreachMessages.AsNoTracking()
            .Where(o => o.Channel == OutreachChannel.Email && o.SentAtUtc != null && o.SentAtUtc > outreachSince)
            .Select(o => o.UserId).ToListAsync(ct)).ToHashSet();
        var users = await NamesAsync(people.Select(p => p.Facts.UserId).ToList(), ct);

        AdvisorPersonRowDto Row(ScoredPerson p, (string Reason, double Priority, string Why)? why)
            => ToRow(p, why?.Reason, why?.Why ?? Headline(p, now), users, notes, now);

        var followUps = people
            .Where(p => !p.Facts.EmailOptedOut && !outreached.Contains(p.Facts.UserId)
                        && !(notes.Sent.TryGetValue(p.Facts.UserId, out var sent) && sent > now.AddDays(-FollowUpQuietDays)))
            .Select(p => (Person: p, Why: AdvisorModel.FollowUp(p, now)))
            .Where(x => x.Why is not null)
            .OrderByDescending(x => x.Why!.Value.Priority).ThenByDescending(x => x.Person.PayChance ?? 1 - (x.Person.RenewChance ?? 1))
            .Take(ListSize)
            .Select(x => Row(x.Person, x.Why))
            .ToList();
        var likely = people.Where(p => p.PayChance is >= 0.03)
            .OrderByDescending(p => p.PayChance).Take(ListSize)
            .Select(p => Row(p, null)).ToList();
        var atRisk = people.Where(p => p.RenewChance is not null && p.Facts.DaysToEnd(now) <= 45)
            .OrderBy(p => p.RenewChance).ThenBy(p => p.Facts.Membership!.EndsUtc).Take(ListSize)
            .Select(p => Row(p, null)).ToList();

        // A Notes pack buys credits, not time: neither the forecast's payers nor their spacing.
        var paidLast30 = await _db.RealPayments().AsNoTracking()
            .Where(p => p.CreatedAtUtc > now.AddDays(-30) && (p.Status == PaymentStatus.Verified || p.Status == PaymentStatus.Completed)
                        && !_db.Plans.Any(plan => plan.Id == p.PlanId && (plan.Interval == BillingInterval.NotesPack || plan.Interval == BillingInterval.CarolPack)))
            .Select(p => p.CreatedAtUtc).ToListAsync(ct);
        var forecast = AdvisorModel.Forecast(people, now, run.RenewalRate, paidLast30);
        return new AdvisorScored(forecast, followUps, likely, atRisk, await SourcesAsync(now, ct), run.Backtest, await SentAsync(now, null, ct));
    }

    public async Task<Result<AdvisorPersonDto>> Handle(GetAdvisorPersonQuery request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var p = await AdvisorModel.ScoreOneAsync(_db, now, request.UserId, _backtest, ct);
        if (p is null)
            return AdvisorErrors.PersonNotFound;
        var notes = await NotesAsync([request.UserId], now, ct);
        var users = await NamesAsync([request.UserId], ct);
        var row = ToRow(p, AdvisorModel.FollowUp(p, now)?.Reason, AdvisorModel.FollowUp(p, now)?.Why ?? Headline(p, now), users, notes, now);
        var reading = await _db.AdvisorNotes.AsNoTracking()
            .Where(n => n.Kind == AdvisorNoteKind.Person && n.UserId == request.UserId)
            .OrderByDescending(n => n.CreatedAtUtc).Select(n => new { n.Json, n.CreatedAtUtc }).FirstOrDefaultAsync(ct);
        var f = p.Facts;
        return new AdvisorPersonDto(
            row,
            f.TimeZone,
            f.SignupSource,
            f.JoinedUtc,
            f.ActiveDays14,
            f.Jobs30,
            f.Failed30,
            f.Payments,
            f.Membership is { } m ? $"{m.Plan}{(m.Paid ? "" : " (gift)")}{(m.ViaGooglePlay ? " via Google Play" : "")}, {(m.EndsUtc > now ? "ends" : "ended")} {m.EndsUtc:d MMM yyyy}" : null,
            p.Drivers,
            f.FeedbackNotes,
            await TimelineAsync(request.UserId, ct),
            reading is null ? null : Read<AdvisorReadingDto>(reading.Json),
            reading?.CreatedAtUtc,
            await SentAsync(now, request.UserId, ct));
    }

    /// <summary>The line under a name when there is no follow-up reason: what the scores say.</summary>
    private static string Headline(ScoredPerson p, DateTime now)
        => p.RenewChance is { } r
            ? $"{p.Facts.Membership!.Plan} {(p.Facts.DaysToEnd(now) is { } d && d >= 0 ? $"ends in {d} days" : "running")}; {AdvisorModel.Pct(r)} chance they buy again"
            : $"{AdvisorModel.Pct(p.PayChance ?? 0)} chance they pay within 30 days";

    private static AdvisorPersonRowDto ToRow(
        ScoredPerson p, string? reason, string why, IReadOnlyDictionary<Guid, (string Name, string Email)> users, PersonNotes notes, DateTime now)
    {
        var (name, email) = users.GetValueOrDefault(p.Facts.UserId, (p.Facts.FirstName, ""));
        return new AdvisorPersonRowDto(
            p.Facts.UserId,
            name,
            email,
            p.Facts.Country,
            p.Stage,
            reason,
            why,
            p.PayChance is { } pay ? Math.Round(pay, 3) : null,
            p.RenewChance is { } renew ? Math.Round(renew, 3) : null,
            p.ExpectedPayUtc,
            p.ExpectedAmountMinor,
            p.Currency,
            p.Facts.DaysToEnd(now),
            p.PainPoints,
            p.Facts.EmailOptedOut,
            notes.Drafted.TryGetValue(p.Facts.UserId, out var drafted) ? drafted : null,
            notes.Sent.TryGetValue(p.Facts.UserId, out var sent) ? sent : null);
    }

    private sealed record PersonNotes(IReadOnlyDictionary<Guid, DateTime> Drafted, IReadOnlyDictionary<Guid, DateTime> Sent);

    private async Task<PersonNotes> NotesAsync(IReadOnlyCollection<Guid> ids, DateTime now, CancellationToken ct)
    {
        var since = now.AddDays(-60);
        var rows = await _db.AdvisorNotes.AsNoTracking()
            .Where(n => n.UserId != null && n.CreatedAtUtc > since && n.Kind != AdvisorNoteKind.Brief)
            .Select(n => new { UserId = n.UserId!.Value, n.Kind, n.CreatedAtUtc })
            .ToListAsync(ct);
        var wanted = ids.ToHashSet();
        return new PersonNotes(
            rows.Where(r => r.Kind == AdvisorNoteKind.Person && wanted.Contains(r.UserId)).GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => g.Max(r => r.CreatedAtUtc)),
            rows.Where(r => r.Kind == AdvisorNoteKind.FollowUp && wanted.Contains(r.UserId)).GroupBy(r => r.UserId).ToDictionary(g => g.Key, g => g.Max(r => r.CreatedAtUtc)));
    }

    private async Task<IReadOnlyDictionary<Guid, (string Name, string Email)>> NamesAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
        => (await _db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).Select(u => new { u.Id, u.FullName, u.Email }).ToListAsync(ct))
            .ToDictionary(u => u.Id, u => (u.FullName, u.Email));

    private async Task<AdvisorPulseDto> PulseAsync(DateTime now, CancellationToken ct)
    {
        var dayStart = ReportingDayStart(now);
        var weekAgoStart = dayStart.AddDays(-7);
        var weekAgoNow = now.AddDays(-7);
        var users = _db.RealUsers();
        var signupsToday = await users.CountAsync(u => u.CreatedAt >= dayStart && u.CreatedAt <= now, ct);
        var signupsLastWeek = await users.CountAsync(u => u.CreatedAt >= weekAgoStart && u.CreatedAt <= weekAgoNow, ct);
        var internalIds = _db.InternalUserIds();
        var activeToday = await _db.UserActivities.Where(a => a.OccurredAtUtc >= dayStart && a.OccurredAtUtc <= now && !internalIds.Contains(a.UserId))
            .Select(a => a.UserId).Distinct().CountAsync(ct);
        var activeLastWeek = await _db.UserActivities.Where(a => a.OccurredAtUtc >= weekAgoStart && a.OccurredAtUtc <= weekAgoNow && !internalIds.Contains(a.UserId))
            .Select(a => a.UserId).Distinct().CountAsync(ct);
        var jobsToday = await _db.RealJobs().CountAsync(j => j.CreatedAtUtc >= dayStart && j.CreatedAtUtc <= now, ct);
        var jobsLastWeek = await _db.RealJobs().CountAsync(j => j.CreatedAtUtc >= weekAgoStart && j.CreatedAtUtc <= weekAgoNow, ct);
        var online = await users.CountAsync(u => u.LastSeenAtUtc != null && u.LastSeenAtUtc >= now.AddMinutes(-5), ct);
        var week = now.AddDays(-7);
        var paid = await _db.RealPayments().AsNoTracking()
            .Where(p => p.CreatedAtUtc >= week && (p.Status == PaymentStatus.Verified || p.Status == PaymentStatus.Completed))
            .Select(p => new { p.CreatedAtUtc, p.AmountMinor, p.Currency })
            .ToListAsync(ct);
        var last = await _db.RealPayments().AsNoTracking()
            .Where(p => p.Status == PaymentStatus.Verified || p.Status == PaymentStatus.Completed)
            .OrderByDescending(p => p.CreatedAtUtc).Select(p => (DateTime?)p.CreatedAtUtc).FirstOrDefaultAsync(ct);
        var visitorsNow = 0;
        var live = await _sender.Send(new GetTrafficLiveQuery(), ct);
        if (live.IsSuccess)
            visitorsNow = live.Value.Visitors;

        static IReadOnlyList<CurrencyAmountDto> Sum<T>(IEnumerable<T> rows, Func<T, string> currency, Func<T, long> amount)
            => rows.GroupBy(currency).Select(g => new CurrencyAmountDto(g.Key, g.Sum(amount))).OrderByDescending(x => x.AmountMinor).ToList();

        var today = paid.Where(p => p.CreatedAtUtc >= dayStart).ToList();
        return new AdvisorPulseDto(
            online,
            visitorsNow,
            signupsToday,
            signupsLastWeek,
            activeToday,
            activeLastWeek,
            jobsToday,
            jobsLastWeek,
            today.Count,
            Sum(today, p => p.Currency, p => p.AmountMinor),
            paid.Count,
            Sum(paid, p => p.Currency, p => p.AmountMinor),
            last);
    }

    /// <summary>Midnight in Lagos (the console's reporting day) before <paramref name="now"/>, in UTC.</summary>
    public static DateTime ReportingDayStart(DateTime now)
    {
        var local = now + FreeTier.WestAfricaOffset;
        return DateTime.SpecifyKind(local.Date - FreeTier.WestAfricaOffset, DateTimeKind.Utc);
    }

    /// <summary>
    /// Sign-ups of the last <see cref="SourceDays"/> days by where their browser first came from (the Traffic page's
    /// source: its referrer, "Direct" for none), and how far they got; an account with no web visit is "Phone app".
    /// </summary>
    private async Task<IReadOnlyList<AdvisorSourceDto>> SourcesAsync(DateTime now, CancellationToken ct)
    {
        var from = now.AddDays(-SourceDays);
        var signups = await _db.RealUsers().Where(u => u.CreatedAt >= from)
            .Select(u => new { u.Id, u.SignupSource }).ToListAsync(ct);
        if (signups.Count == 0)
            return [];
        var ids = signups.Select(s => s.Id).ToList();
        var visitors = await _db.WebEvents.AsNoTracking()
            .Where(e => e.UserId != null && ids.Contains(e.UserId.Value))
            .Select(e => new { UserId = e.UserId!.Value, e.VisitorId }).Distinct().ToListAsync(ct);
        var visitorIds = visitors.Select(v => v.VisitorId).Distinct().ToList();
        var firsts = await _db.WebEvents.AsNoTracking()
            .Where(e => visitorIds.Contains(e.VisitorId) && e.OccurredAtUtc >= from.AddDays(-30))
            .GroupBy(e => e.VisitorId)
            .Select(g => new { VisitorId = g.Key, First = g.Min(e => e.OccurredAtUtc) })
            .ToListAsync(ct);
        var firstAt = firsts.ToDictionary(x => x.VisitorId, x => x.First);
        var firstEvents = await _db.WebEvents.AsNoTracking()
            .Where(e => visitorIds.Contains(e.VisitorId) && e.OccurredAtUtc >= from.AddDays(-30))
            .Select(e => new { e.VisitorId, e.OccurredAtUtc, e.Referrer })
            .ToListAsync(ct);
        var sourceOfVisitor = firstEvents
            .Where(e => firstAt.TryGetValue(e.VisitorId, out var at) && e.OccurredAtUtc == at)
            .GroupBy(e => e.VisitorId)
            .ToDictionary(g => g.Key, g => (At: g.First().OccurredAtUtc, Source: g.Select(e => e.Referrer).FirstOrDefault(r => !string.IsNullOrWhiteSpace(r)) ?? GetTrafficQueryHandler.Direct));
        var sourceOfUser = visitors.GroupBy(v => v.UserId).ToDictionary(g => g.Key, g => g
            .Where(v => sourceOfVisitor.ContainsKey(v.VisitorId))
            .Select(v => sourceOfVisitor[v.VisitorId])
            .OrderBy(x => x.At).Select(x => x.Source).FirstOrDefault());

        var transcribed = (await _db.TranscriptionJobs.AsNoTracking()
            .Where(j => ids.Contains(j.UserId) && j.ResultJson != null).Select(j => j.UserId).Distinct().ToListAsync(ct)).ToHashSet();
        var paid = (await _db.PaymentTransactions.AsNoTracking()
            .Where(p => ids.Contains(p.UserId) && (p.Status == PaymentStatus.Verified || p.Status == PaymentStatus.Completed))
            .Select(p => p.UserId).Distinct().ToListAsync(ct)).ToHashSet();

        var traffic = await _sender.Send(new GetTrafficQuery(from, now), ct);
        var visitorsBy = traffic.IsSuccess
            ? traffic.Value.Sources.ToDictionary(s => s.Label, s => s.Visitors, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        return signups
            .GroupBy(s => sourceOfUser.GetValueOrDefault(s.Id) ?? (s.SignupSource == "mobile" ? "Phone app" : "Unknown"))
            .Select(g =>
            {
                var visitorsFrom = visitorsBy.GetValueOrDefault(g.Key);
                var count = g.Count();
                var paidCount = g.Count(s => paid.Contains(s.Id));
                return new AdvisorSourceDto(
                    g.Key,
                    visitorsFrom,
                    count,
                    g.Count(s => transcribed.Contains(s.Id)),
                    paidCount,
                    visitorsFrom > 0 ? Math.Round((double)count / visitorsFrom, 4) : null,
                    Math.Round((double)paidCount / count, 4));
            })
            .Concat(visitorsBy.Where(v => signups.All(s => (sourceOfUser.GetValueOrDefault(s.Id) ?? "") != v.Key) && v.Value >= 20)
                .Select(v => new AdvisorSourceDto(v.Key, v.Value, 0, 0, 0, 0, null)))
            .OrderByDescending(s => s.Signups).ThenByDescending(s => s.Visitors)
            .Take(SourcesShown)
            .ToList();
    }

    private async Task<IReadOnlyList<AdvisorTimelineDto>> TimelineAsync(Guid userId, CancellationToken ct)
    {
        var rows = await _db.UserActivities.AsNoTracking().Where(a => a.UserId == userId)
            .OrderByDescending(a => a.OccurredAtUtc).Take(TimelineRows)
            .Select(a => new { a.OccurredAtUtc, a.Name, a.Detail, a.Client })
            .ToListAsync(ct);
        return rows.Select(r =>
        {
            var detail = ActivityNames.DetailLine(r.Detail, r.Client);
            return new AdvisorTimelineDto(r.OccurredAtUtc, ActivityNames.TitleOrName(r.Name) + (detail is null ? "" : $" · {detail}"));
        }).ToList();
    }

    /// <summary>Follow-ups sent in the last 60 days (one account's, or everyone's newest 20), and what the person did after.</summary>
    private async Task<IReadOnlyList<AdvisorSentDto>> SentAsync(DateTime now, Guid? userId, CancellationToken ct)
    {
        var since = now.AddDays(-60);
        var q = _db.AdvisorNotes.AsNoTracking().Where(n => n.Kind == AdvisorNoteKind.FollowUp && n.CreatedAtUtc > since && n.UserId != null);
        if (userId is { } id)
            q = q.Where(n => n.UserId == id);
        var sent = await q.OrderByDescending(n => n.CreatedAtUtc).Take(20)
            .Select(n => new { UserId = n.UserId!.Value, n.Json, n.CreatedAtUtc }).ToListAsync(ct);
        if (sent.Count == 0)
            return [];
        var ids = sent.Select(s => s.UserId).Distinct().ToList();
        var names = await NamesAsync(ids, ct);
        var activity = await _db.UserActivities.AsNoTracking().Where(a => ids.Contains(a.UserId) && a.OccurredAtUtc > since)
            .Select(a => new { a.UserId, a.OccurredAtUtc }).ToListAsync(ct);
        // A follow-up "paid" when its person paid for Pro or a song since; a Notes pack buys credits, not what it asked for.
        var payments = await _db.PaymentTransactions.AsNoTracking()
            .Where(p => ids.Contains(p.UserId) && p.CreatedAtUtc > since && (p.Status == PaymentStatus.Verified || p.Status == PaymentStatus.Completed)
                        && !_db.Plans.Any(plan => plan.Id == p.PlanId && (plan.Interval == BillingInterval.NotesPack || plan.Interval == BillingInterval.CarolPack)))
            .Select(p => new { p.UserId, p.CreatedAtUtc }).ToListAsync(ct);
        return sent.Select(s =>
        {
            var what = Read<AdvisorSentNote>(s.Json) ?? new AdvisorSentNote("", "");
            return new AdvisorSentDto(
                s.UserId,
                names.TryGetValue(s.UserId, out var n) ? n.Name : "",
                what.Reason,
                what.Subject,
                s.CreatedAtUtc,
                activity.Any(a => a.UserId == s.UserId && a.OccurredAtUtc > s.CreatedAtUtc),
                payments.Any(p => p.UserId == s.UserId && p.CreatedAtUtc > s.CreatedAtUtc));
        }).ToList();
    }

    private static T? Read<T>(string json) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>What a follow-up note keeps: why it went and its subject.</summary>
public sealed record AdvisorSentNote(string Reason, string Subject);

/// <summary>The Advisor page's heavy half (<see cref="AdvisorPageCache"/>).</summary>
public sealed record AdvisorScored(
    AdvisorForecastDto Forecast,
    IReadOnlyList<AdvisorPersonRowDto> FollowUps,
    IReadOnlyList<AdvisorPersonRowDto> LikelyToPay,
    IReadOnlyList<AdvisorPersonRowDto> AtRisk,
    IReadOnlyList<AdvisorSourceDto> Sources,
    AdvisorBacktestDto Backtest,
    IReadOnlyList<AdvisorSentDto> Sent);

/// <summary>
/// Keeps the Advisor page's scored half for <see cref="Keep"/>: scoring every account reads two months of rows, and the
/// page asks again on every live event. Cleared when an admin does something the lists show (a follow-up sent, a note
/// drafted), so the page they are looking at is never a minute behind their own tap. Single instance.
/// </summary>
public sealed class AdvisorPageCache
{
    public static readonly TimeSpan Keep = TimeSpan.FromSeconds(60);

    private readonly object _gate = new();
    private (AdvisorScored Scored, DateTime At)? _kept;

    public AdvisorScored? Get(DateTime now)
    {
        lock (_gate)
            return _kept is { } k && now - k.At < Keep && now >= k.At ? k.Scored : null;
    }

    public void Set(AdvisorScored scored, DateTime now)
    {
        lock (_gate)
            _kept = (scored, now);
    }

    public void Clear()
    {
        lock (_gate)
            _kept = null;
    }
}

/// <summary>The Advisor's settings (section <c>Advisor</c>).</summary>
public sealed class AdvisorSettings
{
    /// <summary>The most Claude asks (briefs and readings) in a reporting day; the page says when they are spent.</summary>
    public int AsksPerDay { get; init; } = 60;

    /// <summary>A new brief no sooner than this after the last.</summary>
    public int BriefMinMinutes { get; init; } = 10;

    /// <summary>The worker writes the morning brief at this hour, Lagos time (0–23); -1 turns it off.</summary>
    public int MorningBriefHourLagos { get; init; } = 7;

    /// <summary>The watch looks for alerts this often (<c>AdvisorWatchWorker</c>); 0 turns it off.</summary>
    public int WatchMinutes { get; init; } = 15;

    /// <summary>The most alerts the admins are notified of in a reporting day; the rest wait on the page.</summary>
    public int AlertPushesPerDay { get; init; } = 8;

    /// <summary>The most notes Claude drafts for alerts in a reporting day (each is one of the day's asks).</summary>
    public int AlertDraftsPerDay { get; init; } = 6;

    /// <summary>The watch has Claude write the week's decisions once a week (<c>WriteAdvisorDecisionsCommand</c>).</summary>
    public bool WeeklyDecisions { get; init; } = true;
}

/// <summary>The day's Claude asks, counted from the notes Claude wrote.</summary>
public static class AdvisorAsks
{
    public static Task<int> TodayAsync(IApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var start = GetAdvisorQueryHandler.ReportingDayStart(now);
        return db.AdvisorNotes.CountAsync(n => n.CreatedAtUtc >= start
            && (n.Kind == AdvisorNoteKind.Brief || n.Kind == AdvisorNoteKind.Person || n.Kind == AdvisorNoteKind.Decisions
                || n.Kind == AdvisorNoteKind.Ask), ct);
    }
}
