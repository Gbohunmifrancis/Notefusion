using System.Text.Json;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Infrastructure.Http;

namespace NoteFusion.Infrastructure.Geo;

/// <summary>
/// Where an address is, from geojs.io's <c>/v1/ip/geo/{ip}.json</c> (<see cref="GeoSettings.PlaceUrl"/>): its
/// <c>city</c>, <c>region</c>, <c>country</c> and <c>organization_name</c>, each kept only when it is there (geojs leaves
/// a field out when it does not know it, and names an unknown network "Unknown"). Null when the call failed.
/// </summary>
internal sealed class HttpGeoPlaceLookup : IGeoPlaceLookup
{
    private readonly HttpClient _http;
    private readonly GeoSettings _settings;
    private readonly ILogger<HttpGeoPlaceLookup> _logger;

    public HttpGeoPlaceLookup(HttpClient http, GeoSettings settings, ILogger<HttpGeoPlaceLookup> logger)
    {
        _http = http;
        _settings = settings;
        _logger = logger;
    }

    public async Task<GeoPlace?> PlaceForAsync(string ipAddress, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ipAddress))
            return null;
        var url = _settings.PlaceUrl.Replace("{ip}", Uri.EscapeDataString(ipAddress.Trim()), StringComparison.Ordinal);
        try
        {
            using var response = await _http.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Place lookup answered {Status}; the session's place is left unknown for now.", (int)response.StatusCode);
                return null;
            }
            await using var body = await response.Content.ReadAsStreamAsync(ct);
            using var json = await JsonDocument.ParseAsync(body, cancellationToken: ct);
            return Read(json.RootElement);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || OutboundFailure.IsUnanswered(ex, ct))
        {
            _logger.LogWarning(ex, "Place lookup failed; the session's place is left unknown for now.");
            return null;
        }
    }

    /// <summary>The place in geojs.io's answer; an answer without an object is no answer.</summary>
    internal static GeoPlace? Read(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        var network = Text(root, "organization_name");
        if (string.Equals(network, "Unknown", StringComparison.OrdinalIgnoreCase))
            network = null;
        return new GeoPlace(Text(root, "city"), Text(root, "region"), Text(root, "country"), network);
    }

    private static string? Text(JsonElement root, string name)
        => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim()
            : null;
}

/// <summary>The lookup when <see cref="GeoSettings.PlaceUrl"/> is unset: a session shows its address alone.</summary>
internal sealed class DisabledGeoPlaceLookup : IGeoPlaceLookup
{
    public Task<GeoPlace?> PlaceForAsync(string ipAddress, CancellationToken ct = default)
        => Task.FromResult<GeoPlace?>(new GeoPlace(null, null, null, null));
}
