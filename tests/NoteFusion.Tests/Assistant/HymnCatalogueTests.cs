using System.Text.Json;
using System.Text.Json.Nodes;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Assistant.Tools;
using NoteFusion.Tests.Practice;

namespace NoteFusion.Tests.Assistant;

public class HymnCatalogueTests
{
    private static readonly HymnCatalogue Catalogue = HymnCatalogue.Load();

    [Fact]
    public void The_catalogue_loads_and_holds_every_hymn_page()
    {
        // Every published hymn record (not a draft) has its page in web-site/hymns, and every piece is an entry too.
        var root = CarolPathTests.RepoRoot();
        var published = Directory.GetFiles(Path.Combine(root, "content", "hymns"), "*.json")
            .Count(f => !(JsonDocument.Parse(File.ReadAllText(f)).RootElement is var r && r.TryGetProperty("draft", out var d) && d.GetBoolean()));
        var pieces = Directory.GetFiles(Path.Combine(root, "content", "pieces"), "*.json").Length;
        Assert.Equal(published + pieces, Catalogue.Count);

        foreach (var slug in Directory.GetFiles(Path.Combine(root, "content", "hymns"), "*.json")
                     .Where(f => !(JsonDocument.Parse(File.ReadAllText(f)).RootElement is var r && r.TryGetProperty("draft", out var d) && d.GetBoolean()))
                     .Select(f => Path.GetFileNameWithoutExtension(f)))
        {
            Assert.True(Catalogue.Story(slug).IsSuccess, slug);
            Assert.True(File.Exists(Path.Combine(root, "web-site", "hymns", slug, "index.html")), slug);
        }
    }

    [Fact]
    public void Amazing_grace_is_found_by_its_first_line_and_by_its_tune()
    {
        var byLine = Catalogue.Find("how sweet the sound", null, null, null).AsArray();
        Assert.Equal("amazing-grace", (string)byLine[0]!["slug"]!);
        Assert.Equal("https://notefusion.studio/hymns/amazing-grace", (string)byLine[0]!["url"]!);

        var byTune = Catalogue.Find(null, null, null, "new britain", 20).AsArray();
        Assert.Contains(byTune, h => (string)h!["slug"]! == "amazing-grace");
        Assert.Contains(Catalogue.Find("AMAZING GRACE", null, null, null).AsArray(), h => (string)h!["slug"]! == "amazing-grace");
    }

    [Fact]
    public void Carols_are_found_by_the_Christmas_occasion()
    {
        var carols = Catalogue.Find(null, "christmas", null, null, 20).AsArray();
        Assert.NotEmpty(carols);
        var night = Catalogue.Find("silent night", "Christmas", null, null).AsArray();
        Assert.Equal("silent-night", (string)night[0]!["slug"]!);
        Assert.Empty(Catalogue.Find("silent night", "Halloween", null, null).AsArray());
        Assert.Equal(20, Catalogue.Find(null, null, null, null, 500).AsArray().Count);
        Assert.Single(Catalogue.Find(null, null, null, null, 0).AsArray());
    }

    [Fact]
    public void An_unknown_slug_has_no_story()
    {
        Assert.Equal(AssistantErrors.NotFound, Catalogue.Story("no-such-hymn").Error);
        var story = Catalogue.Story("amazing-grace");
        Assert.True(story.IsSuccess);
        Assert.Equal("hymn", (string)story.Value["kind"]!);
        Assert.Contains("John Newton", (string)story.Value["credits"]!);
    }

    [Fact]
    public void A_sentence_ranks_instead_of_demanding_every_word()
    {
        var cross = Catalogue.Find("a hymn about the cross for Good Friday", null, null, null).AsArray();
        Assert.NotEmpty(cross);
        Assert.Contains("cross", ((string)cross[0]!["title"]! + " " + (string)cross[0]!["firstLine"]!).ToLowerInvariant());
        Assert.Contains(Catalogue.Find("John Newton", null, null, null).AsArray(), h => (string)h!["slug"]! == "amazing-grace");
        var a = Catalogue.Find("Noël", null, null, null).AsArray().Select(h => (string)h!["slug"]!);
        var b = Catalogue.Find("Noel", null, null, null).AsArray().Select(h => (string)h!["slug"]!);
        Assert.Equal(b, a);
    }

    [Fact]
    public void Metres_and_occasions_filter_as_people_write_them()
    {
        Assert.NotEmpty(Catalogue.Find(null, null, "8.7.8.7", null).AsArray());
        Assert.All(Catalogue.Find(null, null, "8.7.8.7", null, 20).AsArray(), h => Assert.Equal("8 7 8 7", (string)h!["metre"]!));
        Assert.All(Catalogue.Find(null, null, "CM", null, 20).AsArray(), h => Assert.Equal("8 6 8 6", (string)h!["metre"]!));
        Assert.NotEmpty(Catalogue.Find(null, null, "CMD", null).AsArray());
        Assert.NotEmpty(Catalogue.Find(null, "communion", null, null).AsArray());
    }
}
