using System.Net;
using System.Net.Sockets;

namespace NoteFusion.Application.Admin.Security;

/// <summary>Refused admin requests from one address that reached <see cref="AdminProbeLog.Threshold"/>.</summary>
public sealed record AdminProbe(string Address, int Requests);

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

    private readonly object _gate = new();
    private readonly Dictionary<string, Queue<DateTime>> _refused = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTime> _told = new(StringComparer.Ordinal);

    public void Record(string? address, DateTime utcNow)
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
            while (times.Count > Threshold * 50)
                times.Dequeue();
        }
    }

    /// <summary>The addresses to tell the admins about now, each once per <see cref="Quiet"/>.</summary>
    /// <summary>
    /// Who an address belongs to: itself, or for IPv6 its /64, which is what one subscriber is handed. Counted per
    /// address, a prober with a /64 would never reach the threshold and would fill the log's room with one-offs.
    /// </summary>
    public static string Subscriber(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return "unknown";
        if (!IPAddress.TryParse(address.Trim(), out var ip))
            return address.Trim();
        if (ip.IsIPv4MappedToIPv6)
            return ip.MapToIPv4().ToString();
        if (ip.AddressFamily != AddressFamily.InterNetworkV6)
            return ip.ToString();
        var bytes = ip.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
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
                    continue;
                }
                if (times.Count >= Threshold && !_told.ContainsKey(key))
                {
                    _told[key] = utcNow;
                    due.Add(new AdminProbe(key, times.Count));
                }
            }
        }
        return due;
    }
}
