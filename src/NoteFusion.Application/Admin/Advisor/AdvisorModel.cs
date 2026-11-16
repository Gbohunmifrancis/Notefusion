using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Admin.Advisor;

/// <summary>One account scored: its facts, stage, chances and what moved them.</summary>
public sealed record ScoredPerson(
    PersonFacts Facts,
    string Stage,
    double? PayChance,
    double? RenewChance,
    IReadOnlyList<ScoreDriver> Drivers,
    IReadOnlyList<string> PainPoints,
    DateTime? ExpectedPayUtc,
    long? ExpectedAmountMinor,
    string? Currency);

/// <summary>Everyone worth a look, scored, with how the scores were calibrated.</summary>
public sealed record AdvisorModelRun(
    DateTime AsOfUtc,
    IReadOnlyDictionary<Guid, ScoredPerson> People,
    AdvisorBacktestDto Backtest,
    double RenewalRate);

/// <summary>
/// Scores everyone (<see cref="AdvisorScoring"/>) and calibrates the chances on the same reading run 37 days back
/// (<see cref="Backtest"/>): what share of each pay-score band paid in the 30 days after, and what share of the periods
/// that ended then were bought again.
/// </summary>
public static class AdvisorModel
{
    public const int BacktestDays = 37;
    public const int OutcomeDays = 30;

    /// <summary>The renewal measurement leans on the default by this many periods' worth.</summary>
    private const double RenewalPrior = 5;

    public static async Task<AdvisorModelRun> RunAsync(IApplicationDbContext db, DateTime now, AdvisorBacktestCache? backtest, CancellationToken ct)
    {
        var past = backtest?.Get(now) ?? await BacktestAsync(db, now, ct);
        backtest?.Set(past, now);
        var facts = await AdvisorFactsReader.ReadAsync(db, now, null, ct);
        var people = facts.Values.ToDictionary(f => f.UserId, f => Score(f, now, past.Calibration, past.RenewalRate));
        return new AdvisorModelRun(now, people, past.Dto, past.RenewalRate);
    }

    /// <summary>Scores one account now, on the calibration the full run uses.</summary>
    public static async Task<ScoredPerson?> ScoreOneAsync(IApplicationDbContext db, DateTime now, Guid userId, AdvisorBacktestCache? backtest, CancellationToken ct)
    {
        var past = backtest?.Get(now) ?? await BacktestAsync(db, now, ct);
        backtest?.Set(past, now);
        var facts = await AdvisorFactsReader.ReadAsync(db, now, [userId], ct);
        return facts.TryGetValue(userId, out var f) ? Score(f, now, past.Calibration, past.RenewalRate) : null;
    }

    /// <summary>Scores these accounts now, on the calibration the full run uses (the watch's look at a few people).</summary>
    public static async Task<IReadOnlyList<ScoredPerson>> ScoreManyAsync(
        IApplicationDbContext db, DateTime now, IReadOnlyCollection<Guid> userIds, AdvisorBacktestCache? backtest, CancellationToken ct)
    {
        var past = backtest?.Get(now) ?? await BacktestAsync(db, now, ct);
        backtest?.Set(past, now);
        var facts = await AdvisorFactsReader.ReadAsync(db, now, userIds, ct);
        return facts.Values.Select(f => Score(f, now, past.Calibration, past.RenewalRate)).ToList();
    }

    public static ScoredPerson Score(PersonFacts f, DateTime now, AdvisorCalibration calibration, double renewalRate)
    {
        var stage = AdvisorScoring.Stage(f, now);
        var pain = AdvisorScoring.PainPoints(f, now);
        if (f.IsMember(now))
        {
            var (logit, drivers) = AdvisorScoring.Renew(f, renewalRate);
            var renew = AdvisorScoring.Sigmoid(logit);
            var m = f.Membership!;
            return new ScoredPerson(f, stage, null, renew, drivers, pain, m.EndsUtc, m.PriceMinor > 0 ? m.PriceMinor : null,
                string.IsNullOrEmpty(m.Currency) ? null : m.Currency);
        }
        var (payLogit, payDrivers) = AdvisorScoring.Pay(f);
        var pay = calibration.Apply(AdvisorScoring.Sigmoid(payLogit));
        var when = f.DaysSinceUnpaidCheckout is <= 14 ? now.AddDays(2)
            : f.ReachedFreeLimit30 ? now.AddDays(5)
            : now.AddDays(15);
        long? amount = f.CheckoutPriceMinor > 0 ? f.CheckoutPriceMinor : f.Membership?.PriceMinor is > 0 ? f.Membership.PriceMinor : null;
        var currency = f.CheckoutPriceMinor > 0 ? f.CheckoutCurrency : f.Membership?.Currency;
        return new ScoredPerson(f, stage, pay, null, payDrivers, pain, when, amount, string.IsNullOrEmpty(currency) ? null : currency);
    }

    /// <summary>The calibration and its report, read as of <see cref="BacktestDays"/> days back.</summary>
    public sealed record Past(AdvisorCalibration Calibration, double RenewalRate, AdvisorBacktestDto Dto);

    public static async Task<Past> BacktestAsync(IApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var asOf = now.AddDays(-BacktestDays);
        var until = asOf.AddDays(OutcomeDays);
        var facts = await AdvisorFactsReader.ReadAsync(db, asOf, null, ct);
        // A Notes pack is neither a renewal nor a first payment for Pro: it buys credits, not time.
        var paidAfter = await db.RealPayments().AsNoTracking()
            .Where(p => p.CreatedAtUtc > asOf && p.CreatedAtUtc <= now
                        && (p.Status == PaymentStatus.Verified || p.Status == PaymentStatus.Completed)
                        && !db.Plans.Any(plan => plan.Id == p.PlanId && (plan.Interval == BillingInterval.NotesPack || plan.Interval == BillingInterval.CarolPack)))
            .Select(p => new { p.UserId, p.CreatedAtUtc })
            .ToListAsync(ct);
        var paidBy = paidAfter.ToLookup(p => p.UserId, p => p.CreatedAtUtc);

        // Renewals first: the measured rate is also what the pay scores' members are read against.
        var due = facts.Values.Where(f => f.Membership is { ViaGooglePlay: false, Paid: true } m && m.EndsUtc > asOf && m.EndsUtc <= until).ToList();
        var renewed = due.Where(f => paidBy[f.UserId].Any(at => at <= f.Membership!.EndsUtc.AddDays(Analytics.Queries.GetGrowthQueryHandler.RenewalGraceDays))).Select(f => f.UserId).ToHashSet();
        var rate = (renewed.Count + RenewalPrior * AdvisorScoring.DefaultRenewalRate) / (due.Count + RenewalPrior);
        var calledRight = due.Count(f =>
            AdvisorScoring.Sigmoid(AdvisorScoring.Renew(f, rate).Logit) >= 0.5 == renewed.Contains(f.UserId));

        var scored = facts.Values.Where(f => !f.IsMember(asOf))
            .Select(f => (Raw: AdvisorScoring.Sigmoid(AdvisorScoring.Pay(f).Logit), Paid: paidBy[f.UserId].Any(at => at <= until)))
            .ToList();
        var calibration = scored.Count > 0 ? AdvisorCalibration.Fit(scored) : AdvisorCalibration.None;
        var top = scored.OrderByDescending(s => s.Raw).Take(Math.Max(5, scored.Count / 10)).ToList();
        var paid = scored.Count(s => s.Paid);
        var dto = new AdvisorBacktestDto(
            asOf,
            scored.Count,
            paid,
            scored.Count > 0 ? (double)paid / scored.Count : null,
            top.Count,
            top.Count(s => s.Paid),
            top.Count > 0 ? (double)top.Count(s => s.Paid) / top.Count : null,
            calibration.Bands,
            due.Count,
            renewed.Count,
            calledRight);
        return new Past(calibration, rate, dto);
    }

    /// <summary>
    /// The payments the scores expect over the next 30 days (<see cref="AdvisorForecastDto"/>), with the history beside it.
    /// </summary>
    public static AdvisorForecastDto Forecast(
        IEnumerable<ScoredPerson> people, DateTime now, double renewalRate, IReadOnlyList<DateTime> paidLast30)
    {
        var horizon = now.AddDays(30);
        var events = people
            .Select(p => (At: p.ExpectedPayUtc, Chance: p.RenewChance ?? p.PayChance ?? 0, p.ExpectedAmountMinor, p.Currency, Member: p.RenewChance is not null))
            .Where(e => e.At is { } at && at >= now && at <= horizon && e.Chance > 0)
            .Select(e => (At: e.At!.Value, e.Chance, e.ExpectedAmountMinor, e.Currency, e.Member))
            .OrderBy(e => e.At)
            .ToList();

        DateTime? likelyBy = null;
        var none = 1.0;
        foreach (var e in events)
        {
            none *= 1 - e.Chance;
            if (1 - none >= 0.5)
            {
                likelyBy = e.At;
                break;
            }
        }
        var in7 = events.Where(e => e.At <= now.AddDays(7)).ToList();
        var chance7 = 1 - in7.Aggregate(1.0, (acc, e) => acc * (1 - e.Chance));
        var revenue = events.Where(e => e.ExpectedAmountMinor is > 0 && e.Currency is not null)
            .GroupBy(e => e.Currency!)
            .Select(g => new Analytics.Dtos.CurrencyAmountDto(g.Key, (long)Math.Round(g.Sum(e => e.Chance * e.ExpectedAmountMinor!.Value))))
            .Where(x => x.AmountMinor > 0)
            .OrderByDescending(x => x.AmountMinor)
            .ToList();
        var renewals = events.Where(e => e.Member).ToList();
        var today = now.Date;
        var days = Enumerable.Range(0, 14)
            .Select(i => new AdvisorForecastDayDto(today.AddDays(i),
                Math.Round(events.Where(e => e.At.Date == today.AddDays(i)).Sum(e => e.Chance), 2)))
            .ToList();
        var last = paidLast30.Count > 0 ? paidLast30.Max() : (DateTime?)null;
        return new AdvisorForecastDto(
            likelyBy,
            Math.Round(chance7, 3),
            Math.Round(in7.Sum(e => e.Chance), 2),
            Math.Round(events.Sum(e => e.Chance), 2),
            revenue,
            renewals.Count,
            Math.Round(renewals.Sum(e => e.Chance), 2),
            Math.Round(renewalRate, 3),
            paidLast30.Count,
            paidLast30.Count > 0 ? Math.Round(30.0 / paidLast30.Count, 1) : null,
            last,
            days);
    }

    /// <summary>
    /// Why to reach out now, and how much it is worth, or null when there is no reason: a paying member who may not buy
    /// again, a membership just lapsed, a checkout left, the free limit met, something gone wrong for them, or a new
    /// account with nothing out yet.
    /// </summary>
    public static (string Reason, double Priority, string Why)? FollowUp(ScoredPerson p, DateTime now)
    {
        var f = p.Facts;
        if (p.RenewChance is { } renew && f.Membership is { Paid: true, ViaGooglePlay: false } m && f.DaysToEnd(now) is <= 10 && renew < 0.7)
            return ("renew", 1 + (1 - renew) * 3, $"{m.Plan} ends in {Math.Max(0, f.DaysToEnd(now)!.Value)} days; {Pct(renew)} chance they buy again");
        if (p.Stage == "lapsed" && f.Membership is { Paid: true } l && (now - l.EndsUtc).TotalDays <= 30)
            return ("lapsed", 2 + (p.PayChance ?? 0), $"{l.Plan} ended {AdvisorScoring.Ago((int)(now - l.EndsUtc).TotalDays)} and they haven't bought again");
        if (f.DaysSinceUnpaidCheckout is <= 10 && p.PayChance is { } pc)
            return ("checkout", 2 + pc * 2, $"Opened a checkout{(f.CheckoutPlan is { } plan ? $" for {plan}" : "")} {AdvisorScoring.Ago(f.DaysSinceUnpaidCheckout.Value)} and didn't pay");
        if (f.ReachedFreeLimit30 && p.PayChance is { } lc && lc >= 0.05)
            return ("limit", 1 + lc * 3, $"Ran out of free transcriptions; {Pct(lc)} chance they pay this month");
        if (f.ActiveDays14 > 0 && (f.Failed30 >= 2 || f.OffVerdicts30 >= 2 || f.LowRatings60 > 0))
            return ("rescue", 1.5, p.PainPoints.FirstOrDefault() ?? "Something isn't working for them");
        if (f.DaysSinceSignup is >= 1 and <= 7 && f.Finished30 == 0)
            return ("new", 0.8, f.Jobs30 > 0 ? "New, and nothing has come out right yet" : "New, and hasn't transcribed anything yet");
        return null;
    }

    public static string Pct(double p) => $"{Math.Round(p * 100):0}%";
}

/// <summary>
/// The backtest reads two months of rows twice, so it is kept for <see cref="Keep"/>: the calibration moves by the day,
/// not the minute. Single instance, like the rest of the app's in-memory state.
/// </summary>
public sealed class AdvisorBacktestCache
{
    public static readonly TimeSpan Keep = TimeSpan.FromHours(6);

    private readonly object _gate = new();
    private (AdvisorModel.Past Past, DateTime At)? _kept;

    public AdvisorModel.Past? Get(DateTime now)
    {
        lock (_gate)
            return _kept is { } k && now - k.At < Keep && now >= k.At ? k.Past : null;
    }

    public void Set(AdvisorModel.Past past, DateTime now)
    {
        lock (_gate)
        {
            if (_kept is { } k && now - k.At < Keep && now >= k.At)
                return;
            _kept = (past, now);
        }
    }
}
