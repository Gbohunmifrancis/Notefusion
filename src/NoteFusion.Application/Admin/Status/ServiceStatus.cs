using System.Net;
using NoteFusion.Application.Admin.PaymentAlerts;
using NoteFusion.Core.Entities;

namespace NoteFusion.Application.Admin.Status;

/// <summary>
/// The console's Status page and its alerts (section <c>Status</c>): every <see cref="IntervalSeconds"/> the API looks at
/// each service it depends on and emails every admin, at the highest priority, when one goes down or unhealthy and when it
/// is back. <c>Status__Enabled=false</c> stops the looking and the alerts (the page then says so).
/// </summary>
public sealed class ServiceStatusSettings
{
    public bool Enabled { get; init; } = true;

    public int IntervalSeconds { get; init; } = 60;

    public string WebsiteUrl { get; init; } = "https://notefusion.studio/";

    public string WebAppUrl { get; init; } = "https://notefusion.studio/app";

    public string ConsoleUrl { get; init; } = "https://admin.notefusion.studio/";

    /// <summary>The API's own public health check, through the same edge the apps use.</summary>
    public string ApiUrl { get; init; } = "https://api.notefusion.studio/health";

    /// <summary><c>Status__SheetSageUrl</c>: the SheetSage Worker; blank, it is shown as off.</summary>
    public string? SheetSageUrl { get; init; }

    /// <summary>How often a service still down is said again by email.</summary>
    public int RemindAfterHours { get; init; } = 6;

    /// <summary>The Status page, as the emails and pushes link it.</summary>
    public string PageUrl { get; init; } = "https://admin.notefusion.studio/status";

    public TimeSpan Interval => TimeSpan.FromSeconds(Math.Clamp(IntervalSeconds, 30, 3600));
}

/// <summary>A service's state on the page.</summary>
public static class ServiceState
{
    public const string Healthy = "healthy";
    public const string Degraded = ServiceIncident.Degraded;
    public const string Down = ServiceIncident.Down;

    /// <summary>Not set up here: nothing to watch, never an alert.</summary>
    public const string Off = "off";

    /// <summary>Could not be looked at this time (what it needs was itself down): changes nothing.</summary>
    public const string Unknown = "unknown";

    public static bool IsBad(string status) => status is Down or Degraded;

    public static bool IsFine(string status) => status is Healthy or Off;

    public static int Rank(string status) => status switch
    {
        Down => 4,
        Degraded => 3,
        Unknown => 2,
        Healthy => 1,
        _ => 0,
    };
}

/// <summary>The page's groups, in order.</summary>
public static class ServiceGroups
{
    public const string Servers = "Servers";
    public const string Websites = "Websites";
    public const string Background = "Background work";
    public const string Outside = "Outside services";

    public static readonly string[] Order = [Servers, Websites, Background, Outside];
}

/// <summary>One look at one service.</summary>
public sealed record ServiceCheck(string Key, string Name, string Group, string Status, string Detail, int? LatencyMs = null);

/// <summary>A web address looked at: its HTTP status, or why there was none.</summary>
public sealed record SiteProbe(int? StatusCode, int LatencyMs, string? Error);

/// <summary>Fetches a public address the way a visitor would (no key, no cookies), timed.</summary>
public interface ISiteProbe
{
    Task<SiteProbe> ProbeAsync(string url, CancellationToken ct);
}

/// <summary>
/// The rule that turns looks into incidents: two bad looks in a row open one, two fine ones end it, so one dropped
/// request neither wakes anyone nor clears a real outage. A look that could not be made (<see cref="ServiceState.Unknown"/>)
/// moves neither count.
/// </summary>
public static class ServiceStatusRules
{
    public const int LooksToOpen = 2;
    public const int LooksToClose = 2;

    /// <summary>A website answering slower than this is unhealthy.</summary>
    public const int SlowSiteMs = 8000;

    /// <summary>Breaker trips in <see cref="TripWindow"/> that make an outside service unhealthy.</summary>
    public const int TripsUnhealthy = 3;

    public static readonly TimeSpan TripWindow = TimeSpan.FromMinutes(30);

    public static readonly TimeSpan UptimeWindow = TimeSpan.FromDays(7);

    public sealed record Streak(int Bad, int Good);

    public static Streak Next(Streak streak, string status) => status switch
    {
        _ when ServiceState.IsBad(status) => new Streak(streak.Bad + 1, 0),
        _ when ServiceState.IsFine(status) => new Streak(0, streak.Good + 1),
        _ => streak,
    };

    public static bool Opens(Streak streak, bool open) => !open && streak.Bad >= LooksToOpen;

    public static bool Closes(Streak streak, bool open) => open && streak.Good >= LooksToClose;

    /// <summary>What a website's answer means: any 2xx or 3xx in good time is up, a 5xx or no answer down.</summary>
    public static (string Status, string Detail) Site(SiteProbe probe)
    {
        if (probe.StatusCode is not { } code)
            return (ServiceState.Down, $"No answer: {probe.Error ?? "unreachable"}");
        if (code >= 500)
            return (ServiceState.Down, $"Answered {code} {Reason(code)}");
        if (code >= 400)
            return (ServiceState.Degraded, $"Answered {code} {Reason(code)}");
        return probe.LatencyMs > SlowSiteMs
            ? (ServiceState.Degraded, $"Slow: answered in {probe.LatencyMs / 1000.0:0.0} s")
            : (ServiceState.Healthy, $"Answered in {probe.LatencyMs} ms");
    }

    /// <summary>A service that only has to be there (a keyed endpoint we look at without its key): anything under 500.</summary>
    public static (string Status, string Detail) Reachable(SiteProbe probe)
        => probe.StatusCode is { } code && code < 500
            ? (probe.LatencyMs > SlowSiteMs ? ServiceState.Degraded : ServiceState.Healthy, $"Reachable in {probe.LatencyMs} ms")
            : Site(probe);

    /// <summary>An outside provider by its breaker: open now is down, tripping again and again unhealthy.</summary>
    public static (string Status, string Detail) Breaker(bool open, int trips)
        => open
            ? (ServiceState.Down, "Our calls are failing: we've stopped calling it for a moment.")
            : trips >= TripsUnhealthy
                ? (ServiceState.Degraded, $"Calls failed in bursts {trips} times in the last {TripWindow.TotalMinutes:0} minutes.")
                : (ServiceState.Healthy, trips == 0
                    ? "No failed calls in the last 30 minutes."
                    : $"Failed {trips} time{(trips == 1 ? "" : "s")} in the last 30 minutes, working since.");

    /// <summary>The share of <paramref name="window"/> a service was not down, from its incidents.</summary>
    public static double Uptime(IEnumerable<(DateTime Start, DateTime? End, string Status)> incidents, DateTime now, TimeSpan window)
    {
        var from = now - window;
        var down = TimeSpan.Zero;
        foreach (var (start, end, status) in incidents)
        {
            if (status != ServiceState.Down)
                continue;
            var s = start < from ? from : start;
            var e = end is { } x && x < now ? x : now;
            if (e > s)
                down += e - s;
        }
        return Math.Clamp(1 - down / window, 0, 1);
    }

    private static string Reason(int code) => Enum.IsDefined(typeof(HttpStatusCode), code)
        ? System.Text.RegularExpressions.Regex.Replace(((HttpStatusCode)code).ToString(), "(?<=[a-z])(?=[A-Z])", " ")
        : "";
}

/// <summary>What happened in a run, for the alert's words.</summary>
public sealed record StatusNews(string Kind, string ServiceName, string Status, string Detail, DateTime StartedAtUtc, DateTime? EndedAtUtc)
{
    public const string Opened = "opened";
    public const string Worsened = "worsened";
    public const string Reminder = "reminder";
    public const string Recovered = "recovered";
}

/// <summary>The alert's words: email subject, heading and body, and a push. No dash as punctuation.</summary>
public static class ServiceStatusCopy
{
    public const string SubjectPrefix = "[NoteFusion]";

    public static string Subject(IReadOnlyList<StatusNews> news)
    {
        var first = news.OrderByDescending(Weight).First();
        var more = news.Count > 1 ? $" and {news.Count - 1} more" : "";
        return $"{SubjectPrefix} {Headline(first)}{more}";
    }

    public static string Headline(StatusNews n) => n.Kind switch
    {
        StatusNews.Recovered => $"✅ Recovered: {n.ServiceName} (down {Lasted(n.StartedAtUtc, n.EndedAtUtc ?? n.StartedAtUtc)})",
        StatusNews.Reminder => $"{Dot(n.Status)} Still {Word(n.Status)}: {n.ServiceName}",
        _ => $"{Dot(n.Status)} {(n.Status == ServiceState.Down ? "DOWN" : "Unhealthy")}: {n.ServiceName}",
    };

    public static string Heading(IReadOnlyList<StatusNews> news)
        => news.All(n => n.Kind == StatusNews.Recovered)
            ? "Everything here is working again"
            : news.Any(n => n.Status == ServiceState.Down && n.Kind != StatusNews.Recovered)
                ? "A NoteFusion service is down"
                : "A NoteFusion service is unhealthy";

    public static string BodyHtml(IReadOnlyList<StatusNews> news, DateTime now)
    {
        var rows = news.OrderByDescending(Weight).Select(n =>
            $"<p><strong>{Enc(Headline(n))}</strong><br>{Enc(Line(n, now))}</p>");
        return string.Join("", rows)
               + "<p>The Status page shows every service, what each check saw and the last week's incidents.</p>";
    }

    public static string Line(StatusNews n, DateTime now) => n.Kind switch
    {
        StatusNews.Recovered => $"Working again since {When(n.EndedAtUtc ?? now)}. It began {When(n.StartedAtUtc)}.",
        StatusNews.Reminder => $"{n.Detail} Since {When(n.StartedAtUtc)}, {Lasted(n.StartedAtUtc, now)} so far.",
        _ => $"{n.Detail} Since {When(n.StartedAtUtc)}.",
    };

    public static (string Title, string Body) Push(IReadOnlyList<StatusNews> news)
    {
        var first = news.OrderByDescending(Weight).First();
        var title = Clip(Headline(first) + (news.Count > 1 ? $" +{news.Count - 1}" : ""), PaymentPushCopy.TitleMax);
        var body = Clip(first.Kind == StatusNews.Recovered ? "Working again. Tap for the Status page." : first.Detail, PaymentPushCopy.BodyMax);
        return (title, body);
    }

    public static string Lasted(DateTime from, DateTime to)
    {
        var span = to - from;
        if (span < TimeSpan.FromMinutes(1))
            return "under a minute";
        if (span < TimeSpan.FromHours(1))
            return $"{(int)span.TotalMinutes} min";
        if (span < TimeSpan.FromDays(1))
            return span.Minutes == 0 ? $"{(int)span.TotalHours} h" : $"{(int)span.TotalHours} h {span.Minutes} min";
        return $"{(int)span.TotalDays} d {span.Hours} h";
    }

    private static int Weight(StatusNews n) => n.Kind == StatusNews.Recovered ? 0 : ServiceState.Rank(n.Status);

    private static string Dot(string status) => status == ServiceState.Down ? "🔴" : "🟠";

    private static string Word(string status) => status == ServiceState.Down ? "down" : "unhealthy";

    private static string When(DateTime utc) => $"{utc:ddd d MMM, HH:mm} UTC";

    private static string Enc(string s) => WebUtility.HtmlEncode(s);

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}

/// <summary>
/// The last looks and each service's run of bad or good looks, shared by the worker and the page (one API instance), and
/// the gate that keeps two runs from deciding at once.
/// </summary>
public sealed class ServiceStatusMemory
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ServiceStatusRules.Streak> _streaks = new(StringComparer.Ordinal);
    private IReadOnlyList<ServiceCheck> _checks = [];

    public SemaphoreSlim RunGate { get; } = new(1, 1);

    public DateTime? CheckedAtUtc { get; private set; }

    public IReadOnlyList<ServiceCheck> Checks
    {
        get { lock (_gate) return _checks; }
    }

    public ServiceStatusRules.Streak Look(string key, string status)
    {
        lock (_gate)
        {
            var next = ServiceStatusRules.Next(_streaks.GetValueOrDefault(key, new ServiceStatusRules.Streak(0, 0)), status);
            _streaks[key] = next;
            return next;
        }
    }

    public void Keep(IReadOnlyList<ServiceCheck> checks, DateTime at)
    {
        lock (_gate)
        {
            _checks = checks;
            CheckedAtUtc = at;
        }
    }
}
