using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Research;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Blog.Drafting;

/// <summary>One topic as Claude plans it.</summary>
public sealed record PlannedTopic(string Keyword, IReadOnlyList<string> SecondaryKeywords, string Intent, string Angle, string Slug, IReadOnlyList<string> Links);

/// <summary>
/// Keeps the drafting queue full of specific searches rather than broad subjects: while Claude is set up and fewer than
/// <see cref="BlogSettings.TopicsLowWater"/> topics wait, Claude plans <see cref="BlogSettings.TopicsPerPlan"/> more —
/// long-tail phrases a choir member or teacher would type, each with its secondary keywords, intent, a specific angle and
/// the site's pages it should link to. A topic whose slug or keyword (its carrying words, in any order) is already a post
/// or a topic, or one with no keyword, is dropped; a link to a page the site does not have is left out. Topics are added
/// at the end of the queue, so the founder's own stay first. While web research is set up (<see cref="BlogResearch"/>), Claude also
/// reads what choir singers, directors and teachers around the world ask on forums and Q&amp;A sites, beside Search Console.
/// </summary>
public sealed class BlogTopicPlanner
{
    /// <summary>The hymn pages offered as links, at most (the catalogue has hundreds).</summary>
    public const int HymnPagesOffered = 300;

    private readonly IApplicationDbContext _db;
    private readonly IBlogClaude _claude;
    private readonly BlogSettings _settings;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger _logger;
    private readonly ISearchConsole? _search;
    private readonly BlogResearch _research;

    /// <summary>The searches handed to Claude, at most: most impressions first.</summary>
    public const int SearchesOffered = 60;

    /// <summary>The days of Search Console the planner reads.</summary>
    public const int SearchDays = 28;

    public BlogTopicPlanner(IApplicationDbContext db, IBlogClaude claude, BlogSettings settings, IDateTimeProvider clock, ILogger logger,
        ISearchConsole? search = null, IWebResearch? research = null)
    {
        _search = search;
        _research = new BlogResearch(research ?? NoWebResearch.Instance, settings, logger);
        _db = db;
        _claude = claude;
        _settings = settings;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Plans more topics when the queue is low. Returns how many were added (0 when none were needed or Claude is off).</summary>
    public async Task<int> TopUpAsync(BlogCatalogue catalogue, CancellationToken ct)
    {
        if (!_claude.Ready || _settings.TopicsLowWater <= 0)
            return 0;
        var waiting = await _db.BlogTopics.CountAsync(t => t.Status == BlogTopicStatus.Unused, ct);
        if (waiting >= _settings.TopicsLowWater)
            return 0;
        var added = await PlanAsync(catalogue, Math.Clamp(_settings.TopicsPerPlan, 1, 30), ct);
        if (added.IsFailure)
        {
            _logger.LogWarning("Blog topics could not be planned: {Error}", added.Error.Message);
            return 0;
        }
        return added.Value;
    }

    public async Task<Result<int>> PlanAsync(BlogCatalogue catalogue, int count, CancellationToken ct)
    {
        var posts = await _db.BlogPosts.Select(p => new { p.Slug, p.Title, p.Keyword, p.Status }).ToListAsync(ct);
        var topics = await _db.BlogTopics.Select(t => new { t.Slug, t.Keyword }).ToListAsync(ct);
        var live = await LivePosts.ReadAsync(_db, ct);
        var ctx = new BlogCheckContext(catalogue, live, []);

        var takenSlugs = posts.Select(p => p.Slug).Concat(topics.Select(t => t.Slug)).ToHashSet(StringComparer.Ordinal);
        var takenKeywords = posts.Select(p => p.Keyword ?? p.Title).Concat(topics.Select(t => t.Keyword))
            .Select(KeywordKey).Where(k => k.Length > 0).ToHashSet(StringComparer.Ordinal);

        var searches = await SearchesAsync(ct);
        var asked = await _research.QuestionsAsync(ct);
        var text = Question(count, posts.Select(p => (p.Title, p.Keyword)).ToList(), topics.Select(t => t.Keyword).ToList(), catalogue, live,
            searches, asked);
        var reply = await _claude.AskAsync(new ClaudeAsk(System, text, Schema(), _settings.ClaudeEffort, 16000), ct);
        if (reply.IsFailure)
            return reply.Error;

        IReadOnlyList<PlannedTopic> planned;
        try
        {
            planned = Parse(reply.Value.Json);
        }
        catch (JsonException)
        {
            return AiErrors.Failed("the topics couldn't be read.");
        }

        var now = _clock.UtcNow;
        var position = (await _db.BlogTopics.MaxAsync(t => (int?)t.Position, ct) ?? 0) + 10;
        var added = 0;
        foreach (var t in Accept(planned, takenSlugs, takenKeywords, ctx))
        {
            _db.BlogTopics.Add(BlogTopic.Create(t.Slug, t.Keyword, t.Intent, AngleWithKeywords(t), t.Links, position, now));
            position += 10;
            added++;
        }
        if (added > 0)
            await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Planned {Added} blog topics with Claude ({Offered} offered).", added, planned.Count);
        return added;
    }

    /// <summary>
    /// What people searched and saw the site for over <see cref="SearchDays"/> days, without the brand's own name; none when
    /// Search Console is not set up or does not answer (the planner plans as before).
    /// </summary>
    private async Task<IReadOnlyList<SearchQueryRow>> SearchesAsync(CancellationToken ct)
    {
        if (_search is not { Ready: true })
            return [];
        var read = await _search.TopQueriesAsync(SearchDays, SearchesOffered * 2, ct);
        if (read.IsFailure)
        {
            _logger.LogWarning("Search Console was not read for the blog's topics: {Error}", read.Error.Message);
            return [];
        }
        return Searches(read.Value);
    }

    /// <summary>The searches worth planning from: not the brand's own name, most impressions first, at most <see cref="SearchesOffered"/>.</summary>
    public static IReadOnlyList<SearchQueryRow> Searches(IEnumerable<SearchQueryRow> rows)
        => rows
            .Where(r => !IsBrand(r.Query))
            .OrderByDescending(r => r.Impressions)
            .ThenBy(r => r.Position)
            .Take(SearchesOffered)
            .ToList();

    private static bool IsBrand(string query)
    {
        var q = query.Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant();
        return q.Contains("notefusion", StringComparison.Ordinal);
    }

    /// <summary>The planned topics worth queuing: new slug, new keyword, links the site has.</summary>
    public static IReadOnlyList<PlannedTopic> Accept(
        IEnumerable<PlannedTopic> planned, ISet<string> takenSlugs, ISet<string> takenKeywords, BlogCheckContext ctx)
    {
        var kept = new List<PlannedTopic>();
        foreach (var p in planned)
        {
            var keyword = p.Keyword.Trim();
            var key = KeywordKey(keyword);
            if (keyword.Length is 0 or > BlogTopic.KeywordMaxLength || key.Length == 0 || takenKeywords.Contains(key))
                continue;
            // Claude's slug, else (taken or unusable) the keyword's own.
            var slug = new[] { p.Slug, keyword }.Select(BlogPost.Slugify)
                .FirstOrDefault(c => c.Length is > 0 and <= BlogPost.SlugMaxLength && !takenSlugs.Contains(c));
            if (slug is null)
                continue;
            var links = p.Links.Select(l => l.Trim()).Where(l => l.StartsWith('/') && ctx.LinkExists(l))
                .Distinct(StringComparer.Ordinal).Take(BlogTopic.MaxLinks).ToList();
            takenSlugs.Add(slug);
            takenKeywords.Add(key);
            kept.Add(p with { Keyword = keyword, Slug = slug, Links = links, Intent = Cap(p.Intent.Trim(), BlogTopic.IntentMaxLength) });
        }
        return kept;
    }

    /// <summary>A keyword's carrying words in order of the alphabet: "minor key solfa" and "solfa for minor keys" are one.</summary>
    public static string KeywordKey(string? keyword) => string.Join(' ', BlogChecks.KeywordWords(keyword).Order(StringComparer.Ordinal));

    /// <summary>The angle, then the secondary keywords the post should work in (the drafter reads both).</summary>
    public static string AngleWithKeywords(PlannedTopic t)
    {
        var secondary = t.SecondaryKeywords.Select(k => k.Trim()).Where(k => k.Length > 0).Take(5).ToList();
        var angle = t.Angle.Trim();
        if (secondary.Count > 0)
            angle = $"{angle}\nSecondary keywords to work in: {string.Join(", ", secondary)}";
        return Cap(angle, BlogTopic.AngleMaxLength);
    }

    public static IReadOnlyList<PlannedTopic> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var list = new List<PlannedTopic>();
        if (!doc.RootElement.TryGetProperty("topics", out var topics) || topics.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var t in topics.EnumerateArray())
        {
            string Str(string name) => t.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : string.Empty;
            IReadOnlyList<string> Arr(string name) => t.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
                ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                : [];
            list.Add(new PlannedTopic(Str("keyword"), Arr("secondaryKeywords"), Str("intent"), Str("angle"), Str("slug"), Arr("links")));
        }
        return list;
    }

    public const string System = """
You plan the blog of NoteFusion (notefusion.studio), an app that turns a recording, a hummed tune or a song link into Tonic Solfa and staff notation. Each topic you plan becomes one article written for search: it must answer one specific thing a real person types into Google.

WHO SEARCHES: choir directors, choristers, music teachers, organists, worship leaders and music students around the world who read Tonic Solfa or are learning to, many of them in Nigeria, Ghana and elsewhere in Africa, the UK and the US. Many are volunteers who learn songs from recordings.

WHAT MAKES A GOOD TOPIC:
- A long-tail search with clear intent, 3 to 9 words, phrased the way people type it: questions ("how to find doh in a minor key"), tasks ("convert staff notation to tonic solfa"), comparisons ("tonic solfa vs staff notation for choirs"), specific songs ("how to teach Amazing Grace to a choir in parts"), problems ("choir singing flat how to fix"), seasons ("easy christmas carols for church choir in tonic solfa").
- Specific beats broad: "what does a comma mean in tonic solfa" beats "tonic solfa basics". Never a keyword that only restates a topic the blog already covers, in other words or word order.
- Spread across: reading and writing Tonic Solfa (doh, keys, minor and la-based, octave marks, time names, chromatic syllables, modulation, rests and holds); singing and choir craft (parts, sight-singing, warm-ups, voice ranges, pitch, rehearsal planning); specific hymns and songs the site has pages for (teaching, singing, harmonising them; link their pages); getting music into solfa (from a recording, a hymn book, YouTube, staff notation, by ear); church and school seasons coming up after today's date.
- The angle says what this article will show that a generic one does not: the worked example, the hymn it uses, the exact steps. Never invent facts or numbers, and never promise anything the app does not do: it writes the melody in Tonic Solfa and staff from a hum, a recording or a YouTube, Spotify or Apple Music link, plays it back, transposes for a choir and shares sheets.
- links: only paths from the list you are given, the ones the article should link to (an existing post on a related question, the hymn pages it uses). The app (/app) is linked by every post anyway.
- slug: the keyword's main words, lowercase, joined by hyphens, at most 70 characters.
""";

    private static JsonObject Schema() => (JsonObject)JsonNode.Parse("""
{
  "type": "object",
  "properties": {
    "topics": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "keyword": { "type": "string", "description": "The search phrase, 3-9 words, as people type it." },
          "secondaryKeywords": { "type": "array", "items": { "type": "string" }, "description": "2-4 related phrases the article should also answer." },
          "intent": { "type": "string", "description": "What the searcher wants, in one sentence." },
          "angle": { "type": "string", "description": "What this article shows that a generic one does not, in one or two sentences." },
          "slug": { "type": "string" },
          "links": { "type": "array", "items": { "type": "string" } }
        },
        "required": ["keyword", "secondaryKeywords", "intent", "angle", "slug", "links"],
        "additionalProperties": false
      }
    }
  },
  "required": ["topics"],
  "additionalProperties": false
}
""")!;

    private string Question(int count, IReadOnlyList<(string Title, string? Keyword)> posts, IReadOnlyList<string> topics,
        BlogCatalogue catalogue, IReadOnlyList<LivePost> live, IReadOnlyList<SearchQueryRow> searches, IReadOnlyList<WebSource> asked)
    {
        var searched = searches.Count == 0
            ? ""
            : $"""

What people searched on Google and saw notefusion.studio for, the last {SearchDays} days (Google Search Console: the search, how many times the site was shown, its average position, the page shown):
{string.Join("\n", searches.Select(r => $"- \"{r.Query}\" — shown {r.Impressions}x, position {r.Position:0.#}, {r.Clicks} clicks, page {PathOf(r.Page)}"))}

Plan from these first: a search here that no post answers is the best topic there is (people already type it and Google already shows the site for it). Use the search's own words as the keyword or a close, natural form of it. A search a post already answers (the page shown is that post, or a post's keyword matches it) is never planned again; one that only a hymn or tune page answers can get a post when it asks something that page does not (how to sing, teach or harmonise it, its story, its tune).
""";
        var hymns = catalogue.Hymns.Take(HymnPagesOffered).Select(h => $"- /hymns/{h.Slug} — {h.Title} ({h.Key})");
        var pages = live.Select(p => $"- /blog/{p.Slug} — {p.Title}");
        var written = posts.Select(p => $"- {p.Title}{(string.IsNullOrWhiteSpace(p.Keyword) ? "" : $" [keyword: {p.Keyword}]")}");
        return $"""
Today is {_clock.UtcNow:dddd d MMMM yyyy}. Plan {count} new topics.

Posts the blog already has (never plan these again, in any wording):
{(posts.Count > 0 ? string.Join("\n", written) : "(none yet)")}

Topics already queued (never plan these again either):
{(topics.Count > 0 ? string.Join("\n", topics.Select(t => $"- {t}")) : "(none)")}

{searched}{BlogResearch.Asked(asked)}
Pages you may link to:
- /hymns — Hymns in Tonic Solfa (index)
{string.Join("\n", pages)}
{string.Join("\n", hymns)}

Return the JSON object described by the schema, with {count} topics, most valuable first.
""";
    }

    /// <summary>A page as its path on the site ("/hymns/angelus"), the full address when it is elsewhere.</summary>
    private static string PathOf(string page)
        => Uri.TryCreate(page, UriKind.Absolute, out var u) ? u.AbsolutePath.TrimEnd('/') is { Length: > 0 } p ? p : "/" : page;

    private static string Cap(string s, int max) => s.Length > max ? s[..max].TrimEnd() : s;
}
