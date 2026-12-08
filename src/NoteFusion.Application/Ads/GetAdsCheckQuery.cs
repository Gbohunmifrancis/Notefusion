using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Analytics.Queries;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Ads;

/// <param name="Format">The ad's format as the phone named it (<c>banner</c>, <c>rewarded</c>).</param>
/// <param name="Last24Hours">Shown in the last day.</param>
/// <param name="Last7Days">Shown in the last week.</param>
public sealed record AdImpressionCountDto(string Format, int Last24Hours, int Last7Days);

/// <summary>
/// One account as the ad rule reads it (<see cref="AppAds.Show"/>): whether it is shown ads and, if not, why, with what
/// its phone last said, so an account that should see ads and does not can be told apart from a phone on old code.
/// </summary>
/// <param name="TrialRemaining">The trial counted on the account's inbox and its latest job's phone (the address is not
/// known here, so this can read 1 where the phone is told 0).</param>
/// <param name="Reasons">Why no ads, in words; empty when the account is shown them.</param>
/// <param name="AppBuild">The phone build its latest app event came from; null when it sent none.</param>
/// <param name="AdEventsLast7Days">Its phone's ad events in the last week (shown, tapped, the result).</param>
public sealed record AdsAccountCheckDto(
    Guid UserId,
    string Email,
    bool ShownAds,
    IReadOnlyList<string> Reasons,
    bool IsPro,
    int TrialRemaining,
    string Role,
    bool IsInternal,
    int? AppBuild,
    DateTime? LastAppEventUtc,
    int AdEventsLast7Days);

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
    int AccountsShownLast7Days,
    AdsAccountCheckDto? Account = null);

/// <summary>GET /api/admin/ads/check[?email=]: with an email, that account as the ad rule reads it too.</summary>
public sealed record GetAdsCheckQuery(string? Email = null) : IRequest<Result<AdsCheckDto>>;

public sealed class GetAdsCheckQueryHandler : IRequestHandler<GetAdsCheckQuery, Result<AdsCheckDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly AdsSettings _ads;

    private readonly bool _payPerSong;

    public GetAdsCheckQueryHandler(IApplicationDbContext db, IDateTimeProvider clock, AdsSettings ads, PricingSettings? pricing = null)
    {
        _payPerSong = (pricing ?? new PricingSettings()).PayPerSong;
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
            shown.Select(e => e.UserId).Distinct().Count(),
            await AccountAsync(request.Email, now, ct)));
    }

    private async Task<AdsAccountCheckDto?> AccountAsync(string? email, DateTime now, CancellationToken ct)
    {
        var wanted = email?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(wanted))
            return null;
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Email == wanted, ct);
        if (user is null)
            return null;

        var isPro = await ProStatus.IsProAsync(_db, _clock, user.Id, ct);
        // The phone the account last transcribed from: the trial is counted per phone as well as per inbox.
        var device = await _db.TranscriptionJobs.AsNoTracking()
            .Where(j => j.UserId == user.Id && j.DeviceFingerprint != null)
            .OrderByDescending(j => j.CreatedAtUtc)
            .Select(j => j.DeviceFingerprint)
            .FirstOrDefaultAsync(ct);
        var accounts = await TrialUsage.MailboxAccountsAsync(_db, user.Id, ct);
        // Pay per song has no trial: the ads rule reads it as spent (GetMySubscriptionQuery).
        var trial = _payPerSong || device is null ? 0 : await FreeTrial.RemainingAsync(_db, accounts, device, null, now, ct);

        var reasons = new List<string>();
        if (!_ads.Enabled) reasons.Add("Ads are switched off on the server (ADS_ENABLED).");
        if (string.IsNullOrWhiteSpace(_ads.AndroidBannerUnitId)) reasons.Add("No banner unit is set on the server.");
        if (user.Role == UserRole.Admin) reasons.Add("It is an admin account.");
        if (isPro) reasons.Add("It has Pro (its own, a gift or a choir seat).");
        if (trial > 0) reasons.Add("Its free first transcription is not used yet.");

        var weekAgo = now.AddDays(-7);
        var latest = await _db.AppEvents.AsNoTracking()
            .Where(e => e.UserId == user.Id)
            .OrderByDescending(e => e.ReceivedAtUtc)
            .Select(e => new { e.AppBuild, e.ReceivedAtUtc })
            .FirstOrDefaultAsync(ct);
        var adEvents = await _db.AppEvents.AsNoTracking()
            .CountAsync(e => e.UserId == user.Id && e.OccurredAtUtc >= weekAgo
                             && (e.Name == AdsTestReport.ImpressionEvent || e.Name.StartsWith("rewarded_ad")), ct);

        return new AdsAccountCheckDto(
            user.Id, user.Email, reasons.Count == 0, reasons, isPro, trial, user.Role.ToString(), user.IsInternal,
            latest?.AppBuild, latest?.ReceivedAtUtc, adEvents);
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
