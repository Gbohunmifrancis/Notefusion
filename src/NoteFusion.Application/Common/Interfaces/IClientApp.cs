namespace NoteFusion.Application.Common.Interfaces;

/// <summary>
/// Which client the request in flight came from: <c>"web"</c> (a browser), <c>"app"</c> (the mobile app) or
/// null when there is no request (a background job, a test). Read from the request by the Api layer, the
/// same seam as <see cref="IDeviceFingerprint"/>; only the activity log uses it, to say where a
/// transcription was sent from.
/// </summary>
public interface IClientApp
{
    string? Current { get; }

    /// <summary>
    /// Where the request came from, as a person reads it: "Android app", "iOS app", or "Web · Chrome on Android" (the
    /// browser and system families only, <see cref="Web.UserAgentFamily"/>); null with no request. Kept on feedback rows.
    /// </summary>
    string? Platform => null;

    /// <summary>The device as exactly as the User-Agent and the client's own <c>X-Client-Device</c> hint say it (<c>AdminDevice.Describe</c>); null with no request.</summary>
    string? DeviceDetail => null;
}
