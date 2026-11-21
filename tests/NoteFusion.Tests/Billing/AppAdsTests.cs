using NoteFusion.Application.Ads;
using NoteFusion.Application.Billing.Dtos;
using NoteFusion.Application.Billing.Queries;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Billing;

/// <summary>
/// Who the phone shows banner ads to (<see cref="AppAds"/>): every free account after its trial, a past buyer or lapsed
/// member included, not an admin or a team account, while ads are on and a banner unit is set; nobody else. The test
/// half (<see cref="AppAds.InTestGroup"/>) no longer decides; it is kept for the Growth report's history.
/// </summary>
public class AppAdsTests
{
    private static readonly DateTime Now = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);
    private const string Unit = "ca-app-pub-9689970545592081/1234567890";

    private static AdsSettings On(int share = 100) => new() { Enabled = true, SharePercent = share, AndroidBannerUnitId = Unit };

    [Fact]
    public void The_test_group_is_a_fixed_half_by_account()
    {
        var ids = Enumerable.Range(0, 2000).Select(_ => Guid.NewGuid()).ToList();
        var shown = ids.Count(id => AppAds.InTestGroup(id, 50));
        Assert.InRange(shown, 900, 1100);
        Assert.All(ids.Take(50), id => Assert.Equal(AppAds.InTestGroup(id, 50), AppAds.InTestGroup(id, 50)));
        Assert.DoesNotContain(ids, id => AppAds.InTestGroup(id, 0));
        Assert.All(ids, id => Assert.True(AppAds.InTestGroup(id, 100)));
    }

    [Fact]
    public async Task A_free_account_after_its_trial_is_shown_banners()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        TrialFixtures.SpendTrial(h, user.Id);

        var sub = await Read(h, user, On());

        Assert.True(sub.ShowAds);
        Assert.Equal(Unit, sub.AdBannerUnitId);
    }

    [Fact]
    public async Task No_ads_during_the_trial_when_switched_off_or_without_a_unit()
    {
        using var h = new TestHarness(Now);
        var inTrial = Seed(h, "trial@example.com");
        Assert.False((await Read(h, inTrial, On())).ShowAds);

        var spent = Seed(h, "spent@example.com");
        TrialFixtures.SpendTrial(h, spent.Id);
        var off = await Read(h, spent, new AdsSettings { Enabled = false, SharePercent = 100, AndroidBannerUnitId = Unit });
        Assert.False(off.ShowAds);
        Assert.Null(off.AdBannerUnitId);
        Assert.False((await Read(h, spent, new AdsSettings { Enabled = true, SharePercent = 100 })).ShowAds);
    }

    [Fact]
    public async Task Each_placement_has_its_own_unit_or_the_banner_unit_and_native_only_its_own()
    {
        using var h = new TestHarness(Now);
        var spent = Seed(h);
        TrialFixtures.SpendTrial(h, spent.Id);

        var shared = await Read(h, spent, On());
        Assert.Equal((Unit, Unit), (shared.AdTabBannerUnitId, shared.AdHymnBannerUnitId));
        Assert.Null(shared.AdNativeUnitId);

        var own = await Read(h, spent, new AdsSettings
        {
            Enabled = true, AndroidBannerUnitId = Unit, AndroidTabBannerUnitId = " tab ", AndroidHymnBannerUnitId = "hymn",
            AndroidNativeUnitId = "native",
        });
        Assert.Equal(("tab", "hymn", "native"), (own.AdTabBannerUnitId, own.AdHymnBannerUnitId, own.AdNativeUnitId));

        var trial = Seed(h, "trial@example.com"); // its trial unspent: no ads, so no units
        var none = await Read(h, trial, new AdsSettings { Enabled = true, AndroidBannerUnitId = Unit, AndroidNativeUnitId = "native" });
        Assert.Null(none.AdTabBannerUnitId);
        Assert.Null(none.AdNativeUnitId);
    }

    [Fact]
    public async Task The_test_half_no_longer_decides()
    {
        using var h = new TestHarness(Now);
        var spent = Seed(h);
        TrialFixtures.SpendTrial(h, spent.Id);

        Assert.True((await Read(h, spent, On(share: 0))).ShowAds);
    }

    [Fact]
    public async Task A_past_song_buyer_and_a_lapsed_member_are_free_accounts_and_shown_ads()
    {
        using var h = new TestHarness(Now);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "NoteFusion Pro (Monthly)", 750_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);

        var lapsed = Seed(h, "lapsed@example.com");
        TrialFixtures.SpendTrial(h, lapsed.Id);
        h.Db.Subscriptions.Add(Subscription.Start(lapsed.Id, plan.Id, PaymentProvider.Paystack, Now.AddDays(-60), Now.AddDays(-30), null, Now.AddDays(-60)));

        var buyer = Seed(h, "buyer@example.com");
        TrialFixtures.SpendTrial(h, buyer.Id);
        var tx = PaymentTransaction.Create(buyer.Id, Guid.NewGuid(), PaymentProvider.Paystack, "checkout:x", "NF_x", 300_000, "NGN", Now.AddDays(-2));
        h.Db.PaymentTransactions.Add(tx);
        h.Db.LedgerEntries.Add(LedgerEntry.Create(buyer.Id, tx.Id, LedgerDirection.Credit, LedgerEntryReason.TranscriptionPurchase, 300_000, "NGN", "One song", Now.AddDays(-2)));
        h.Db.SaveChanges();

        foreach (var user in new[] { lapsed, buyer })
            Assert.True((await Read(h, user, On())).ShowAds, user.Email);
    }

    [Fact]
    public async Task No_ads_for_Pro_or_an_admin_but_a_team_or_test_account_sees_them()
    {
        using var h = new TestHarness(Now);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "NoteFusion Pro (Monthly)", 750_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);

        var pro = Seed(h, "pro@example.com");
        TrialFixtures.SpendTrial(h, pro.Id);
        h.Db.Subscriptions.Add(Subscription.Start(pro.Id, plan.Id, PaymentProvider.Paystack, Now.AddDays(-1), Now.AddDays(29), null, Now.AddDays(-1)));

        var admin = Seed(h, "admin@example.com");
        TrialFixtures.SpendTrial(h, admin.Id);
        admin.PromoteToAdmin();

        var team = Seed(h, "team@example.com");
        TrialFixtures.SpendTrial(h, team.Id);
        team.SetInternal(true);
        h.Db.SaveChanges();

        foreach (var user in new[] { pro, admin })
            Assert.False((await Read(h, user, On())).ShowAds, user.Email);
        Assert.True((await Read(h, team, On())).ShowAds);
    }

    private static User Seed(TestHarness h, string email = "free@example.com")
    {
        var user = User.Create("Free User", email, h.Hasher.Hash("password123"), Now.AddDays(-90));
        user.RecordCountry("NG");
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static async Task<SubscriptionDto> Read(TestHarness h, User user, AdsSettings ads)
    {
        var result = await new GetMySubscriptionQueryHandler(
                h.Db, new StubCurrentUser(user.Id), h.Clock, new StubDeviceFingerprint(StubDeviceFingerprint.OwnPhone(user.Id)),
                new StubClientIpAddress(null), ads)
            .Handle(new GetMySubscriptionQuery(), CancellationToken.None);
        Assert.True(result.IsSuccess);
        return result.Value;
    }
}
