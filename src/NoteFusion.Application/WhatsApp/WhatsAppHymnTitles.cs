using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using NoteFusion.Application.Assistant.Tools;

namespace NoteFusion.Application.WhatsApp;

/// <summary>A hymn the chat may name: one we hold, with a page (never a piece).</summary>
public sealed record WhatsAppHymnOption(string Slug, string Title, string FirstLine, string Occasions);

/// <summary>
/// Which texts are a hymn's name, and which hymns a chat about a topic may name. Pure over the embedded catalogue
/// (<see cref="HymnCatalogue"/>), so every rule is a test.
/// <para>
/// A text is a hymn's name (<see cref="Confident"/>) when, after the words of a request are set aside ("please send me
/// the solfa for…"), it keeps at least two words and either holds every significant word of a title of two or more
/// (with at most one word of its own beyond the title and first line: "send me amazing grace"; a tune named in brackets
/// is no part of a title), or is a run of three or more words of a first line, in its order with at most one other word
/// between two, that make up three fifths of it or more ("how sweet the sound"). One loose word
/// ("grace"), a chat line sharing a word or two with a title ("help me", "how do I find my alto part?") and a question
/// about a hymn ("what is the meaning of amazing grace") are not names: they go to the chat.
/// </para>
/// </summary>
public static class WhatsAppHymnTitles
{
    /// <summary>Words a title is matched without: articles, small prepositions, the vocative O.</summary>
    private static readonly HashSet<string> Stop =
        ["a", "an", "the", "of", "to", "in", "on", "for", "with", "and", "o", "oh", "is", "at", "by", "as", "be", "from"];

    /// <summary>The words of a request around a hymn's name.</summary>
    private static readonly HashSet<string> Request =
    [
        "please", "pls", "plz", "send", "give", "get", "want", "need", "can", "could", "would", "you", "u", "i", "hymn",
        "hymns", "song", "solfa", "sol", "fa", "tonic", "notes", "note", "pdf", "lyrics", "words", "sheet", "music", "find",
    ];

    /// <summary>The hymn <paramref name="text"/> names, or null when it does not clearly name one.</summary>
    public static WhatsAppHymnOption? Confident(string? text)
    {
        var query = Significant(text).Where(w => !Request.Contains(w)).Distinct().ToList();
        if (query.Count < 2)
            return null;

        var catalogue = HymnCatalogue.Load();
        if (catalogue.Find(string.Join(' ', query), null, null, null, 20) is not JsonArray hits)
            return null;

        WhatsAppHymnOption? best = null;
        var bestWords = 0;
        foreach (var hit in hits.OfType<JsonObject>())
        {
            if (Option(catalogue, hit) is not { } option)
                continue;
            // A tune named in brackets ("The Lord's My Shepherd (Marosa)") is not part of the name people type.
            var title = Significant(System.Text.RegularExpressions.Regex.Replace(option.Title, @"\([^)]*\)", " ")).Distinct().ToList();
            var firstLine = Significant(option.FirstLine).ToList();

            var byTitle = title.Count >= 2
                          && title.All(t => query.Any(q => Same(q, t)))
                          && query.Count(q => !title.Concat(firstLine).Any(w => Same(q, w))) <= 1;
            var byFirstLine = query.Count >= 3
                              && InARun(query, firstLine)
                              && query.Count * 5 >= firstLine.Distinct().Count() * 3;
            if (!byTitle && !byFirstLine)
                continue;
            var words = byTitle ? title.Count : query.Count;
            if (words > bestWords)
            {
                best = option;
                bestWords = words;
            }
        }
        return best;
    }

    // ------------------------------------------------------------------ hymns for a topic

    /// <summary>Words in "find me a hymn about peace for our Sunday service" that are not its topic.</summary>
    private static readonly HashSet<string> TopicFiller =
    [
        "find", "me", "hymn", "hymns", "song", "songs", "about", "for", "a", "an", "some", "any", "suggest", "recommend",
        "give", "please", "can", "could", "you", "i", "need", "want", "good", "nice", "sing", "to", "our", "church",
        "service", "choir", "the", "of", "on", "with", "that", "is", "are", "what", "which", "there", "do", "have", "know",
        "carol", "carols", "something", "one", "ones", "list", "tell", "show", "send", "best", "popular", "famous",
        "sunday", "us", "we", "my", "your", "by", "in", "and", "or", "hi", "hello", "solfa", "tonic", "sung", "sang",
        "singing", "worship", "theme", "themed", "topic", "occasion", "day", "time", "season", "like", "it", "pls",
        "other", "more", "few", "three",
    ];

    /// <summary>The words that mean an occasion the catalogue files hymns under, and the occasion they mean.</summary>
    private static readonly Dictionary<string, string> OccasionWords = new(StringComparer.Ordinal)
    {
        ["christmas"] = "christmas", ["xmas"] = "christmas", ["nativity"] = "christmas",
        ["easter"] = "easter", ["resurrection"] = "easter",
        ["funeral"] = "funeral", ["burial"] = "funeral", ["memorial"] = "funeral",
        ["advent"] = "advent", ["communion"] = "communion", ["eucharist"] = "communion",
        ["thanksgiving"] = "thanksgiving", ["lent"] = "lent", ["lenten"] = "lent",
        ["evening"] = "evening", ["night"] = "evening", ["morning"] = "morning",
        ["epiphany"] = "epiphany", ["ascension"] = "ascension", ["harvest"] = "harvest",
        ["pentecost"] = "pentecost", ["baptism"] = "baptism", ["christening"] = "baptism",
        ["wedding"] = "wedding", ["marriage"] = "wedding", ["trinity"] = "trinity",
        ["halloween"] = "halloween", ["saints"] = "all saints",
        ["palm"] = "holy week", ["holy"] = "holy week", ["good"] = "good friday",
    };

    /// <summary>The words that make a message a request for hymns, even without an occasion.</summary>
    private static readonly HashSet<string> HymnWords = ["hymn", "hymns", "song", "songs", "carol", "carols", "worship"];

    /// <summary>
    /// Up to <paramref name="limit"/> hymns we hold for a chat that asks for hymns on a topic or for an occasion ("a hymn
    /// about peace", "something for Easter", "carols"), so the reply names only real ones; none for a message that does
    /// not ask for hymns.
    /// </summary>
    public static IReadOnlyList<WhatsAppHymnOption> ForTopic(string? text, int limit = 6)
    {
        var words = Words(text);
        var occasion = Occasion(words);
        var asksForHymns = words.Any(HymnWords.Contains);
        // "Good morning" and "good evening" are greetings: a time of day is an occasion only beside a word for hymns.
        if (occasion is "morning" or "evening" && !asksForHymns)
            occasion = null;
        if (occasion is null && !asksForHymns)
            return [];
        if (occasion is null && words.Any(w => w is "carol" or "carols"))
            occasion = "christmas";

        var topic = words
            .Where(w => w.Length >= 3 && !TopicFiller.Contains(w) && !OccasionWords.ContainsKey(w))
            .Distinct()
            .ToList();
        if (topic.Count == 0 && occasion is null)
            return [];

        var catalogue = HymnCatalogue.Load();
        if (catalogue.Find(topic.Count > 0 ? string.Join(' ', topic) : null, occasion, null, null, 20) is not JsonArray hits)
            return [];

        var found = new List<WhatsAppHymnOption>();
        foreach (var hit in hits.OfType<JsonObject>())
        {
            if (Option(catalogue, hit) is not { } option)
                continue;
            // A topic word must be in the title or first line: a match on a writer's or a tune's name is no theme.
            if (topic.Count > 0)
            {
                var shown = Words(option.Title + " " + option.FirstLine);
                if (!topic.Any(t => shown.Any(s => s.StartsWith(t, StringComparison.Ordinal))))
                    continue;
            }
            found.Add(option);
            if (found.Count == limit)
                break;
        }
        return found;
    }

    private static string? Occasion(IReadOnlyList<string> words)
    {
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            // "holy" and "good" mean an occasion only beside the word that makes it one.
            if (w == "holy" && (i + 1 >= words.Count || words[i + 1] != "week")) continue;
            if (w == "palm" && (i + 1 >= words.Count || words[i + 1] != "sunday")) continue;
            if (w == "good" && (i + 1 >= words.Count || words[i + 1] != "friday")) continue;
            if (w == "saints" && (i == 0 || words[i - 1] != "all")) continue;
            if (w == "night" && words.Any(x => x is "christmas" or "silent")) continue;
            if (OccasionWords.TryGetValue(w, out var occasion))
                return occasion;
        }
        return null;
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>A hit that is a hymn or a words page with a page of its own; never a piece.</summary>
    private static WhatsAppHymnOption? Option(HymnCatalogue catalogue, JsonObject hit)
    {
        var slug = (string?)hit["slug"] ?? "";
        if (string.IsNullOrWhiteSpace((string?)hit["url"]))
            return null;
        var story = catalogue.Story(slug);
        if (!story.IsSuccess || (string?)story.Value["kind"] is not ("hymn" or "words"))
            return null;
        var occasions = story.Value["occasions"] is JsonArray a
            ? string.Join(", ", a.Select(x => x?.GetValue<string>()).Where(x => !string.IsNullOrEmpty(x)))
            : "";
        return new WhatsAppHymnOption(slug, (string?)hit["title"] ?? slug, (string?)hit["firstLine"] ?? "", occasions);
    }

    /// <summary>Two words that are one: the same, or one the other with an s ("lord", "lords").</summary>
    private static bool Same(string a, string b)
        => a == b || (a.Length > 3 && b == a + "s") || (b.Length > 3 && a == b + "s");

    /// <summary>
    /// Every word of <paramref name="words"/> found in <paramref name="line"/> as a run, in that order with at most one
    /// other word between two of them ("how sweet the sound"; never "my god … great" picked out of a longer line).
    /// </summary>
    private static bool InARun(IReadOnlyList<string> words, IReadOnlyList<string> line)
    {
        for (var start = 0; start < line.Count; start++)
        {
            if (!Same(words[0], line[start]))
                continue;
            var at = start;
            var all = true;
            for (var i = 1; i < words.Count && all; i++)
            {
                var next = at + 1;
                if (next < line.Count && Same(words[i], line[next])) at = next;
                else if (next + 1 < line.Count && Same(words[i], line[next + 1])) at = next + 1;
                else all = false;
            }
            if (all)
                return true;
        }
        return false;
    }

    private static IEnumerable<string> Significant(string? text) => Words(text).Where(w => !Stop.Contains(w));

    /// <summary>Lower case, accents and apostrophes off ("Lord's" is "lords"), split on anything not a letter or digit.</summary>
    public static List<string> Words(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (c is '\'' or '’' or '‘') continue;
            sb.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
        }
        return sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
    }
}
