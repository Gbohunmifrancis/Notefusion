using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Api.Common;

/// <summary>
/// Tells a browser from the mobile app by the User-Agent: every browser's begins "Mozilla/", and the app's
/// HTTP stacks (okhttp on Android, CFNetwork on iOS) never do. A label, and one the caller chooses: it names the
/// client on the activity log and says which of the two admin locks a token answers to, so neither lock may be
/// weaker than the other (<see cref="NoteFusion.Api.Auth.AdminPhoneLockSettings"/>).
/// </summary>
public sealed class RequestClientApp : IClientApp
{
    private readonly IHttpContextAccessor _http;

    public RequestClientApp(IHttpContextAccessor http) => _http = http;

    public string? Current
    {
        get
        {
            var agent = _http.HttpContext?.Request.Headers.UserAgent.ToString();
            if (string.IsNullOrEmpty(agent))
                return null;
            return agent.StartsWith("Mozilla/", StringComparison.Ordinal) ? "web" : "app";
        }
    }

    public string? Platform => Label(_http.HttpContext?.Request.Headers.UserAgent.ToString());

    public string? DeviceDetail
        => _http.HttpContext?.Request is { } r
            ? NoteFusion.Application.Admin.Security.AdminDevice.Describe(r.Headers.UserAgent.ToString(), r.Headers[NoteFusion.Application.Admin.Security.AdminDevice.Header].ToString())
            : null;

    /// <summary>
    /// The app's own HTTP stack names no browser: CFNetwork (and Darwin) is the iPhone app, anything else not a browser
    /// the Android app (okhttp). A browser is its browser and system families.
    /// </summary>
    public static string? Label(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
            return null;
        if (!userAgent.StartsWith("Mozilla/", StringComparison.Ordinal))
            return userAgent.Contains("CFNetwork", StringComparison.Ordinal) || userAgent.Contains("Darwin", StringComparison.Ordinal)
                ? "iOS app" : "Android app";
        var agent = Application.Web.UserAgentFamily.Read(userAgent);
        return agent.IsBot ? "Web" : $"Web · {agent.Browser} on {agent.Os}";
    }
}
