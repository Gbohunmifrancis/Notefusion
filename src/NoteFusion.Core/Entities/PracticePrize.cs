using NoteFusion.Core.Enums;
using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// A prize earned by practising (a streak's day, a finished grade), written once when the take that earned it was
/// recorded. Unique per (account, key) in the database, so a prize cannot be granted twice however two takes race.
/// Goes with the account.
/// </summary>
public class PracticePrize : BaseEntity
{
    public const int KeyMaxLength = 40;

    private PracticePrize() { } // EF Core

    public Guid UserId { get; private set; }

    /// <summary><c>streak-7</c>, <c>streak-30</c>, <c>grade-3</c> and so on.</summary>
    public string Key { get; private set; } = string.Empty;

    public PracticePrizeKind Kind { get; private set; }

    /// <summary>Transcriptions, or days of Pro.</summary>
    public int Amount { get; private set; }

    public DateTime GrantedAtUtc { get; private set; }

    public static PracticePrize Grant(Guid userId, string key, PracticePrizeKind kind, int amount, DateTime utcNow)
    {
        if (amount < 1) throw new ArgumentOutOfRangeException(nameof(amount));
        return new PracticePrize
        {
            Id = Guid.NewGuid(),
            UserId = Guard.AgainstEmpty(userId),
            Key = Guard.NotNullOrWhiteSpace(key),
            Kind = kind,
            Amount = amount,
            GrantedAtUtc = utcNow
        };
    }
}
