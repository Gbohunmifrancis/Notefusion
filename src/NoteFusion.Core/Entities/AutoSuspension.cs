using NoteFusion.Core.Seedwork;

namespace NoteFusion.Core.Entities;

/// <summary>
/// An account the server suspended by itself, and why (<see cref="Reason"/>: same-device, same-inbox, jobs-account or
/// jobs-device; <see cref="Evidence"/> one plain sentence; <see cref="OtherUserId"/> the account it was matched with, when
/// there is one). Unique on account + reason, and saved with the suspension, so an account is suspended once for a reason:
/// one an admin lets back in (Reactivate) is never suspended again for it. The admins are told as it is saved. Goes with
/// the account.
/// </summary>
public class AutoSuspension : BaseEntity
{
    public const int ReasonMaxLength = 32;
    public const int EvidenceMaxLength = 300;

    private AutoSuspension() { } // EF Core

    public Guid UserId { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public string Evidence { get; private set; } = string.Empty;

    public Guid? OtherUserId { get; private set; }

    public DateTime SuspendedAtUtc { get; private set; }

    public static AutoSuspension Record(Guid userId, string reason, string evidence, Guid? otherUserId, DateTime utcNow)
    {
        if (userId == Guid.Empty) throw new ArgumentException("An account is required.", nameof(userId));
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("A reason is required.", nameof(reason));
        var words = string.IsNullOrWhiteSpace(evidence) ? reason : evidence.Trim();
        return new AutoSuspension
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Reason = reason.Length <= ReasonMaxLength ? reason : reason[..ReasonMaxLength],
            Evidence = words.Length <= EvidenceMaxLength ? words : words[..(EvidenceMaxLength - 1)] + "…",
            OtherUserId = otherUserId == userId ? null : otherUserId,
            SuspendedAtUtc = utcNow,
        };
    }
}
