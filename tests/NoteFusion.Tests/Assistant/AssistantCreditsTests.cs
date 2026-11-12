using NoteFusion.Application.Assistant;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Assistant;

/// <summary>
/// Notes' credits, counted from the turn rows and the ledger: Pro's 100 a month, a free account's 10 once (per account,
/// inbox and phone), bought packs after the allowance, held credits while a turn runs, and the day's ceiling.
/// </summary>
public class AssistantCreditsTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);
    private static readonly AssistantSettings Settings = new() { Enabled = true };

    [Fact]
    public async Task Pro_gets_100_a_month_and_they_come_back_on_the_first()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h, "ada@example.com");
        GoPro(h, ada, until: Now.AddDays(60));
        Spread(h, ada, AssistantCreditPool.Pro, 100);

        var november = await Read(h, ada);
        Assert.True(november.Pro);
        Assert.Equal(100, november.Allowance);
        Assert.Equal(100, november.AllowanceUsed);
        Assert.Equal(0, november.Remaining);
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), november.ResetsAtUtc);
        Assert.Null(november.PoolFor(1, Settings));

        h.Clock.UtcNow = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var december = await Read(h, ada);
        Assert.Equal(0, december.AllowanceUsed);
        Assert.Equal(100, december.Remaining);
        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), december.ResetsAtUtc);
        Assert.Equal(AssistantCreditPool.Pro, december.PoolFor(1, Settings));
    }

    [Fact]
    public async Task A_free_account_gets_10_once_shared_with_its_inbox_and_phone()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h, "ada@gmail.com");
        var alias = Seed(h, "a.da+notes@gmail.com"); // the same inbox
        var chi = Seed(h, "chi@example.com");        // another inbox, on Ada's phone
        Turn(h, ada, AssistantCreditPool.Free, 4, Now.AddDays(-3), device: "phone-1");
        Turn(h, ada, AssistantCreditPool.Free, 6, Now.AddDays(-2), device: "phone-1");

        var spent = await Read(h, ada, "phone-1");
        Assert.False(spent.Pro);
        Assert.Equal(10, spent.Allowance);
        Assert.Equal(0, spent.AllowanceLeft);
        Assert.Null(spent.ResetsAtUtc);
        Assert.Equal(0, (await Read(h, alias)).AllowanceLeft);
        Assert.Equal(0, (await Read(h, chi, "phone-1")).AllowanceLeft);
        Assert.Equal(10, (await Read(h, chi, "phone-2")).AllowanceLeft);

        // Once ever: a new month brings nothing back.
        h.Clock.UtcNow = Now.AddDays(60);
        Assert.Equal(0, (await Read(h, ada, "phone-1")).AllowanceLeft);
    }

    [Fact]
    public async Task Free_credits_spent_before_Pro_do_not_reduce_the_first_Pro_month()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h, "ada@example.com");
        Turn(h, ada, AssistantCreditPool.Free, 10, new DateTime(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc), device: "phone-1");
        GoPro(h, ada, until: Now.AddDays(30), from: new DateTime(2026, 11, 5, 9, 0, 0, DateTimeKind.Utc));

        var balance = await Read(h, ada, "phone-1");
        Assert.True(balance.Pro);
        Assert.Equal(0, balance.AllowanceUsed);
        Assert.Equal(100, balance.AllowanceLeft);
        Assert.Equal(AssistantCreditPool.Pro, balance.PoolFor(1, Settings));
    }

    [Fact]
    public async Task A_bought_pack_adds_100_and_is_spent_after_the_allowance()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h, "ada@example.com");
        GoPro(h, ada, until: Now.AddDays(30));
        Buy(h, ada, Guid.NewGuid(), Now.AddDays(-10));
        Spread(h, ada, AssistantCreditPool.Pro, 99);

        var one = await Read(h, ada);
        Assert.Equal(1, one.AllowanceLeft);
        Assert.Equal(100, one.Bought);
        Assert.Equal(100, one.BoughtLeft);
        Assert.Equal(100, one.BoughtTotal);
        Assert.Equal(101, one.Remaining);
        Assert.Equal(AssistantCreditPool.Pro, one.PoolFor(1, Settings));
        Assert.Equal(AssistantCreditPool.Bought, one.PoolFor(2, Settings)); // one pool a turn: the allowance's 1 is not split

        Turn(h, ada, AssistantCreditPool.Pro, 1, Now);
        var none = await Read(h, ada);
        Assert.Equal(0, none.AllowanceLeft);
        Assert.Equal(AssistantCreditPool.Bought, none.PoolFor(1, Settings));

        Turn(h, ada, AssistantCreditPool.Bought, 2, Now);
        var after = await Read(h, ada);
        Assert.Equal(2, after.BoughtUsed);
        Assert.Equal(98, after.BoughtLeft);
        Assert.Equal(100, after.BoughtTotal); // what was bought, spent or not
        Assert.Equal(98, after.Remaining);
    }

    [Fact]
    public async Task A_refunded_pack_takes_back_only_unspent_credits()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h, "ada@example.com");
        GoPro(h, ada, until: Now.AddDays(30));
        var first = Guid.NewGuid();
        Buy(h, ada, first, new DateTime(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc));
        for (var day = 3; day <= 5; day++)
            Turn(h, ada, AssistantCreditPool.Bought, 10, new DateTime(2026, 11, day, 9, 0, 0, DateTimeKind.Utc));
        Refund(h, ada, first, new DateTime(2026, 11, 6, 9, 0, 0, DateTimeKind.Utc));
        // A refund of something else (a one-song purchase) is not a pack's and takes nothing.
        Refund(h, ada, Guid.NewGuid(), new DateTime(2026, 11, 6, 10, 0, 0, DateTimeKind.Utc));

        var refunded = await Read(h, ada);
        Assert.Equal(30, refunded.Bought); // the 70 unspent went back with the money; the 30 spent stay spent
        Assert.Equal(30, refunded.BoughtUsed);
        Assert.Equal(0, refunded.BoughtLeft);
        Assert.Equal(0, refunded.BoughtTotal); // the refunded pack is no longer bought; the one-song refund took nothing
        Assert.Equal(100, refunded.Remaining); // the month's allowance is untouched

        Buy(h, ada, Guid.NewGuid(), new DateTime(2026, 11, 7, 9, 0, 0, DateTimeKind.Utc));
        var again = await Read(h, ada);
        Assert.Equal(130, again.Bought);
        Assert.Equal(100, again.BoughtLeft); // a later pack is never spent on the refunded one's turns
        Assert.Equal(100, again.BoughtTotal); // so a client sees the new pack land
    }

    [Fact]
    public async Task Held_credits_count_until_the_turn_ends()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h, "ada@example.com");
        GoPro(h, ada, until: Now.AddDays(30));

        var answered = Turn(h, ada, AssistantCreditPool.Pro, 4, Now, AssistantTurnStatus.Queued);
        Assert.Equal(4, (await Read(h, ada)).AllowanceUsed);
        Assert.Equal(4, (await Read(h, ada)).UsedToday);

        answered.Start(Now);
        h.Db.SaveChanges();
        Assert.Equal(4, (await Read(h, ada)).AllowanceUsed);

        answered.Answer("{}", charged: 2, Now.AddSeconds(20));
        h.Db.SaveChanges();
        Assert.Equal(2, (await Read(h, ada)).AllowanceUsed);

        var failed = Turn(h, ada, AssistantCreditPool.Pro, 4, Now, AssistantTurnStatus.Running);
        Assert.Equal(6, (await Read(h, ada)).AllowanceUsed);
        failed.Fail("ASSISTANT_STALLED", Now.AddMinutes(10));
        h.Db.SaveChanges();

        var settled = await Read(h, ada);
        Assert.Equal(2, settled.AllowanceUsed);
        Assert.Equal(2, settled.UsedToday);
        Assert.Equal(98, settled.Remaining);
    }

    [Fact]
    public async Task The_daily_ceiling_is_40_across_pools()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h, "ada@example.com");
        GoPro(h, ada, until: Now.AddDays(30));
        Buy(h, ada, Guid.NewGuid(), Now.AddDays(-5));
        Turn(h, ada, AssistantCreditPool.Pro, 10, Now.AddDays(-1)); // yesterday's
        for (var i = 0; i < 3; i++)
            Turn(h, ada, AssistantCreditPool.Pro, 10, Now.Date.AddHours(1 + i));
        Turn(h, ada, AssistantCreditPool.Bought, 10, Now.Date.AddHours(5));

        var today = await Read(h, ada);
        Assert.Equal(40, today.UsedToday);
        Assert.Equal(0, today.DailyLeft(Settings));
        Assert.Equal(60, today.AllowanceLeft);
        Assert.Equal(150, today.Remaining);
        Assert.Null(today.PoolFor(1, Settings)); // credits left, but not today

        h.Clock.UtcNow = Now.Date.AddDays(1);
        var tomorrow = await Read(h, ada);
        Assert.Equal(0, tomorrow.UsedToday);
        Assert.Equal(40, tomorrow.DailyLeft(Settings));
        Assert.Equal(AssistantCreditPool.Pro, tomorrow.PoolFor(1, Settings));
    }

    [Fact]
    public async Task A_turn_that_does_not_fit_one_pool_is_refused()
    {
        using var h = new TestHarness(Now);
        var ada = Seed(h, "ada@example.com");
        Turn(h, ada, AssistantCreditPool.Free, 8, Now.AddDays(-1), device: "phone-1");

        var balance = await Read(h, ada, "phone-1");
        Assert.Equal(2, balance.AllowanceLeft);
        Assert.Equal(0, balance.BoughtLeft);
        Assert.Equal(4, AssistantCredits.HoldFor(hasPage: true, Settings));
        Assert.Equal(2, AssistantCredits.HoldFor(hasPage: false, Settings));
        Assert.Null(balance.PoolFor(AssistantCredits.HoldFor(hasPage: true, Settings), Settings));
        Assert.Equal(AssistantCreditPool.Free, balance.PoolFor(AssistantCredits.HoldFor(hasPage: false, Settings), Settings));

        // Two left in each pool is still not four in one.
        Buy(h, ada, Guid.NewGuid(), new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc));
        for (var day = 1; day <= 10; day++)
            Turn(h, ada, AssistantCreditPool.Bought, day == 10 ? 8 : 10, new DateTime(2026, 11, day, 10, 0, 0, DateTimeKind.Utc));
        var split = await Read(h, ada, "phone-1");
        Assert.Equal(2, split.AllowanceLeft);
        Assert.Equal(2, split.BoughtLeft);
        Assert.Equal(4, split.Remaining);
        Assert.Null(split.PoolFor(4, Settings));
    }

    private static Task<AssistantBalance> Read(TestHarness h, User user, string? device = null)
        => AssistantCredits.ReadAsync(h.Db, h.Clock, Settings, user.Id, device, CancellationToken.None);

    private static User Seed(TestHarness h, string email)
    {
        var user = User.Create("Ada", email, "hash", Now.AddDays(-40));
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static void GoPro(TestHarness h, User user, DateTime until, DateTime? from = null)
    {
        var start = from ?? new DateTime(2026, 10, 27, 9, 0, 0, DateTimeKind.Utc);
        var plan = Plan.Create(Guid.NewGuid(), $"pro_monthly_usd_{user.Id:N}", "NoteFusion Pro", 999, "USD", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        h.Db.Subscriptions.Add(Subscription.Start(user.Id, plan.Id, PaymentProvider.Paystack, start, until, null, start));
        h.Db.SaveChanges();
    }

    /// <summary>
    /// <paramref name="total"/> credits charged in turns of at most 10, one a day from the 1st of November, so the day's
    /// ceiling is never the story.
    /// </summary>
    private static void Spread(TestHarness h, User user, AssistantCreditPool pool, int total)
    {
        for (var day = 1; total > 0; day++)
        {
            var credits = Math.Min(10, total);
            Turn(h, user, pool, credits, new DateTime(2026, 11, day, 9, 0, 0, DateTimeKind.Utc));
            total -= credits;
        }
    }

    private static AssistantTurn Turn(
        TestHarness h, User user, AssistantCreditPool pool, int credits, DateTime at,
        AssistantTurnStatus status = AssistantTurnStatus.Answered, string? device = null)
    {
        var conversation = AssistantConversation.Start(user.Id, null, at);
        var turn = AssistantTurn.Queue(conversation.Id, user.Id, 0, "Why fe?", pool, credits, "low", device, at);
        if (status != AssistantTurnStatus.Queued)
            turn.Start(at);
        if (status == AssistantTurnStatus.Answered)
            turn.Answer("{}", credits, at);
        h.Db.AssistantConversations.Add(conversation);
        h.Db.AssistantTurns.Add(turn);
        h.Db.SaveChanges();
        return turn;
    }

    private static void Buy(TestHarness h, User user, Guid transactionId, DateTime at)
    {
        h.Db.LedgerEntries.Add(LedgerEntry.Create(
            user.Id, transactionId, LedgerDirection.Credit, LedgerEntryReason.AssistantCredits, 499, "USD", "Notes credits", at));
        h.Db.SaveChanges();
    }

    private static void Refund(TestHarness h, User user, Guid transactionId, DateTime at)
    {
        h.Db.LedgerEntries.Add(LedgerEntry.Create(
            user.Id, transactionId, LedgerDirection.Debit, LedgerEntryReason.Refund, 499, "USD", "Refund", at));
        h.Db.SaveChanges();
    }
}
