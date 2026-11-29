using System.Text.Json;
using NoteFusion.Application.Blog;
using NoteFusion.Core.Entities;
using NoteFusion.Infrastructure.Persistence.Migrations;
using NoteFusion.Tests.Practice;

namespace NoteFusion.Tests.Blog;

/// <summary>
/// The WhatsApp launch post the migration publishes by hand: it passes every check a post in the console must pass
/// (blockers, advice and the search brief), its links go to pages the site has (and /whatsapp, the chat's page), it is
/// the length the brief asks, and it never prints the chat's number.
/// </summary>
public class WhatsAppLaunchPostTests
{
    private static readonly PublishChristmasServicePosts.Post Post = PublishWhatsAppLaunchPost.Post;

    private static BlogCheckInput Input()
    {
        var faq = JsonSerializer.Deserialize<List<BlogFaqItem>>(Post.Faq, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var tags = JsonSerializer.Deserialize<List<string>>(Post.Tags)!;
        return new BlogCheckInput(Post.Slug, Post.Title, Post.Description, null, tags, faq, Post.Body, "francis", null, null, null, null);
    }

    /// <summary>The site's pages as the repository holds them, and /whatsapp, the chat's page that ships beside the post.</summary>
    private static BlogCatalogue Site()
    {
        var root = Path.Combine(CarolPathTests.RepoRoot(), "web-site");
        var pages = Directory.EnumerateFiles(root, "index.html", SearchOption.AllDirectories)
            .Select(f => "/" + Path.GetRelativePath(root, Path.GetDirectoryName(f)!).Replace('\\', '/'))
            .Select(p => p == "/." ? "/" : p)
            .Append("/whatsapp")
            .ToList();
        return new BlogCatalogue([], pages, [BlogPost.DefaultAuthor]);
    }

    [Fact]
    public void It_passes_every_check_a_post_must_pass()
    {
        var input = Input();
        var result = BlogChecks.Check(input, new BlogCheckContext(Site(), [], ["/whatsapp", "/tools", "/app"]));

        Assert.Empty(result.Blockers);
        Assert.Empty(result.Advice);
        Assert.Empty(BlogChecks.Search(Post.Title, Post.Body, Post.Keyword));
        Assert.True(Post.SeoTitle.Length <= 60);
        Assert.True(Post.Description.Length <= BlogChecks.DescMax);
    }

    [Fact]
    public void It_is_the_length_asked_answers_first_and_links_where_it_should()
    {
        var words = BlogChecks.CountWords(BlogChecks.StripFences(Post.Body));
        Assert.InRange(words, BlogChecks.WordsMin, 1000);

        // The answer comes first: the opening paragraph is 40 to 90 words.
        var opening = BlogChecks.CountWords(Post.Body.Split("\n\n")[0]);
        Assert.InRange(opening, 40, 90);

        var links = BlogChecks.Links(Post.Body);
        Assert.Contains("/whatsapp", links);
        Assert.Contains("/tools", links);
        Assert.Contains(links, l => l.StartsWith("/hymns/", StringComparison.Ordinal));
        // Only the site's own pages: the chat's address is on /whatsapp, never in the post.
        Assert.All(links, l => Assert.StartsWith("/", l));
    }

    [Fact]
    public void It_never_prints_the_number_or_a_dash_as_punctuation()
    {
        var all = string.Join("\n", Post.Title, Post.SeoTitle, Post.Description, Post.Body, Post.Faq);
        Assert.DoesNotContain("9157581398", all);
        Assert.DoesNotContain("wa.me", all);
        Assert.DoesNotContain("+234", all);
        Assert.DoesNotContain("—", all);
        Assert.DoesNotContain(" – ", all);
        Assert.DoesNotContain(" - ", all.Replace("\n- ", "\n"));
    }
}
