using System.Text;
using System.Text.RegularExpressions;
using NoteFusion.Application.Web;

namespace NoteFusion.Application.Admin.Security;

/// <summary>
/// The device line an admin sign-in is kept and told with ("Chrome 131.0.6778.86 on Windows 11", "NoteFusion app 1.9.2 (412)
/// on Android 14 (Google Pixel 8)"), as exact as the User-Agent and the clients' own <see cref="Header"/> hint allow.
/// Both are the sender's words, so every value is cleaned (<see cref="Clean"/>) when read and again when it is put in an email.
/// </summary>
public static partial class AdminDevice
{
    /// <summary>The hint header the website, console and phone send on /api/auth/ and /api/admin/: "key=value; key=value".</summary>
    public const string Header = "X-Client-Device";

    public const int MaxLength = 160;

    private const int HintMaxLength = 60;

    private static readonly HashSet<string> HintKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "model", "platform", "platformVersion", "browser", "browserVersion", "maker", "os", "osVersion", "app",
    };

    private static readonly Dictionary<string, string[]> VersionTokens = new()
    {
        ["Chrome"] = ["Chrome/", "CriOS/"], ["Safari"] = ["Version/"], ["Firefox"] = ["Firefox/", "FxiOS/"],
        ["Edge"] = ["Edg/", "EdgA/", "EdgiOS/"], ["Samsung Internet"] = ["SamsungBrowser/"], ["Opera"] = ["OPR/", "OPiOS/"],
    };

    /// <summary>
    /// The device as exactly as the two sources say it; null when neither says anything. Never throws on odd input.
    /// </summary>
    public static string? Describe(string? userAgent, string? clientDevice)
    {
        var ua = userAgent?.Trim();
        var hints = Hints(clientDevice);
        if (string.IsNullOrEmpty(ua) && hints.Count == 0)
            return null;
        ua ??= "";

        string? line;
        var mozilla = ua.StartsWith("Mozilla/", StringComparison.Ordinal);
        if ((!mozilla && (ua.Contains("okhttp/", StringComparison.Ordinal) || ua.Contains("CFNetwork", StringComparison.Ordinal)
                          || ua.Contains("Darwin", StringComparison.Ordinal))) || hints.ContainsKey("app"))
            line = DescribeApp(ua, hints);
        else if (!mozilla)
            line = ua.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        else if (UserAgentFamily.Read(ua).IsBot)
            line = BotName().Match(ua) is { Success: true } m ? m.Value : "Web";
        else
            line = DescribeBrowser(ua, hints);
        return Clean(line, MaxLength);
    }

    /// <summary>Control, bidi and zero-width characters out, whitespace runs one space, clipped to <paramref name="max"/> with "…"; null when nothing is left.</summary>
    public static string? Clean(string? value, int max)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        var sb = new StringBuilder(value.Length);
        var space = false;
        foreach (var c in value)
        {
            if (char.IsWhiteSpace(c))
            {
                space = sb.Length > 0;
                continue;
            }
            if (char.IsControl(c) || c is >= '\u200B' and <= '\u200F' or >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069')
                continue;
            if (space)
                sb.Append(' ');
            space = false;
            sb.Append(c);
        }
        if (sb.Length == 0)
            return null;
        return sb.Length <= max ? sb.ToString() : sb.ToString(0, Math.Max(0, max - 1)).TrimEnd() + "…";
    }

    internal static IReadOnlyDictionary<string, string> Hints(string? header)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(header))
            return map;
        foreach (var pair in header.Split(';'))
        {
            var at = pair.IndexOf('=');
            if (at <= 0)
                continue;
            var key = pair[..at].Trim();
            if (!HintKeys.Contains(key))
                continue;
            if (Clean(pair[(at + 1)..], HintMaxLength) is { } value)
                map[key] = value;
        }
        return map;
    }

    private static string? DescribeApp(string ua, IReadOnlyDictionary<string, string> hints)
    {
        var ios = ua.Contains("CFNetwork", StringComparison.Ordinal) || ua.Contains("Darwin", StringComparison.Ordinal)
                  || hints.GetValueOrDefault("os") == "iOS";
        var name = hints.TryGetValue("app", out var app) ? $"NoteFusion app {app}" : ios ? "iOS app" : "Android app";
        var os = hints.GetValueOrDefault("os");
        if (os is null)
            return name;
        var sb = new StringBuilder(name).Append(" on ").Append(os);
        if (hints.TryGetValue("osVersion", out var v))
            sb.Append(' ').Append(v);
        var model = hints.GetValueOrDefault("model");
        var maker = hints.GetValueOrDefault("maker");
        var device = maker is not null && model is not null && !model.StartsWith(maker, StringComparison.OrdinalIgnoreCase)
            ? $"{maker} {model}" : model ?? maker;
        if (device is not null)
            sb.Append(" (").Append(device).Append(')');
        return sb.ToString();
    }

    private static string DescribeBrowser(string ua, IReadOnlyDictionary<string, string> hints)
    {
        var family = UserAgentFamily.Read(ua);
        var browser = family.Browser ?? "Web";
        var version = hints.GetValueOrDefault("browserVersion") ?? UaVersion(ua, browser);
        var os = family.Os;
        var frozen = false;
        string? osVersion = null, model = hints.GetValueOrDefault("model");

        var android = AndroidUa().Match(ua);
        if (android.Success)
        {
            var uaModel = android.Groups[2].Success ? ModelOf(android.Groups[2].Value) : null;
            frozen = uaModel is null or "K";   // Chrome's reduced UA says "Android 10; K" for every phone
            if (!frozen)
            {
                osVersion = android.Groups[1].Value;
                model ??= uaModel;
            }
        }
        var ios = IosUa().Match(ua);
        if (ios.Success)
        {
            osVersion = ios.Groups[1].Value.Replace('_', '.');
            model ??= ua.Contains("iPad", StringComparison.Ordinal) ? "iPad" : ua.Contains("iPod", StringComparison.Ordinal) ? "iPod" : "iPhone";
        }

        if (hints.TryGetValue("platform", out var platform))
        {
            os = platform;
            hints.TryGetValue("platformVersion", out var pv);
            var major = pv is null ? null : pv.Split('.')[0];
            if (platform.Equals("Windows", StringComparison.OrdinalIgnoreCase))
                osVersion = int.TryParse(major, out var n) ? (n >= 13 ? "11" : "10") : null;
            else if (platform.Equals("Android", StringComparison.OrdinalIgnoreCase))
                osVersion = int.TryParse(major, out var a) && a > 0 ? major : osVersion;
        }
        else if (os == "Windows")
            osVersion = "10 or 11";

        var sb = new StringBuilder(browser);
        if (version is not null)
            sb.Append(' ').Append(version);
        sb.Append(" on ").Append(os ?? "an unknown system");
        if (osVersion is not null)
            sb.Append(' ').Append(osVersion);
        if (model is not null && !(frozen && !hints.ContainsKey("model")))
            sb.Append(" (").Append(model).Append(')');
        return sb.ToString();
    }

    private static string? ModelOf(string raw)
    {
        var at = raw.IndexOf(" Build/", StringComparison.Ordinal);
        var model = (at >= 0 ? raw[..at] : raw).Trim();
        return model.Length == 0 || model == "wv" ? null : model;
    }

    private static string? UaVersion(string ua, string browser)
    {
        if (!VersionTokens.TryGetValue(browser, out var tokens))
            return null;
        foreach (var token in tokens)
        {
            var at = ua.IndexOf(token, StringComparison.Ordinal);
            if (at < 0)
                continue;
            var rest = ua[(at + token.Length)..];
            var end = 0;
            while (end < rest.Length && char.IsDigit(rest[end]))
                end++;
            if (end > 0)
                return rest[..end];
        }
        return null;
    }

    [GeneratedRegex(@"\b[\w.-]*bot[\w.-]*/[\d.]+", RegexOptions.IgnoreCase)]
    private static partial Regex BotName();

    [GeneratedRegex(@"Android (\d+(?:\.\d+)*)(?:; ([^;)]+))?")]
    private static partial Regex AndroidUa();

    [GeneratedRegex(@"OS (\d+(?:_\d+)+) like Mac OS X")]
    private static partial Regex IosUa();
}
