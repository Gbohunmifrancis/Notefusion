using NoteFusion.Application.Analytics.Seo;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Infrastructure.Seo;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Analytics;

/// <summary>
/// The console's Search page: Search Console's last 28 days against the 28 before (top searches, searches just past page
/// one, pages losing and gaining clicks), kept six hours, and the visits AI assistants sent.
/// </summary>
public class SeoInsightsTests
{
    private static readonly DateTime Now = new(2026, 11, 18, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly To = new(2026, 11, 16);
    private static readonly DateOnly From = To.AddDays(-27);

    private static SearchRow Row(string key, int clicks, int impressions, double position) => new(key, clicks, impressions, position);

    /// <summary>Answers each window and dimension from what the test hands it; counts the calls.</summary>
    private sealed class FakeSearchConsole : ISearchConsole
    {
        public bool Ready { get; init; } = true;
        public string? Refuses { get; init; }
        public int Calls { get; private set; }
        public Dictionary<(bool Now, SearchDimension By), SearchRow[]> Rows { get; } = new();
        public SearchQueryRow[] Top { get; init; } = [];

        public DateOnly LastCompleteDay => To;

        public Task<Result<IReadOnlyList<SearchQueryRow>>> TopQueriesAsync(int days, int rows, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(Result.Success<IReadOnlyList<SearchQueryRow>>(Top));
        }

        public Task<Result<IReadOnlyList<SearchRow>>> ReadAsync(DateOnly from, DateOnly to, SearchDimension by, int rows, CancellationToken ct)
        {
            Calls++;
            if (Refuses is { } why)
                return Task.FromResult(Result.Failure<IReadOnlyList<SearchRow>>(Error.Failure("SEO_SEARCH_CONSOLE", why)));
            var now = from == From && to == To;
            Assert.True(now || (to == From.AddDays(-1) && from == From.AddDays(-28)), $"an unexpected window {from}..{to}");
            return Task.FromResult(Result.Success<IReadOnlyList<SearchRow>>(Rows.GetValueOrDefault((now, by)) ?? []));
        }
    }

    private static async Task<SeoInsightsDto> Read(TestHarness h, FakeSearchConsole search, SeoSearchCache cache, bool fresh = false)
        => (await new GetSeoInsightsQueryHandler(h.Db, h.Clock, search, cache).Handle(new GetSeoInsightsQuery(fresh), default)).Value;

    [Theory]
    [InlineData("chatgpt.com", null, "ChatGPT")]
    [InlineData("www.perplexity.ai", null, "Perplexity")]
    [InlineData("claude.ai", null, "Claude")]
    [InlineData("gemini.google.com", null, "Gemini")]
    [InlineData(null, "chatgpt.com", "ChatGPT")]
    [InlineData("google.com", null, null)]
    [InlineData("www.google.com", "newsletter", null)]
    [InlineData("notchatgpt.com", null, null)]
    public void A_visit_is_an_assistant_s_by_its_referring_site_or_its_utm_source(string? referrer, string? utm, string? expected)
        => Assert.Equal(expected, AiAssistants.Of(referrer, utm));

    [Fact]
    public void Near_page_one_is_a_search_shown_often_between_positions_8_and_20_most_shown_first()
    {
        var now = new[]
        {
            Row("tonic solfa app", 4, 300, 4.2),          // already on page one
            Row("convert song to solfa", 1, 120, 11.5),   // near
            Row("solfa notes of amazing grace", 0, 80, 8.4), // near
            Row("tonic solfa of hallelujah", 0, 9, 12),   // too rarely shown
            Row("sheet music", 0, 400, 38),               // far off
        };
        var before = new[] { Row("convert song to solfa", 0, 60, 16.0) };
        var near = SeoMath.NearPageOne(now, before, new Dictionary<string, string> { ["convert song to solfa"] = "https://notefusion.studio/tools/tonic-solfa-converter" });

        Assert.Equal(["convert song to solfa", "solfa notes of amazing grace"], near.Select(q => q.Query));
        Assert.Equal("https://notefusion.studio/tools/tonic-solfa-converter", near[0].Page);
        Assert.Equal(16.0, near[0].PositionBefore);
        Assert.Null(near[1].PositionBefore);
    }

    [Fact]
    public void Pages_losing_and_gaining_clicks_are_listed_by_how_far_they_moved_with_a_few_clicks_at_least()
    {
        var now = new[] { Row("/a", 2, 100, 9), Row("/b", 30, 900, 3), Row("/c", 5, 50, 6), Row("/new", 4, 40, 7) };
        var before = new[] { Row("/a", 20, 300, 4), Row("/b", 10, 500, 5), Row("/c", 6, 60, 6), Row("/gone", 3, 30, 8), Row("/tiny", 2, 10, 9) };

        Assert.Equal(["/a", "/gone", "/c"], SeoMath.Losing(now, before).Select(p => p.Page));
        Assert.Equal(["/b", "/new"], SeoMath.Gaining(now, before).Select(p => p.Page));
        var gone = SeoMath.Losing(now, before).Single(p => p.Page == "/gone");
        Assert.Equal((0, 3), (gone.Clicks, gone.ClicksBefore));
    }

    [Fact]
    public void Google_s_rows_of_one_dimension_are_read_most_clicks_first_and_a_total_has_an_empty_key()
    {
        const string json = """
        {"rows":[
          {"keys":["/hymns/amazing-grace"],"clicks":3,"impressions":90,"ctr":0.03,"position":7.26},
          {"keys":["/"],"clicks":12,"impressions":200,"ctr":0.06,"position":2.04}
        ]}
        """;
        Assert.Equal(["/", "/hymns/amazing-grace"], GoogleSearchConsole.ReadRows(json, 10).Select(r => r.Key));
        Assert.Equal(7.3, GoogleSearchConsole.ReadRows(json, 10)[1].Position);
        var total = Assert.Single(GoogleSearchConsole.ReadRows("""{"rows":[{"clicks":900,"impressions":40000,"position":18.3}]}""", 1));
        Assert.Equal(("", 900), (total.Key, total.Clicks));
        Assert.Empty(GoogleSearchConsole.ReadRows("{}", 10));
    }

    [Fact]
    public void A_refusal_carries_google_s_own_reason_so_the_page_says_what_to_fix()
    {
        const string disabled = """
        {"error":{"code":403,"message":"Google Search Console API has not been used in project 123456 before or it is disabled. Enable it by visiting https://console.developers.google.com/apis/api/searchconsole.googleapis.com/overview?project=123456 then retry.","status":"PERMISSION_DENIED"}}
        """;
        Assert.StartsWith("Google Search Console API has not been used in project 123456", GoogleSearchConsole.Refusal(disabled));
        Assert.Equal("User does not have sufficient permission for site 'sc-domain:notefusion.studio'.",
            GoogleSearchConsole.Refusal("""{"error":{"code":403,"message":"User does not have sufficient permission for site 'sc-domain:notefusion.studio'."}}"""));
        Assert.Null(GoogleSearchConsole.Refusal("<html>Forbidden</html>"));
        Assert.Null(GoogleSearchConsole.Refusal("{}"));
        var longOne = "{\"error\":{\"message\":\"" + new string('x', 500) + "\"}}";
        Assert.True(GoogleSearchConsole.Refusal(longOne)!.Length <= 301);
    }

    [Fact]
    public async Task The_page_compares_the_last_28_days_with_the_28_before_and_keeps_google_s_half_six_hours()
    {
        using var h = new TestHarness(Now);
        var search = new FakeSearchConsole
        {
            Top = [new SearchQueryRow("tonic solfa app", "https://notefusion.studio/", 9, 300, 4.2)],
        };
        search.Rows[(true, SearchDimension.Total)] = [Row("", 900, 40000, 18.3)];
        search.Rows[(false, SearchDimension.Total)] = [Row("", 600, 30000, 21.0)];
        search.Rows[(true, SearchDimension.Query)] = [Row("tonic solfa app", 9, 300, 4.2), Row("convert song to solfa", 1, 120, 11.5)];
        search.Rows[(false, SearchDimension.Query)] = [Row("tonic solfa app", 5, 200, 6.0)];
        search.Rows[(true, SearchDimension.Page)] = [Row("https://notefusion.studio/", 30, 900, 3)];
        search.Rows[(false, SearchDimension.Page)] = [Row("https://notefusion.studio/", 10, 500, 5)];
        var cache = new SeoSearchCache();

        var page = await Read(h, search, cache);
        var s = page.Search;
        Assert.True(s.Connected);
        Assert.Equal((From, To, From.AddDays(-28), From.AddDays(-1)), (s.From, s.To, s.BeforeFrom, s.BeforeTo));
        Assert.Equal(new SeoTotalsDto(900, 40000, 0.0225, 18.3), s.Now);
        Assert.Equal(600, s.Before!.Clicks);
        var top = s.TopQueries[0];
        Assert.Equal(("tonic solfa app", "https://notefusion.studio/", 9, 5), (top.Query, top.Page, top.Clicks, top.ClicksBefore));
        Assert.Equal(["convert song to solfa"], s.NearPageOne.Select(q => q.Query));
        Assert.Equal(["https://notefusion.studio/"], s.Gaining.Select(p => p.Page));
        var calls = search.Calls;

        h.Clock.UtcNow = Now.AddHours(5);
        await Read(h, search, cache);
        Assert.Equal(calls, search.Calls);   // kept
        await Read(h, search, cache, fresh: true);
        Assert.True(search.Calls > calls);   // read again on asking
    }

    [Fact]
    public async Task Without_search_console_the_page_says_why_and_still_counts_the_assistants_visits()
    {
        using var h = new TestHarness(Now);
        void Visit(string session, string visitor, string path, DateTime at, string? referrer, string? utm = null)
            => h.Db.WebEvents.Add(WebEvent.TryCreate("pageview", null, path, null, referrer, visitor, session, null, "mobile", at)!
                .WithVisit(utm is null ? null : new WebCampaign(utm, null, null, null, null, null), null, null, null));
        Visit("s1", "v1", "/guides/what-is-tonic-solfa", Now.AddDays(-2), "chatgpt.com");
        Visit("s1", "v1", "/tools/tonic-solfa-converter", Now.AddDays(-2).AddMinutes(1), "chatgpt.com"); // the same visit
        Visit("s2", "v1", "/", Now.AddDays(-3), null, "chatgpt.com");                                     // tagged by ChatGPT
        Visit("s3", "v2", "/guides/tonic-solfa-apps/", Now.AddDays(-5), "www.perplexity.ai");
        Visit("s4", "v3", "/", Now.AddDays(-4), "www.google.com");                                        // a search, not an assistant
        Visit("s5", "v4", "/", Now.AddDays(-40), "claude.ai");                                            // the 28 days before
        Visit("s6", "v5", "/", Now.AddDays(-80), "claude.ai");                                            // older still
        await h.Db.SaveChangesAsync();

        var page = await Read(h, new FakeSearchConsole { Refuses = "Search Console answered 403." }, new SeoSearchCache());

        Assert.False(page.Search.Connected);
        Assert.Equal("Search Console answered 403.", page.Search.Problem);
        Assert.Empty(page.Search.TopQueries);
        var ai = page.Ai;
        Assert.Equal((3, 1, 2), (ai.Visits, ai.VisitsBefore, ai.Visitors));
        Assert.Equal([("ChatGPT", 2, 0), ("Perplexity", 1, 0), ("Claude", 0, 1)], ai.Assistants.Select(a => (a.Assistant, a.Visits, a.VisitsBefore)));
        Assert.Equal(["/", "/guides/tonic-solfa-apps", "/guides/what-is-tonic-solfa"], ai.Landing.Select(p => p.Path));
    }
}
