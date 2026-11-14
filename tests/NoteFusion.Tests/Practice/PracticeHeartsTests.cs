using NoteFusion.Application.Practice;
using NoteFusion.Application.Practice.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Practice;

/// <summary>
/// The hearts a free singer practises with, replayed from the takes that spent one and the ads that gave one back:
/// five at most, one back every four hours from the moment the count first dropped, an ad's heart never moving that
/// clock, none spent in the account's first week or on Pro.
/// </summary>
public class PracticeHeartsTests
{
    private static readonly DateTime Created = new(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime T = Created.AddDays(10);

    private static HeartsDto Read(DateTime now, DateTime[]? losses = null, DateTime[]? ads = null, int xpAds = 0, bool unlimited = false)
        => PracticeHearts.Read(losses ?? [], ads ?? [], xpAds, now, unlimited, Created);

    [Fact]
    public void No_losses_is_full_with_no_clock()
    {
        var h = Read(T);

        Assert.Equal((5, 5), (h.Hearts, h.Max));
        Assert.Null(h.NextHeartAtUtc);
        Assert.False(h.Unlimited);
    }

    [Fact]
    public void One_loss_comes_back_four_hours_later()
    {
        var after = Read(T.AddMinutes(1), losses: [T]);
        Assert.Equal(4, after.Hearts);
        Assert.Equal(T.AddHours(4), after.NextHeartAtUtc);

        var back = Read(T.AddHours(4), losses: [T]);
        Assert.Equal(5, back.Hearts);
        Assert.Null(back.NextHeartAtUtc);
    }

    [Fact]
    public void A_second_loss_does_not_restart_the_clock()
    {
        var losses = new[] { T, T.AddHours(2) };

        var now = Read(T.AddHours(3), losses);
        Assert.Equal(3, now.Hearts);
        Assert.Equal(T.AddHours(4), now.NextHeartAtUtc);

        var later = Read(T.AddHours(4), losses);
        Assert.Equal(4, later.Hearts);
        Assert.Equal(T.AddHours(8), later.NextHeartAtUtc);
    }

    [Fact]
    public void Six_losses_in_a_row_leave_none_never_fewer()
    {
        var losses = Enumerable.Range(0, 6).Select(i => T.AddMinutes(i)).ToArray();

        var h = Read(T.AddMinutes(10), losses);

        Assert.Equal(0, h.Hearts);
        Assert.Equal(T.AddHours(4), h.NextHeartAtUtc);
    }

    [Fact]
    public void An_ad_gives_a_heart_back_and_never_past_five()
    {
        var back = Read(T.AddHours(2), losses: [T], ads: [T.AddHours(1)]);
        Assert.Equal(5, back.Hearts);
        Assert.Null(back.NextHeartAtUtc);

        var full = Read(T.AddHours(2), ads: [T.AddHours(1)]);
        Assert.Equal(5, full.Hearts);
        Assert.Null(full.NextHeartAtUtc);
    }

    [Fact]
    public void An_ad_heart_does_not_move_the_clock()
    {
        var h = Read(T.AddHours(3), losses: [T, T.AddHours(1)], ads: [T.AddHours(2)]);

        Assert.Equal(4, h.Hearts);
        Assert.Equal(T.AddHours(4), h.NextHeartAtUtc);
    }

    [Fact]
    public void Ads_left_are_counted_over_the_last_24_hours_and_never_below_zero()
    {
        var now = T.AddDays(1);
        var ads = new[] { T.AddHours(-1), T.AddHours(1), T.AddHours(2), T.AddHours(3) }; // the first is over a day old

        var h = Read(now, ads: ads, xpAds: 2);

        Assert.Equal(PracticeRules.HeartAdsPerDay - 3, h.HeartAdsLeft);
        Assert.Equal(PracticeRules.DoubleXpAdsPerDay - 2, h.DoubleXpAdsLeft);

        var many = Enumerable.Range(0, 12).Select(i => now.AddMinutes(-i - 1)).ToArray();
        var spent = Read(now, ads: many, xpAds: 7);
        Assert.Equal((0, 0), (spent.HeartAdsLeft, spent.DoubleXpAdsLeft));
    }

    [Fact]
    public void Unlimited_is_full_with_no_clock()
    {
        var h = Read(T.AddMinutes(10), losses: [T, T.AddMinutes(1)], unlimited: true);

        Assert.Equal((5, 5, true), (h.Hearts, h.Max, h.Unlimited));
        Assert.Null(h.NextHeartAtUtc);
    }

    [Fact]
    public void The_first_week_is_told_until_it_ends()
    {
        Assert.Equal(Created.AddDays(7), Read(Created.AddDays(3)).FirstWeekUntilUtc);
        Assert.Null(Read(Created.AddDays(7)).FirstWeekUntilUtc);
        Assert.Null(Read(Created.AddDays(9)).FirstWeekUntilUtc);
    }

    [Fact]
    public void The_rules_are_the_owners_numbers()
    {
        Assert.Equal(5, PracticeRules.MaxHearts);
        Assert.Equal(50, PracticeRules.HeartLossBelow);
        Assert.Equal(4, PracticeRules.HeartRefillHours);
        Assert.Equal(10, PracticeRules.HeartAdsPerDay);
        Assert.Equal(5, PracticeRules.DoubleXpAdsPerDay);
        Assert.Equal(7, PracticeRules.FirstWeekDays);
        Assert.Equal(40, PracticeRules.MarkedTakesPerDay);
    }

    [Fact]
    public void A_take_under_50_costs_a_heart_from_the_eighth_day_on_a_free_account()
    {
        var day8 = Created.AddDays(7);

        Assert.True(PracticeHearts.Costs(PracticeKind.Drill, 49, pro: false, day8, Created));
        Assert.False(PracticeHearts.Costs(PracticeKind.Drill, 50, pro: false, day8, Created));
        Assert.False(PracticeHearts.Costs(PracticeKind.Drill, 10, pro: false, day8.AddMinutes(-1), Created));
        Assert.False(PracticeHearts.Costs(PracticeKind.Drill, 10, pro: true, day8, Created));
        Assert.False(PracticeHearts.Costs(PracticeKind.Game, 10, pro: false, day8, Created));
        Assert.False(PracticeHearts.Costs(PracticeKind.Part, 10, pro: false, day8, Created));
        Assert.True(PracticeHearts.Costs(PracticeKind.Scale, 10, pro: false, day8, Created));
    }

    [Fact]
    public async Task ReadAsync_reads_the_spent_takes_and_the_granted_ads_of_the_account_alone()
    {
        var now = T.AddHours(3);
        using var h = new TestHarness(now);
        var user = User.Create("Chorister", "soprano@example.com", h.Hasher.Hash("password123"), Created);
        var other = User.Create("Other", "alto@example.com", h.Hasher.Hash("password123"), Created);
        h.Db.Users.AddRange(user, other);

        PracticeSession Take(User u, DateTime at, bool spent)
        {
            var s = PracticeSession.Record(u.Id, PracticeKind.Drill, 30, 1, 0, 2, 0, 3, at, DateOnly.FromDateTime(at), "d");
            if (spent)
                s.MarkHeartSpent();
            return s;
        }

        h.Db.PracticeSessions.AddRange(
            Take(user, T, spent: true),
            Take(user, T.AddHours(1), spent: true),
            Take(user, T.AddHours(1.5), spent: false), // in the first week, or on Pro: not a loss
            Take(other, T, spent: true));
        h.Db.RewardedAdGrants.AddRange(
            RewardedAdGrant.Record(user.Id, "tx-1", PracticeHearts.HeartsTarget, granted: true, T.AddHours(2)),
            RewardedAdGrant.Record(user.Id, "tx-2", PracticeHearts.HeartsTarget, granted: false, T.AddHours(2.5)),
            RewardedAdGrant.Record(user.Id, "tx-3", "xp:" + Guid.NewGuid(), granted: true, T.AddHours(2)),
            RewardedAdGrant.Record(user.Id, "tx-4", "xp:" + Guid.NewGuid(), granted: true, T.AddDays(-2)),
            RewardedAdGrant.Record(user.Id, "tx-5", "sheet:" + Guid.NewGuid(), granted: true, T.AddHours(2)),
            RewardedAdGrant.Record(other.Id, "tx-6", PracticeHearts.HeartsTarget, granted: true, T.AddHours(2)));
        await h.Db.SaveChangesAsync();

        var hearts = await PracticeHearts.ReadAsync(h.Db, user.Id, pro: false, Created, now, default);

        Assert.Equal(4, hearts.Hearts);
        Assert.Equal(T.AddHours(4), hearts.NextHeartAtUtc);
        Assert.Equal(PracticeRules.HeartAdsPerDay - 1, hearts.HeartAdsLeft);
        Assert.Equal(PracticeRules.DoubleXpAdsPerDay - 1, hearts.DoubleXpAdsLeft);

        var pro = await PracticeHearts.ReadAsync(h.Db, user.Id, pro: true, Created, now, default);
        Assert.Equal((5, true), (pro.Hearts, pro.Unlimited));
    }
}
