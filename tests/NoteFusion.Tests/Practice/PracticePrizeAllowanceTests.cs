using NoteFusion.Application.Common;
using NoteFusion.Application.Practice.Prizes;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Practice;

/// <summary>A prize transcription is a bought one: counted by every allowance, never refunded, never a ledger entry.</summary>
public sealed class PracticePrizeAllowanceTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    private static User Singer(TestHarness h)
    {
        var user = User.Create("Ada Singer", "ada@example.com", "hash", Now.AddDays(-90));
        h.MarkEmailVerified(user);
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static void Prize(TestHarness h, User user, string key, DateTime at)
    {
        h.Db.PracticePrizes.Add(PracticePrize.Grant(user.Id, key, PracticePrizeKind.Transcription, 1, at));
        h.Db.SaveChanges();
    }

    private static PaymentTransaction Buy(TestHarness h, User user, DateTime at)
    {
        var reference = $"NF_{Guid.NewGuid():N}";
        var tx = PaymentTransaction.Create(user.Id, Guid.NewGuid(), PaymentProvider.Paystack, $"checkout:{reference}", reference, 150_000, "NGN", at);
        h.Db.PaymentTransactions.Add(tx);
        h.Db.LedgerEntries.Add(LedgerEntry.Create(
            user.Id, tx.Id, LedgerDirection.Credit, LedgerEntryReason.TranscriptionPurchase, 150_000, "NGN", "One song", at));
        h.Db.SaveChanges();
        return tx;
    }

    [Fact]
    public async Task A_prize_transcription_adds_one_bought()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        Assert.Equal(0, (await TrialUsage.ReadAsync(h.Db, user.Id, "dev", "NG", Now)).Bought);

        Prize(h, user, "streak-7", Now.AddHours(-1));

        Assert.Equal(1, (await TrialUsage.ReadAsync(h.Db, user.Id, "dev", "NG", Now)).Bought);
    }

    [Fact]
    public async Task A_prize_transcription_is_a_song_credit_under_pay_per_song()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        Prize(h, user, "streak-7", Now.AddHours(-1));

        var credits = await TrialUsage.CountSongCreditsAsync(h.Db, user.Id, Now);

        Assert.Equal(1, credits.Remaining);
    }

    [Fact]
    public async Task A_refunded_purchase_never_takes_a_prize()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        var tx = Buy(h, user, Now.AddHours(-3));
        Prize(h, user, "streak-7", Now.AddHours(-2));
        h.Db.LedgerEntries.Add(LedgerEntry.Create(
            user.Id, tx.Id, LedgerDirection.Debit, LedgerEntryReason.Refund, tx.AmountMinor, tx.Currency, "Refund", Now.AddHours(-1)));
        h.Db.SaveChanges();

        Assert.Equal(1, await TrialUsage.CountBoughtAsync(h.Db, user.Id, Now));
    }

    [Fact]
    public async Task A_prize_writes_no_ledger_entry()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);

        await PracticePrizes.GrantAsync(h.Db, user.Id, 7, null, Now, default);

        Assert.Single(h.Db.PracticePrizes);
        Assert.Empty(h.Db.LedgerEntries);
        Assert.Equal(1, await TrialUsage.CountBoughtAsync(h.Db, user.Id, Now));
    }
}
