using System.Text;
using System.Text.RegularExpressions;
using NoteFusion.Application.Web;

namespace NoteFusion.Application.Admin.Security;

/// <summary>
/// The device line an admin sign-in is kept and told with ("Chrome 131.0.6778.86 on Windows 11", "NoteFusion app 1.9.2 (412)
/// on Android 14 (Google Pixel 8)"), as exact as the User-Agent and the clients' own <see cref="Header"/> hint allow.
/// Both are the sender's words, so every value is cleaned (<see cref="Clean"/>) when read and again when it is put in an email,
/// each piece a stranger could choose is narrowed to plain letters, digits and a few marks (<see cref="Narrow"/>), and every
/// alert introduces the line with <see cref="SaysItIs"/>. Nothing here backtracks: the User-Agent is clipped to
/// <see cref="MaxUserAgent"/> first, and the two regexes run without backtracking under a timeout.
/// </summary>
public static partial class AdminDevice
{
    /// <summary>The hint header the website, console and phone send on /api/auth/ and /api/admin/: "key=value; key=value".</summary>
    public const string Header = "X-Client-Device";

    public const int MaxLength = 160;

    /// <summary>How much of a User-Agent is read; the rest is never looked at.</summary>
    public const int MaxUserAgent = 512;

    /// <summary>How much of the <see cref="Header"/> hint is read.</summary>
    public const int MaxHeader = 512;

    /// <summary>How every alert introduces the device line: it is the device's own word, never ours.</summary>
    public const string SaysItIs = "on a device that says it is";

    private const int HintMaxLength = 32;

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
        var ua = Clip(userAgent, MaxUserAgent)?.Trim();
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
            line = ua.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() is { } first ? Product(first) : null;
        else if (UserAgentFamily.Read(ua).IsBot)
            line = BotName(ua) ?? "Web";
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
        if (sb.Length <= max)
            return sb.ToString();
        var keep = Math.Max(0, max - 1);
        if (keep > 0 && char.IsHighSurrogate(sb[keep - 1]))
            keep--;   // never half a pair
        return sb.ToString(0, keep).TrimEnd() + "…";
    }

    /// <summary>The device line as an alert says it ("on a device that says it is Chrome 131 on Windows 11"); null when it is unknown.</summary>
    public static string? Said(string? device)
        => Known(device) is { } d ? $"{SaysItIs} {d}" : null;

    /// <summary>
    /// The device line as a lock screen says it, short and still the device's own word: <c>on "Chrome 131 on Windows 11"</c>.
    /// Pushes have 90 characters, so the quotes stand in for <see cref="SaysItIs"/>; emails use <see cref="Said"/>.
    /// </summary>
    public static string? Quoted(string? device)
        => Known(device) is { } d ? $"on \u201C{d}\u201D" : null;

    /// <summary>The device line, or null for none or the entities' "Unknown device".</summary>
    public static string? Known(string? device)
    {
        var d = device?.Trim();
        return string.IsNullOrEmpty(d) || string.Equals(d, NoteFusion.Core.Entities.AdminSession.UnknownDevice, StringComparison.OrdinalIgnoreCase)
            ? null : d;
    }

    /// <summary>
    /// A piece a stranger could choose, kept to at most <paramref name="max"/> of letters, digits, spaces and <c>._()+-</c>:
    /// no address, markup or sentence survives. Null when nothing is left.
    /// </summary>
    public static string? Narrow(string? value, int max = HintMaxLength)
    {
        if (string.IsNullOrEmpty(value))
            return null;
        var sb = new StringBuilder(Math.Min(value.Length, max));
        foreach (var c in value)
        {
            if (sb.Length >= max)
                break;
            if (char.IsWhiteSpace(c))
            {
                if (sb.Length > 0 && sb[^1] != ' ')
                    sb.Append(' ');
            }
            else if (c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '(' or ')' or '+' or '-')
                sb.Append(c);
        }
        var s = sb.ToString().Trim();
        return s.Length == 0 ? null : s;
    }

    internal static IReadOnlyDictionary<string, string> Hints(string? header)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(header))
            return map;
        foreach (var pair in Clip(header, MaxHeader)!.Split(';'))
        {
            var at = pair.IndexOf('=');
            if (at <= 0)
                continue;
            var key = pair[..at].Trim();
            if (!HintKeys.Contains(key))
                continue;
            if (Narrow(pair[(at + 1)..]) is { } value)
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

        var android = TryMatch(AndroidUa(), ua);
        if (android.Success)
        {
            var uaModel = android.Groups[2].Success ? Narrow(ModelOf(android.Groups[2].Value)) : null;
            frozen = uaModel is null or "K";   // Chrome's reduced UA says "Android 10; K" for every phone
            if (!frozen)
            {
                osVersion = android.Groups[1].Value;
                model ??= uaModel;
            }
        }
        var ios = TryMatch(IosUa(), ua);
        if (ios.Success)
        {
            osVersion = ios.Groups[1].Value.Replace('_', '.');
            model ??= ua.Contains("iPad", StringComparison.Ordinal) ? "iPad" : ua.Contains("iPod", StringComparison.Ordinal) ? "iPod" : "iPhone";
        }

        hints.TryGetValue("platformVersion", out var pv);
        var major = pv is null ? null : pv.Split('.')[0];
        if (hints.TryGetValue("platform", out var platform))
            os = platform;
        if (os == "Windows")
            osVersion = hints.ContainsKey("platform") || major is not null
                ? (int.TryParse(major, out var n) ? (n >= 13 ? "11" : "10") : "10 or 11")
                : "10 or 11";
        else if (os == "Android" && int.TryParse(major, out var a) && a > 0)
            osVersion = major;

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

    /// <summary>At most <paramref name="max"/> characters, never half a surrogate pair.</summary>
    private static string? Clip(string? value, int max)
    {
        if (value is null || value.Length <= max)
            return value;
        return value[..(char.IsHighSurrogate(value[max - 1]) ? max - 1 : max)];
    }

    /// <summary>A product token ("curl/8.4.0") as name/version, both narrowed; "http://x" keeps only "http".</summary>
    private static string? Product(string token)
    {
        var slash = token.IndexOf('/');
        if (slash < 0)
            return Narrow(token);
        var name = Narrow(token[..slash]);
        var version = Version(token, slash + 1);
        return name is null ? null : version.Length == 0 ? name : $"{name}/{version}";
    }

    /// <summary>The first "somethingbot/1.2" in the User-Agent, by one pass over its words (what the old regex found, linearly).</summary>
    private static string? BotName(string ua)
    {
        foreach (var word in ua.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            for (var slash = word.IndexOf('/'); slash > 0; slash = word.IndexOf('/', slash + 1))
            {
                var start = slash;
                while (start > 0 && IsWordChar(word[start - 1]))
                    start--;
                var name = word[start..slash];
                var version = Version(word, slash + 1);
                if (version.Length > 0 && name.Contains("bot", StringComparison.OrdinalIgnoreCase))
                    return Narrow(name) is { } n ? $"{n}/{version}" : null;
            }
        }
        return null;
    }

    private static bool IsWordChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-';

    private static string Version(string s, int from)
    {
        var end = from;
        while (end < s.Length && end - from < 20 && (char.IsAsciiDigit(s[end]) || s[end] == '.'))
            end++;
        return s[from..end];
    }

    private static System.Text.RegularExpressions.Match TryMatch(Regex regex, string input)
    {
        try
        {
            return regex.Match(input);
        }
        catch (RegexMatchTimeoutException)
        {
            return System.Text.RegularExpressions.Match.Empty;
        }
    }

    [GeneratedRegex(@"Android (\d+(?:\.\d+)*)(?:; ([^;)]+))?", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 50)]
    private static partial Regex AndroidUa();

    [GeneratedRegex(@"OS (\d+(?:_\d+)+) like Mac OS X", RegexOptions.NonBacktracking, matchTimeoutMilliseconds: 50)]
    private static partial Regex IosUa();
}
