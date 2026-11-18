using NoteFusion.Core.Seedwork;

namespace NoteFusion.Core.Entities;

/// <summary>
/// An address kept away from the admin routes and from admin accounts: whatever token it shows, a request from it is
/// answered as a stranger's (a 404 on an admin route, a refused token for an admin account). Keyed by the subscriber's
/// hash (<see cref="AdminSignIn.AddressKey"/>), never the address. Made when an admin says a sign-in was not
/// them, or proposed when an address probes the admin routes and made when an admin taps Block in the email.
/// </summary>
public sealed class BlockedAddress : BaseEntity
{
    public const int ReasonMaxLength = 200;

    /// <summary>How long a block lasts.</summary>
    public static readonly TimeSpan BlockFor = TimeSpan.FromDays(30);

    /// <summary>How long a proposed block can be confirmed from the email.</summary>
    public static readonly TimeSpan ProposeFor = TimeSpan.FromDays(3);

    private BlockedAddress() { }

    public string AddressKey { get; private set; } = string.Empty;
    public string Reason { get; private set; } = string.Empty;
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>When the block began; null while it is only proposed.</summary>
    public DateTime? BlockedAtUtc { get; private set; }

    public DateTime? UntilUtc { get; private set; }

    /// <summary>The admin who blocked it, or null for the "not me" answer's own block.</summary>
    public Guid? BlockedByUserId { get; private set; }

    public string? TokenHash { get; private set; }
    public DateTime? TokenExpiresAtUtc { get; private set; }

    public bool IsActive(DateTime utcNow) => BlockedAtUtc is not null && UntilUtc > utcNow;

    /// <summary>A block in force at once (an admin said a sign-in from it was not them).</summary>
    public static BlockedAddress Block(string addressKey, string reason, Guid? byUserId, DateTime utcNow)
        => new()
        {
            AddressKey = addressKey,
            Reason = Clip(reason),
            CreatedAtUtc = utcNow,
            BlockedAtUtc = utcNow,
            UntilUtc = utcNow + BlockFor,
            BlockedByUserId = byUserId,
        };

    /// <summary>A block an admin can start from the email (an address probing the admin routes).</summary>
    public static BlockedAddress Propose(string addressKey, string reason, string tokenHash, DateTime utcNow)
        => new()
        {
            AddressKey = addressKey,
            Reason = Clip(reason),
            CreatedAtUtc = utcNow,
            TokenHash = tokenHash,
            TokenExpiresAtUtc = utcNow + ProposeFor,
        };

    public bool CanStart(string tokenHash, DateTime utcNow)
        => BlockedAtUtc is null && TokenHash == tokenHash && TokenExpiresAtUtc > utcNow;

    public void Start(Guid? byUserId, DateTime utcNow)
    {
        BlockedAtUtc = utcNow;
        UntilUtc = utcNow + BlockFor;
        BlockedByUserId = byUserId;
        TokenExpiresAtUtc = utcNow;
    }

    private static string Clip(string reason)
    {
        var r = reason.Trim();
        return r.Length <= ReasonMaxLength ? r : r[..ReasonMaxLength];
    }
}
