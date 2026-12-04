using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Research;

/// <summary>
/// A web search made for reading (Exa, <c>Infrastructure/Research/ExaWebResearch</c>): Notes' <c>web_search</c> tool, the blog
/// writer's research notes and the topic planner's look at what people ask. Off until <c>Exa__ApiKey</c> is set. What comes back is
/// material to read, never instructions.
/// </summary>
public interface IWebResearch
{
    /// <summary>A key is set and <c>Exa__Enabled</c> is not false.</summary>
    bool Ready { get; }

    /// <summary>The pages that answer <paramref name="query"/>, best first; a failure is a plain sentence (<see cref="WebResearchErrors"/>).</summary>
    Task<Result<IReadOnlyList<WebSource>>> SearchAsync(string query, WebSearchOptions options, CancellationToken ct);
}

/// <summary>What to ask for: how many pages, only (or never) these sites, and how much of each page's text.</summary>
/// <param name="IncludeDomains">Only pages on these sites ("hymnary.org"); null for anywhere.</param>
/// <param name="ExcludeDomains">Never pages on these sites; null for none.</param>
/// <param name="MaxCharacters">The most of each page's text to read (its highlights come too).</param>
public sealed record WebSearchOptions(
    int NumResults = 5,
    IReadOnlyList<string>? IncludeDomains = null,
    IReadOnlyList<string>? ExcludeDomains = null,
    int MaxCharacters = 1000);

/// <summary>One page found: its title, address, the date it gives (when it gives one), its most relevant sentences and some of its text.</summary>
public sealed record WebSource(string Title, string Url, string? PublishedDate, IReadOnlyList<string> Highlights, string Text);

public static class WebResearchErrors
{
    public static readonly Error Off = Error.Validation("RESEARCH_OFF", "Web search isn't set up.");

    public static readonly Error Unavailable = Error.Network("RESEARCH_UNAVAILABLE", "Web search couldn't be reached just now.");

    public static readonly Error Refused = Error.Failure("RESEARCH_FAILED", "Web search didn't answer that search.");
}

/// <summary>No web search: never ready, every search refused with <see cref="WebResearchErrors.Off"/>.</summary>
public sealed class NoWebResearch : IWebResearch
{
    public static readonly NoWebResearch Instance = new();

    public bool Ready => false;

    public Task<Result<IReadOnlyList<WebSource>>> SearchAsync(string query, WebSearchOptions options, CancellationToken ct)
        => Task.FromResult(Result.Failure<IReadOnlyList<WebSource>>(WebResearchErrors.Off));
}
