using Microsoft.EntityFrameworkCore;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Practice;

/// <summary>The prize row: one per account and key for good, and gone with the account.</summary>
public class PracticePrizeTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    private static User Singer(TestHarness h)
    {
        var user = User.Create("Ada Singer", "ada@example.com", "hash", Now.AddDays(-60));
        h.Db.Users.Add(user);
        return user;
    }

    [Fact]
    public async Task A_prize_key_is_held_once_per_account()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        h.Db.PracticePrizes.Add(PracticePrize.Grant(user.Id, "streak-7", PracticePrizeKind.Transcription, 1, Now));
        await h.Db.SaveChangesAsync();

        h.Db.PracticePrizes.Add(PracticePrize.Grant(user.Id, "streak-7", PracticePrizeKind.Transcription, 1, Now));
        await Assert.ThrowsAsync<DbUpdateException>(() => h.Db.SaveChangesAsync());
    }

    [Fact]
    public async Task Prizes_go_with_the_account()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        h.Db.PracticePrizes.Add(PracticePrize.Grant(user.Id, "streak-30", PracticePrizeKind.ProDays, 7, Now));
        await h.Db.SaveChangesAsync();

        h.Db.Users.Remove(user);
        await h.Db.SaveChangesAsync();

        Assert.Empty(h.Db.PracticePrizes.AsNoTracking());
    }
}
