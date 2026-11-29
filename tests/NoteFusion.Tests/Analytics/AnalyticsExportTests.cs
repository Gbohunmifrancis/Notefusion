using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Activity.Queries;
using NoteFusion.Application.Admin.Advisor;
using NoteFusion.Application.Analytics.Export;
using NoteFusion.Application.Analytics.Queries;
using NoteFusion.Application.Analytics.Seo;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Application.Transcriptions.Tuning;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Analytics;

/// <summary>
/// The console's "Export for AI": one Markdown document of every analytics page's aggregates under the fixed preamble,
/// built from the pages' own queries (real handlers here), each section on its own; a person's name, address, id or
/// own words never in it; the window 7, 28 or 90 days; every build in the audit log.
/// </summary>
public class AnalyticsExportTests
{
    private static readonly DateTime Now = new(2026, 11, 23, 12, 0, 0, DateTimeKind.Utc);

    private static readonly string[] Headings =
    [
        "## Overview: accounts, transcriptions and membership",
        "## Growth: renewals, free to paid, the trial and checkouts",
        "## Unpaid checkouts",
        "## Insights: countries, the path to paying, retention",
        "## Engagement",
        "## Website traffic",
        "## Blog, hymn and tool pages",
        "## Google Search and AI assistants",
        "## Hymns recognised",
        "## Practice",
        "## Listen from anywhere (Android)",
        "## Notes, the chat assistant",
        "## What drives paying and coming back",
        "## Engine feedback: verdicts and corrections",
        "## Where transcriptions stop",
    ];

    /// <summary>Dispatches each page's query to its real handler on the harness; a type in <see cref="Failing"/> throws.</summary>
    private sealed class PagesSender(TestHarness h) : ISender
    {
        private readonly SeoSearchCache _seo = new();

        public HashSet<Type> Failing { get; } = [];

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken ct = default)
        {
            if (Failing.Contains(request.GetType()))
                throw new InvalidOperationException("relation \"secret_table\" does not exist (as a database would say it)");
            object task = request switch
            {
                GetAnalyticsOverviewQuery q => new GetAnalyticsOverviewQueryHandler(h.Db, h.Clock).Handle(q, ct),
                GetGrowthQuery q => new GetGrowthQueryHandler(h.Db, h.Clock, new AppReleaseSettings()).Handle(q, ct),
                GetUnpaidCheckoutsQuery q => new GetUnpaidCheckoutsQueryHandler(h.Db, h.Clock).Handle(q, ct),
                GetInsightsQuery q => new GetInsightsQueryHandler(h.Db, h.Clock).Handle(q, ct),
                GetEngagementQuery q => new GetEngagementQueryHandler(h.Db, h.Clock).Handle(q, ct),
                GetTrafficQuery q => new GetTrafficQueryHandler(h.Db, h.Clock).Handle(q, ct),
                GetBlogAnalyticsQuery q => new GetBlogAnalyticsQueryHandler(h.Db, h.Clock).Handle(q, ct),
                GetSeoInsightsQuery q => new GetSeoInsightsQueryHandler(h.Db, h.Clock, new NoSearchConsole(), _seo).Handle(q, ct),
                GetRecognisedHymnsQuery q => new GetRecognisedHymnsQueryHandler(h.Db, h.Clock).Handle(q, ct),
                GetPracticeAnalyticsQuery q => new GetPracticeAnalyticsQueryHandler(h.Db, h.Clock).Handle(q, ct),
                GetListenAnalyticsQuery q => new GetListenAnalyticsQueryHandler(h.Db, h.Clock).Handle(q, ct),
                GetAssistantAnalyticsQuery q => new GetAssistantAnalyticsQueryHandler(h.Db, h.Clock, new AssistantSettings()).Handle(q, ct),
                GetEngineFeedbackQuery q => new GetEngineFeedbackQueryHandler(h.Db, h.Clock).Handle(q, ct),
                GetTranscriptionLogQuery q => new GetTranscriptionLogQueryHandler(h.Db).Handle(q, ct),
                _ => throw new NotSupportedException($"{request.GetType().Name} is not a page the export reads.")
            };
            return (Task<TResponse>)task;
        }

        public Task Send<TRequest>(TRequest request, CancellationToken ct = default) where TRequest : IRequest
            => throw new NotSupportedException();

        public Task<object?> Send(object request, CancellationToken ct = default) => throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>Search Console not set up: the section says so and nothing is called.</summary>
    private sealed class NoSearchConsole : ISearchConsole
    {
        public bool Ready => false;
        public DateOnly LastCompleteDay => new(2026, 11, 21);

        public Task<Result<IReadOnlyList<SearchQueryRow>>> TopQueriesAsync(int days, int rows, CancellationToken ct)
            => throw new InvalidOperationException("Search Console is never called when it is not set up.");

        public Task<Result<IReadOnlyList<SearchRow>>> ReadAsync(DateOnly from, DateOnly to, SearchDimension by, int rows, CancellationToken ct)
            => throw new InvalidOperationException("Search Console is never called when it is not set up.");
    }

    private static User Admin(TestHarness h)
    {
        var admin = User.CreateAdmin("Ada Admin", "ada.admin@example.com", "hash", Now.AddDays(-400));
        h.Db.Users.Add(admin);
        h.Db.SaveChanges();
        return admin;
    }

    private static GetAnalyticsExportQueryHandler Handler(TestHarness h, User admin, PagesSender sender)
        => new(sender, h.Db, h.Clock, h.AuditAs(admin), new AdvisorDriversCache(), NullLogger<GetAnalyticsExportQueryHandler>.Instance);

    private static async Task<AnalyticsExportDto> Build(TestHarness h, User admin, PagesSender? sender = null, int days = 28)
    {
        var result = await Handler(h, admin, sender ?? new PagesSender(h)).Handle(new GetAnalyticsExportQuery(days), default);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    [Fact]
    public async Task An_empty_database_still_builds_the_whole_document_under_the_preamble()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);

        var export = await Build(h, admin);

        Assert.StartsWith("# NoteFusion analytics export", export.Markdown);
        Assert.Contains("# About this document", export.Markdown);
        Assert.Contains("## What we want from you", export.Markdown);
        Assert.Contains(AnalyticsExportPreamble.Markdown.Trim()[..200], export.Markdown);
        foreach (var heading in Headings)
            Assert.Contains("\n" + heading + "\n", export.Markdown);
        Assert.Equal(Headings.Length, export.Sections.Count);
        Assert.All(export.Sections, s => Assert.True(s.Ok, $"{s.Key}: {s.Error}"));
        Assert.Contains("Search Console is not connected", export.Markdown);

        Assert.Equal(System.Text.Encoding.UTF8.GetByteCount(export.Markdown), export.Bytes);
        Assert.True(export.Bytes < GetAnalyticsExportQueryHandler.MaxBytes);
        Assert.DoesNotContain("{SIZE}", export.Markdown);
        Assert.Contains("tokens", export.Markdown);
        Assert.Equal((Now, 28), (export.GeneratedAtUtc, export.Days));
        Assert.Equal(new DateTime(2026, 10, 26, 23, 0, 0, DateTimeKind.Utc), export.FromUtc); // 27 Oct, West Africa Time
        Assert.Equal(new DateTime(2026, 11, 23, 23, 0, 0, DateTimeKind.Utc), export.ToUtc);   // the end of 23 Nov
    }

    [Fact]
    public async Task Seeded_numbers_come_through_and_no_person_does()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        const string email = "zebedee.quartermaine@example.com";
        const string name = "Zebedee Quartermaine";
        var person = User.Create(name, email, "hash", Now.AddDays(-5));
        person.RecordCountry("NG");
        h.Db.Users.Add(person);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "Pro Monthly", 750_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        h.Db.SaveChanges();

        // A transcription, a link the worker refused in words that name them, a page their address got into, and an
        // unpaid checkout they explained in their own words.
        h.Db.TranscriptionJobs.Add(TranscriptionJob.Record("job-zebedee-1", person.Id, Now.AddDays(-3)));
        h.Db.TranscriptionLogs.Add(TranscriptionLog.Refuse(
            new TranscriptionLog.Request(TranscriptionLog.AccountOrigin, person.Id, "device-hash", "web", "link", "melody",
                LinkUrl: $"https://youtu.be/x?u={email}"),
            $"Could not read the link {email} sent", Now.AddDays(-2), "parse", "invalid_link"));
        h.Db.WebEvents.Add(WebEvent.TryCreate(WebEvent.Pageview, null, "/hymns/amazing-grace", null, null, "v1", "s1", person.Id, "mobile", Now.AddDays(-2))!);
        h.Db.WebEvents.Add(WebEvent.TryCreate(WebEvent.Pageview, null, $"/u/{email}", null, null, "v1", "s1", person.Id, "mobile", Now.AddDays(-2))!);
        var reference = $"NF_{Guid.NewGuid():N}";
        var tx = PaymentTransaction.Create(person.Id, plan.Id, PaymentProvider.Paystack, $"checkout:{reference}", reference, plan.AmountMinor, plan.Currency, Now.AddDays(-1));
        tx.AttachCheckout("ps_" + reference, "https://checkout.paystack.com/" + reference, null, Now.AddDays(-1));
        h.Db.PaymentTransactions.Add(tx);
        var exit = CheckoutExit.Record(tx.Id, person.Id, 40, Now.AddDays(-1));
        exit.Answer(CheckoutExitReason.SomethingElse, $"Call {name} on 0803 000 0000", Now.AddDays(-1));
        h.Db.CheckoutExits.Add(exit);
        h.Db.SaveChanges();

        var export = await Build(h, admin);
        var md = export.Markdown;

        Assert.All(export.Sections, s => Assert.True(s.Ok, $"{s.Key}: {s.Error}"));
        Assert.Contains("/hymns/amazing-grace", md);
        Assert.Contains("| Checkouts opened and not paid | 1 |", md);
        Assert.Contains("| SomethingElse | 1 | 0 |", md);
        Assert.Contains("| parse | invalid_link | 1 |", md);
        Assert.Contains("| NG |", md);

        foreach (var secret in new[] { email, "zebedee.quartermaine", name, "Zebedee", "Quartermaine", "0803 000 0000", "Ada Admin", "ada.admin@example.com",
                     person.Id.ToString(), person.Id.ToString("N"), admin.Id.ToString(), tx.Id.ToString(), reference, "device-hash" })
            Assert.DoesNotContain(secret, md, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(AnalyticsExportScrub.EmailMask, md);
    }

    [Fact]
    public async Task The_blog_section_lists_the_posts_the_blog_has_and_the_topics_waiting_but_no_archived_post()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        BlogPost Post(string slug, string title) => BlogPost.Create(slug,
            new BlogPostContent(title, null, "d", "body", [], null, null, null, null, null, [], null, null, "francis"),
            BlogPostSource.Manual, Now.AddDays(-30));
        var live = Post("la-based-minor-explained", "La-Based Minor in Tonic Solfa: The Choir Guide");
        live.Publish(Now.AddDays(-30));
        var gone = Post("an-old-post", "An Old Post Taken Down");
        gone.Publish(Now.AddDays(-30));
        gone.Archive(Now.AddDays(-1));
        h.Db.BlogPosts.AddRange(live, gone, Post("a-draft-post", "A Draft Still Waiting"));
        h.Db.BlogTopics.Add(BlogTopic.Create("hark-the-herald-angels-sing-for-choir", "hark the herald angels sing tonic solfa", "i", "a", [], 10, Now));
        await h.Db.SaveChangesAsync();

        var md = (await Build(h, admin)).Markdown;

        Assert.Contains("| /blog/la-based-minor-explained | La-Based Minor in Tonic Solfa: The Choir Guide | Published |", md);
        Assert.Contains("| /blog/a-draft-post | A Draft Still Waiting | Draft |", md);
        Assert.DoesNotContain("an-old-post", md);
        Assert.Contains("| /blog/hark-the-herald-angels-sing-for-choir | hark the herald angels sing tonic solfa |", md);
        Assert.Contains("Never suggest\n   a post the blog already has", md);
    }

    [Fact]
    public async Task A_section_that_fails_is_said_and_the_rest_are_built()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var sender = new PagesSender(h);
        sender.Failing.Add(typeof(GetTrafficQuery));

        var export = await Build(h, admin, sender);

        var traffic = Assert.Single(export.Sections, s => s.Key == "traffic");
        Assert.False(traffic.Ok);
        Assert.Equal("it could not be read just now", traffic.Error);
        Assert.Contains("## Website traffic\n\nNot available: it could not be read just now.", export.Markdown);
        Assert.DoesNotContain("secret_table", export.Markdown);
        Assert.Contains("1 not available", export.Markdown);
        Assert.All(export.Sections.Where(s => s.Key != "traffic"), s => Assert.True(s.Ok, s.Key));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(30)]
    [InlineData(365)]
    public async Task Only_7_28_or_90_days_are_allowed(int days)
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);

        var result = await Handler(h, admin, new PagesSender(h)).Handle(new GetAnalyticsExportQuery(days), default);

        Assert.True(result.IsFailure);
        Assert.Equal((ErrorType.Validation, "ANALYTICS_EXPORT_DAYS"), (result.Error.Type, result.Error.Code));
        Assert.Empty(h.Db.AdminAuditLogs);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(90)]
    public async Task Every_build_is_in_the_audit_log_with_its_window(int days)
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);

        var export = await Build(h, admin, days: days);

        var entry = Assert.Single(h.Db.AdminAuditLogs);
        Assert.Equal((AdminAuditAction.ExportAnalytics, admin.Id, (Guid?)null), (entry.Action, entry.ActorUserId, entry.TargetUserId));
        Assert.Contains($"the last {days} days", entry.Summary);
        Assert.Contains($"Window: the last {days} days", export.Markdown);
    }

    [Fact]
    public void The_scrub_masks_addresses_ids_and_tokens_and_leaves_slugs_alone()
    {
        var id = Guid.NewGuid();
        var text = AnalyticsExportScrub.Scrub(
            $"mail a.b+c@mail.example.org | {id} | {id:N} | /app/x/AbCdEf0123456789XyZ0123456 | /hymns/how-great-thou-art-2026 | /blog/tonic-solfa-for-beginners");

        Assert.Equal(
            $"mail {AnalyticsExportScrub.EmailMask} | {AnalyticsExportScrub.IdMask} | {AnalyticsExportScrub.IdMask} | /app/x/{AnalyticsExportScrub.TokenMask} | /hymns/how-great-thou-art-2026 | /blog/tonic-solfa-for-beginners",
            text);
    }
}
