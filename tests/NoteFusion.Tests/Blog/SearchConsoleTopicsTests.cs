using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Blog;
using NoteFusion.Application.Blog.Drafting;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Infrastructure.Seo;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Blog;

/// <summary>
/// The blog plans from what Google already shows the site for (Search Console): the planner hands Claude the searches,
/// never the brand's own name, and plans as before when Search Console is not connected or does not answer.
/// </summary>
public class SearchConsoleTopicsTests
{
    private static readonly DateTime Now = new(2026, 11, 4, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task The_planner_hands_claude_the_searches_people_see_the_site_for()
    {
        using var h = new TestHarness(Now);
        var claude = new FakeBlogClaude().Plan(
            new { keyword = "what is a descant in music", secondaryKeywords = new[] { "descant" }, intent = "i", angle = "a", slug = "what-is-a-descant", links = Array.Empty<string>() });
        var search = new FakeSearchConsole(
            new SearchQueryRow("descant", "https://notefusion.studio/blog/how-to-sing-a-descant", 0, 3, 6.8),
            new SearchQueryRow("note fusion", "https://notefusion.studio/", 0, 2, 1.0),
            new SearchQueryRow("NoteFusion app", "https://notefusion.studio/", 1, 5, 1.0),
            new SearchQueryRow("angelus hymn tune", "https://notefusion.studio/hymns/tunes/angelus", 0, 3, 9.4));

        var added = await new BlogTopicPlanner(h.Db, claude, new BlogSettings(), h.Clock, NullLogger.Instance, search)
            .TopUpAsync(FakeCatalogue.Site, default);

        Assert.Equal(1, added);
        var ask = Assert.Single(claude.Asks).Text;
        Assert.Contains("\"descant\" — shown 3x, position 6.8, 0 clicks, page /blog/how-to-sing-a-descant", ask);
        Assert.Contains("\"angelus hymn tune\" — shown 3x, position 9.4, 0 clicks, page /hymns/tunes/angelus", ask);
        Assert.Contains("Plan from these first", ask);
        Assert.DoesNotContain("note fusion", ask, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("NoteFusion app", ask);
        Assert.Equal(BlogTopicPlanner.SearchDays, search.AskedDays);
    }

    [Fact]
    public async Task Without_search_console_or_its_answer_the_planner_plans_as_before()
    {
        foreach (var search in new ISearchConsole?[] { null, new FakeSearchConsole { IsReady = false }, new FakeSearchConsole { Refuses = true } })
        {
            using var h = new TestHarness(Now);
            var claude = new FakeBlogClaude().Plan(
                new { keyword = "how to sing a round", secondaryKeywords = new[] { "x" }, intent = "i", angle = "a", slug = "sing-a-round", links = Array.Empty<string>() });

            var added = await new BlogTopicPlanner(h.Db, claude, new BlogSettings(), h.Clock, NullLogger.Instance, search)
                .TopUpAsync(FakeCatalogue.Site, default);

            Assert.Equal(1, added);
            Assert.DoesNotContain("Search Console", Assert.Single(claude.Asks).Text);
        }
    }

    [Fact]
    public void Google_s_rows_become_one_per_search_with_its_most_shown_page_and_weighted_position()
    {
        const string json = """
        {"rows":[
          {"keys":["descant","https://notefusion.studio/blog/how-to-sing-a-descant"],"clicks":1,"impressions":3,"ctr":0.33,"position":6},
          {"keys":["descant","https://notefusion.studio/hymns"],"clicks":0,"impressions":1,"ctr":0,"position":10},
          {"keys":["choir sectionals","https://notefusion.studio/blog/how-to-run-sectional-rehearsals"],"clicks":0,"impressions":9,"ctr":0,"position":7.5},
          {"keys":["","https://notefusion.studio/"],"clicks":0,"impressions":50,"ctr":0,"position":1}
        ]}
        """;

        var rows = GoogleSearchConsole.Read(json, 10);

        Assert.Equal(["choir sectionals", "descant"], rows.Select(r => r.Query));
        var descant = rows[1];
        Assert.Equal("https://notefusion.studio/blog/how-to-sing-a-descant", descant.Page);
        Assert.Equal(4, descant.Impressions);
        Assert.Equal(1, descant.Clicks);
        Assert.Equal(7.0, descant.Position); // (6×3 + 10×1) / 4
        Assert.Empty(GoogleSearchConsole.Read("{}", 10));
    }

    [Fact]
    public async Task The_console_is_told_whether_search_console_answers_and_why_not()
    {
        var off = await new GetBlogSearchesQueryHandler().Handle(new GetBlogSearchesQuery(), default);
        Assert.False(off.Value.Connected);
        Assert.Contains("not set up", off.Value.Problem);

        var refused = await new GetBlogSearchesQueryHandler(new FakeSearchConsole { Refuses = true }).Handle(new GetBlogSearchesQuery(), default);
        Assert.False(refused.Value.Connected);
        Assert.Equal("Search Console answered 403.", refused.Value.Problem);

        var row = new SearchQueryRow("descant", "https://notefusion.studio/blog/how-to-sing-a-descant", 0, 3, 6.8);
        var on = await new GetBlogSearchesQueryHandler(new FakeSearchConsole(row)).Handle(new GetBlogSearchesQuery(), default);
        Assert.True(on.Value.Connected);
        Assert.Equal([row], on.Value.Searches);
    }

    [Fact]
    public async Task Plan_now_plans_from_the_searches_whatever_the_queue_holds()
    {
        using var h = new TestHarness(Now);
        for (var i = 0; i < 20; i++)
            h.Db.BlogTopics.Add(Core.Entities.BlogTopic.Create($"waiting-{i}", $"waiting topic number {i}", "i", "a", [], i * 10, Now));
        await h.Db.SaveChangesAsync();
        var claude = new FakeBlogClaude().Plan(
            new { keyword = "what is a descant in music", secondaryKeywords = new[] { "descant" }, intent = "i", angle = "a", slug = "what-is-a-descant", links = Array.Empty<string>() });
        var search = new FakeSearchConsole(new SearchQueryRow("descant", "https://notefusion.studio/blog/how-to-sing-a-descant", 0, 3, 6.8));

        var added = await new PlanBlogTopicsCommandHandler(h.Db, new FakeCatalogue(), new BlogSettings(), h.Clock,
            NullLogger<PlanBlogTopicsCommandHandler>.Instance, claude, search).Handle(new PlanBlogTopicsCommand(), default);

        Assert.Equal(1, added.Value);
        Assert.Contains("\"descant\"", Assert.Single(claude.Asks).Text);
        var off = await new PlanBlogTopicsCommandHandler(h.Db, new FakeCatalogue(), new BlogSettings(), h.Clock,
            NullLogger<PlanBlogTopicsCommandHandler>.Instance, new FakeBlogClaude { Ready = false }).Handle(new PlanBlogTopicsCommand(), default);
        Assert.Equal("AI_OFF", off.Error.Code);
    }

    private sealed class FakeSearchConsole(params SearchQueryRow[] rows) : ISearchConsole
    {
        public bool IsReady { get; init; } = true;
        public bool Refuses { get; init; }
        public int AskedDays { get; private set; }
        public bool Ready => IsReady;

        public Task<Result<IReadOnlyList<SearchQueryRow>>> TopQueriesAsync(int days, int count, CancellationToken ct)
        {
            AskedDays = days;
            return Task.FromResult(Refuses
                ? Result.Failure<IReadOnlyList<SearchQueryRow>>(Error.Failure("SEO_SEARCH_CONSOLE", "Search Console answered 403."))
                : Result.Success<IReadOnlyList<SearchQueryRow>>(rows));
        }

        public DateOnly LastCompleteDay => new(2026, 11, 1);

        public Task<Result<IReadOnlyList<SearchRow>>> ReadAsync(DateOnly from, DateOnly to, SearchDimension by, int rows, CancellationToken ct)
            => Task.FromResult(Result.Success<IReadOnlyList<SearchRow>>([]));
    }
}
