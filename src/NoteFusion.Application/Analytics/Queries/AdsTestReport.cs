using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Ads;
using NoteFusion.Application.Analytics.Dtos;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Analytics.Queries;

/// <summary>
/// The Growth page's ads test (<see cref="AppAds"/>): the window's sign-ups split into the group shown ads and the
/// comparison group, by the same hash the server uses, and how each did since — spent the trial, still active, paid
/// (Pro or a song) — with the banner impressions the phone reported (<see cref="ImpressionEvent"/>). Customers only.
/// Before ads are switched on the two halves should match; after, a gap in paying is what ads cost or earn.
/// </summary>
public static class AdsTestReport
{
    /// <summary>The phone's event when an ad is shown (components/ads/JobBanner, and a rewarded ad opening: lib/ads).</summary>
    public const string ImpressionEvent = "ad_impression";

    /// <summary>Seen within this long counts as still active.</summary>
    public static readonly TimeSpan ActiveWithin = TimeSpan.FromDays(7);

    public static async Task<AdsTestDto> BuildAsync(
        IApplicationDbContext db, AdsSettings settings, DateTime fromUtc, DateTime toUtc, DateTime now, CancellationToken ct)
    {
        var users = await db.RealUsers().AsNoTracking()
            .Where(u => u.CreatedAt >= fromUtc && u.CreatedAt < toUtc && u.Role != UserRole.Admin)
            .Select(u => new { u.Id, Seen = u.LastSeenAtUtc ?? u.LastLoginAt })
            .ToListAsync(ct);
        var ids = users.Select(u => u.Id).ToList();

        var spent = ids.Count == 0
            ? []
            : (await db.RealJobs().AsNoTracking()
                    .Where(j => j.IsTrial && j.TrialConsumedAtUtc != null && ids.Contains(j.UserId))
                    .GroupBy(j => j.UserId)
                    .Select(g => new { UserId = g.Key, Count = g.Count() })
                    .ToListAsync(ct))
                .Where(g => g.Count >= FreeTrial.Transcriptions).Select(g => g.UserId).ToHashSet();
        var paid = ids.Count == 0
            ? []
            : await db.RealLedger().AsNoTracking()
                .Where(e => ids.Contains(e.UserId) && e.Direction == LedgerDirection.Credit
                            && (e.Reason == LedgerEntryReason.SubscriptionCharge || e.Reason == LedgerEntryReason.TranscriptionPurchase))
                .Select(e => new { e.UserId, e.Reason })
                .ToListAsync(ct);
        var impressions = ids.Count == 0
            ? []
            : await db.RealAppEvents().AsNoTracking()
                .Where(e => e.Name == ImpressionEvent && ids.Contains(e.UserId))
                .GroupBy(e => e.UserId)
                .Select(g => new { UserId = g.Key, Count = g.Count() })
                .ToListAsync(ct);
        var shown = impressions.ToDictionary(i => i.UserId, i => i.Count);
        var activeSince = now - ActiveWithin;

        AdsGroupDto Group(bool test)
        {
            var group = users.Where(u => AppAds.InTestGroup(u.Id, settings.SharePercent) == test).ToList();
            var inGroup = group.Select(u => u.Id).ToHashSet();
            var payers = paid.Where(p => inGroup.Contains(p.UserId)).ToList();
            var payerCount = payers.Select(p => p.UserId).Distinct().Count();
            return new AdsGroupDto(
                group.Count,
                group.Count(u => spent.Contains(u.Id)),
                group.Count(u => u.Seen is { } s && s >= activeSince),
                payerCount,
                payers.Where(p => p.Reason == LedgerEntryReason.SubscriptionCharge).Select(p => p.UserId).Distinct().Count(),
                group.Count == 0 ? null : Math.Round(payerCount / (double)group.Count, 4),
                group.Count(u => shown.ContainsKey(u.Id)),
                group.Where(u => shown.ContainsKey(u.Id)).Sum(u => shown[u.Id]));
        }

        return new AdsTestDto(settings.Enabled, settings.SharePercent, Group(test: true), Group(test: false));
    }
}
