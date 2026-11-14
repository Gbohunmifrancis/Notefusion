using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// One rewarded ad watched to its end, as AdMob's signed server-side verification callback reported it: whose it was,
/// what it was watched for (a sheet, a practice heart, a take's XP doubled or the fast lane for the next send), and whether that was granted. <see cref="TransactionId"/> is unique, so AdMob
/// sending the same callback again (it retries until it hears 200) unlocks nothing twice. Goes with the account.
/// </summary>
public class RewardedAdGrant : BaseEntity
{
    public const int TransactionIdMaxLength = 128;
    public const int TargetMaxLength = 80;

    private RewardedAdGrant() { } // EF Core

    public Guid UserId { get; private set; }

    /// <summary>AdMob's id for this reward.</summary>
    public string TransactionId { get; private set; } = string.Empty;

    /// <summary>
    /// What the ad was watched for, as the phone named it: <c>job:{jobId}</c>, <c>sheet:{id}</c>, <c>hearts</c>,
    /// <c>xp:{sessionId}</c> or <c>fast</c> (the last three written one way by <c>RewardedAds.Stored</c>).
    /// </summary>
    public string Target { get; private set; } = string.Empty;

    /// <summary>
    /// False when the day's rewards of its kind were used, the target was not the account's own, a heart ad came at five
    /// hearts, the take was not one to double (or doubled already), or a fast lane was asked for by a Pro account.
    /// </summary>
    public bool Granted { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>
    /// When a fast-lane grant (<c>fast</c>) put a transcription in the fast lane; null until then. A grant is used once,
    /// in the same save as the job it sped up.
    /// </summary>
    public DateTime? UsedAtUtc { get; private set; }

    public static RewardedAdGrant Record(Guid userId, string transactionId, string target, bool granted, DateTime utcNow)
    {
        var id = Guard.NotNullOrWhiteSpace(transactionId).Trim();
        var t = (target ?? string.Empty).Trim();
        return new RewardedAdGrant
        {
            Id = Guid.NewGuid(),
            UserId = Guard.AgainstEmpty(userId),
            TransactionId = id.Length <= TransactionIdMaxLength ? id : id[..TransactionIdMaxLength],
            Target = t.Length <= TargetMaxLength ? t : t[..TargetMaxLength],
            Granted = granted,
            CreatedAtUtc = utcNow,
        };
    }

    /// <summary>Spends a fast-lane grant on the transcription being sent.</summary>
    public void MarkUsed(DateTime utcNow) => UsedAtUtc ??= utcNow;
}
