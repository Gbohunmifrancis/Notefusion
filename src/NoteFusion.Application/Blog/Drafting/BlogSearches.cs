using MediatR;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Research;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Blog.Drafting;

/// <summary>
/// The console's look at what Google shows the site for: whether Search Console answers (and why not, when it does not),
/// and the searches of the last <see cref="BlogTopicPlanner.SearchDays"/> days the topic planner plans from.
/// </summary>
/// <param name="Problem">Why there are none: not set up, or Search Console's refusal (a 403 until the account is a user).</param>
public sealed record BlogSearchesDto(bool Connected, string? Problem, int Days, IReadOnlyList<SearchQueryRow> Searches);

public sealed record GetBlogSearchesQuery : IRequest<Result<BlogSearchesDto>>;

public sealed class GetBlogSearchesQueryHandler : IRequestHandler<GetBlogSearchesQuery, Result<BlogSearchesDto>>
{
    /// <summary>The searches shown, at most.</summary>
    public const int Shown = 50;

    private readonly ISearchConsole? _search;

    public GetBlogSearchesQueryHandler(ISearchConsole? search = null) => _search = search;

    public async Task<Result<BlogSearchesDto>> Handle(GetBlogSearchesQuery request, CancellationToken ct)
    {
        var days = BlogTopicPlanner.SearchDays;
        if (_search is not { Ready: true })
            return new BlogSearchesDto(false, "Search Console is not set up on the server.", days, []);
        var read = await _search.TopQueriesAsync(days, Shown, ct);
        return read.IsFailure
            ? new BlogSearchesDto(false, read.Error.Message, days, [])
            : new BlogSearchesDto(true, null, days, read.Value);
    }
}

/// <summary>
/// Plans topics now (Claude, from the searches when Search Console answers), whatever the queue holds: the console's
/// "Plan topics from these" button. They join the queue after the founder's own.
/// </summary>
public sealed record PlanBlogTopicsCommand(int Count = 12) : IRequest<Result<int>>;

public sealed class PlanBlogTopicsCommandHandler : IRequestHandler<PlanBlogTopicsCommand, Result<int>>
{
    private readonly IApplicationDbContext _db;
    private readonly IBlogClaude? _claude;
    private readonly IBlogSiteCatalogue _catalogue;
    private readonly BlogSettings _settings;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<PlanBlogTopicsCommandHandler> _logger;
    private readonly ISearchConsole? _search;
    private readonly IWebResearch? _research;

    public PlanBlogTopicsCommandHandler(
        IApplicationDbContext db, IBlogSiteCatalogue catalogue, BlogSettings settings, IDateTimeProvider clock,
        ILogger<PlanBlogTopicsCommandHandler> logger, IBlogClaude? claude = null, ISearchConsole? search = null,
        IWebResearch? research = null)
    {
        _research = research;
        _db = db;
        _catalogue = catalogue;
        _settings = settings;
        _clock = clock;
        _logger = logger;
        _claude = claude;
        _search = search;
    }

    public async Task<Result<int>> Handle(PlanBlogTopicsCommand request, CancellationToken ct)
    {
        if (_claude is not { Ready: true })
            return Common.Ai.AiErrors.Off;
        var catalogue = await _catalogue.GetAsync(ct);
        if (catalogue.IsFailure)
            return catalogue.Error;
        return await new BlogTopicPlanner(_db, _claude, _settings, _clock, _logger, _search, _research)
            .PlanAsync(catalogue.Value, Math.Clamp(request.Count, 1, 30), ct);
    }
}
