using System.Net;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Assistant.Tools;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Infrastructure.Assistant;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Assistant;

public class WikimediaReferenceTests
{
    private static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assistant", "Fixtures", name));

    private static (WikimediaReference Ref, StubHttpMessageHandler Stub) Make(string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        var stub = StubHttpMessageHandler.Returning(status, body);
        return (new WikimediaReference(new HttpClient(stub)), stub);
    }

    [Fact]
    public async Task Pictures_keep_only_public_domain_CC0_CC_BY_and_CC_BY_SA()
    {
        var (r, stub) = Make(Fixture("commons-pictures.json"));
        var result = await r.PicturesAsync("Isaac Watts", default);
        Assert.True(result.IsSuccess);
        Assert.Equal(["File:Isaac Watts.jpg", "File:Wesley.png"], result.Value.Select(p => p.Id));
        var req = Assert.Single(stub.Requests);
        Assert.Equal("commons.wikimedia.org", req.Uri!.Host);
        // The stub joins the parsed product and comment with a comma; the wire form is the single string.
        Assert.Equal(WikimediaReference.UserAgent, req.Headers["User-Agent"].Replace("1.0,(", "1.0 ("));
    }

    [Fact]
    public async Task Each_picture_carries_its_author_licence_and_credit()
    {
        var (r, _) = Make(Fixture("commons-pictures.json"));
        var pics = (await r.PicturesAsync("Isaac Watts", default)).Value;
        var pd = pics[0];
        Assert.Equal("Godfrey Kneller", pd.Author);
        Assert.Equal("Public domain", pd.Licence);
        Assert.Equal("Own work via Wikimedia", pd.Credit);
        Assert.Equal("https://commons.wikimedia.org/wiki/File:Isaac_Watts.jpg", pd.FilePage);
        Assert.Equal("https://upload.wikimedia.org/thumb/watts.jpg/640px-watts.jpg", pd.ThumbUrl);
        Assert.Equal("Ada Obi / CC BY-SA 4.0", pics[1].Credit);
    }

    [Fact]
    public async Task A_page_extract_is_capped_at_6000_characters()
    {
        var long_ = string.Concat(Enumerable.Repeat("A sentence of words. ", 500));
        var (r, stub) = Make(Fixture("wiki-page.json").Replace("__EXTRACT__", long_));
        var page = (await r.PageAsync("Isaac Watts", default)).Value;
        Assert.True(page.Extract.Length <= 6000);
        Assert.EndsWith(".", page.Extract);
        Assert.Equal("https://en.wikipedia.org/wiki/Isaac_Watts", page.Url);
        var query = stub.Requests[0].Uri!.Query;
        Assert.DoesNotContain("exintro", query);
        Assert.Contains("explaintext", query);
    }

    [Fact]
    public async Task A_missing_page_is_not_found()
    {
        var (r, _) = Make(Fixture("wiki-missing.json"));
        var result = await r.PageAsync("Nope", default);
        Assert.True(result.IsFailure);
        Assert.Equal(AssistantErrors.NotFound, result.Error);
    }

    [Fact]
    public async Task Search_strips_match_markup_and_builds_urls()
    {
        var (r, _) = Make(Fixture("wiki-search.json"));
        var hits = (await r.SearchAsync("hymn", default)).Value;
        Assert.Equal("English hymn writer", hits[0].Snippet);
        Assert.Equal("https://en.wikipedia.org/wiki/Amazing_Grace", hits[1].Url);
    }

    [Fact]
    public async Task An_unanswered_call_is_busy_not_an_exception()
    {
        var r = new WikimediaReference(new HttpClient(StubHttpMessageHandler.Throwing(new HttpRequestException("down"))));
        Assert.Equal(AiErrors.Busy, (await r.SearchAsync("x", default)).Error);
        Assert.Equal(AiErrors.Busy, (await r.PageAsync("x", default)).Error);
        Assert.Equal(AiErrors.Busy, (await r.PicturesAsync("x", default)).Error);
        var (bad, _) = Make("not json");
        Assert.Equal(AiErrors.Busy, (await bad.SearchAsync("x", default)).Error);
    }

    [Fact]
    public async Task A_hit_without_a_title_is_skipped()
    {
        var (r, _) = Make("""{"query":{"search":[{"snippet":"x"},{"title":"Amazing Grace","snippet":"a"}]}}""");
        var hits = (await r.SearchAsync("g", default)).Value;
        Assert.Equal(["Amazing Grace"], hits.Select(h => h.Title));
    }

    [Theory]
    [InlineData("CC BY 3.0 Poland", true)]
    [InlineData("CC BY-ND 4.0", false)]
    [InlineData("CC BY-NC-SA 2.0", false)]
    [InlineData("CC0", true)]
    [InlineData("Public domain", true)]
    [InlineData("", false)]
    [InlineData("Fair use", false)]
    public void Licence_tokens(string licence, bool kept) =>
        Assert.Equal(kept, WikimediaReference.IsOpenLicence(licence));

    [Fact]
    public async Task Pictures_come_in_search_index_order()
    {
        static string P(string t, int i) => "{\"title\":\"" + t + "\",\"index\":" + i + ",\"imageinfo\":[{\"thumburl\":\"https://u/" + t + "\",\"descriptionurl\":\"https://c/" + t + "\",\"extmetadata\":{\"LicenseShortName\":{\"value\":\"CC0\"}}}]}";
        var (r, _) = Make("{\"query\":{\"pages\":[" + string.Join(",", P("B", 2), P("C", 3), P("A", 1)) + "]}}");
        Assert.Equal(["A", "B", "C"], (await r.PicturesAsync("x", default)).Value.Select(p => p.Id));
    }
}
