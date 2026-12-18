namespace NoteFusion.Api.Auth;

/// <summary>
/// The Cloudflare WAF custom rule that turns strangers away from <c>/api/admin</c> before they reach Railway, kept as
/// code so a test can check it against the routes. A request passes the edge when it carries an admin pass
/// (<c>X-Admin-Session</c>) or a JWT bearer token: the console's first call after a reload and the phone's background
/// calls have a token and no pass yet, and depend on the server's JSON <c>403 ADMIN_LOCKED</c>, which a Cloudflare block
/// page would hide. The server still answers a bare 404 to anyone who is not an admin. The routes that work while
/// locked (<c>[AllowLockedPhone]</c>) are exempt, as is CORS preflight. The text is pasted into Cloudflare by hand:
/// <c>ops/cloudflare/api-admin-waf.md</c> holds it and a test keeps the two equal.
/// </summary>
public static class AdminEdgeRule
{
    public const string Host = "api.notefusion.studio";

    /// <summary>Lowercase path prefixes of the routes that work while Admin is locked.</summary>
    public static readonly string[] ExemptPrefixes = ["/api/admin/console-lock/", "/api/admin/phone-lock/"];

    /// <summary>Lowercase exact paths of the other routes that work while Admin is locked.</summary>
    public static readonly string[] ExemptPaths = ["/api/admin/alerts/device/mute"];

    public static string Expression()
    {
        var lines = new List<string>
        {
            $"(http.host eq \"{Host}\"",
            " and starts_with(lower(http.request.uri.path), \"/api/admin\")",
            " and http.request.method ne \"OPTIONS\"",
        };
        lines.AddRange(ExemptPrefixes.Select(p => $" and not starts_with(lower(http.request.uri.path), \"{p}\")"));
        lines.AddRange(ExemptPaths.Select(p => $" and lower(http.request.uri.path) ne \"{p}\""));
        lines.Add(" and not any(lower(http.request.headers.names[*])[*] eq \"x-admin-session\")");
        lines.Add(" and not any(starts_with(http.request.headers[\"authorization\"][*], \"Bearer eyJ\")))");
        return string.Join("\n", lines);
    }
}
