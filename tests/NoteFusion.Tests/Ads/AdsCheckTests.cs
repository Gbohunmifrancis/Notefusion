using NoteFusion.Application.Ads;
using NoteFusion.Core.Entities;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Ads;

/// <summary>The phone admin's Ad check (<see cref="GetAdsCheckQuery"/>): the server's ad settings and the ads phones showed.</summary>
public class AdsCheckTests
{
    private static readonly DateTime Now = new(2026, 11, 21, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task It_says_the_settings_and_counts_the_ads_shown_by_format()
    {
        using var h = new TestHarness(Now);
        var a = Seed(h, "a@example.com");
        var b = Seed(h, "b@example.com");
        h.Db.AppEvents.Add(AppEvent.TryCreate(a.Id, "ad_impression", "format=banner;where=record", Now.AddHours(-2), null, 74, Now)!);
        h.Db.AppEvents.Add(AppEvent.TryCreate(a.Id, "ad_impression", "format=banner;where=link", Now.AddDays(-3), null, 74, Now)!);
        h.Db.AppEvents.Add(AppEvent.TryCreate(b.Id, "ad_impression", "format=rewarded", Now.AddHours(-1), null, 74, Now)!);
        h.Db.AppEvents.Add(AppEvent.TryCreate(b.Id, "ad_impression", "format=banner", Now.AddDays(-9), null, 74, Now)!);
        h.Db.AppEvents.Add(AppEvent.TryCreate(b.Id, "screen_view", "format=banner", Now.AddHours(-1), null, 74, Now)!);
        await h.Db.SaveChangesAsync();

        var settings = new AdsSettings { Enabled = true, AndroidBannerUnitId = " ca-app-pub-1/2 ", AndroidRewardedUnitId = "" };
        var check = (await new GetAdsCheckQueryHandler(h.Db, h.Clock, settings).Handle(new GetAdsCheckQuery(), default)).Value;

        Assert.True(check.Enabled);
        Assert.Equal("ca-app-pub-1/2", check.BannerUnitId);
        Assert.Null(check.RewardedUnitId);
        Assert.Equal(2, check.AccountsShownLast7Days);
        var banner = check.Impressions.Single(i => i.Format == "banner");
        Assert.Equal((1, 2), (banner.Last24Hours, banner.Last7Days));
        var rewarded = check.Impressions.Single(i => i.Format == "rewarded");
        Assert.Equal((1, 1), (rewarded.Last24Hours, rewarded.Last7Days));
    }

    [Fact]
    public async Task An_account_named_says_whether_it_is_shown_ads_and_why_not()
    {
        using var h = new TestHarness(Now);
        var free = Seed(h, "free@example.com");
        h.Db.AppEvents.Add(AppEvent.TryCreate(free.Id, "rewarded_ad_tap", "target=job:1", Now.AddHours(-1), null, 74, Now)!);
        h.Db.AppEvents.Add(AppEvent.TryCreate(free.Id, "screen_view", null, Now.AddMinutes(-5), null, 74, Now)!);
        await h.Db.SaveChangesAsync();
        var on = new AdsSettings { Enabled = true, AndroidBannerUnitId = "ca-app-pub-1/2" };

        var check = (await new GetAdsCheckQueryHandler(h.Db, h.Clock, on).Handle(new GetAdsCheckQuery(" Free@Example.com "), default)).Value;
        var account = check.Account!;
        Assert.True(account.ShownAds);
        Assert.Empty(account.Reasons);
        Assert.Equal(74, account.AppBuild);
        Assert.Equal(1, account.AdEventsLast7Days);

        var off = new AdsSettings { Enabled = false };
        var why = (await new GetAdsCheckQueryHandler(h.Db, h.Clock, off).Handle(new GetAdsCheckQuery("free@example.com"), default)).Value.Account!;
        Assert.False(why.ShownAds);
        Assert.Contains(why.Reasons, r => r.Contains("switched off"));
        Assert.Contains(why.Reasons, r => r.Contains("No banner unit"));

        Assert.Null((await new GetAdsCheckQueryHandler(h.Db, h.Clock, on).Handle(new GetAdsCheckQuery("nobody@example.com"), default)).Value.Account);
    }

    private static User Seed(TestHarness h, string email)
    {
        var user = User.Create("Ada Obi", email, h.Hasher.Hash("password123"), Now.AddDays(-10));
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }
}
