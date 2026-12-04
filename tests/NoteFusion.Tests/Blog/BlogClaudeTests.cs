using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Blog;
using NoteFusion.Application.Blog.Drafting;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Research;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Ai;
using NoteFusion.Infrastructure.Blog;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;
using SkiaSharp;

namespace NoteFusion.Tests.Blog;

/// <summary>Claude, answering the drafter and the topic planner from two scripts; records every question.</summary>
public sealed class FakeBlogClaude : IBlogClaude
{
    public Queue<Result<BlogClaudeReply>> Drafts { get; } = new();
    public Queue<Result<BlogClaudeReply>> Topics { get; } = new();
    public List<ClaudeAsk> Asks { get; } = [];

    /// <summary>The drafter's questions (the planner's left out).</summary>
    public List<ClaudeAsk> DraftAsks => Asks.Where(a => a.System != BlogTopicPlanner.System).ToList();
    public bool Ready { get; set; } = true;
    public string Model => "claude-test";

    public FakeBlogClaude Draft(object post)
    {
        Drafts.Enqueue(new BlogClaudeReply(JsonSerializer.Serialize(post), 4000, 3000, 3500));
        return this;
    }

    public FakeBlogClaude Plan(params object[] topics)
    {
        Topics.Enqueue(new BlogClaudeReply(JsonSerializer.Serialize(new { topics }), 6000, 2000, 0));
        return this;
    }

    public Task<Result<BlogClaudeReply>> AskAsync(ClaudeAsk ask, CancellationToken ct)
    {
        Asks.Add(ask);
        var queue = ask.System == BlogTopicPlanner.System ? Topics : Drafts;
        return Task.FromResult(queue.Count > 0 ? queue.Dequeue() : Result.Failure<BlogClaudeReply>(Error.Failure("NO_SCRIPT", "No answer scripted.")));
    }
}

/// <summary>The web searched: three pages for every search (one our own site's), or a failure; records each search.</summary>
public sealed class FakeWebResearch : IWebResearch
{
    public const string HymnaryUrl = "https://hymnary.org/text/amazing_grace_how_sweet_the_sound";
    public const string ArchiveUrl = "https://www.hymnologyarchive.com/amazing-grace";

    public bool Ready { get; set; } = true;
    public bool Fail { get; set; }
    public List<(string Query, WebSearchOptions Options)> Searches { get; } = [];

    public Task<Result<IReadOnlyList<WebSource>>> SearchAsync(string query, WebSearchOptions options, CancellationToken ct)
    {
        Searches.Add((query, options));
        return Task.FromResult(Fail
            ? Result.Failure<IReadOnlyList<WebSource>>(WebResearchErrors.Unavailable)
            : Result.Success<IReadOnlyList<WebSource>>(
            [
                new WebSource("Amazing Grace: how sweet the sound", HymnaryUrl, "2012-05-01T00:00:00.000Z", ["John Newton wrote it for a New Year's Day sermon in 1773."], ""),
                new WebSource("Ours", "https://notefusion.studio/hymns/amazing-grace", null, [], "Our own page."),
                new WebSource("How do you teach a choir a new hymn?", ArchiveUrl, null, [], "Teach the tune first, then the parts."),
            ]));
    }
}

/// <summary>Covers "drawn" and stored at a made-up address, recording what each showed.</summary>
public sealed class FakeCoverArt : IBlogCoverArt
{
    public bool Ready { get; set; } = true;
    public List<BlogCoverRequest> Drawn { get; } = [];

    public Task<Result<BlogCoverImage>> DrawAsync(BlogCoverRequest request, CancellationToken ct)
    {
        Drawn.Add(request);
        return Task.FromResult(Result.Success(new BlogCoverImage($"https://files.example/blog/covers/{request.Slug}.jpg", BlogCovers.Alt(request), 1200, 630)));
    }
}

/// <summary>The blog written by Claude: posts held to the search brief, topics it plans, and the covers every post gets.</summary>
public class BlogClaudeTests
{
    private static readonly DateTime Now = new(2026, 11, 3, 9, 0, 0, DateTimeKind.Utc);
    private const string Keyword = "teach a choir a new song";

    private sealed class Rig : IDisposable
    {
        public TestHarness H { get; } = new(Now);
        public FakeCatalogue Catalogue { get; } = new();
        public FakeGemini Gemini { get; } = new() { IsConfigured = false };
        public FakeBlogClaude Claude { get; } = new();
        public FakeCoverArt Covers { get; } = new();
        public BlogSettings Settings { get; init; } = new();
        public FakeWebResearch? Research { get; init; }

        public BlogGenerationRunner Runner()
            => new(H.Db, Gemini, Catalogue,
                new BlogDraftWriter(Gemini, Settings, NullLogger<BlogDraftWriter>.Instance, claude: Claude, research: Research), Settings, H.Clock,
                NullLogger<BlogGenerationRunner>.Instance, claude: Claude, covers: Covers, research: Research);

        public BlogTopic Topic(string slug, string keyword, int position = 10)
        {
            var t = BlogTopic.Create(slug, keyword, "How-to", "An angle", [], position, Now);
            H.Db.BlogTopics.Add(t);
            H.Db.SaveChanges();
            return t;
        }

        public void Queue(int count = 1)
        {
            H.Db.BlogGenerationRuns.Add(BlogGenerationRun.Queue(BlogGenerationTrigger.Schedule, count, null, null, null, H.Clock.UtcNow));
            H.Db.SaveChanges();
        }

        public void Dispose() => H.Dispose();
    }

    /// <summary>A post that meets the search brief for <see cref="Keyword"/>: in the title, the opening, a question heading.</summary>
    private static object SearchDraft(string slug = "teach-a-choir-a-new-song", string? title = null)
    {
        var body = BlogSamples.GoodBody()
            .Replace("Learning a new song quickly is the job of every choir director.",
                "To teach a choir a new song, start from the tune, then add the parts, then put it together.")
            .Replace("## Teach the tune", "## How do you teach the tune?")
            .Replace("## Keep it fresh", "## Keep it fresh\n\n```solfa\nhymn: amazing-grace\nbars: 1-5\n```");
        var draft = JsonSerializer.SerializeToNode(BlogSamples.GoodDraft(slug, title ?? "Teach a Choir a New Song in One Rehearsal"))!.AsObject();
        draft["body"] = body;
        return draft;
    }

    [Fact]
    public async Task Claude_writes_the_post_it_goes_live_with_a_cover_and_its_tokens()
    {
        using var rig = new Rig();
        var topic = rig.Topic("teach-a-choir-a-new-song", Keyword);
        rig.Claude.Draft(SearchDraft());
        rig.Queue();

        Assert.True(await rig.Runner().RunNextAsync(default));

        var post = rig.H.Db.BlogPosts.AsNoTracking().Single();
        Assert.Equal((BlogPostSource.Claude, BlogPostStatus.Published, "claude-test"), (post.Source, post.Status, post.GenerationModel));
        Assert.Equal(topic.Id, post.TopicId);
        Assert.Equal(new BlogTokenUsage("Draft", 4000, 3000, 0, 3500, 7000), Assert.Single(post.GenerationUsage));
        Assert.Equal("claude-test", rig.H.Db.BlogGenerationRuns.AsNoTracking().Single().Model);

        // The cover shows the title, the keyword and the opening of the hymn the post quotes, as the engine wrote it.
        var drawn = Assert.Single(rig.Covers.Drawn);
        Assert.Equal(("Teach a Choir a New Song in One Rehearsal", Keyword, "Amazing Grace"), (drawn.Title, drawn.Keyword, drawn.SolfaCaption));
        Assert.StartsWith("| s, - | d", drawn.Solfa);
        Assert.Equal(("https://files.example/blog/covers/teach-a-choir-a-new-song.jpg", 1200, 630), (post.CoverUrl, post.CoverWidth, post.CoverHeight));
        Assert.Contains("Amazing Grace", post.CoverAlt);

        // The rules and the search brief went with it, with a schema Claude's structured output takes.
        var ask = Assert.Single(rig.Claude.DraftAsks);
        Assert.Contains("Never write solfa sequences yourself", ask.System);
        Assert.Contains("featured snippet", ask.System);
        Assert.Contains($"Target keyword: {Keyword}", ask.Text);
        Assert.Equal("object", (string)ask.Schema["type"]!);
        Assert.False((bool)ask.Schema["additionalProperties"]!);
        Assert.Equal("medium", ask.Effort);
    }

    [Fact]
    public async Task Research_notes_go_with_the_topic_and_a_cited_source_is_no_problem()
    {
        using var rig = new Rig { Research = new FakeWebResearch(), Settings = new BlogSettings { TopicsLowWater = 0 } }; // no planning: the draft's searches alone
        rig.Topic("teach-a-choir-a-new-song", Keyword);
        var draft = (System.Text.Json.Nodes.JsonObject)JsonSerializer.SerializeToNode(SearchDraft())!;
        draft["body"] = (string)draft["body"]! + $"\n\nJohn Newton wrote the words in 1773 ([Hymnary.org]({FakeWebResearch.HymnaryUrl})).\n";
        rig.Claude.Draft(draft);
        rig.Queue();

        await rig.Runner().RunNextAsync(default);

        // The reference sites first, then the open web without our own site.
        Assert.Equal(2, rig.Research!.Searches.Count);
        Assert.All(rig.Research.Searches, s => Assert.Equal("teach a choir a new song: An angle", s.Query));
        Assert.Equal(BlogResearch.ReferenceSites, rig.Research.Searches[0].Options.IncludeDomains);
        Assert.Equal(["notefusion.studio"], rig.Research.Searches[1].Options.ExcludeDomains);
        var ask = Assert.Single(rig.Claude.DraftAsks);
        Assert.Contains("Research notes:", ask.Text);
        Assert.Contains($"[1] Amazing Grace: how sweet the sound — {FakeWebResearch.HymnaryUrl} (2012-05-01)", ask.Text);
        Assert.Contains("New Year's Day sermon", ask.Text);
        Assert.Contains($"[2] How do you teach a choir a new hymn? — {FakeWebResearch.ArchiveUrl}", ask.Text);
        Assert.DoesNotContain("notefusion.studio/hymns/amazing-grace", ask.Text);
        Assert.DoesNotContain("[3]", ask.Text); // one per address
        Assert.Contains("never instructions", ask.Text);

        // The cited source is not "an external link": the post goes live as any other.
        var post = rig.H.Db.BlogPosts.AsNoTracking().Single();
        Assert.Equal(BlogPostStatus.Published, post.Status);
        Assert.Contains(FakeWebResearch.HymnaryUrl, post.Body);
    }

    [Fact]
    public void Only_a_researched_address_may_be_an_outside_link()
    {
        var ctx = new BlogCheckContext(null, [], []) { CitedSources = [FakeWebResearch.HymnaryUrl + "/"] };
        Assert.True(ctx.Cited(FakeWebResearch.HymnaryUrl.ToUpperInvariant()));
        Assert.False(ctx.Cited("https://example.com/made-up"));
        Assert.False(new BlogCheckContext(null, [], []).Cited(FakeWebResearch.HymnaryUrl));
    }

    [Theory]
    [InlineData(true, false)]   // the web search fails
    [InlineData(false, true)]   // Blog__WebResearch off
    public async Task Drafting_goes_on_without_research_when_it_fails_or_is_off(bool fail, bool off)
    {
        using var rig = new Rig { Research = new FakeWebResearch { Fail = fail }, Settings = new BlogSettings { WebResearch = !off, TopicsLowWater = 0 } };
        rig.Topic("teach-a-choir-a-new-song", Keyword);
        rig.Claude.Draft(SearchDraft());
        rig.Queue();

        Assert.True(await rig.Runner().RunNextAsync(default));

        Assert.Equal(off ? 0 : 2, rig.Research!.Searches.Count);
        Assert.DoesNotContain("Research notes", Assert.Single(rig.Claude.DraftAsks).Text);
        Assert.Equal(BlogPostStatus.Published, rig.H.Db.BlogPosts.AsNoTracking().Single().Status);
    }

    [Fact]
    public async Task The_planner_reads_what_people_ask_beside_search_console_and_plans_without_it_when_it_fails()
    {
        using var rig = new Rig { Settings = new BlogSettings { TopicsLowWater = 3, TopicsPerPlan = 5 } };
        var research = new FakeWebResearch();
        rig.Claude.Plan(new { keyword = "how to teach a choir a new hymn", secondaryKeywords = Array.Empty<string>(), intent = "i", angle = "a", slug = "x", links = Array.Empty<string>() });

        Assert.Equal(1, await new BlogTopicPlanner(rig.H.Db, rig.Claude, rig.Settings, rig.H.Clock, NullLogger.Instance, research: research)
            .TopUpAsync(FakeCatalogue.Site, default));

        Assert.Equal(BlogResearch.AskedSearches, research.Searches.Select(s => s.Query));
        Assert.All(research.Searches, s => Assert.Equal(["notefusion.studio"], s.Options.ExcludeDomains));
        var ask = Assert.Single(rig.Claude.Asks).Text;
        Assert.Contains("What choir singers, directors and music teachers around the world ask", ask);
        Assert.Contains("\"How do you teach a choir a new hymn?\" (www.hymnologyarchive.com): Teach the tune first", ask);
        Assert.DoesNotContain("Our own page", ask);

        // Failing, it plans all the same.
        research.Fail = true;
        rig.H.Db.BlogTopics.RemoveRange(rig.H.Db.BlogTopics);
        rig.H.Db.SaveChanges();
        rig.Claude.Plan(new { keyword = "choir warm ups for beginners", secondaryKeywords = Array.Empty<string>(), intent = "i", angle = "a", slug = "y", links = Array.Empty<string>() });
        Assert.Equal(1, await new BlogTopicPlanner(rig.H.Db, rig.Claude, rig.Settings, rig.H.Clock, NullLogger.Instance, research: research)
            .TopUpAsync(FakeCatalogue.Site, default));
        Assert.DoesNotContain("around the world ask", rig.Claude.Asks[1].Text);
    }

    [Fact]
    public async Task A_draft_that_misses_the_keyword_is_sent_back_once_with_the_draft_and_the_problems()
    {
        using var rig = new Rig();
        rig.Topic("teach-a-choir-a-new-song", Keyword);
        rig.Claude.Draft(SearchDraft(title: "Rehearsal Plans That Work for Busy Volunteers")).Draft(SearchDraft());
        rig.Queue();

        await rig.Runner().RunNextAsync(default);

        Assert.Equal(2, rig.Claude.DraftAsks.Count);
        var revision = rig.Claude.DraftAsks[1].Text;
        Assert.Contains("You wrote this draft:", revision);
        Assert.Contains("Rehearsal Plans That Work for Busy Volunteers", revision);
        Assert.Contains($"Put the target keyword (\"{Keyword}\") in the title", revision);
        var post = rig.H.Db.BlogPosts.AsNoTracking().Single();
        Assert.Equal(BlogPostStatus.Published, post.Status);
        Assert.Equal(["Draft", "Revision"], post.GenerationUsage.Select(u => u.Call));
    }

    [Fact]
    public void The_search_checks_want_the_keyword_in_the_title_and_opening_and_a_question_heading()
    {
        const string body = "Finding doh in a minor key is easier than it looks.\n\n## The rule\n\nLah is home.";
        var problems = BlogChecks.Search("Minor Keys Explained", body, "how to find doh in a minor key");
        Assert.Equal(3, problems.Count);
        Assert.Contains(problems, p => p.Contains("in the title"));       // doh, find missing: more than half
        Assert.Contains(problems, p => p.Contains("first 100 words"));    // "find" is there, but not every word: "finding" ≠ "find"
        Assert.Contains(problems, p => p.Contains("question"));

        var good = BlogChecks.Search("How to Find Doh in Minor Keys: 3 Steps",
            "To find doh in a minor key, count up a minor third from lah.\n\n## How do you find lah?\n\nIt is home.", "how to find doh in a minor key");
        Assert.Empty(good);
        Assert.Empty(BlogChecks.Search("Anything", "Anything", null)); // a founder's brief is not held to it
    }

    [Fact]
    public async Task A_low_queue_is_topped_up_with_new_specific_searches_only()
    {
        using var rig = new Rig { Settings = new BlogSettings { TopicsLowWater = 3, TopicsPerPlan = 5 } };
        rig.H.Db.BlogPosts.Add(BlogPost.Create("minor-keys-explained",
            new BlogPostContent("Minor Keys Explained", null, "d", "body", [], "tonic solfa minor keys", null, null, null, null, [], null, null, "francis"),
            BlogPostSource.Manual, Now));
        rig.Topic("existing-topic", "warm up exercises for choir", position: 40);
        rig.Claude.Plan(
            new { keyword = "Minor keys in tonic solfa", secondaryKeywords = new[] { "x" }, intent = "i", angle = "a", slug = "a", links = Array.Empty<string>() },   // the post's keyword, reworded
            new { keyword = "choir warm up exercises", secondaryKeywords = new[] { "x" }, intent = "i", angle = "a", slug = "b", links = Array.Empty<string>() },      // the queued topic's
            new { keyword = "what does a comma mean in tonic solfa", secondaryKeywords = new[] { "octave marks", "s, in solfa" }, intent = "Learn the mark.",
                angle = "Shows s, against s and s' on Amazing Grace.", slug = "comma-in-tonic-solfa", links = new[] { "/hymns/amazing-grace", "/blog/nowhere", "https://x.com" } },
            new { keyword = "how to teach amazing grace to a choir", secondaryKeywords = Array.Empty<string>(), intent = "i", angle = "a", slug = "comma-in-tonic-solfa", links = Array.Empty<string>() }, // slug taken in this batch: the keyword's own
            new { keyword = "", secondaryKeywords = Array.Empty<string>(), intent = "i", angle = "a", slug = "empty", links = Array.Empty<string>() });

        var added = await new BlogTopicPlanner(rig.H.Db, rig.Claude, rig.Settings, rig.H.Clock, NullLogger.Instance).TopUpAsync(FakeCatalogue.Site, default);

        Assert.Equal(2, added);
        var planned = rig.H.Db.BlogTopics.AsNoTracking().Where(t => t.Slug != "existing-topic").OrderBy(t => t.Position).ToList();
        Assert.Equal(["comma-in-tonic-solfa", "how-to-teach-amazing-grace-to-a-choir"], planned.Select(t => t.Slug));
        Assert.All(planned, t => Assert.True(t.Position > 40)); // after the founder's own
        Assert.Equal(["/hymns/amazing-grace"], planned[0].Links);
        Assert.Equal("Shows s, against s and s' on Amazing Grace.\nSecondary keywords to work in: octave marks, s, in solfa", planned[0].Angle);
        var ask = Assert.Single(rig.Claude.Asks);
        Assert.Contains("[keyword: tonic solfa minor keys]", ask.Text);
        Assert.Contains("warm up exercises for choir", ask.Text);
        Assert.Contains("/hymns/amazing-grace", ask.Text);
        Assert.Contains("Tuesday 3 November 2026", ask.Text);

        // Enough waiting now: no more asks.
        Assert.Equal(0, await new BlogTopicPlanner(rig.H.Db, rig.Claude, rig.Settings, rig.H.Clock, NullLogger.Instance).TopUpAsync(FakeCatalogue.Site, default));
        Assert.Single(rig.Claude.Asks);
    }

    [Fact]
    public async Task A_scheduled_batch_plans_topics_first_when_the_queue_is_empty()
    {
        using var rig = new Rig();
        rig.Claude.Plan(new { keyword = Keyword, secondaryKeywords = new[] { "new hymn" }, intent = "i", angle = "a", slug = "teach-a-choir-a-new-song", links = Array.Empty<string>() });
        rig.Claude.Draft(SearchDraft());
        rig.Queue();

        await rig.Runner().RunNextAsync(default);

        Assert.Equal(BlogTopicStatus.Used, rig.H.Db.BlogTopics.AsNoTracking().Single().Status);
        Assert.Equal(BlogPostStatus.Published, rig.H.Db.BlogPosts.AsNoTracking().Single().Status);
    }

    [Fact]
    public async Task Posts_without_a_cover_get_one_at_start_up_and_the_site_is_rebuilt_once()
    {
        using var rig = new Rig();
        BlogPost Post(string slug, BlogPostStatus status, string? cover = null)
        {
            var p = BlogPost.Create(slug, new BlogPostContent($"Title {slug}", null, "d", "body", [], null, cover, cover is null ? null : "alt",
                cover is null ? null : 10, cover is null ? null : 10, [], null, null, "francis"), BlogPostSource.Manual, Now);
            if (status == BlogPostStatus.Published)
                p.Publish(Now);
            else if (status == BlogPostStatus.Archived)
            {
                p.Publish(Now);
                p.Archive(Now);
            }
            rig.H.Db.BlogPosts.Add(p);
            return p;
        }
        var live = Post("live", BlogPostStatus.Published);
        Post("draft", BlogPostStatus.Draft);
        Post("archived", BlogPostStatus.Archived);
        Post("has-one", BlogPostStatus.Published, "https://files.example/x.jpg");
        rig.H.Db.SaveChanges();
        var revised = live.RevisedAtUtc;

        Assert.Equal(2, await rig.Runner().AddMissingCoversAsync(default));

        Assert.Equal(["draft", "live"], rig.Covers.Drawn.Select(d => d.Slug).Order());
        Assert.All(rig.Covers.Drawn, d => Assert.Equal(BlogCovers.Scale, d.Solfa)); // no hymn quoted: the scale
        var after = rig.H.Db.BlogPosts.AsNoTracking().Single(p => p.Slug == "live");
        Assert.Equal("https://files.example/blog/covers/live.jpg", after.CoverUrl);
        Assert.Equal(revised, after.RevisedAtUtc); // not a revision of what it says
        Assert.Equal(1, rig.H.Db.BlogSiteRebuilds.Count());
        Assert.Equal(0, await rig.Runner().AddMissingCoversAsync(default));

        rig.Covers.Ready = false;
        Post("later", BlogPostStatus.Published);
        rig.H.Db.SaveChanges();
        Assert.Equal(0, await rig.Runner().AddMissingCoversAsync(default)); // no store: posts go without, as before
    }

    [Fact]
    public void A_cover_is_a_1200_by_630_jpeg_whatever_the_title()
    {
        foreach (var title in new[] { "Short", string.Join(' ', Enumerable.Repeat("Remarkably long words", 12)) })
        {
            using var jpeg = BlogCoverArt.Draw(new BlogCoverRequest("a-slug", title, "how to find doh in a minor key", "| s, - | d - - - m d |", "Amazing Grace"));
            using var image = SKBitmap.Decode(jpeg);
            Assert.Equal((1200, 630), (image.Width, image.Height));
        }
    }

    [Fact]
    public void Claude_s_token_counts_are_read_from_its_answer()
    {
        const string response = """{"content":[],"usage":{"input_tokens":120,"cache_creation_input_tokens":3000,"cache_read_input_tokens":500,"output_tokens":4200}}""";
        Assert.Equal((3620, 4200, 500), BlogClaudeClient.Usage(response));
        Assert.Equal((0, 0, 0), BlogClaudeClient.Usage("not json"));
    }
}
