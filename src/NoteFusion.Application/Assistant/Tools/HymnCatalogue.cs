using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Assistant.Tools;

/// <summary>
/// The hymns, words pages and pieces the website publishes, for Notes' <c>find_hymns</c> and <c>hymn_story</c>. The API
/// image holds only <c>src/</c>, so <c>tools/blog/lib/assistant-catalogue.mjs</c> writes
/// <c>Assistant/Catalogue/hymn-catalogue.json</c> at the site build, it is committed (the build's check fails when it is
/// stale) and embedded here.
/// </summary>
public sealed class HymnCatalogue
{
    public const string ResourceName = "NoteFusion.Assistant.HymnCatalogue.json";
    private const int TitleWeight = 3;
    private const int OtherWeight = 1;

    private static readonly Lazy<HymnCatalogue> Instance = new(ReadEmbedded);

    private readonly List<Entry> _entries;
    private readonly Dictionary<string, JsonObject> _bySlug;

    private HymnCatalogue(JsonArray entries)
    {
        _entries = [];
        _bySlug = new(StringComparer.Ordinal);
        foreach (var node in entries.OfType<JsonObject>())
        {
            var slug = Text(node, "slug");
            _bySlug[slug] = node;
            _entries.Add(new Entry(
                node,
                slug,
                Words(Text(node, "title")),
                Words(Text(node, "firstLine")),
                Words(Text(node, "tune") + " " + Text(node, "metre") + " " + string.Join(' ', Occasions(node)) + " " + Text(node, "credits")),
                Fold(Text(node, "tune")),
                MetreKey(Text(node, "metre")),
                Occasions(node).Select(Fold).ToList()));
        }
    }

    public static HymnCatalogue Load() => Instance.Value;

    public int Count => _entries.Count;

    private static readonly HashSet<string> Stop = ["a", "an", "the", "of", "to", "in", "on", "for", "with", "about", "hymn", "hymns", "song", "songs", "by", "and"];

    /// <summary>
    /// Entries ranked by the query's words (stop words left out; case and accents ignored): a word in the title or
    /// first line scores 3, in the tune, metre, occasion or credits 1, a whole word twice a prefix; at least one must
    /// match, ties to hymns with their own melody before words pages, then by slug. <paramref name="occasion"/> (contains), <paramref name="metre"/> (the same digits, so
    /// "8.7.8.7" is "8 7 8 7"; CM, LM, SM and their D forms are the numbers they stand for) and <paramref name="tune"/>
    /// (contains) filter. At most <paramref name="limit"/> (1 to 20) as <c>{slug, title, firstLine, tune, metre, url}</c>.
    /// </summary>
    public JsonNode Find(string? query, string? occasion, string? metre, string? tune, int limit = 10)
    {
        limit = Math.Clamp(limit, 1, 20);
        var words = Words(query).Where(w => !Stop.Contains(w)).Distinct().ToArray();
        var occ = Fold(occasion);
        var met = MetreKey(metre);
        var tun = Fold(tune);

        var hits = new List<(Entry E, int Score)>();
        foreach (var e in _entries)
        {
            if (occ.Length > 0 && !e.Occasions.Any(o => o.Contains(occ, StringComparison.Ordinal))) continue;
            if (met.Length > 0 && e.Metre != met) continue;
            if (tun.Length > 0 && !e.Tune.Contains(tun, StringComparison.Ordinal)) continue;

            var score = 0;
            foreach (var w in words)
                score += Math.Max(Weight(e.Title, w, TitleWeight), Math.Max(Weight(e.FirstLine, w, TitleWeight), Weight(e.Other, w, OtherWeight)));
            if (words.Length > 0 && score == 0) continue;
            hits.Add((e, score));
        }

        var result = new JsonArray();
        foreach (var (e, _) in hits.OrderByDescending(h => h.Score).ThenBy(h => Text(h.E.Node, "kind") == "words" ? 1 : 0).ThenBy(h => h.E.Slug, StringComparer.Ordinal).Take(limit))
        {
            result.Add(new JsonObject
            {
                ["slug"] = e.Slug,
                ["title"] = Text(e.Node, "title"),
                ["firstLine"] = Text(e.Node, "firstLine"),
                ["tune"] = Text(e.Node, "tune"),
                ["metre"] = Text(e.Node, "metre"),
                ["url"] = Text(e.Node, "url"),
            });
        }
        return result;
    }

    /// <summary>The whole entry (credits, when the words were published, about, address), or not found.</summary>
    public Result<JsonNode> Story(string slug)
        => !string.IsNullOrWhiteSpace(slug) && _bySlug.TryGetValue(slug.Trim(), out var node)
            ? Result.Success<JsonNode>(node.DeepClone())
            : Result.Failure<JsonNode>(AssistantErrors.NotFound);

    // A metre as its digits ("8.7.8.7" and "8 7 8 7" alike); CM, LM, SM are 8 6 8 6, 8 8 8 8, 6 6 8 6 and a trailing D
    // (CMD, "8.7.8.7 D") says the line twice, as the records spell a double metre.
    private static string MetreKey(string? text)
    {
        var t = (text ?? "").Trim().ToUpperInvariant();
        if (t.Length == 0) return "";
        var doubled = false;
        if (t.EndsWith('D') && t.Length > 1 && (char.IsDigit(t[^2]) || t[^2] is ' ' or '.' or 'M')) { doubled = true; t = t[..^1].Trim(); }
        t = t switch { "CM" => "8 6 8 6", "LM" => "8 8 8 8", "SM" => "6 6 8 6", _ => t };
        var digits = System.Text.RegularExpressions.Regex.Matches(t, "[0-9]+").Select(m => m.Value).ToList();
        if (digits.Count == 0) return "";
        var key = string.Join(' ', digits);
        return doubled ? key + " " + key : key;
    }

    // A word in the title or first line counts in full, a prefix of one a little less than a whole word.
    private static int Weight(string[] haystack, string word, int weight)
    {
        var best = 0;
        foreach (var h in haystack)
        {
            if (h == word) return weight * 2;
            if (h.StartsWith(word, StringComparison.Ordinal)) best = Math.Max(best, weight);
        }
        return best;
    }

    private static string Text(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    private static IEnumerable<string> Occasions(JsonObject o)
        => o["occasions"] is JsonArray a ? a.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0) : [];

    private static string[] Words(string? text)
    {
        var folded = Fold(text);
        var sb = new StringBuilder(folded.Length);
        foreach (var c in folded) sb.Append(char.IsLetterOrDigit(c) ? c : ' ');
        return sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    // Lower case, accents taken off, curly apostrophes dropped ("Twas").
    private static string Fold(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (c is '\'' or '’' or '‘') continue;
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString().Trim();
    }

    private static HymnCatalogue ReadEmbedded()
    {
        using var stream = typeof(HymnCatalogue).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded resource {ResourceName} is missing.");
        return new HymnCatalogue(JsonNode.Parse(stream)!.AsArray());
    }

    private sealed record Entry(JsonObject Node, string Slug, string[] Title, string[] FirstLine, string[] Other, string Tune, string Metre, List<string> Occasions);
}
