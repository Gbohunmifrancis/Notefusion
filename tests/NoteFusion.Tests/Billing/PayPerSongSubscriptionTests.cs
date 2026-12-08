using NoteFusion.Application.Ads;
using NoteFusion.Application.Billing.Dtos;
using NoteFusion.Application.Billing.Queries;
using NoteFusion.Application.Common;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Billing;

/// <summary>
/// What <c>GET /api/billing/subscription</c> tells the clients about pay per song: the free take, the song credits, the
/// locked takes left today, and the old fields as a shipped app reads them. Switch off, it answers as it always did.
/// </summary>
public class PayPerSongSubscriptionTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
    private static readonly PricingSettings On = new() { PayPerSong = true };

    [Fact]
    public async Task Fresh_account_has_its_free_take_and_no_credits()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);

        var dto = await Mine(h, user, On);

        Assert.True(dto.PayPerSong);
        Assert.True(dto.FreeTakeAvailable);
        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), dto.FreeTakeResetsAtUtc);
        Assert.Equal(30, dto.FreeTakeSeconds);
        Assert.Equal(0, dto.SongCredits);
        Assert.Equal(3, dto.LockedTakesLeftToday);
    }

    [Fact]
    public async Task After_the_free_take_it_says_when_it_returns()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        AddJob(h, user, "free", SongAccess.FreePart, Now.AddMinutes(-5), settle: false);

        var dto = await Mine(h, user, On);

        Assert.False(dto.FreeTakeAvailable);
        Assert.Equal(FreeTier.NextMonth(Now), dto.FreeTakeResetsAtUtc);
        Assert.Equal(3, dto.LockedTakesLeftToday);
    }

    [Fact]
    public async Task Credits_and_locked_takes_left_are_counted()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        Buy(h, user, songs: 5);
        AddJob(h, user, "l1", SongAccess.Locked, Now.AddHours(-2));
        AddJob(h, user, "l2", SongAccess.Locked, Now.AddHours(-1));
        AddJob(h, user, "old", SongAccess.Locked, Now.AddDays(-2)); // a day old: no longer counts

        var dto = await Mine(h, user, On);

        Assert.Equal(5, dto.SongCredits);
        Assert.Equal(1, dto.LockedTakesLeftToday);
    }

    [Fact]
    public async Task Old_fields_still_answer_sensibly()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        Buy(h, user, songs: 5);

        var fresh = await Mine(h, user, On);
        Assert.Equal(1, fresh.FreeTranscriptionsRemaining);
        Assert.Equal(1, fresh.FreeTranscriptionsPerWeek);
        Assert.Equal(fresh.FreeTakeResetsAtUtc, fresh.FreeResetsAtUtc);
        Assert.Equal(5, fresh.BoughtTranscriptionsRemaining);
        Assert.Equal(5, fresh.BoughtTranscriptionsTotal);
        Assert.Equal(0, fresh.FreeTrialRemaining);
        Assert.Equal(6, fresh.TrialGenerationsRemaining);
        Assert.Equal(6, fresh.TrialGenerationsTotal);

        AddJob(h, user, "free", SongAccess.FreePart, Now.AddMinutes(-5), settle: false);
        var spent = await Mine(h, user, On);
        Assert.Equal(0, spent.FreeTranscriptionsRemaining);
        Assert.Equal(5, spent.TrialGenerationsRemaining);
    }

    [Fact]
    public async Task Switch_off_answers_as_today()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        Buy(h, user, songs: 5);

        var off = await Mine(h, user, new PricingSettings());
        var none = await Mine(h, user, null);

        Assert.Equal(off, none);
        Assert.False(off.PayPerSong);
        Assert.False(off.FreeTakeAvailable);
        Assert.Null(off.FreeTakeResetsAtUtc);
        Assert.Equal(0, off.SongCredits);
        Assert.Equal(0, off.LockedTakesLeftToday);
        // Today's weekly free one and the trial, with the five bought songs counted as bought transcriptions.
        Assert.Equal(1, off.FreeTrialRemaining);
        Assert.Equal(FreeTier.NextReset(Now), off.FreeResetsAtUtc);
        Assert.Equal(FreeTier.TrialGenerationsFor("NG"), off.FreeTranscriptionsPerWeek);
        Assert.Equal(5, off.BoughtTranscriptionsRemaining);
        Assert.Equal(off.FreeTrialRemaining + off.FreeTranscriptionsRemaining + 5, off.TrialGenerationsRemaining);
    }

    [Fact]
    public async Task Pro_is_not_metered_and_keeps_its_fields()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_usd", "NoteFusion Pro", 999, "USD", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        h.Db.Subscriptions.Add(Subscription.Start(user.Id, plan.Id, PaymentProvider.Paystack, Now.AddDays(-3), Now.AddDays(27), "prov-sub-1", Now.AddDays(-3)));
        h.Db.SaveChanges();

        var off = await Mine(h, user, new PricingSettings());
        var pro = await Mine(h, user, On);

        Assert.True(pro.IsActive);
        Assert.True(pro.PayPerSong);
        Assert.False(pro.FreeTakeAvailable);
        Assert.Null(pro.FreeTakeResetsAtUtc);
        Assert.Equal(0, pro.SongCredits);
        Assert.Equal(PayPerSong.LockedPerDay, pro.LockedTakesLeftToday);
        Assert.Equal(off with { PayPerSong = true, LockedTakesLeftToday = PayPerSong.LockedPerDay }, pro);
    }

    [Fact]
    public async Task Trial_is_over_for_ads_while_the_switch_is_on()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        var ads = new AdsSettings { Enabled = true, AndroidBannerUnitId = "ca-app-pub-1/2" };

        var off = await Mine(h, user, new PricingSettings(), ads);
        var on = await Mine(h, user, On, ads);

        // Today an unused trial keeps ads away; under pay per song there is no trial, so a free account is shown them.
        Assert.False(off.ShowAds);
        Assert.Null(off.AdBannerUnitId);
        Assert.True(on.ShowAds);
        Assert.Equal("ca-app-pub-1/2", on.AdBannerUnitId);
    }

    private static async Task<SubscriptionDto> Mine(TestHarness h, User user, PricingSettings? pricing, AdsSettings? ads = null)
    {
        var read = await new GetMySubscriptionQueryHandler(h.Db, new StubCurrentUser(user.Id), h.Clock,
                new StubDeviceFingerprint(StubDeviceFingerprint.OwnPhone(user.Id)), ads: ads, pricing: pricing)
            .Handle(new GetMySubscriptionQuery(), default);
        Assert.True(read.IsSuccess);
        return read.Value;
    }

    private static User SeedUser(TestHarness h)
    {
        var user = User.Create("Ada Singer", "ada@example.com", "hash", Now.AddDays(-30));
        user.RecordCountry("NG");
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static void AddJob(TestHarness h, User user, string jobId, SongAccess access, DateTime at, bool settle = true)
    {
        var job = TranscriptionJob.Record(jobId, user.Id, at, StubDeviceFingerprint.OwnPhone(user.Id));
        job.StampAccess(access);
        if (settle)
            job.Settle("{}", at.AddMinutes(1));
        h.Db.TranscriptionJobs.Add(job);
        h.Db.SaveChanges();
    }

    private static void Buy(TestHarness h, User user, int songs)
    {
        var plan = Plan.Create(Guid.NewGuid(), $"songs_{Guid.NewGuid():N}", $"{songs} songs", 150_000, "NGN", BillingInterval.Single, songs: songs);
        h.Db.Plans.Add(plan);
        var reference = $"NF_{Guid.NewGuid():N}";
        var tx = PaymentTransaction.Create(user.Id, plan.Id, PaymentProvider.Paystack, $"checkout:{reference}", reference, 150_000, "NGN", Now.AddMinutes(-2));
        h.Db.PaymentTransactions.Add(tx);
        h.Db.LedgerEntries.Add(LedgerEntry.Create(
            user.Id, tx.Id, LedgerDirection.Credit, LedgerEntryReason.TranscriptionPurchase, 150_000, "NGN", plan.Name, Now.AddMinutes(-2)));
        h.Db.SaveChanges();
    }
}
