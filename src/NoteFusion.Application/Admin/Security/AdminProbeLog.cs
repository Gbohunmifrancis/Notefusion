using NoteFusion.Application.Common;

namespace NoteFusion.Application.Admin.Security;

/// <summary>Refused admin requests from one address that reached <see cref="AdminProbeLog.Threshold"/>.</summary>
public sealed record AdminProbe(string Address, int Requests, string? LastDevice = null, IReadOnlyList<string>? Paths = null, string? LastAddress = null);

/// <summary>
/// Counts the admin requests that were turned away (answered 404: no token, a forged one, an account that is not an
/// admin, a route that does not exist), per caller address and in memory (one instance). An address that reaches
/// <see cref="Threshold"/> within <see cref="Window"/> is handed to the security alert once, then left alone for
/// <see cref="Quiet"/>, however much more it sends.
/// </summary>
public sealed class AdminProbeLog
{
    public const int Threshold = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan Quiet = TimeSpan.FromHours(1);

    /// <summary>The most addresses remembered at once; past it, new ones are not counted until the window clears some.</summary>
    public const int MaxAddresses = 5000;

    /// <summary>The most distinct paths kept for one address.</summary>
    public const int MaxPaths = 5;

    private readonly object _gate = new();
    private readonly Dictionary<string, Queue<DateTime>> _refused = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string? Device, List<string> Paths, string? Address)> _seen = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _told = new(StringComparer.Ordinal);

    public void Record(string? address, DateTime utcNow, string? device = null, string? path = null)
    {
        var key = Subscriber(address);
        lock (_gate)
        {
            if (!_refused.TryGetValue(key, out var times))
            {
                if (_refused.Count >= MaxAddresses)
                    return;
                _refused[key] = times = new Queue<DateTime>();
            }
            times.Enqueue(utcNow);
            if (!_seen.TryGetValue(key, out var seen))
                _seen[key] = seen = (null, [], null);
            if (!string.IsNullOrWhiteSpace(device))
                _seen[key] = seen = (AdminDevice.Clean(device, 200), seen.Paths, seen.Address);
            if (!string.IsNullOrWhiteSpace(address))
                _seen[key] = seen = (seen.Device, seen.Paths, Exact(address));
            var bare = path is null ? null : AdminDevice.Clean(path.Split('?')[0], 100);
            if (bare is not null && seen.Paths.Count < MaxPaths && !seen.Paths.Contains(bare))
                seen.Paths.Add(bare);
            while (times.Count > Threshold * 50)
                times.Dequeue();
        }
    }

    /// <summary>The addresses to tell the admins about now, each once per <see cref="Quiet"/>.</summary>
    /// <summary>The subscriber an address belongs to (<see cref="NetworkAddress.Subscriber"/>): a prober with a whole IPv6 /64 is one.</summary>
    public static string Subscriber(string? address) => NetworkAddress.Subscriber(address) ?? "unknown";

    /// <summary>The address as it came, normalised (an IPv4-mapped one as IPv4); one that does not parse is kept trimmed.</summary>
    private static string Exact(string address)
    {
        var text = address.Trim();
        if (!System.Net.IPAddress.TryParse(text, out var ip))
            return text;
        return ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4().ToString() : ip.ToString();
    }

    public IReadOnlyList<AdminProbe> Drain(DateTime utcNow)
    {
        var due = new List<AdminProbe>();
        lock (_gate)
        {
            foreach (var key in _told.Where(t => utcNow - t.Value >= Quiet).Select(t => t.Key).ToList())
                _told.Remove(key);
            foreach (var (key, times) in _refused.ToList())
            {
                while (times.Count > 0 && utcNow - times.Peek() > Window)
                    times.Dequeue();
                if (times.Count == 0)
                {
                    _refused.Remove(key);
                    _seen.Remove(key);
                    continue;
                }
                if (times.Count >= Threshold && !_told.ContainsKey(key))
                {
                    _told[key] = utcNow;
                    _seen.TryGetValue(key, out var seen);
                    due.Add(new AdminProbe(key, times.Count, seen.Device, seen.Paths?.ToList(), seen.Address));
                }
            }
        }
        return due;
    }
}
