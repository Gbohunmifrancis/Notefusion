using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Assistant.Tools;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Assistant;

/// <summary>
/// Wikipedia and Wikimedia Commons over <see cref="OutboundResilience.Wikimedia"/>. Unanswered, breaker open or unreadable: busy.
/// A picture is offered only when Commons' own licence field says public domain, CC0, CC BY or CC BY-SA.
/// </summary>
internal sealed partial class WikimediaReference : IReference
{
    public const string UserAgent = "NoteFusion/1.0 (https://notefusion.studio; hello@notefusion.studio)";
    public const int MaxExtract = 6000;
    private const string Wikipedia = "https://en.wikipedia.org";
    private const string Commons = "https://commons.wikimedia.org";

    private readonly HttpClient _http;

    public WikimediaReference(HttpClient http) => _http = http;

    public async Task<Result<IReadOnlyList<WikiHit>>> SearchAsync(string query, CancellationToken ct)
    {
        var url = $"{Wikipedia}/w/api.php?action=query&list=search&srsearch={Uri.EscapeDataString(query)}&srlimit=5&format=json&formatversion=2";
        var root = await GetAsync(url, ct);
        if (root is null) return AiErrors.Busy;
        try
        {
            var hits = new List<WikiHit>();
            if (root.Value.TryGetProperty("query", out var q) && q.TryGetProperty("search", out var search))
                foreach (var h in search.EnumerateArray().Take(5))
                {
                    var title = Str(h, "title");
                    if (title.Length == 0) continue;
                    hits.Add(new WikiHit(title, ArticleUrl(title), Strip(Str(h, "snippet"))));
                }
            return hits;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return AiErrors.Busy; }
    }

    public async Task<Result<WikiPage>> PageAsync(string title, CancellationToken ct)
    {
        var url = $"{Wikipedia}/w/api.php?action=query&prop=extracts&explaintext=1&titles={Uri.EscapeDataString(title)}&redirects=1&format=json&formatversion=2";
        var root = await GetAsync(url, ct);
        if (root is null) return AiErrors.Busy;
        try
        {
            if (!root.Value.TryGetProperty("query", out var q) || !q.TryGetProperty("pages", out var pages)
                || pages.GetArrayLength() == 0)
                return AssistantErrors.NotFound;
            var page = pages[0];
            var extract = Str(page, "extract");
            if (page.TryGetProperty("missing", out _) || extract.Length == 0) return AssistantErrors.NotFound;
            var found = Str(page, "title");
            return new WikiPage(found, ArticleUrl(found), Cap(extract.Trim()));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return AiErrors.Busy; }
    }

    public async Task<Result<IReadOnlyList<Picture>>> PicturesAsync(string subject, CancellationToken ct)
    {
        var search = Uri.EscapeDataString($"{subject} filetype:bitmap");
        var url = $"{Commons}/w/api.php?action=query&generator=search&gsrsearch={search}&gsrnamespace=6&gsrlimit=10" +
                  "&prop=imageinfo&iiprop=url%7Cextmetadata&iiurlwidth=640&format=json&formatversion=2";
        var root = await GetAsync(url, ct);
        if (root is null) return AiErrors.Busy;
        try
        {
            var pics = new List<Picture>();
            if (root.Value.TryGetProperty("query", out var q) && q.TryGetProperty("pages", out var pages))
                foreach (var p in pages.EnumerateArray().OrderBy(x => x.TryGetProperty("index", out var i) && i.ValueKind == JsonValueKind.Number ? i.GetInt32() : int.MaxValue))
                {
                    if (!p.TryGetProperty("imageinfo", out var infos) || infos.GetArrayLength() == 0) continue;
                    var info = infos[0];
                    if (!info.TryGetProperty("extmetadata", out var meta)) continue;
                    var licence = Strip(Meta(meta, "LicenseShortName"));
                    if (!IsOpenLicence(licence)) continue;
                    var thumb = Str(info, "thumburl");
                    var page = Str(info, "descriptionurl");
                    if (thumb.Length == 0 || page.Length == 0) continue;
                    var author = Strip(Meta(meta, "Artist"));
                    if (author.Length == 0) author = "Unknown";
                    var credit = Strip(Meta(meta, "Credit"));
                    if (credit.Length == 0) credit = $"{author} / {licence}";
                    pics.Add(new Picture(Str(p, "title"), page, thumb, author, licence, credit));
                    if (pics.Count == 3) break;
                }
            return pics;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return AiErrors.Busy; }
    }

    private async Task<JsonElement?> GetAsync(string url, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
            using var response = await _http.SendAsync(request, ct);
            if (response.StatusCode != HttpStatusCode.OK) return null;
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return doc.RootElement.Clone();
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || OutboundFailure.IsUnanswered(e, ct))
        {
            return null;
        }
    }

    internal static bool IsOpenLicence(string licence)
    {
        var l = licence.Trim();
        var tokens = Regex.Split(l, "[^A-Za-z0-9]+");
        if (l.StartsWith("CC", StringComparison.OrdinalIgnoreCase)
            && tokens.Any(t => t.Equals("NC", StringComparison.OrdinalIgnoreCase) || t.Equals("ND", StringComparison.OrdinalIgnoreCase)))
            return false;
        return l.StartsWith("Public domain", StringComparison.OrdinalIgnoreCase)
            || l.StartsWith("PD", StringComparison.OrdinalIgnoreCase)
            || l.Equals("CC0", StringComparison.OrdinalIgnoreCase)
            || l.StartsWith("CC0 ", StringComparison.OrdinalIgnoreCase)
            || l.StartsWith("CC BY ", StringComparison.OrdinalIgnoreCase)
            || l.StartsWith("CC BY-SA ", StringComparison.OrdinalIgnoreCase)
            || l.Equals("CC BY", StringComparison.OrdinalIgnoreCase)
            || l.Equals("CC BY-SA", StringComparison.OrdinalIgnoreCase);
    }

    private static string Cap(string text)
    {
        if (text.Length <= MaxExtract) return text;
        var cut = text[..MaxExtract];
        var end = cut.LastIndexOfAny(['.', '!', '?']);
        return end > MaxExtract / 2 ? cut[..(end + 1)] : cut;
    }

    private static string ArticleUrl(string title) => $"{Wikipedia}/wiki/{Uri.EscapeDataString(title.Replace(' ', '_')).Replace("%3A", ":")}";

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string Meta(JsonElement meta, string name) =>
        meta.TryGetProperty(name, out var f) && f.ValueKind == JsonValueKind.Object ? Str(f, "value") : "";

    private static string Strip(string html) =>
        Spaces().Replace(WebUtility.HtmlDecode(Tags().Replace(html, "")), " ").Trim();

    [GeneratedRegex("<[^>]*>")] private static partial Regex Tags();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
