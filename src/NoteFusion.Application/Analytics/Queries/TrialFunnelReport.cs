using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Analytics.Dtos;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Analytics.Queries;

/// <summary>
/// The Growth page's trial funnel (<see cref="FreeTrial"/>): the accounts whose first trial transcription was started in
/// the window, and how far each got since, ever — a trial transcription that counted, both, a transcription after the
/// trial, a tap on locked playback (web "Tapped locked playback", phone <see cref="LockedTapAppEvent"/>), a checkout opened
/// and a payment, each after the trial began. Beside it, the window's sign-ups and how many of them started one, and what
/// the low-accuracy pass handed back. Customers only (<see cref="AnalyticsScope"/>).
/// </summary>
public static class TrialFunnelReport
{
    /// <summary>The web app's action when a free account taps locked playback or Learn my part (app.js <c>pitchLocked</c>).</summary>
    public const string LockedTapWebAction = "Tapped locked playback";

    /// <summary>The phone's event for the same tap (ResultScreen <c>unlockPlayback</c>).</summary>
    public const string LockedTapAppEvent = "locked_playback_tap";

    public static async Task<TrialFunnelDto> BuildAsync(IApplicationDbContext db, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        var signedUp = db.RealUsers().Where(u => u.CreatedAt >= fromUtc && u.CreatedAt < toUtc).Select(u => u.Id);
        var signedUpCount = await signedUp.CountAsync(ct);
        var signedUpTried = await db.RealJobs().Where(j => j.IsTrial && signedUp.Contains(j.UserId))
            .Select(j => j.UserId).Distinct().CountAsync(ct);

        // The cohort: accounts whose first trial job falls in the window.
        var firstTrial = (await db.RealJobs().AsNoTracking()
                .Where(j => j.IsTrial)
                .GroupBy(j => j.UserId)
                .Select(g => new { UserId = g.Key, At = g.Min(j => j.CreatedAtUtc) })
                .ToListAsync(ct))
            .Where(t => t.At >= fromUtc && t.At < toUtc)
            .ToDictionary(t => t.UserId, t => t.At);
        var ids = firstTrial.Keys.ToList();

        var jobs = ids.Count == 0
            ? []
            : await db.RealJobs().AsNoTracking()
                .Where(j => ids.Contains(j.UserId))
                .Select(j => new
                {
                    j.UserId,
                    j.IsTrial,
                    j.CreatedAtUtc,
                    Counted = j.TrialConsumedAtUtc != null,
                    Waived = j.LowAccuracyWaivedAtUtc != null,
                    Failed = j.ResultJson == null && j.SettledAtUtc != null,
                })
                .ToListAsync(ct);
        var counted = jobs.Where(j => j.IsTrial && j.Counted).GroupBy(j => j.UserId)
            .ToDictionary(g => g.Key, g => (Count: g.Count(), Last: g.Max(j => j.CreatedAtUtc)));
        var usedBoth = counted.Where(c => c.Value.Count >= FreeTrial.Transcriptions).Select(c => c.Key).ToHashSet();
        var cameBack = jobs.Where(j => !j.IsTrial && usedBoth.Contains(j.UserId) && j.CreatedAtUtc > counted[j.UserId].Last)
            .Select(j => j.UserId).ToHashSet();
        var waivedJobs = jobs.Where(j => j.Waived).ToList();

        var webTaps = ids.Count == 0
            ? []
            : await db.RealWebEvents().AsNoTracking()
                .Where(e => e.Kind == WebEvent.Action && e.Name == LockedTapWebAction && e.UserId != null && ids.Contains(e.UserId.Value))
                .Select(e => e.UserId!.Value).Distinct().ToListAsync(ct);
        var appTaps = ids.Count == 0
            ? []
            : await db.RealAppEvents().AsNoTracking()
                .Where(e => e.Name == LockedTapAppEvent && ids.Contains(e.UserId))
                .Select(e => e.UserId).Distinct().ToListAsync(ct);
        var tapped = webTaps.Concat(appTaps).ToHashSet();

        var checkouts = ids.Count == 0
            ? []
            : await db.RealPayments().AsNoTracking()
                .Where(p => ids.Contains(p.UserId))
                .Select(p => new { p.UserId, p.CreatedAtUtc })
                .ToListAsync(ct);
        var openedCheckout = checkouts.Where(p => p.CreatedAtUtc >= firstTrial[p.UserId]).Select(p => p.UserId).ToHashSet();

        var credits = ids.Count == 0
            ? []
            : await db.RealLedger().AsNoTracking()
                .Where(e => ids.Contains(e.UserId) && e.Direction == LedgerDirection.Credit
                            && (e.Reason == LedgerEntryReason.SubscriptionCharge || e.Reason == LedgerEntryReason.TranscriptionPurchase))
                .Select(e => new { e.UserId, e.CreatedAtUtc, e.Reason })
                .ToListAsync(ct);
        var paid = credits.Where(c => c.CreatedAtUtc >= firstTrial[c.UserId]).ToList();
        var payers = paid.GroupBy(c => c.UserId).ToDictionary(g => g.Key, g => g.Min(c => c.CreatedAtUtc));
        var waits = payers.Select(p => Math.Max(0, (p.Value - firstTrial[p.Key]).TotalDays)).Order().ToList();

        return new TrialFunnelDto(
            FreeTrial.Transcriptions,
            FreeTrial.LowAccuracyPasses,
            signedUpCount,
            signedUpTried,
            ids.Count,
            counted.Count,
            usedBoth.Count,
            cameBack.Count,
            tapped.Count,
            openedCheckout.Count,
            payers.Count,
            paid.Where(c => c.Reason == LedgerEntryReason.SubscriptionCharge).Select(c => c.UserId).Distinct().Count(),
            paid.Where(c => c.Reason == LedgerEntryReason.TranscriptionPurchase).Select(c => c.UserId).Distinct().Count(),
            ids.Count == 0 ? null : Math.Round(payers.Count / (double)ids.Count, 4),
            Median(waits),
            waivedJobs.Count,
            waivedJobs.Select(j => j.UserId).Distinct().Count(),
            waivedJobs.GroupBy(j => j.UserId).Count(g => g.Count() >= FreeTrial.LowAccuracyPasses),
            jobs.Count(j => j.IsTrial && j.Failed));
    }

    private static double? Median(IReadOnlyList<double> sorted)
    {
        if (sorted.Count == 0)
            return null;
        var mid = sorted.Count / 2;
        var value = sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
        return Math.Round(value, 1);
    }
}
