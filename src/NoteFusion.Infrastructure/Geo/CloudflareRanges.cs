using System.Net;

namespace NoteFusion.Infrastructure.Geo;

/// <summary>
/// Cloudflare's published edge addresses. Used only together with <see cref="EdgeSettings.Vouches"/>: a request from
/// one of these ranges is not trusted for that alone.
/// </summary>
/// <remarks>
/// As published at cloudflare.com/ips-v4 and cloudflare.com/ips-v6, list in the plan of 18 Dec 2026; re-check at
/// cloudflare.com/ips (the pages could not be re-read from the build machine that day). Parsed once.
/// </remarks>
public static class CloudflareRanges
{
    private static readonly IPNetwork[] Networks = new[]
    {
        "173.245.48.0/20", "103.21.244.0/22", "103.22.200.0/22", "103.31.4.0/22", "141.101.64.0/18",
        "108.162.192.0/18", "190.93.240.0/20", "188.114.96.0/20", "197.234.240.0/22", "198.41.128.0/17",
        "162.158.0.0/15", "104.16.0.0/13", "104.24.0.0/14", "172.64.0.0/13", "131.0.72.0/22",
        "2400:cb00::/32", "2606:4700::/32", "2803:f800::/32", "2405:b500::/32", "2405:8100::/32",
        "2a06:98c0::/29", "2c0f:f248::/32",
    }.Select(IPNetwork.Parse).ToArray();

    /// <summary>True when the entry (brackets, a port or an IPv4-mapped form allowed) is a Cloudflare address.</summary>
    public static bool Contains(string? address)
    {
        var ip = ClientIpAddress.ParseEntry(address);
        return ip is not null && Networks.Any(n => n.Contains(ip));
    }
}
