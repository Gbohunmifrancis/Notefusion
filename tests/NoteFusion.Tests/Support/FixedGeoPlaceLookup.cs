using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Tests.Support;

/// <summary>An <see cref="IGeoPlaceLookup"/> that answers from a table and counts its calls.</summary>
public sealed class FixedGeoPlaceLookup : IGeoPlaceLookup
{
    public Dictionary<string, GeoPlace> Places { get; } = [];
    public int Calls { get; private set; }

    public Task<GeoPlace?> PlaceForAsync(string ipAddress, CancellationToken ct = default)
    {
        Calls++;
        return Task.FromResult(Places.TryGetValue(ipAddress, out var p) ? p : null);
    }
}
