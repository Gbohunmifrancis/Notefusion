using System.Net;
using System.Net.Sockets;

namespace NoteFusion.Application.Common;

/// <summary>
/// Who an address belongs to, for anything counted per address: itself, or for IPv6 its /64, which is what one
/// subscriber is handed. Counted per address, a caller with a /64 is 2^64 callers and no count ever reaches its limit.
/// The sign-in limiter folds the same way (AuthRateLimiting).
/// </summary>
public static class NetworkAddress
{
    /// <summary>Null for no address; an address that does not parse is kept as it came.</summary>
    public static string? Subscriber(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return null;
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
}
