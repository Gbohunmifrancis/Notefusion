using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// One rewarded ad watched to its end, as AdMob's signed server-side verification callback reported it: whose it was,
/// the sheet it was watched for, and whether that sheet was unlocked. <see cref="TransactionId"/> is unique, so AdMob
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

    /// <summary>What the ad was watched for, as the phone named it: <c>job:{jobId}</c> or <c>sheet:{id}</c>.</summary>
    public string Target { get; private set; } = string.Empty;

    /// <summary>False when the day's rewards were used, or the target was not the account's own.</summary>
    public bool Granted { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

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
}
