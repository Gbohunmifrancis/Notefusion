using NoteFusion.Core.Seedwork;

namespace NoteFusion.Core.Entities;

/// <summary>
/// A phone or browser an account signed up or signed in on: the hash of the device id the request carried
/// (<c>X-Device-Id</c>, the same hash jobs, app events and website events keep), from the moment the account exists, so
/// a second account made on the same device is seen before it does anything else. One row per account and device (kept
/// so by the writer, which looks first; a rare duplicate is harmless). Goes with the account.
/// </summary>
public class AccountDevice : BaseEntity
{
    /// <summary>A SHA-256 in lower-case hex.</summary>
    public const int DeviceHashMaxLength = 64;

    private AccountDevice() { } // EF Core

    public Guid UserId { get; private set; }

    public string DeviceHash { get; private set; } = string.Empty;

    public DateTime FirstSeenAtUtc { get; private set; }

    public static AccountDevice Record(Guid userId, string deviceHash, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(deviceHash)) throw new ArgumentException("A device hash is required.", nameof(deviceHash));
        return new AccountDevice
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            DeviceHash = deviceHash.Length <= DeviceHashMaxLength ? deviceHash : deviceHash[..DeviceHashMaxLength],
            FirstSeenAtUtc = utcNow,
        };
    }
}
