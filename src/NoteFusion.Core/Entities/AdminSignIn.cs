using NoteFusion.Core.Seedwork;

namespace NoteFusion.Core.Entities;

/// <summary>Where an admin sign-in stands: told apart from the admin's own devices, and answered when it was not.</summary>
public enum AdminSignInStatus
{
    /// <summary>Recorded at sign-in, not yet looked at by the security alert.</summary>
    New = 0,

    /// <summary>The same device on the same network as a sign-in the admin has made before: nothing to ask.</summary>
    Known = 1,

    /// <summary>A device or network the admin has not used: the admin was emailed to say whether it was them.</summary>
    Asked = 2,

    /// <summary>The admin said it was them; this device and network are known from now on.</summary>
    Confirmed = 3,

    /// <summary>The admin said it was not them: the account was secured (every session ended, the password reset, the address blocked).</summary>
    Denied = 4,
}

/// <summary>
/// One sign-in to an admin account, kept to tell the admin's own devices from an intruder's: the device as the browser
/// names itself ("Chrome on Windows", "Android app") and two hashes of the address (SHA-256, as the trial's address is kept), never the address itself — the
/// subscriber (the address, or an IPv6 /64) to block, and its wider network to recognise a phone moving between towers.
/// A sign-in from a device and network the admin has not used is asked about by email (a single-use token, its hash
/// here); "not me" secures the account.
/// </summary>
public sealed class AdminSignIn : BaseEntity
{
    public const int DeviceMaxLength = 80;
    public const int MethodMaxLength = 20;
    public const int KeyLength = 64;

    /// <summary>How long the emailed question can be answered.</summary>
    public static readonly TimeSpan AskFor = TimeSpan.FromDays(3);

    private AdminSignIn() { }

    public Guid UserId { get; private set; }
    public DateTime AtUtc { get; private set; }

    /// <summary>password, passkey, google, email_code.</summary>
    public string Method { get; private set; } = string.Empty;

    /// <summary>"web" or "phone" (<see cref="UserActivity.Client"/>).</summary>
    public string? Client { get; private set; }

    public string Device { get; private set; } = string.Empty;

    /// <summary>The subscriber's hash: what a block holds. Null when the address could not be read.</summary>
    public string? AddressKey { get; private set; }

    /// <summary>The wider network's hash (an IPv4 /16, an IPv6 /48): what makes a known place.</summary>
    public string? NetworkKey { get; private set; }

    public AdminSignInStatus Status { get; private set; }
    public string? TokenHash { get; private set; }
    public DateTime? TokenExpiresAtUtc { get; private set; }
    public DateTime? AnsweredAtUtc { get; private set; }

    public static AdminSignIn Record(Guid userId, string method, string? client, string? device, string? addressKey, string? networkKey, DateTime atUtc)
        => new()
        {
            UserId = userId,
            AtUtc = atUtc,
            Method = Clip(method, MethodMaxLength) ?? "password",
            Client = client,
            Device = Clip(device, DeviceMaxLength) ?? "Unknown device",
            AddressKey = addressKey,
            NetworkKey = networkKey,
            Status = AdminSignInStatus.New,
        };

    public void MarkKnown() => Status = AdminSignInStatus.Known;

    public void Ask(string tokenHash, DateTime utcNow)
    {
        Status = AdminSignInStatus.Asked;
        TokenHash = tokenHash;
        TokenExpiresAtUtc = utcNow + AskFor;
    }

    /// <summary>Whether the emailed question can still be answered with a token hashing to <paramref name="tokenHash"/>.</summary>
    public bool CanAnswer(string tokenHash, DateTime utcNow)
        => Status == AdminSignInStatus.Asked && TokenHash == tokenHash && TokenExpiresAtUtc > utcNow;

    public void Confirm(DateTime utcNow) => Answer(AdminSignInStatus.Confirmed, utcNow);

    public void Deny(DateTime utcNow) => Answer(AdminSignInStatus.Denied, utcNow);

    private void Answer(AdminSignInStatus status, DateTime utcNow)
    {
        Status = status;
        AnsweredAtUtc = utcNow;
        // Single use: the link only shows what was decided from now on.
        TokenExpiresAtUtc = utcNow;
    }

    private static string? Clip(string? value, int max)
    {
        var v = value?.Trim();
        return string.IsNullOrEmpty(v) ? null : v.Length <= max ? v : v[..max];
    }
}
