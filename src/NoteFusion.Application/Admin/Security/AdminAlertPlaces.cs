using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;

namespace NoteFusion.Application.Admin.Security;

/// <summary>
/// Where an address was seen, kept for an hour so a burst of alerts from one address asks the lookup once. Only
/// answers are kept: a failed lookup is asked again. Full, it drops the oldest entry.
/// </summary>
public sealed class AdminPlaceCache
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);
    public const int MaxAddresses = 1000;

    private readonly object _gate = new();
    private readonly Dictionary<string, (GeoPlace Place, DateTime At)> _items = [];

    public bool TryGet(string address, DateTime utcNow, out GeoPlace place)
    {
        lock (_gate)
        {
            if (_items.TryGetValue(address, out var hit) && utcNow - hit.At < Lifetime)
            {
                place = hit.Place;
                return true;
            }
            _items.Remove(address);
        }
        place = null!;
        return false;
    }

    public void Put(string address, GeoPlace place, DateTime utcNow)
    {
        lock (_gate)
        {
            if (!_items.ContainsKey(address) && _items.Count >= MaxAddresses)
                _items.Remove(_items.MinBy(i => i.Value.At).Key);
            _items[address] = (place, utcNow);
        }
    }
}

/// <summary>
/// Turns an address into a place for the admin alerts: the pushes say only the place (<see cref="Short"/>), the emails
/// the place and network (<see cref="Long"/>) beside the address.
/// </summary>
public sealed class AdminAlertPlaces(IGeoPlaceLookup lookup, AdminPlaceCache cache, IDateTimeProvider clock)
{
    public async Task<GeoPlace?> ForAddressAsync(string? address, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(address))
            return null;
        var now = clock.UtcNow;
        if (cache.TryGet(address, now, out var cached))
            return cached;
        var place = await lookup.PlaceForAsync(address, ct);
        if (place is not null)
            cache.Put(address, place, now);
        return place;
    }

    /// <summary>The session's own place when it was looked up; else looked up now and set on it (the caller saves).</summary>
    public async Task<GeoPlace?> ForSessionAsync(AdminSession session, CancellationToken ct)
    {
        if (session.PlaceLookedUpAtUtc is not null)
            return session.City is null && session.Region is null && session.Country is null && session.Network is null
                ? null
                : new GeoPlace(session.City, session.Region, session.Country, session.Network);
        var place = await ForAddressAsync(session.IpAddress, ct);
        if (place is not null)
            session.SetPlace(place.City, place.Region, place.Country, place.Network, clock.UtcNow);
        return place;
    }

    /// <summary>"Ikeja, Nigeria": city and country for a lock screen; null when neither is known.</summary>
    public static string? Short(GeoPlace? p) => Join([p?.City, p?.Country]);

    /// <summary>"Ikeja, Lagos, Nigeria · MTN NIGERIA": the full place and network for an email.</summary>
    public static string? Long(GeoPlace? p)
    {
        var place = Join([p?.City, p?.Region, p?.Country]);
        var network = string.IsNullOrWhiteSpace(p?.Network) ? null : p!.Network!.Trim();
        return place is null ? network : network is null ? place : $"{place} · {network}";
    }

    private static string? Join(IEnumerable<string?> parts)
    {
        var kept = new List<string>();
        foreach (var part in parts)
            if (!string.IsNullOrWhiteSpace(part) && (kept.Count == 0 || !string.Equals(kept[^1], part.Trim(), StringComparison.OrdinalIgnoreCase)))
                kept.Add(part.Trim());
        return kept.Count == 0 ? null : string.Join(", ", kept);
    }
}
