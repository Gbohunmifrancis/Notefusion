using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Analytics.Queries;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Ads;

/// <param name="Format">The ad's format as the phone named it (<c>banner</c>, <c>rewarded</c>).</param>
/// <param name="Last24Hours">Shown in the last day.</param>
/// <param name="Last7Days">Shown in the last week.</param>
public sealed record AdImpressionCountDto(string Format, int Last24Hours, int Last7Days);

/// <summary>
/// The phone admin's Ad check: the ad settings this server runs with (the units are not secret, every phone shown ads is
/// handed them) and the ads phones have said they showed, so an admin, never shown ads themself, can tell whether ads
/// work at all.
/// </summary>
/// <param name="Enabled"><c>Ads__Enabled</c>.</param>
/// <param name="AccountsShownLast7Days">Accounts whose phone showed at least one ad in the last week.</param>
public sealed record AdsCheckDto(
    bool Enabled,
    string? BannerUnitId,
    string? RewardedUnitId,
    string? PracticeRewardedUnitId,
    string? FastLaneRewardedUnitId,
    IReadOnlyList<AdImpressionCountDto> Impressions,
    int AccountsShownLast7Days);

/// <summary>GET /api/admin/ads/check.</summary>
public sealed record GetAdsCheckQuery : IRequest<Result<AdsCheckDto>>;

public sealed class GetAdsCheckQueryHandler : IRequestHandler<GetAdsCheckQuery, Result<AdsCheckDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly AdsSettings _ads;

    public GetAdsCheckQueryHandler(IApplicationDbContext db, IDateTimeProvider clock, AdsSettings ads)
    {
        _db = db;
        _clock = clock;
        _ads = ads;
    }

    public async Task<Result<AdsCheckDto>> Handle(GetAdsCheckQuery request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var weekAgo = now.AddDays(-7);
        var dayAgo = now.AddDays(-1);
        var shown = await _db.AppEvents.AsNoTracking()
            .Where(e => e.Name == AdsTestReport.ImpressionEvent && e.OccurredAtUtc >= weekAgo)
            .Select(e => new { e.UserId, e.Detail, e.OccurredAtUtc })
            .ToListAsync(ct);

        var impressions = shown
            .GroupBy(e => FormatOf(e.Detail))
            .Select(g => new AdImpressionCountDto(g.Key, g.Count(e => e.OccurredAtUtc >= dayAgo), g.Count()))
            .OrderByDescending(c => c.Last7Days)
            .ToList();

        return Result.Success(new AdsCheckDto(
            _ads.Enabled,
            Unit(_ads.AndroidBannerUnitId),
            Unit(_ads.AndroidRewardedUnitId),
            Unit(_ads.AndroidPracticeRewardedUnitId),
            Unit(_ads.AndroidFastLaneRewardedUnitId),
            impressions,
            shown.Select(e => e.UserId).Distinct().Count()));
    }

    private static string? Unit(string? id) => string.IsNullOrWhiteSpace(id) ? null : id.Trim();

    /// <summary>The <c>format=</c> pair of the event's <c>key=value;…</c> details, else "other".</summary>
    private static string FormatOf(string? detail)
    {
        foreach (var pair in (detail ?? "").Split(';'))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2 && kv[0].Trim() == "format" && kv[1].Trim().Length > 0)
                return kv[1].Trim();
        }
        return "other";
    }
}
