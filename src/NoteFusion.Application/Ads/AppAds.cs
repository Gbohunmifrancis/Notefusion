using System.Security.Cryptography;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Ads;

/// <summary>
/// The phone's banner ads (AdMob), section <c>Ads</c>: <c>Ads__Enabled</c>, <c>Ads__SharePercent</c>,
/// <c>Ads__AndroidBannerUnitId</c>. Off until enabled, so every ad can be switched off in a deploy without a store build.
/// </summary>
public sealed class AdsSettings
{
    /// <summary>The switch. Off: no account is shown an ad, whatever the phone carries.</summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// The share of accounts that were in the test group while ads were a test, 0–100 (<see cref="AppAds.InTestGroup"/>).
    /// No longer decides who sees ads; the Growth report reads the test's history by it.
    /// </summary>
    public int SharePercent { get; init; } = 50;

    /// <summary>The AdMob banner ad unit the Android app shows (<c>ca-app-pub-…/…</c>); none and no ad is shown.</summary>
    public string? AndroidBannerUnitId { get; init; }

    /// <summary>
    /// The AdMob rewarded ad unit a free account can choose to watch to unlock one sheet's playback (<c>RewardedAds</c>);
    /// none and the phone offers no ad. Its server-side verification callback is <c>/api/ads/admob/reward</c>.
    /// </summary>
    public string? AndroidRewardedUnitId { get; init; }

    /// <summary>
    /// The AdMob rewarded ad unit Practice offers a free singer (<c>RewardedAds</c>: a heart back, <c>customData</c>
    /// <c>hearts</c>, or a good take's XP doubled, <c>xp:{sessionId}</c>); none and the phone offers neither. Its callback is
    /// the same <c>/api/ads/admob/reward</c>.
    /// </summary>
    public string? AndroidPracticeRewardedUnitId { get; init; }

    /// <summary>
    /// The AdMob rewarded ad unit for the fast lane before a send (<c>customData</c> <c>fast</c>), so AdMob reports it apart;
    /// none and the fast lane rides on <see cref="AndroidPracticeRewardedUnitId"/>. Its callback is the same.
    /// </summary>
    public string? AndroidFastLaneRewardedUnitId { get; init; }

    /// <summary>
    /// The banner unit for the strip above the tab bar, so AdMob reports it apart; none and it shows
    /// <see cref="AndroidBannerUnitId"/>.
    /// </summary>
    public string? AndroidTabBannerUnitId { get; init; }

    /// <summary>The banner unit under a hymn's player; none and it shows <see cref="AndroidBannerUnitId"/>.</summary>
    public string? AndroidHymnBannerUnitId { get; init; }

    /// <summary>The native ad unit (AdMob "Native advanced") for the Library and Hymns lists; none and no native ad shows.</summary>
    public string? AndroidNativeUnitId { get; init; }

    /// <summary>
    /// The AdMob rewarded interstitial unit: shown at a break after its intro's countdown, for Practice's prize (a heart back,
    /// <c>hearts</c>, or a good take's XP doubled, <c>xp:{sessionId}</c>) and for moving a free job waiting in line into the
    /// fast lane (<c>lane:{jobId}</c>). None and the phone offers neither. Its callback is the same <c>/api/ads/admob/reward</c>.
    /// </summary>
    public string? AndroidRewardedInterstitialUnitId { get; init; }
}

/// <summary>
/// Who is shown ads: every free account after its trial, a past song buyer or lapsed member included; only a running
/// membership (Pro, a choir seat, a gift) takes them away. The server decides (<c>SubscriptionDto.ShowAds</c>); the phone
/// only shows what it is told, and nothing while it has not heard.
/// </summary>
public static class AppAds
{
    /// <summary>
    /// Whether an account was in the half shown ads while ads were a test (<see cref="AdsSettings.SharePercent"/>), picked
    /// by a hash of the account id so the same account is always on the same side. No longer decides who sees ads; kept
    /// for the Growth report's Ads test, which reads the test's history.
    /// </summary>
    public static bool InTestGroup(Guid userId, int sharePercent)
    {
        if (sharePercent <= 0)
            return false;
        if (sharePercent >= 100)
            return true;
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("nf-ads:" + userId.ToString("N")));
        var bucket = BitConverter.ToUInt16(hash, 0) % 100;
        return bucket < sharePercent;
    }

    /// <summary>
    /// Whether this account sees ads: the switch on, a banner unit set, a free account (no running Pro of its own or
    /// through a choir), its trial spent (<c>FreeTrial</c>: the trial is everything Pro has, ads included), not an admin.
    /// A team or test account is shown them like any free account (it is only left out of the numbers), so the team can
    /// see the ads its customers see.
    /// </summary>
    public static bool Show(AdsSettings settings, bool isPro, int trialRemaining, UserRole role)
        => settings.Enabled
           && !string.IsNullOrWhiteSpace(settings.AndroidBannerUnitId)
           && !isPro
           && trialRemaining <= 0
           && role != UserRole.Admin;
}
