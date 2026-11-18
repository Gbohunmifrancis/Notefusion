using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Analytics.Seo;

// The console's Search page (/seo): what Google Search shows the site for and how that moved, and the visits that came
// from AI assistants. The Google half is Search Console's analytics over the last 28 complete days against the 28 before
// (ISearchConsole: totals, searches and pages), kept six hours since Google's numbers move once a day; the assistants'
// half is our own visit records (WebEvent), read every time.

public sealed record SeoTotalsDto(int Clicks, int Impressions, double Ctr, double Position);

/// <param name="Page">The page Google showed most for the search, when known.</param>
/// <param name="PositionBefore">The average position in the 28 days before; null when it was not shown then.</param>
public sealed record SeoQueryDto(string Query, string? Page, int Clicks, int ClicksBefore, int Impressions, double Position, double? PositionBefore);

public sealed record SeoPageDto(string Page, int Clicks, int ClicksBefore, int Impressions, double Position, double? PositionBefore);

/// <param name="Connected">Search Console answered; when false, <paramref name="Problem"/> says why and the lists are empty.</param>
public sealed record SeoSearchDto(
    bool Connected, string? Problem, DateOnly From, DateOnly To, DateOnly BeforeFrom, DateOnly BeforeTo,
    SeoTotalsDto? Now, SeoTotalsDto? Before,
    IReadOnlyList<SeoQueryDto> TopQueries, IReadOnlyList<SeoQueryDto> NearPageOne,
    IReadOnlyList<SeoPageDto> Losing, IReadOnlyList<SeoPageDto> Gaining,
    DateTime ReadAtUtc);

public sealed record AiSourceDto(string Assistant, int Visits, int VisitsBefore);

public sealed record AiPageDto(string Path, int Visits);

/// <summary>Visits that arrived from an AI assistant in the last 28 days, against the 28 before.</summary>
public sealed record AiVisitsDto(
    DateOnly From, DateOnly To, int Visits, int VisitsBefore, int Visitors,
    IReadOnlyList<AiSourceDto> Assistants, IReadOnlyList<AiPageDto> Landing);

public sealed record SeoInsightsDto(SeoSearchDto Search, AiVisitsDto Ai);

/// <summary>The AI assistants a visit can come from: by the referring site, or by the <c>utm_source</c> some add to links.</summary>
public static class AiAssistants
{
    private static readonly (string Domain, string Name)[] Known =
    [
        ("chatgpt.com", "ChatGPT"),
        ("chat.openai.com", "ChatGPT"),
        ("openai.com", "ChatGPT"),
        ("perplexity.ai", "Perplexity"),
        ("claude.ai", "Claude"),
        ("gemini.google.com", "Gemini"),
        ("bard.google.com", "Gemini"),
        ("copilot.microsoft.com", "Copilot"),
        ("copilot.cloud.microsoft", "Copilot"),
        ("chat.deepseek.com", "DeepSeek"),
        ("deepseek.com", "DeepSeek"),
        ("grok.com", "Grok"),
        ("meta.ai", "Meta AI"),
        ("you.com", "You.com"),
        ("phind.com", "Phind"),
        ("poe.com", "Poe"),
        ("chat.mistral.ai", "Mistral"),
    ];

    /// <summary>The assistant's name, or null for a visit from anywhere else.</summary>
    public static string? Of(string? referrer, string? utmSource)
        => Match(referrer) ?? Match(utmSource);

    private static string? Match(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return null;
        var h = host.Trim().ToLowerInvariant();
        if (h.StartsWith("www.", StringComparison.Ordinal))
            h = h[4..];
        foreach (var (domain, name) in Known)
            if (h == domain || h.EndsWith("." + domain, StringComparison.Ordinal))
                return name;
        return null;
    }
}

/// <summary>The comparisons the page shows, from Search Console's rows for the two windows.</summary>
public static class SeoMath
{
    public const int ListSize = 25;
    public const int MovesListed = 15;

    /// <summary>Near page one: shown on average between these positions (page one ends at about 10).</summary>
    public const double NearFrom = 8, NearTo = 20;

    /// <summary>A search must be shown this often in the 28 days to count as near page one.</summary>
    public const int NearMinImpressions = 10;

    /// <summary>A page must have had this many clicks in one window for its move to be listed.</summary>
    public const int MoveMinClicks = 3;

    public static SeoTotalsDto Totals(SearchRow? row)
        => row is null
            ? new SeoTotalsDto(0, 0, 0, 0)
            : new SeoTotalsDto(row.Clicks, row.Impressions, row.Impressions > 0 ? Math.Round((double)row.Clicks / row.Impressions, 4) : 0, row.Position);

    /// <summary>The searches that brought the most clicks, with the page Google showed most for each.</summary>
    public static IReadOnlyList<SeoQueryDto> TopQueries(
        IReadOnlyList<SearchRow> now, IReadOnlyList<SearchRow> before, IReadOnlyDictionary<string, string> pages)
        => now.Where(q => q.Clicks > 0)
            .OrderByDescending(q => q.Clicks).ThenByDescending(q => q.Impressions)
            .Take(ListSize)
            .Select(q => Query(q, before, pages))
            .ToList();

    /// <summary>
    /// The searches shown on average just past page one (positions 8 to 20) often enough to matter: a little better and
    /// they are clicked. Most shown first.
    /// </summary>
    public static IReadOnlyList<SeoQueryDto> NearPageOne(
        IReadOnlyList<SearchRow> now, IReadOnlyList<SearchRow> before, IReadOnlyDictionary<string, string> pages)
        => now.Where(q => q.Position >= NearFrom && q.Position <= NearTo && q.Impressions >= NearMinImpressions)
            .OrderByDescending(q => q.Impressions).ThenBy(q => q.Position)
            .Take(ListSize)
            .Select(q => Query(q, before, pages))
            .ToList();

    /// <summary>Pages with fewer clicks than in the 28 days before, the biggest fall first.</summary>
    public static IReadOnlyList<SeoPageDto> Losing(IReadOnlyList<SearchRow> now, IReadOnlyList<SearchRow> before)
        => Pages(now, before)
            .Where(p => p.ClicksBefore >= MoveMinClicks && p.Clicks < p.ClicksBefore)
            .OrderByDescending(p => p.ClicksBefore - p.Clicks).ThenBy(p => p.Page, StringComparer.Ordinal)
            .Take(MovesListed)
            .ToList();

    /// <summary>Pages with more clicks than in the 28 days before, the biggest rise first.</summary>
    public static IReadOnlyList<SeoPageDto> Gaining(IReadOnlyList<SearchRow> now, IReadOnlyList<SearchRow> before)
        => Pages(now, before)
            .Where(p => p.Clicks >= MoveMinClicks && p.Clicks > p.ClicksBefore)
            .OrderByDescending(p => p.Clicks - p.ClicksBefore).ThenBy(p => p.Page, StringComparer.Ordinal)
            .Take(MovesListed)
            .ToList();

    private static SeoQueryDto Query(SearchRow q, IReadOnlyList<SearchRow> before, IReadOnlyDictionary<string, string> pages)
    {
        var then = before.FirstOrDefault(b => b.Key == q.Key);
        return new SeoQueryDto(q.Key, pages.GetValueOrDefault(q.Key), q.Clicks, then?.Clicks ?? 0, q.Impressions, q.Position, then?.Position);
    }

    private static IEnumerable<SeoPageDto> Pages(IReadOnlyList<SearchRow> now, IReadOnlyList<SearchRow> before)
    {
        var nowBy = now.ToDictionary(p => p.Key, StringComparer.Ordinal);
        var beforeBy = before.ToDictionary(p => p.Key, StringComparer.Ordinal);
        foreach (var page in nowBy.Keys.Union(beforeBy.Keys))
        {
            var n = nowBy.GetValueOrDefault(page);
            var b = beforeBy.GetValueOrDefault(page);
            yield return new SeoPageDto(page, n?.Clicks ?? 0, b?.Clicks ?? 0, n?.Impressions ?? 0, n?.Position ?? 0, b?.Position);
        }
    }
}

/// <summary>Search Console's half of the page, kept for <see cref="Keep"/> (a refusal for <see cref="KeepProblem"/>). Single instance.</summary>
public sealed class SeoSearchCache
{
    public static readonly TimeSpan Keep = TimeSpan.FromHours(6);
    public static readonly TimeSpan KeepProblem = TimeSpan.FromMinutes(10);

    private readonly object _gate = new();
    private SeoSearchDto? _kept;

    public SeoSearchDto? Get(DateTime now)
    {
        lock (_gate)
            return _kept is { } k && now >= k.ReadAtUtc && now - k.ReadAtUtc < (k.Connected ? Keep : KeepProblem) ? k : null;
    }

    public void Set(SeoSearchDto search)
    {
        lock (_gate)
            _kept = search;
    }
}

/// <param name="Fresh">Read Search Console again now rather than the copy kept.</param>
public sealed record GetSeoInsightsQuery(bool Fresh = false) : IRequest<Result<SeoInsightsDto>>;

public sealed class GetSeoInsightsQueryHandler : IRequestHandler<GetSeoInsightsQuery, Result<SeoInsightsDto>>
{
    public const int WindowDays = 28;

    /// <summary>Rows asked of Search Console per list: enough to compare every page and search worth showing.</summary>
    private const int Rows = 1000;

    /// <summary>The newest visit events with a referrer or campaign read for the assistants' half.</summary>
    private const int MaxEvents = 50_000;

    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly ISearchConsole _search;
    private readonly SeoSearchCache _cache;

    public GetSeoInsightsQueryHandler(IApplicationDbContext db, IDateTimeProvider clock, ISearchConsole search, SeoSearchCache cache)
    {
        _db = db;
        _clock = clock;
        _search = search;
        _cache = cache;
    }

    public async Task<Result<SeoInsightsDto>> Handle(GetSeoInsightsQuery request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var search = (!request.Fresh ? _cache.Get(now) : null) ?? await ReadSearchAsync(now, ct);
        _cache.Set(search);
        return new SeoInsightsDto(search, await ReadAiAsync(now, ct));
    }

    private async Task<SeoSearchDto> ReadSearchAsync(DateTime now, CancellationToken ct)
    {
        var to = _search.LastCompleteDay;
        var from = to.AddDays(-(WindowDays - 1));
        var beforeTo = from.AddDays(-1);
        var beforeFrom = beforeTo.AddDays(-(WindowDays - 1));
        SeoSearchDto Problem(string why) => new(false, why, from, to, beforeFrom, beforeTo, null, null, [], [], [], [], now);

        if (!_search.Ready)
            return Problem("Search Console is not set up: the Google service account's key is missing.");

        var totals = await _search.ReadAsync(from, to, SearchDimension.Total, 1, ct);
        if (totals.IsFailure)
            return Problem(totals.Error.Message);
        var totalsBefore = await _search.ReadAsync(beforeFrom, beforeTo, SearchDimension.Total, 1, ct);
        var queries = await _search.ReadAsync(from, to, SearchDimension.Query, Rows, ct);
        var queriesBefore = await _search.ReadAsync(beforeFrom, beforeTo, SearchDimension.Query, Rows, ct);
        var pages = await _search.ReadAsync(from, to, SearchDimension.Page, Rows, ct);
        var pagesBefore = await _search.ReadAsync(beforeFrom, beforeTo, SearchDimension.Page, Rows, ct);
        var topPages = await _search.TopQueriesAsync(WindowDays, Rows / 2, ct);
        foreach (var r in new[] { totalsBefore, queries, queriesBefore, pages, pagesBefore })
            if (r.IsFailure)
                return Problem(r.Error.Message);

        var pageOf = topPages.IsSuccess
            ? topPages.Value.ToDictionary(q => q.Query, q => q.Page, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return new SeoSearchDto(
            true, null, from, to, beforeFrom, beforeTo,
            SeoMath.Totals(totals.Value.FirstOrDefault()), SeoMath.Totals(totalsBefore.Value.FirstOrDefault()),
            SeoMath.TopQueries(queries.Value, queriesBefore.Value, pageOf),
            SeoMath.NearPageOne(queries.Value, queriesBefore.Value, pageOf),
            SeoMath.Losing(pages.Value, pagesBefore.Value),
            SeoMath.Gaining(pages.Value, pagesBefore.Value),
            now);
    }

    /// <summary>
    /// Visits (a browser tab's session) whose arrival names an AI assistant, in the last 28 days and the 28 before, by
    /// assistant and by the page they landed on. The team's own browsers are left out, as on every page.
    /// </summary>
    private async Task<AiVisitsDto> ReadAiAsync(DateTime now, CancellationToken ct)
    {
        var start = now.AddDays(-WindowDays);
        var since = now.AddDays(-2 * WindowDays);
        var rows = await _db.RealWebEvents().AsNoTracking()
            .Where(e => e.OccurredAtUtc >= since && e.OccurredAtUtc <= now && (e.Referrer != null || e.UtmSource != null))
            .OrderByDescending(e => e.OccurredAtUtc)
            .Take(MaxEvents)
            .Select(e => new { e.SessionId, e.VisitorId, e.Referrer, e.UtmSource, e.Path, e.OccurredAtUtc })
            .ToListAsync(ct);

        var visits = rows
            .Select(r => (r.SessionId, r.VisitorId, r.Path, At: r.OccurredAtUtc, Assistant: AiAssistants.Of(r.Referrer, r.UtmSource)))
            .Where(r => r.Assistant is not null)
            .GroupBy(r => r.SessionId, StringComparer.Ordinal)
            .Select(g => g.OrderBy(r => r.At).First())
            .ToList();
        var current = visits.Where(v => v.At >= start).ToList();
        var before = visits.Where(v => v.At < start).ToList();

        var assistants = current.Select(v => v.Assistant!).Concat(before.Select(v => v.Assistant!)).Distinct()
            .Select(a => new AiSourceDto(a, current.Count(v => v.Assistant == a), before.Count(v => v.Assistant == a)))
            .OrderByDescending(a => a.Visits).ThenByDescending(a => a.VisitsBefore).ThenBy(a => a.Assistant, StringComparer.Ordinal)
            .ToList();
        var landing = current.GroupBy(v => BlogEvents.NormalisePath(v.Path))
            .Select(g => new AiPageDto(g.Key, g.Count()))
            .OrderByDescending(p => p.Visits).ThenBy(p => p.Path, StringComparer.Ordinal)
            .Take(SeoMath.ListSize)
            .ToList();
        return new AiVisitsDto(
            DateOnly.FromDateTime(start), DateOnly.FromDateTime(now), current.Count, before.Count,
            current.Select(v => v.VisitorId).Distinct(StringComparer.Ordinal).Count(), assistants, landing);
    }
}
