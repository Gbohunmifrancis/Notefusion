using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Interfaces;

/// <summary>One search people typed that showed the site, over a period (Google Search Console).</summary>
/// <param name="Page">The page Google showed most for it.</param>
/// <param name="Position">The average position the site was shown at (1 = first).</param>
public sealed record SearchQueryRow(string Query, string Page, int Clicks, int Impressions, double Position);

/// <summary>What one row of Search Console's analytics is about: a search, a page, or the whole site.</summary>
public enum SearchDimension
{
    Total,
    Query,
    Page,
}

/// <summary>One search, one page, or the whole site (<see cref="SearchDimension.Total"/>, an empty key) over two dates.</summary>
/// <param name="Position">The average position shown at (1 = first), weighted by impressions.</param>
public sealed record SearchRow(string Key, int Clicks, int Impressions, double Position);

/// <summary>
/// What Google Search shows the site for (Search Console's search analytics), read with the same Google service account
/// the Play billing uses, once that account is a user of the Search Console property. The blog's topic planner plans from
/// it, so posts answer searches people already make and see the site for.
/// </summary>
public interface ISearchConsole
{
    /// <summary>A key and a property are set; Search Console may still refuse until the account is added there.</summary>
    bool Ready { get; }

    /// <summary>The searches of the last <paramref name="days"/> days (Google's data lags 2–3 days), most impressions first.</summary>
    Task<Result<IReadOnlyList<SearchQueryRow>>> TopQueriesAsync(int days, int rows, CancellationToken ct);

    /// <summary>The last day whose numbers Google has finished (its data runs two or three days behind).</summary>
    DateOnly LastCompleteDay { get; }

    /// <summary>
    /// The site's searches, pages or totals between <paramref name="from"/> and <paramref name="to"/> (both included), most
    /// clicks first, at most <paramref name="rows"/> (a total is one row).
    /// </summary>
    Task<Result<IReadOnlyList<SearchRow>>> ReadAsync(DateOnly from, DateOnly to, SearchDimension by, int rows, CancellationToken ct);
}
