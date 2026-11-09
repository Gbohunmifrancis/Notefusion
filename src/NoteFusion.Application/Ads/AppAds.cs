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
    /// The share of eligible accounts shown ads (the test group), 0–100; the rest are the comparison group and see none, so
    /// the console can tell whether ads cost Pro sales (<see cref="AppAds.InTestGroup"/>).
    /// </summary>
    public int SharePercent { get; init; } = 50;

    /// <summary>The AdMob banner ad unit the Android app shows (<c>ca-app-pub-…/…</c>); none and no ad is shown.</summary>
    public string? AndroidBannerUnitId { get; init; }

    /// <summary>
    /// The AdMob rewarded ad unit a free account can choose to watch to unlock one sheet's playback (<c>RewardedAds</c>);
    /// none and the phone offers no ad. Its server-side verification callback is <c>/api/ads/admob/reward</c>.
    /// </summary>
    public string? AndroidRewardedUnitId { get; init; }
}

/// <summary>
/// Who is shown ads: free accounts after their trial, never anyone who pays or has paid. The server decides
/// (<c>SubscriptionDto.ShowAds</c>); the phone only shows what it is told, and nothing while it has not heard.
/// </summary>
public static class AppAds
{
    /// <summary>
    /// Whether an account is in the group shown ads: a fixed half (<see cref="AdsSettings.SharePercent"/>) of accounts,
    /// picked by a hash of the account id so the same account is always on the same side.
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
    /// Whether this account sees ads: the switch on, a banner unit set, a free account (no Pro of its own or through a
    /// choir), its trial spent (<c>FreeTrial</c>: the trial is everything Pro has, ads included), never having bought a
    /// song (a lapsed paid membership is kept out by the caller), not an admin or a team account, and in the test group.
    /// </summary>
    public static bool Show(
        AdsSettings settings, Guid userId, bool isPro, int trialRemaining, int boughtEver, UserRole role, bool isInternal)
        => settings.Enabled
           && !string.IsNullOrWhiteSpace(settings.AndroidBannerUnitId)
           && !isPro
           && trialRemaining <= 0
           && boughtEver <= 0
           && role != UserRole.Admin
           && !isInternal
           && InTestGroup(userId, settings.SharePercent);
}
