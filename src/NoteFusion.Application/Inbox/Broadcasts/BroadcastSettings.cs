namespace NoteFusion.Application.Inbox.Broadcasts;

/// <summary>
/// The email library and "Send to everyone": <c>Broadcasts__Enabled</c> (the worker; on by default),
/// <c>Broadcasts__BatchSize</c>, <c>Broadcasts__IntervalMinutes</c>, and what the emails link to and carry, read from the
/// email's own settings: the site (<c>Email__AppUrl</c>), the pictures' origin (<c>Email__AssetBaseUrl</c>), the legal
/// footer (<c>Email__PostalAddress</c>; "Send to everyone" is refused until it is set) and the unsubscribe link's origin
/// (<c>Outreach__ApiBaseUrl</c>).
/// </summary>
public sealed class BroadcastSettings
{
    public bool Enabled { get; init; } = true;

    /// <summary>The most emails one run sends; the quota and each person's sending hours are what really pace it.</summary>
    public int BatchSize { get; init; } = 100;

    public int IntervalMinutes { get; init; } = 5;

    public string PostalAddress { get; init; } = string.Empty;

    public string ApiBaseUrl { get; init; } = "https://api.notefusion.studio";

    public string SiteUrl { get; init; } = "https://notefusion.studio";

    public string AssetBaseUrl { get; init; } = "https://notefusion.studio";

    public bool PostalAddressSet => !string.IsNullOrWhiteSpace(PostalAddress);
}
