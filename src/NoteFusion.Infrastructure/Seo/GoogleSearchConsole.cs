using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Infrastructure.Billing.GooglePlay;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Seo;

/// <summary>Where Search Console's data comes from: the property and the service account's key.</summary>
public sealed class SearchConsoleOptions
{
    /// <summary>The Search Console property: <c>sc-domain:notefusion.studio</c> for a domain property, or a URL prefix.</summary>
    public string SiteUrl { get; init; } = "sc-domain:notefusion.studio";

    /// <summary>The service account's key (raw or base64); empty takes the Google Play one (<c>GooglePlay__ServiceAccountJson</c>).</summary>
    public string? ServiceAccountJson { get; init; }

    public bool Enabled { get; init; } = true;
}

/// <summary>
/// Search Console's search analytics through the service account: a JWT signed with its key is traded for a read-only
/// token (<c>webmasters.readonly</c>), kept until five minutes before it runs out, then the last days' queries are read
/// by query and page. Nothing is answered until the account is added as a user of the property in Search Console.
/// </summary>
internal sealed class GoogleSearchConsole : ISearchConsole
{
    public const string HttpClientName = "search-console";
    private const string Scope = "https://www.googleapis.com/auth/webmasters.readonly";

    private readonly IHttpClientFactory _http;
    private readonly SearchConsoleOptions _options;
    private readonly string _keyJson;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<GoogleSearchConsole> _logger;
    private readonly SemaphoreSlim _exchange = new(1, 1);
    private string? _token;
    private DateTime _renewAfterUtc;

    public GoogleSearchConsole(
        IHttpClientFactory http, SearchConsoleOptions options, GooglePlayOptions play, IDateTimeProvider clock,
        ILogger<GoogleSearchConsole> logger)
    {
        _http = http;
        _options = options;
        _keyJson = string.IsNullOrWhiteSpace(options.ServiceAccountJson)
            ? play.ServiceAccountJsonText()
            : new GooglePlayOptions { ServiceAccountJson = options.ServiceAccountJson }.ServiceAccountJsonText();
        _clock = clock;
        _logger = logger;
    }

    public bool Ready => _options.Enabled && !string.IsNullOrWhiteSpace(_options.SiteUrl)
                         && GooglePlayAccessTokens.ServiceAccountKey.Read(_keyJson) is not null;

    public DateOnly LastCompleteDay => DateOnly.FromDateTime(_clock.UtcNow).AddDays(-2);

    public async Task<Result<IReadOnlyList<SearchQueryRow>>> TopQueriesAsync(int days, int rows, CancellationToken ct)
    {
        // Google's data runs two or three days behind; the window ends where it is complete.
        var end = LastCompleteDay;
        var start = end.AddDays(-Math.Clamp(days, 1, 90) + 1);
        var raw = await QueryAsync(start, end, ["query", "page"], Math.Clamp(rows * 4, 50, 1000), ct);
        if (raw.IsFailure)
            return raw.Error;
        return Result.Success(Read(raw.Value, rows));
    }

    public async Task<Result<IReadOnlyList<SearchRow>>> ReadAsync(
        DateOnly from, DateOnly to, SearchDimension by, int rows, CancellationToken ct)
    {
        string[] dimensions = by switch
        {
            SearchDimension.Query => ["query"],
            SearchDimension.Page => ["page"],
            _ => [],
        };
        var raw = await QueryAsync(from, to, dimensions, Math.Clamp(rows, 1, 25_000), ct);
        if (raw.IsFailure)
            return raw.Error;
        return Result.Success(ReadRows(raw.Value, rows));
    }

    /// <summary>One search analytics call: the answer's JSON, or why there is none.</summary>
    private async Task<Result<string>> QueryAsync(DateOnly start, DateOnly end, string[] dimensions, int rowLimit, CancellationToken ct)
    {
        if (!Ready)
            return Error.Failure("SEO_SEARCH_CONSOLE", "Search Console is not set up.");
        var token = await TokenAsync(ct);
        if (token is null)
            return Error.Failure("SEO_SEARCH_CONSOLE", "Google did not hand out a Search Console token.");
        try
        {
            var client = _http.CreateClient(HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Post,
                $"https://searchconsole.googleapis.com/webmasters/v3/sites/{Uri.EscapeDataString(_options.SiteUrl)}/searchAnalytics/query")
            {
                Content = JsonContent.Create(new
                {
                    startDate = start.ToString("yyyy-MM-dd"),
                    endDate = end.ToString("yyyy-MM-dd"),
                    dimensions,
                    type = "web",
                    rowLimit,
                }),
            };
            request.Headers.Authorization = new("Bearer", token);
            using var response = await client.SendAsync(request, ct);
            var raw = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                // 403: the service account is not (yet) a user of the property, or the API is off in its Cloud project.
                // Google's own sentence says which, so it goes to the console's page and the log.
                var why = Refusal(raw);
                _logger.LogWarning("Search Console refused the query: {Status} {Reason}", (int)response.StatusCode, why);
                return Error.Failure("SEO_SEARCH_CONSOLE", why is null
                    ? $"Search Console answered {(int)response.StatusCode}."
                    : $"Search Console answered {(int)response.StatusCode}: {why}");
            }
            return Result.Success(raw);
        }
        catch (Exception ex) when (ex is HttpRequestException || OutboundFailure.IsUnanswered(ex, ct))
        {
            _logger.LogWarning("Search Console could not be reached: {Message}", ex.Message);
            return Error.Failure("SEO_SEARCH_CONSOLE", "Search Console could not be reached.");
        }
    }

    /// <summary>
    /// Google's reason for a refusal (<c>error.message</c>, e.g. "Google Search Console API has not been used in project
    /// … or it is disabled", or "User does not have sufficient permission for site …"), at most 300 characters; null when
    /// the answer is not Google's error shape.
    /// </summary>
    internal static string? Refusal(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
                && error.TryGetProperty("message", out var message) && message.GetString() is { Length: > 0 } text)
            {
                text = text.Trim();
                return text.Length <= 300 ? text : text[..300].TrimEnd() + "…";
            }
        }
        catch (JsonException)
        {
            // Not JSON: no reason to show.
        }
        return null;
    }

    /// <summary>The rows of one dimension (or the total, keyed ""), as Google gives them, most clicks first.</summary>
    internal static IReadOnlyList<SearchRow> ReadRows(string json, int rows)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("rows", out var list) || list.ValueKind != JsonValueKind.Array)
            return [];
        var read = new List<SearchRow>();
        foreach (var row in list.EnumerateArray())
        {
            var key = row.TryGetProperty("keys", out var keys) && keys.GetArrayLength() > 0 ? keys[0].GetString() ?? "" : "";
            read.Add(new SearchRow(key, (int)Num(row, "clicks"), (int)Num(row, "impressions"), Math.Round(Num(row, "position"), 1)));
        }
        return read.OrderByDescending(r => r.Clicks).ThenByDescending(r => r.Impressions).Take(rows).ToList();
    }

    private static double Num(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.TryGetDouble(out var d) ? d : 0;

    /// <summary>
    /// One row per search, the page Google showed most for it, the clicks, impressions and position over all its pages
    /// (position weighted by impressions); most impressions first.
    /// </summary>
    internal static IReadOnlyList<SearchQueryRow> Read(string json, int rows)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("rows", out var list) || list.ValueKind != JsonValueKind.Array)
            return [];
        var raw = new List<(string Query, string Page, int Clicks, int Impressions, double Position)>();
        foreach (var row in list.EnumerateArray())
        {
            if (!row.TryGetProperty("keys", out var keys) || keys.GetArrayLength() < 2)
                continue;
            var query = keys[0].GetString() ?? "";
            var page = keys[1].GetString() ?? "";
            if (query.Length == 0)
                continue;
            raw.Add((query, page, (int)Num(row, "clicks"), (int)Num(row, "impressions"), Num(row, "position")));
        }
        return raw
            .GroupBy(r => r.Query)
            .Select(g =>
            {
                var impressions = g.Sum(r => r.Impressions);
                var position = impressions > 0 ? g.Sum(r => r.Position * r.Impressions) / impressions : g.Average(r => r.Position);
                var top = g.OrderByDescending(r => r.Impressions).First();
                return new SearchQueryRow(g.Key, top.Page, g.Sum(r => r.Clicks), impressions, Math.Round(position, 1));
            })
            .OrderByDescending(r => r.Impressions)
            .ThenBy(r => r.Position)
            .Take(rows)
            .ToList();
    }

    private async Task<string?> TokenAsync(CancellationToken ct)
    {
        if (_token is { } cached && _clock.UtcNow < _renewAfterUtc)
            return cached;
        await _exchange.WaitAsync(ct);
        try
        {
            if (_token is { } fresh && _clock.UtcNow < _renewAfterUtc)
                return fresh;
            if (GooglePlayAccessTokens.ServiceAccountKey.Read(_keyJson) is not { } key)
                return null;
            var now = _clock.UtcNow;
            using var response = await _http.CreateClient(HttpClientName).PostAsync(key.TokenUri,
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                    ["assertion"] = GooglePlayAccessTokens.Assertion(key, now, Scope),
                }), ct);
            var raw = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Google token exchange for Search Console refused: {Status}", (int)response.StatusCode);
                return null;
            }
            using var doc = JsonDocument.Parse(raw);
            var token = doc.RootElement.TryGetProperty("access_token", out var t) ? t.GetString() : null;
            if (string.IsNullOrEmpty(token))
                return null;
            var lifetime = doc.RootElement.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var s) ? s : 3600;
            _token = token;
            _renewAfterUtc = now.AddSeconds(Math.Max(60, lifetime - 300));
            return token;
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is JsonException || OutboundFailure.IsUnanswered(ex, ct))
        {
            _logger.LogWarning("Google's token endpoint could not be used for Search Console: {Message}", ex.Message);
            return null;
        }
        finally
        {
            _exchange.Release();
        }
    }
}
