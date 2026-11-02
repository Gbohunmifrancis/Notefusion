using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Ads;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Web.Commands;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Ads;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Ads;

/// <summary>
/// Meta's Conversions API: a visit from a Meta ad is kept and tied to the account its browser signs in to, and only those
/// accounts' sign-up, checkouts and purchases are told to Meta, once each.
/// </summary>
public class MetaConversionsTests
{
    private static readonly DateTime Now = new(2026, 11, 2, 12, 0, 0, DateTimeKind.Utc);
    private const string Chrome = "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Mobile Safari/537.36";
    private static readonly MetaConversionsSettings On = new() { DatasetId = "123", AccessToken = "secret-token" };

    private sealed class FakeMeta : IMetaConversionsApi
    {
        public List<IReadOnlyList<MetaEvent>> Batches { get; } = [];
        public Result Answer { get; set; } = Result.Success();

        public Task<Result> SendAsync(IReadOnlyList<MetaEvent> events, CancellationToken ct)
        {
            Batches.Add(events);
            return Task.FromResult(Answer);
        }
    }

    private static User Signup(TestHarness h, string email, DateTime at)
    {
        var user = User.Create(email.Split('@')[0], email, h.Hasher.Hash("pw"), at);
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static Task Visit(TestHarness h, string visitor, Guid? user, string? fbclid, MetaConversionsSettings? settings = null)
        => new RecordWebEventsCommandHandler(h.Db, new StubCurrentUser(user), h.Clock, meta: settings ?? On)
            .Handle(new RecordWebEventsCommand(visitor, "s1",
                [new WebEventInput("pageview", null, "/tools/song-to-solfa", null, null, "mobile", null, Fbclid: fbclid)],
                UserAgent: Chrome), default);

    private static Task<MetaConversionsRun> Run(TestHarness h, FakeMeta meta, MetaConversionsSettings? settings = null)
        => new SendMetaConversionsCommandHandler(h.Db, h.Clock, settings ?? On, meta).Handle(new SendMetaConversionsCommand(), default);

    [Fact]
    public async Task A_visit_from_a_meta_ad_is_kept_and_tied_to_the_account_that_browser_signs_in_to()
    {
        using var h = new TestHarness(Now);
        await Visit(h, "v1", null, "IwAR0abc");
        await Visit(h, "v1", null, "IwAR0abc");   // the same click again is one
        await Visit(h, "v2", null, null);          // no ad: nothing kept

        var click = Assert.Single(h.Db.MetaAdClicks.AsNoTracking());
        Assert.Equal(("v1", $"fb.1.{new DateTimeOffset(Now).ToUnixTimeMilliseconds()}.IwAR0abc", Chrome), (click.VisitorId, click.Fbc, click.UserAgent));
        Assert.Null(click.UserId);

        h.Clock.UtcNow = Now.AddMinutes(5);
        var ada = Signup(h, "ada@example.com", h.Clock.UtcNow);
        await Visit(h, "v1", ada.Id, null);
        Assert.Equal(ada.Id, h.Db.MetaAdClicks.AsNoTracking().Single().UserId);
    }

    [Fact]
    public async Task Nothing_is_kept_or_sent_while_it_is_off()
    {
        using var h = new TestHarness(Now);
        var off = new MetaConversionsSettings();
        await Visit(h, "v1", null, "IwAR0abc", off);
        Assert.Empty(h.Db.MetaAdClicks);
        var meta = new FakeMeta();
        Assert.Equal(MetaConversionsRun.Off, await Run(h, meta, off));
        Assert.Empty(meta.Batches);
    }

    [Fact]
    public async Task The_sign_up_a_checkout_and_the_purchase_are_sent_once_each_and_nobody_else_is_ever_sent()
    {
        using var h = new TestHarness(Now);
        await Visit(h, "v1", null, "IwAR0abc");
        h.Clock.UtcNow = Now.AddMinutes(10);
        var ada = Signup(h, "Ada@Example.com", h.Clock.UtcNow);
        await Visit(h, "v1", ada.Id, null);
        var bola = Signup(h, "bola@example.com", h.Clock.UtcNow);   // came from no ad

        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly", "Pro Monthly", 999, "USD", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        h.Clock.UtcNow = Now.AddHours(1);
        var paid = PaymentTransaction.Create(ada.Id, plan.Id, PaymentProvider.Bachs, "idem-1", "ref-1", 999, "USD", h.Clock.UtcNow);
        paid.AttachCheckout(null, "https://pay.example/1", null, h.Clock.UtcNow);
        paid.MarkVerified("p-1", null, h.Clock.UtcNow);
        paid.MarkCompleted(h.Clock.UtcNow);
        var theirs = PaymentTransaction.Create(bola.Id, plan.Id, PaymentProvider.Bachs, "idem-2", "ref-2", 999, "USD", h.Clock.UtcNow);
        h.Db.PaymentTransactions.AddRange(paid, theirs);
        h.Db.SaveChanges();

        var meta = new FakeMeta();
        var run = await Run(h, meta);

        Assert.Equal((3, 3, 0), (run.Staged, run.Sent, run.Failed));
        var batch = Assert.Single(meta.Batches);
        Assert.Equal(["CompleteRegistration", "InitiateCheckout", "Purchase"], batch.Select(e => e.EventName));
        var purchase = batch.Single(e => e.EventName == "Purchase");
        Assert.Equal((9.99m, "USD", "Pro Monthly"), (purchase.Value, purchase.Currency, purchase.ContentName));
        Assert.Equal(MetaConversionRules.Hash("ada@example.com"), purchase.User.EmailHash);   // trimmed and lowercased first
        Assert.Equal(MetaConversionRules.Hash(ada.Id.ToString()), purchase.User.ExternalIdHash);
        Assert.StartsWith("fb.1.", purchase.User.Fbc);
        Assert.Equal(Chrome, purchase.User.UserAgent);
        Assert.Equal(64, purchase.User.EmailHash.Length);
        Assert.DoesNotContain(h.Db.MetaConversions, m => m.UserId == bola.Id);

        // Once each: the next run has nothing new.
        var again = await Run(h, meta);
        Assert.Equal((0, 0), (again.Staged, again.Sent));
        Assert.Single(meta.Batches);
    }

    [Fact]
    public async Task A_sign_up_long_after_the_click_is_not_the_ad_s()
    {
        using var h = new TestHarness(Now.AddDays(-20));
        await Visit(h, "v1", null, "IwAR0abc");
        h.Clock.UtcNow = Now;
        var ada = Signup(h, "ada@example.com", Now);
        h.Db.MetaAdClicks.Single().LinkTo(ada.Id);   // tied by hand: the window for linking has passed too
        h.Db.SaveChanges();

        await Run(h, new FakeMeta());

        Assert.Empty(h.Db.MetaConversions);
    }

    [Fact]
    public async Task A_refusal_is_tried_again_up_to_three_times_and_an_open_breaker_spends_no_try()
    {
        using var h = new TestHarness(Now);
        await Visit(h, "v1", null, "IwAR0abc");
        var ada = Signup(h, "ada@example.com", Now.AddMinutes(1));
        await Visit(h, "v1", ada.Id, null);
        var meta = new FakeMeta { Answer = ProviderErrors.Unavailable };

        await Run(h, meta);
        Assert.Equal(0, h.Db.MetaConversions.AsNoTracking().Single().Attempts);

        meta.Answer = Error.Failure("META_REFUSED", "Invalid parameter");
        for (var i = 0; i < 4; i++)
            await Run(h, meta);
        var row = h.Db.MetaConversions.AsNoTracking().Single();
        Assert.Equal((3, "Invalid parameter", (DateTime?)null), (row.Attempts, row.Error, row.SentAtUtc));
        Assert.Equal(1 + 3, meta.Batches.Count);   // the breaker's, then three tries, then no more
    }

    [Fact]
    public async Task Clicks_are_deleted_after_28_days_user_agent_and_all()
    {
        using var h = new TestHarness(Now.AddDays(-30));
        await Visit(h, "v1", null, "IwAR0old");
        h.Clock.UtcNow = Now;
        await Visit(h, "v2", null, "IwAR0new");

        var run = await Run(h, new FakeMeta());

        Assert.Equal(1, run.Purged);
        Assert.Equal("v2", h.Db.MetaAdClicks.AsNoTracking().Single().VisitorId);
    }

    [Fact]
    public void The_request_is_what_meta_takes()
    {
        var user = new MetaUserData("e", "x", "fb.1.1.abc", Chrome, "c");
        var body = MetaConversionsClient.Body(
            [new MetaEvent("Purchase", Now, "id1", "https://notefusion.studio/app", user, 9.99m, "USD", "Pro Monthly")],
            new MetaConversionsSettings { DatasetId = "1", AccessToken = "t", TestEventCode = "TEST1" });

        var e = body["data"]![0]!;
        Assert.Equal("Purchase", (string)e["event_name"]!);
        Assert.Equal(new DateTimeOffset(Now).ToUnixTimeSeconds(), (long)e["event_time"]!);
        Assert.Equal("website", (string)e["action_source"]!);
        Assert.Equal("e", (string)e["user_data"]!["em"]![0]!);
        Assert.Equal("fb.1.1.abc", (string)e["user_data"]!["fbc"]!);
        Assert.Equal(Chrome, (string)e["user_data"]!["client_user_agent"]!);
        Assert.Equal(9.99m, (decimal)e["custom_data"]!["value"]!);
        Assert.Equal("TEST1", (string)body["test_event_code"]!);
    }
}
