using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Ads;
using NoteFusion.Infrastructure.Http;

namespace NoteFusion.Infrastructure.Ads;

/// <summary>
/// Google's keys for AdMob's rewarded-ad callbacks, read from gstatic.com through <see cref="OutboundResilience.AdMobKeys"/>
/// and kept a day. A key id it does not know reads the file again, at most every ten minutes, as Google rotates keys.
/// Unreached: null, so the callback is refused and AdMob sends it again later.
/// </summary>
internal sealed class AdMobVerifierKeys : IAdMobVerifierKeys
{
    public const string KeysUrl = "https://www.gstatic.com/admob/reward/verifier-keys.json";
    private static readonly TimeSpan KeptFor = TimeSpan.FromHours(24);
    private static readonly TimeSpan RereadAfter = TimeSpan.FromMinutes(10);

    private readonly HttpClient _http;
    private readonly AdMobKeysCache _cache;
    private readonly TimeProvider _time;
    private readonly ILogger<AdMobVerifierKeys> _logger;

    public AdMobVerifierKeys(HttpClient http, AdMobKeysCache cache, ILogger<AdMobVerifierKeys> logger, TimeProvider? time = null)
    {
        _http = http;
        _cache = cache;
        _logger = logger;
        _time = time ?? TimeProvider.System;
    }

    public async Task<string?> PemAsync(long keyId, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var held = _cache.Entry;
        if (held is not null && now - held.At < KeptFor && held.Keys.TryGetValue(keyId, out var pem))
            return pem;
        if (held is not null && now - held.At < RereadAfter)
            return null; // read moments ago and the key was not in it
        try
        {
            var file = await _http.GetFromJsonAsync<KeysFile>(KeysUrl, ct);
            var keys = (file?.Keys ?? [])
                .Where(k => !string.IsNullOrWhiteSpace(k.Pem))
                .GroupBy(k => k.KeyId)
                .ToDictionary(g => g.Key, g => g.First().Pem!);
            _cache.Entry = new AdMobKeysCache.Held(now, keys);
            return keys.TryGetValue(keyId, out var found) ? found : null;
        }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException || OutboundFailure.IsUnanswered(e, ct))
        {
            _logger.LogWarning("Google's AdMob verifier keys could not be read; a rewarded-ad callback waits for AdMob to send it again.");
            return held?.Keys.TryGetValue(keyId, out var old) == true ? old : null;
        }
    }

    private sealed record KeysFile([property: JsonPropertyName("keys")] IReadOnlyList<KeyEntry>? Keys);

    private sealed record KeyEntry(
        [property: JsonPropertyName("keyId")] long KeyId,
        [property: JsonPropertyName("pem")] string? Pem);
}

/// <summary>The last read of Google's keys, shared by every request (the client itself is made per request).</summary>
internal sealed class AdMobKeysCache
{
    private Held? _entry;

    public sealed record Held(DateTimeOffset At, IReadOnlyDictionary<long, string> Keys);

    public Held? Entry
    {
        get => Volatile.Read(ref _entry);
        set => Volatile.Write(ref _entry, value);
    }
}

internal static class AdMobDependencyInjection
{
    public static IServiceCollection AddAdMobRewards(this IServiceCollection services)
    {
        services.AddSingleton<AdMobKeysCache>();
        services.AddHttpClient<IAdMobVerifierKeys, AdMobVerifierKeys>().AddOutboundResilience(OutboundResilience.AdMobKeys);
        return services;
    }
}
