using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Analytics;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Admin.Advisor;

/// <summary>An account's membership as it stood: its own Pro, or the choir it directs.</summary>
/// <param name="Kind">"pro" or "choir".</param>
/// <param name="Paid">Bought (a provider is named), not a console gift.</param>
/// <param name="ViaGooglePlay">Google Play renews it by itself until cancelled; nothing else does.</param>
/// <param name="PriceMinor">The plan's price, for what a renewal would bring in.</param>
public sealed record AdvisorMembership(
    string Kind,
    string Plan,
    BillingInterval Interval,
    DateTime EndsUtc,
    bool Paid,
    bool ViaGooglePlay,
    bool Canceled,
    long PriceMinor,
    string Currency);

/// <summary>
/// What the Advisor knows of one account as of a moment (<see cref="AdvisorFactsReader"/>): only rows written before it, so
/// the same reading run a month back is what the backtest scores against what happened next.
/// </summary>
/// <param name="ActiveDays14">Days in the 14 before the moment with anything done (an action, a transcription, a practice take).</param>
/// <param name="ReachedFreeLimit30">Spent a whole free week in the last 30 days, so met the paywall.</param>
/// <param name="DaysSinceUnpaidCheckout">The latest checkout opened and not paid in the last 30 days, and nothing paid since.</param>
/// <param name="OffVerdicts30">Results called off or close ("How did this transcription come out?").</param>
/// <param name="LowRatings60">App ratings of 3 stars or fewer.</param>
public sealed record PersonFacts(
    Guid UserId,
    string FirstName,
    string? Country,
    string? TimeZone,
    string SignupSource,
    DateTime JoinedUtc,
    int DaysSinceSignup,
    int ActiveDays14,
    int ActiveDaysPrev14,
    int? DaysSinceActive,
    int Jobs30,
    int Finished30,
    int Failed30,
    IReadOnlyList<string> FailureCodes,
    bool ReachedFreeLimit30,
    int UnpaidCheckouts30,
    int? DaysSinceUnpaidCheckout,
    string? CheckoutPlan,
    long CheckoutPriceMinor,
    string? CheckoutCurrency,
    IReadOnlyList<CheckoutExitReason> ExitReasons,
    int Payments,
    int? DaysSinceLastPayment,
    AdvisorMembership? Membership,
    int OffVerdicts30,
    int SpotOnVerdicts30,
    int LowRatings60,
    IReadOnlyList<string> FeedbackNotes,
    int SupportMessages30,
    int Practice14,
    int KeptSheets,
    bool FromMetaAd,
    string? HeardAbout,
    bool EmailOptedOut)
{
    /// <summary>A membership running at the moment the facts were read.</summary>
    public bool IsMember(DateTime asOf) => Membership is { } m && m.EndsUtc > asOf;

    /// <summary>Whole days until the membership ends (negative once it has).</summary>
    public int? DaysToEnd(DateTime asOf) => Membership is { } m ? (int)Math.Floor((m.EndsUtc - asOf).TotalDays) : null;
}

/// <summary>
/// Reads <see cref="PersonFacts"/> for the accounts worth a look as of a moment: customers (never the team) seen in the
/// 60 days before it, joined in them, or whose membership ends within 45 days after it or ended in the 30 before. At most
/// <see cref="MaxPeople"/>, the most recently active first.
/// </summary>
public static class AdvisorFactsReader
{
    public const int MaxPeople = 4000;
    public const int LookbackDays = 60;

    private const int FeedbackNotesKept = 3;
    private const int FeedbackNoteLength = 200;

    public static async Task<IReadOnlyDictionary<Guid, PersonFacts>> ReadAsync(
        IApplicationDbContext db, DateTime asOf, IReadOnlyCollection<Guid>? only, CancellationToken ct)
    {
        var from = asOf.AddDays(-LookbackDays);
        var d30 = asOf.AddDays(-30);
        var d14 = asOf.AddDays(-14);
        var d28 = asOf.AddDays(-28);

        List<Guid> ids;
        if (only is not null)
            ids = await db.RealUsers().Where(u => only.Contains(u.Id) && u.CreatedAt <= asOf).Select(u => u.Id).ToListAsync(ct);
        else
        {
            var lastSeen = await db.UserActivities.AsNoTracking()
                .Where(a => a.OccurredAtUtc >= from && a.OccurredAtUtc < asOf)
                .GroupBy(a => a.UserId)
                .Select(g => new { g.Key, Last = g.Max(a => a.OccurredAtUtc) })
                .ToListAsync(ct);
            var joined = await db.RealUsers().Where(u => u.CreatedAt >= from && u.CreatedAt <= asOf)
                .Select(u => new { u.Id, u.CreatedAt }).ToListAsync(ct);
            var endFrom = asOf.AddDays(-30);
            var endTo = asOf.AddDays(45);
            var members = await db.Subscriptions.AsNoTracking()
                .Where(s => s.CurrentPeriodEndUtc >= endFrom && s.CurrentPeriodEndUtc <= endTo && s.CreatedAtUtc <= asOf)
                .Select(s => s.UserId)
                .Concat(db.Choirs.Where(c => c.CurrentPeriodEndUtc >= endFrom && c.CurrentPeriodEndUtc <= endTo && c.CreatedAtUtc <= asOf).Select(c => c.OwnerId))
                .ToListAsync(ct);

            var recency = new Dictionary<Guid, DateTime>();
            foreach (var x in lastSeen)
                recency[x.Key] = x.Last;
            foreach (var x in joined)
                recency[x.Id] = recency.TryGetValue(x.Id, out var at) && at > x.CreatedAt ? at : x.CreatedAt;
            foreach (var id in members)
                recency.TryAdd(id, from);
            var candidates = recency.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).Take(MaxPeople * 2).ToList();
            ids = await db.RealUsers().Where(u => candidates.Contains(u.Id) && u.CreatedAt <= asOf).Select(u => u.Id).ToListAsync(ct);
            var order = candidates.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
            ids = ids.OrderBy(id => order[id]).Take(MaxPeople).ToList();
        }
        if (ids.Count == 0)
            return new Dictionary<Guid, PersonFacts>();

        var users = await db.Users.AsNoTracking().Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.Country, u.TimeZone, u.SignupSource, u.CreatedAt })
            .ToListAsync(ct);

        var activity = await db.UserActivities.AsNoTracking()
            .Where(a => ids.Contains(a.UserId) && a.OccurredAtUtc >= d28 && a.OccurredAtUtc < asOf)
            .Select(a => new { a.UserId, At = a.OccurredAtUtc })
            .ToListAsync(ct);
        var lastActive = await db.UserActivities.AsNoTracking()
            .Where(a => ids.Contains(a.UserId) && a.OccurredAtUtc >= from && a.OccurredAtUtc < asOf)
            .GroupBy(a => a.UserId)
            .Select(g => new { g.Key, Last = g.Max(a => a.OccurredAtUtc) })
            .ToDictionaryAsync(x => x.Key, x => x.Last, ct);

        var jobs = await db.TranscriptionJobs.AsNoTracking()
            .Where(j => ids.Contains(j.UserId) && j.CreatedAtUtc >= from && j.CreatedAtUtc < asOf)
            .Select(j => new
            {
                j.UserId, j.CreatedAtUtc, j.FailureCode, j.DeviceFingerprint,
                Done = j.ResultJson != null && (j.SettledAtUtc == null || j.SettledAtUtc < asOf),
                Charged = j.TrialConsumedAtUtc != null && j.TrialConsumedAtUtc < asOf && !j.IsTrial, // the trial is not the free week (FreeLimitReach)
            })
            .ToListAsync(ct);

        var practice = await db.PracticeSessions.AsNoTracking()
            .Where(p => ids.Contains(p.UserId) && p.CreatedAtUtc >= d28 && p.CreatedAtUtc < asOf)
            .Select(p => new { p.UserId, At = p.CreatedAtUtc })
            .ToListAsync(ct);

        var plans = await db.Plans.AsNoTracking()
            .Select(p => new { p.Id, p.Name, p.Interval, p.AmountMinor, p.Currency })
            .ToDictionaryAsync(p => p.Id, ct);

        var payments = await db.PaymentTransactions.AsNoTracking()
            .Where(p => ids.Contains(p.UserId) && p.CreatedAtUtc < asOf)
            .Select(p => new { p.Id, p.UserId, p.CreatedAtUtc, p.UpdatedAtUtc, p.Status, p.PlanId, p.AmountMinor, p.Currency })
            .ToListAsync(ct);
        var exits = await db.CheckoutExits.AsNoTracking()
            .Where(e => ids.Contains(e.UserId) && e.ReturnedAtUtc >= d30 && e.ReturnedAtUtc < asOf && e.Reason != null)
            .Select(e => new { e.UserId, Reason = e.Reason!.Value })
            .ToListAsync(ct);

        var subs = await db.Subscriptions.AsNoTracking()
            .Where(s => ids.Contains(s.UserId) && s.CreatedAtUtc <= asOf)
            .Select(s => new { s.UserId, s.PlanId, s.Provider, s.CurrentPeriodEndUtc, s.CanceledAtUtc })
            .ToListAsync(ct);
        var choirs = await db.Choirs.AsNoTracking()
            .Where(c => ids.Contains(c.OwnerId) && c.CreatedAtUtc <= asOf)
            .Select(c => new { UserId = c.OwnerId, c.PlanId, c.Provider, c.CurrentPeriodEndUtc })
            .ToListAsync(ct);

        var d60 = asOf.AddDays(-60);
        var feedback = await db.UserFeedback.AsNoTracking()
            .Where(f => ids.Contains(f.UserId) && f.CreatedAtUtc >= d60 && f.CreatedAtUtc < asOf)
            .Select(f => new { f.UserId, f.Kind, f.Rating, f.Category, f.Message, f.CreatedAtUtc })
            .ToListAsync(ct);

        var support = await db.SupportMessages.AsNoTracking()
            .Where(m => m.AdminId == null && !m.Automatic && m.CreatedAtUtc >= d30 && m.CreatedAtUtc < asOf)
            .Join(db.SupportConversations.Where(c => c.UserId != null && ids.Contains(c.UserId.Value)),
                m => m.ConversationId, c => c.Id, (m, c) => c.UserId!.Value)
            .ToListAsync(ct);

        var kept = await db.KeptSheets().Where(t => ids.Contains(t.UserId) && t.CreatedAtUtc < asOf)
            .GroupBy(t => t.UserId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        var fromAd = (await db.MetaAdClicks.AsNoTracking()
            .Where(c => c.UserId != null && ids.Contains(c.UserId.Value) && c.ClickedAtUtc < asOf)
            .Select(c => c.UserId!.Value).Distinct().ToListAsync(ct)).ToHashSet();
        var optedOut = (await db.EmailOptOuts.AsNoTracking()
            .Where(o => ids.Contains(o.UserId) && o.OptedOutAtUtc < asOf)
            .Select(o => o.UserId).ToListAsync(ct)).ToHashSet();

        var traces = jobs.Select(j => new FreeLimitReach.JobTrace(j.UserId, j.CreatedAtUtc, j.Charged, j.DeviceFingerprint))
            .Where(j => j.CreatedAtUtc >= d30).ToList();
        var overLimit = FreeLimitReach.Over(traces);

        var activityBy = activity.Select(a => (a.UserId, a.At))
            .Concat(jobs.Where(j => j.CreatedAtUtc >= d28).Select(j => (j.UserId, At: j.CreatedAtUtc)))
            .Concat(practice.Select(p => (p.UserId, p.At)))
            .ToLookup(x => x.UserId, x => x.At);
        var jobsBy = jobs.Where(j => j.CreatedAtUtc >= d30).ToLookup(j => j.UserId);
        var paymentsBy = payments.ToLookup(p => p.UserId);
        var exitsBy = exits.ToLookup(e => e.UserId, e => e.Reason);
        var feedbackBy = feedback.ToLookup(f => f.UserId);
        var supportBy = support.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var practiceBy = practice.Where(p => p.At >= d14).GroupBy(p => p.UserId).ToDictionary(g => g.Key, g => g.Count());

        var result = new Dictionary<Guid, PersonFacts>(users.Count);
        foreach (var u in users)
        {
            var days = activityBy[u.Id].Select(at => at.Date).Distinct().ToList();
            var lastAt = new[] { lastActive.TryGetValue(u.Id, out var la) ? la : (DateTime?)null }
                .Concat(activityBy[u.Id].Select(at => (DateTime?)at))
                .Max();

            var ownJobs = jobsBy[u.Id].ToList();
            // Payments for membership only: a Notes pack buys credits, so it is neither "paid" nor "last paid" here.
            var paid = paymentsBy[u.Id]
                .Where(p => p.Status is PaymentStatus.Verified or PaymentStatus.Completed && p.UpdatedAtUtc < asOf)
                .Where(p => plans.GetValueOrDefault(p.PlanId)?.Interval is not (BillingInterval.NotesPack or BillingInterval.CarolPack))
                .OrderBy(p => p.CreatedAtUtc).ToList();
            var lastPaidAt = paid.Count > 0 ? paid[^1].CreatedAtUtc : (DateTime?)null;
            var unpaid = paymentsBy[u.Id]
                .Where(p => p.CreatedAtUtc >= d30 && !(p.Status is PaymentStatus.Verified or PaymentStatus.Completed && p.UpdatedAtUtc < asOf))
                .Where(p => lastPaidAt is null || p.CreatedAtUtc > lastPaidAt)
                .OrderBy(p => p.CreatedAtUtc).ToList();
            var checkout = unpaid.Count > 0 ? unpaid[^1] : null;
            var checkoutPlan = checkout is not null ? plans.GetValueOrDefault(checkout.PlanId) : null;

            AdvisorMembership? membership = null;
            var sub = subs.Where(s => s.UserId == u.Id).OrderByDescending(s => s.CurrentPeriodEndUtc).FirstOrDefault();
            var choir = choirs.Where(c => c.UserId == u.Id).OrderByDescending(c => c.CurrentPeriodEndUtc).FirstOrDefault();
            if (choir is not null && (sub is null || choir.CurrentPeriodEndUtc > sub.CurrentPeriodEndUtc))
            {
                var plan = plans.GetValueOrDefault(choir.PlanId);
                membership = new AdvisorMembership("choir", plan?.Name ?? "Choir", plan?.Interval ?? BillingInterval.Monthly,
                    choir.CurrentPeriodEndUtc, choir.Provider != null, choir.Provider == PaymentProvider.GooglePlay, false,
                    plan?.AmountMinor ?? 0, plan?.Currency ?? "");
            }
            else if (sub is not null)
            {
                var plan = plans.GetValueOrDefault(sub.PlanId);
                membership = new AdvisorMembership("pro", plan?.Name ?? "Pro", plan?.Interval ?? BillingInterval.Monthly,
                    sub.CurrentPeriodEndUtc, sub.Provider != null, sub.Provider == PaymentProvider.GooglePlay,
                    sub.CanceledAtUtc is { } c && c < asOf, plan?.AmountMinor ?? 0, plan?.Currency ?? "");
            }

            var fb = feedbackBy[u.Id].ToList();
            var verdicts = fb.Where(f => f.Kind == UserFeedback.TranscriptionKind && f.CreatedAtUtc >= d30).ToList();
            result[u.Id] = new PersonFacts(
                u.Id,
                FirstName(u.FullName),
                u.Country,
                u.TimeZone,
                u.SignupSource ?? "web",
                u.CreatedAt,
                Math.Max(0, (int)(asOf - u.CreatedAt).TotalDays),
                days.Count(d => d >= d14.Date),
                days.Count(d => d < d14.Date),
                lastAt is { } last ? Math.Max(0, (int)(asOf - last).TotalDays) : null,
                ownJobs.Count,
                ownJobs.Count(j => j.Done),
                ownJobs.Count(j => j.FailureCode != null),
                ownJobs.Where(j => j.FailureCode != null).Select(j => j.FailureCode!).Distinct().Take(4).ToList(),
                overLimit(u.Id),
                unpaid.Count,
                checkout is not null ? Math.Max(0, (int)(asOf - checkout.CreatedAtUtc).TotalDays) : null,
                checkoutPlan?.Name,
                checkout?.AmountMinor ?? 0,
                checkout?.Currency,
                exitsBy[u.Id].Distinct().ToList(),
                paid.Count,
                lastPaidAt is { } lp ? Math.Max(0, (int)(asOf - lp).TotalDays) : null,
                membership,
                verdicts.Count(v => v.Rating is 1 or 3),
                verdicts.Count(v => v.Rating == 5),
                fb.Count(f => f.Kind == UserFeedback.RatingKind && f.Rating is <= 3),
                fb.Where(f => !string.IsNullOrWhiteSpace(f.Message))
                    .OrderByDescending(f => f.CreatedAtUtc).Take(FeedbackNotesKept)
                    .Select(f => Clip(f.Message!.Trim(), FeedbackNoteLength)).ToList(),
                supportBy.GetValueOrDefault(u.Id),
                practiceBy.GetValueOrDefault(u.Id),
                kept.GetValueOrDefault(u.Id),
                fromAd.Contains(u.Id),
                fb.Where(f => f.Kind == UserFeedback.HeardAboutKind).OrderByDescending(f => f.CreatedAtUtc).Select(f => f.Category).FirstOrDefault(),
                optedOut.Contains(u.Id));
        }
        return result;
    }

    public static string FirstName(string fullName)
    {
        var first = fullName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return string.IsNullOrEmpty(first) ? "there" : first;
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
