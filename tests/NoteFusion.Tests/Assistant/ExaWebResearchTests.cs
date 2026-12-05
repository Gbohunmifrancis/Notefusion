using System.Net;
using Microsoft.Extensions.Configuration;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Common.Research;
using NoteFusion.Infrastructure.Research;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Assistant;

/// <summary>Exa's web search: what is sent, what is read back, and every failure a plain sentence.</summary>
public class ExaWebResearchTests
{
    private const string Results = """
        {"requestId":"r1","results":[
          {"title":"When I Survey the Wondrous Cross","url":"https://hymnary.org/text/when_i_survey","publishedDate":"2019-04-02T00:00:00.000Z",
           "highlights":["Written by Isaac   Watts\nin 1707."," First sung at communion. "],"text":"Isaac Watts wrote it\n\nfor communion."},
          {"title":"","url":"https://www.hymnologyarchive.com/when-i-survey","text":"An essay."},
          {"title":"Not a page","url":"ftp://files.example/x"},
          {"title":"No address"}
        ]}
        """;

    private static (ExaWebResearch Exa, StubHttpMessageHandler Http) Make(StubHttpMessageHandler http, string key = "exa-test-key", bool enabled = true)
        => (new ExaWebResearch(new HttpClient(http), new ExaSettings { ApiKey = key, Enabled = enabled }, NullLogger<ExaWebResearch>.Instance), http);

    [Fact]
    public async Task Reads_each_page_with_its_title_date_highlights_and_text()
    {
        var (exa, http) = Make(StubHttpMessageHandler.Returning(HttpStatusCode.OK, Results));

        var result = await exa.SearchAsync("when i survey history", new WebSearchOptions(5), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.Count); // ftp and a result with no address left out
        var first = result.Value[0];
        Assert.Equal(("When I Survey the Wondrous Cross", "https://hymnary.org/text/when_i_survey", "2019-04-02T00:00:00.000Z"),
            (first.Title, first.Url, first.PublishedDate));
        Assert.Equal(["Written by Isaac Watts in 1707.", "First sung at communion."], first.Highlights);
        Assert.Equal("Isaac Watts wrote it for communion.", first.Text);
        var second = result.Value[1];
        Assert.Equal(("www.hymnologyarchive.com", null), (second.Title, second.PublishedDate)); // no title: its site
        Assert.Empty(second.Highlights);
        Assert.Single(http.Requests);
    }

    [Fact]
    public async Task Sends_the_key_and_asks_for_highlights_text_and_the_sites()
    {
        var (exa, http) = Make(StubHttpMessageHandler.Returning(HttpStatusCode.OK, Results));

        await exa.SearchAsync("  welsh hymn tunes  ", new WebSearchOptions(3, ["hymnary.org"], ["notefusion.studio"], 600), default);

        var sent = Assert.Single(http.Requests);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal("https://api.exa.ai/search", sent.Uri!.ToString());
        Assert.Equal("exa-test-key", sent.Headers["x-api-key"]);
        using var body = JsonDocument.Parse(sent.Body!);
        var root = body.RootElement;
        Assert.Equal("welsh hymn tunes", root.GetProperty("query").GetString());
        Assert.Equal(3, root.GetProperty("numResults").GetInt32());
        Assert.Equal("auto", root.GetProperty("type").GetString());
        var contents = root.GetProperty("contents");
        Assert.Equal(3, contents.GetProperty("highlights").GetProperty("numSentences").GetInt32());
        Assert.Equal(2, contents.GetProperty("highlights").GetProperty("highlightsPerUrl").GetInt32());
        Assert.Equal(600, contents.GetProperty("text").GetProperty("maxCharacters").GetInt32());
        Assert.Equal(["hymnary.org"], root.GetProperty("includeDomains").EnumerateArray().Select(d => d.GetString()));
        Assert.Equal(["notefusion.studio"], root.GetProperty("excludeDomains").EnumerateArray().Select(d => d.GetString()));
    }

    [Fact]
    public void Leaves_out_empty_site_lists_and_keeps_the_counts_in_bounds()
    {
        var body = ExaWebResearch.Body("q", new WebSearchOptions(50, [], [" "], 99_999));
        Assert.False(body.ContainsKey("includeDomains"));
        Assert.False(body.ContainsKey("excludeDomains"));
        Assert.Equal(ExaWebResearch.MaxResults, (int)body["numResults"]!);
        Assert.Equal(ExaWebResearch.MaxCharactersCap, (int)body["contents"]!["text"]!["maxCharacters"]!);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("exa-test-key", false)]
    public async Task Is_off_without_a_key_or_switched_off_and_asks_nothing(string key, bool enabled)
    {
        var (exa, http) = Make(StubHttpMessageHandler.Returning(HttpStatusCode.OK, Results), key, enabled);

        Assert.False(exa.Ready);
        var result = await exa.SearchAsync("anything", new WebSearchOptions(), default);

        Assert.True(result.IsFailure);
        Assert.Equal("RESEARCH_OFF", result.Error.Code);
        Assert.Empty(http.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "RESEARCH_FAILED")]
    [InlineData(HttpStatusCode.BadRequest, "RESEARCH_FAILED")]
    [InlineData(HttpStatusCode.TooManyRequests, "RESEARCH_UNAVAILABLE")]
    [InlineData(HttpStatusCode.InternalServerError, "RESEARCH_UNAVAILABLE")]
    public async Task A_refusal_is_a_plain_failure_never_the_providers_words(HttpStatusCode status, string code)
    {
        var (exa, _) = Make(StubHttpMessageHandler.Returning(status, """{"error":"Invalid API key sk-secret-detail"}"""));

        var result = await exa.SearchAsync("q", new WebSearchOptions(), default);

        Assert.True(result.IsFailure);
        Assert.Equal(code, result.Error.Code);
        Assert.DoesNotContain("sk-secret", result.Error.Message);
        Assert.DoesNotContain("Invalid", result.Error.Message);
    }

    [Fact]
    public async Task Unanswered_or_unreadable_is_unavailable()
    {
        var (down, _) = Make(StubHttpMessageHandler.Throwing(new HttpRequestException("connection refused")));
        Assert.Equal("RESEARCH_UNAVAILABLE", (await down.SearchAsync("q", new WebSearchOptions(), default)).Error.Code);

        var (garbled, _) = Make(StubHttpMessageHandler.Returning(HttpStatusCode.OK, "<html>not json"));
        Assert.Equal("RESEARCH_UNAVAILABLE", (await garbled.SearchAsync("q", new WebSearchOptions(), default)).Error.Code);
    }

    [Fact]
    public void Settings_are_ready_only_with_a_key_and_on_by_default()
    {
        var none = ExaSettings.Resolve(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Exa:ApiKey"] = "", ["Exa:Enabled"] = "" }).Build());
        Assert.False(none.Ready);
        Assert.True(none.Enabled);

        var keyed = ExaSettings.Resolve(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Exa:ApiKey"] = " k " }).Build());
        Assert.True(keyed.Ready);
        Assert.Equal("k", keyed.ApiKey);

        var off = ExaSettings.Resolve(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Exa:ApiKey"] = "k", ["Exa:Enabled"] = "false" }).Build());
        Assert.False(off.Ready);
    }
}
