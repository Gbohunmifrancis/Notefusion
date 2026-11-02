using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Ads;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Ads;

/// <summary>
/// <see cref="IMetaConversionsApi"/> over Meta's Graph API: <c>POST /{version}/{dataset}/events</c> with the batch as
/// <c>data</c>, each a website event with its hashed matching keys, its click id and the browser's User-Agent. Through
/// <see cref="OutboundResilience.MetaConversions"/>; the token is sent in the body, never logged.
/// </summary>
internal sealed class MetaConversionsClient : IMetaConversionsApi
{
    private readonly HttpClient _http;
    private readonly MetaConversionsSettings _settings;
    private readonly ILogger<MetaConversionsClient> _logger;

    public MetaConversionsClient(HttpClient http, MetaConversionsSettings settings, ILogger<MetaConversionsClient> logger)
    {
        _http = http;
        _settings = settings;
        _logger = logger;
    }

    public async Task<Result> SendAsync(IReadOnlyList<MetaEvent> events, CancellationToken ct)
    {
        var url = $"https://graph.facebook.com/{_settings.GraphVersion}/{Uri.EscapeDataString(_settings.DatasetId)}/events";
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(Body(events, _settings).ToJsonString(), Encoding.UTF8, "application/json"),
        };
        try
        {
            using var response = await _http.SendAsync(request, ct);
            if (response.IsSuccessStatusCode)
                return Result.Success();
            var text = await response.Content.ReadAsStringAsync(ct);
            var message = ErrorMessage(text) ?? $"Meta answered {(int)response.StatusCode}.";
            _logger.LogWarning("Meta's Conversions API refused {Count} events: {Message}", events.Count, message);
            return Error.Failure("META_REFUSED", message);
        }
        catch (Exception ex) when (OutboundFailure.IsUnanswered(ex, ct) || ex is HttpRequestException)
        {
            _logger.LogWarning("Meta's Conversions API did not answer: {Kind}", ex.GetType().Name);
            return OutboundFailure.ToError(ex, "META_UNANSWERED", "Meta");
        }
    }

    /// <summary>The request body, as Meta's Conversions API takes it.</summary>
    public static JsonObject Body(IReadOnlyList<MetaEvent> events, MetaConversionsSettings settings)
    {
        var data = new JsonArray();
        foreach (var e in events)
        {
            var user = new JsonObject
            {
                ["em"] = new JsonArray(e.User.EmailHash),
                ["external_id"] = new JsonArray(e.User.ExternalIdHash),
                ["fbc"] = e.User.Fbc,
            };
            if (e.User.UserAgent is { } agent)
                user["client_user_agent"] = agent;
            if (e.User.CountryHash is { } country)
                user["country"] = new JsonArray(country);
            var evt = new JsonObject
            {
                ["event_name"] = e.EventName,
                ["event_time"] = new DateTimeOffset(DateTime.SpecifyKind(e.EventTimeUtc, DateTimeKind.Utc)).ToUnixTimeSeconds(),
                ["event_id"] = e.EventId,
                ["action_source"] = "website",
                ["event_source_url"] = e.SourceUrl,
                ["user_data"] = user,
            };
            if (e.Value is { } value && e.Currency is { } currency)
            {
                var custom = new JsonObject
                {
                    ["currency"] = currency,
                    ["value"] = JsonValue.Create(decimal.Round(value, 2)),
                };
                if (e.ContentName is { } name)
                    custom["content_name"] = name;
                evt["custom_data"] = custom;
            }
            data.Add(evt);
        }
        var body = new JsonObject { ["data"] = data, ["access_token"] = settings.AccessToken };
        if (!string.IsNullOrWhiteSpace(settings.TestEventCode))
            body["test_event_code"] = settings.TestEventCode;
        return body;
    }

    private static string? ErrorMessage(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m)
                ? m.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
