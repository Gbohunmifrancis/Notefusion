using NoteFusion.Core.Seedwork;

namespace NoteFusion.Core.Entities;

/// <summary>
/// One signed-in session of an admin account, from its sign-in until it is signed out, ended from the console's Security
/// page, or ended with every other (a lockdown, Sign out everywhere). Its id is the <see cref="Claim"/> on every access
/// token of its chain and the <see cref="RefreshToken.SessionId"/> of every refresh token, so ending it refuses both at
/// once. Unlike <see cref="AdminSignIn"/>, which keeps only hashes, it keeps the address itself and where it appears to
/// be, for the admins to see who is in; those are forgotten after <see cref="KeepPlaceFor"/>. Admin accounts only.
/// </summary>
public sealed class AdminSession : BaseEntity
{
    /// <summary>The access token's claim that names the session.</summary>
    public const string Claim = "sid";

    public const int MethodMaxLength = 20;
    public const int DeviceMaxLength = 80;
    public const int DeviceDetailMaxLength = 160;

    /// <summary>What <see cref="Device"/> holds when nothing named the device.</summary>
    public const string UnknownDevice = "Unknown device";
    public const int IpMaxLength = 45;
    public const int PlaceMaxLength = 80;
    public const int NetworkMaxLength = 120;
    public const int EndReasonMaxLength = 200;
    public const int KeyLength = 64;

    /// <summary>How long the address and the place are kept after the sign-in.</summary>
    public static readonly TimeSpan KeepPlaceFor = TimeSpan.FromDays(90);

    private AdminSession() { }

    public Guid UserId { get; private set; }

    /// <summary>The <see cref="AdminSignIn"/> it began with (what a lockdown from this session blocks and reaches back to).</summary>
    public Guid? SignInId { get; private set; }

    public DateTime StartedAtUtc { get; private set; }
    public DateTime LastSeenAtUtc { get; private set; }

    /// <summary>password, passkey, google, email_code.</summary>
    public string Method { get; private set; } = string.Empty;

    /// <summary><see cref="ClientKinds"/>: "web" or "app".</summary>
    public string? Client { get; private set; }

    /// <summary>The device as the browser or app names itself ("Chrome on Windows", "Android app").</summary>
    public string Device { get; private set; } = string.Empty;

    /// <summary>The device as exactly as the User-Agent and the client's hint say it ("Chrome 131.0.6778.86 on Windows 11"); null for sessions made before it was kept.</summary>
    public string? DeviceDetail { get; private set; }

    /// <summary>The address it signed in from; null when unreadable, or once forgotten.</summary>
    public string? IpAddress { get; private set; }

    /// <summary>The subscriber's hash (<see cref="AdminSignIn.AddressKey"/>): what a block holds, kept after the address goes.</summary>
    public string? AddressKey { get; private set; }

    public string? City { get; private set; }
    public string? Region { get; private set; }
    public string? Country { get; private set; }

    /// <summary>The network or provider the address belongs to ("MTN NIGERIA Communication limited").</summary>
    public string? Network { get; private set; }

    /// <summary>When the place was looked up (found or not), so it is asked once; null while it waits.</summary>
    public DateTime? PlaceLookedUpAtUtc { get; private set; }

    /// <summary>When the address and place were forgotten (<see cref="KeepPlaceFor"/>).</summary>
    public DateTime? PlaceForgottenAtUtc { get; private set; }

    /// <summary>When an admin ended it (alone, or with every other); null while it runs or when it ended by signing out.</summary>
    public DateTime? EndedAtUtc { get; private set; }

    public Guid? EndedByUserId { get; private set; }
    public string? EndReason { get; private set; }

    public bool IsEnded => EndedAtUtc is not null;

    public static AdminSession Start(
        Guid id, Guid userId, Guid? signInId, string method, string? client, string? device, string? ipAddress, string? addressKey, DateTime utcNow,
        string? deviceDetail = null)
        => new()
        {
            Id = id,
            UserId = userId,
            SignInId = signInId,
            StartedAtUtc = utcNow,
            LastSeenAtUtc = utcNow,
            Method = Clip(method, MethodMaxLength) ?? "password",
            Client = Clip(client, 8),
            Device = Clip(device, DeviceMaxLength) ?? UnknownDevice,
            DeviceDetail = Clip(deviceDetail, DeviceDetailMaxLength),
            IpAddress = Clip(ipAddress, IpMaxLength),
            AddressKey = addressKey,
            // Nothing to look up without an address.
            PlaceLookedUpAtUtc = string.IsNullOrWhiteSpace(ipAddress) ? utcNow : null,
        };

    public void SetPlace(string? city, string? region, string? country, string? network, DateTime utcNow)
    {
        City = Clip(city, PlaceMaxLength);
        Region = Clip(region, PlaceMaxLength);
        Country = Clip(country, PlaceMaxLength);
        Network = Clip(network, NetworkMaxLength);
        PlaceLookedUpAtUtc = utcNow;
    }

    /// <summary>Ends it; false when it had ended already.</summary>
    public bool End(DateTime utcNow, Guid? byUserId, string reason)
    {
        if (IsEnded)
            return false;
        EndedAtUtc = utcNow;
        EndedByUserId = byUserId;
        EndReason = Clip(reason, EndReasonMaxLength) ?? "Ended";
        return true;
    }

    private static string? Clip(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var v = value.Trim();
        return v.Length <= max ? v : v[..max];
    }
}
