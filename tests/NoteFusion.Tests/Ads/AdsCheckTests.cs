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

    private static User Seed(TestHarness h, string email)
    {
        var user = User.Create("Ada Obi", email, h.Hasher.Hash("password123"), Now.AddDays(-10));
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }
}
