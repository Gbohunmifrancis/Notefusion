using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Research;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Research;

/// <summary>Exa's key and switch: <c>Exa__ApiKey</c> (a secret) and <c>Exa__Enabled</c> (on unless "false"; nothing without a key).</summary>
public sealed class ExaSettings
{
    public const string DefaultBaseUrl = "https://api.exa.ai";

    public string ApiKey { get; init; } = string.Empty;

    public bool Enabled { get; init; } = true;

    public string BaseUrl { get; init; } = DefaultBaseUrl;

    public bool Ready => Enabled && !string.IsNullOrWhiteSpace(ApiKey);

    /// <summary>Read by hand, as the other settings are: the deploy writes every variable, so an unset one is "".</summary>
    public static ExaSettings Resolve(IConfiguration configuration)
    {
        var s = configuration.GetSection("Exa");
        return new ExaSettings
        {
            ApiKey = s["ApiKey"]?.Trim() ?? string.Empty,
            Enabled = !bool.TryParse(s["Enabled"], out var on) || on,
        };
    }
}

/// <summary>
/// <see cref="IWebResearch"/> over Exa's <c>POST /search</c> (header <c>x-api-key</c>, <c>type: auto</c>, each page's highlights and
/// the start of its text), through <see cref="OutboundResilience.Exa"/>. Unanswered, refused by the breaker or unreadable: unavailable;
/// a refusal (a bad key, a bad request) is logged with its status only and answered with a plain sentence, never Exa's own text.
/// </summary>
internal sealed class ExaWebResearch : IWebResearch
{
    public const int MaxResults = 10;
    public const int MaxCharactersCap = 4000;
    public const int HighlightSentences = 3, HighlightsPerUrl = 2;

    private readonly HttpClient _http;
    private readonly ExaSettings _settings;
    private readonly ILogger<ExaWebResearch> _logger;

    public ExaWebResearch(HttpClient http, ExaSettings settings, ILogger<ExaWebResearch> logger)
    {
        _http = http;
        _settings = settings;
        _logger = logger;
    }

    public bool Ready => _settings.Ready;

    public async Task<Result<IReadOnlyList<WebSource>>> SearchAsync(string query, WebSearchOptions options, CancellationToken ct)
    {
        if (!Ready)
            return WebResearchErrors.Off;
        if (string.IsNullOrWhiteSpace(query))
            return WebResearchErrors.Refused;

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_settings.BaseUrl.TrimEnd('/')}/search")
        {
            Content = new StringContent(Body(query, options).ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.TryAddWithoutValidation("x-api-key", _settings.ApiKey);
        try
        {
            using var response = await _http.SendAsync(request, ct);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                var busy = response.StatusCode is HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
                _logger.LogWarning("Exa did not search ({Status})", (int)response.StatusCode);
                return busy ? WebResearchErrors.Unavailable : WebResearchErrors.Refused;
            }
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return Result.Success(Read(doc.RootElement, Math.Clamp(options.NumResults, 1, MaxResults)));
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || OutboundFailure.IsUnanswered(e, ct))
        {
            _logger.LogWarning("Exa did not answer: {Kind}", e.GetType().Name);
            return WebResearchErrors.Unavailable;
        }
    }

    /// <summary>The request body: the query, how many, <c>type: auto</c>, highlights and text, and the sites asked for or left out.</summary>
    internal static JsonObject Body(string query, WebSearchOptions options)
    {
        var body = new JsonObject
        {
            ["query"] = query.Trim(),
            ["numResults"] = Math.Clamp(options.NumResults, 1, MaxResults),
            ["type"] = "auto",
            ["contents"] = new JsonObject
            {
                ["highlights"] = new JsonObject { ["numSentences"] = HighlightSentences, ["highlightsPerUrl"] = HighlightsPerUrl },
                ["text"] = new JsonObject { ["maxCharacters"] = Math.Clamp(options.MaxCharacters, 100, MaxCharactersCap) },
            },
        };
        if (Domains(options.IncludeDomains) is { } include)
            body["includeDomains"] = include;
        if (Domains(options.ExcludeDomains) is { } exclude)
            body["excludeDomains"] = exclude;
        return body;
    }

    private static JsonArray? Domains(IReadOnlyList<string>? domains)
    {
        var list = (domains ?? []).Select(d => d.Trim()).Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return list.Count == 0 ? null : new JsonArray([.. list.Select(d => (JsonNode?)d)]);
    }

    /// <summary>Each result with an http(s) address, at most <paramref name="max"/>; a page with no title is named by its site.</summary>
    internal static IReadOnlyList<WebSource> Read(JsonElement root, int max)
    {
        var sources = new List<WebSource>();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            return sources;
        foreach (var r in results.EnumerateArray())
        {
            var url = Str(r, "url");
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                continue;
            var title = Str(r, "title");
            var highlights = r.TryGetProperty("highlights", out var h) && h.ValueKind == JsonValueKind.Array
                ? h.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => Tidy(x.GetString()!)).Where(x => x.Length > 0).ToList()
                : [];
            var date = Str(r, "publishedDate");
            sources.Add(new WebSource(title.Length > 0 ? title : uri.Host, url, date.Length > 0 ? date : null, highlights, Tidy(Str(r, "text"))));
            if (sources.Count == max)
                break;
        }
        return sources;
    }

    private static string Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() ?? "" : "";

    private static string Tidy(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

public static class ResearchDependencyInjection
{
    /// <summary>Exa's web search on <see cref="OutboundResilience.Exa"/>; never ready without <c>Exa__ApiKey</c>.</summary>
    public static IServiceCollection AddWebResearch(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(ExaSettings.Resolve(configuration));
        services.AddHttpClient<IWebResearch, ExaWebResearch>().AddOutboundResilience(OutboundResilience.Exa);
        return services;
    }
}
