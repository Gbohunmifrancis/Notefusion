using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NoteFusion.Application.Practice;
using NoteFusion.Application.Practice.Prizes;
using NoteFusion.Application.Referrals;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Persistence;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Practice;

/// <summary>
/// Granting a practice prize: the streak's rungs (a singer already past several collects them all at once) and a finished
/// grade (at most one in 30 days, never a Mastery tier), once per account ever, only to an account that is a real person
/// by the invite checks (not the team, verified, not a throwaway inbox, its own phone, an inbox no other account collected
/// the key on); Pro days on the invite reward's grant; and a save that loses a race leaves no prize and no error.
/// </summary>
public sealed class PracticePrizeGrantTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    private static User Singer(TestHarness h, string email = "ada@example.com", bool verified = true)
    {
        var user = User.Create("Ada Singer", email, "hash", Now.AddDays(-90));
        if (verified)
            h.MarkEmailVerified(user);
        h.Db.Users.Add(user);
        return user;
    }

    private static void SeedProPlan(TestHarness h)
        => h.Db.Plans.Add(Plan.Create(
            PlanId(ReferralRewards.ProGiftPlanCode), ReferralRewards.ProGiftPlanCode, "NoteFusion Pro (Monthly)", 750_000, "NGN",
            BillingInterval.Monthly));

    private static Guid PlanId(string code)
    {
        using var md5 = System.Security.Cryptography.MD5.Create();
        return new Guid(md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes($"plan:{code}")));
    }

    private static PathMilestone Grade(int tier)
        => new(Guid.NewGuid(), MilestoneKind.Grade, new PathUnit(0, tier, 1, 1, 3, 5, true), null);

    private static Task<PrizeOutcome> Grant(TestHarness h, Guid userId, int streak, PathMilestone? milestone = null, DateTime? at = null)
        => PracticePrizes.GrantAsync(h.Db, userId, streak, milestone, at ?? Now, default);

    private static List<string> Keys(TestHarness h, Guid userId)
        => h.Db.PracticePrizes.AsNoTracking().Where(p => p.UserId == userId).Select(p => p.Key).OrderBy(k => k).ToList();

    [Fact]
    public async Task Seven_days_in_a_row_earn_a_free_transcription()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        await h.Db.SaveChangesAsync();

        var outcome = await Grant(h, user.Id, 7);

        Assert.False(outcome.Waiting);
        var prize = Assert.Single(outcome.Granted);
        Assert.Equal("streak-7", prize.Key);
        Assert.Equal("transcription", prize.Kind);
        Assert.Equal(new[] { "streak-7" }, Keys(h, user.Id));
        var row = h.Db.PracticePrizes.AsNoTracking().Single();
        Assert.Equal(PracticePrizeKind.Transcription, row.Kind);
        Assert.Equal(1, row.Amount);
        Assert.Equal(Now, row.GrantedAtUtc);
    }

    [Fact]
    public async Task Six_days_earn_nothing()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        await h.Db.SaveChangesAsync();

        var outcome = await Grant(h, user.Id, 6);

        Assert.Same(PrizeOutcome.None, outcome);
        Assert.Empty(Keys(h, user.Id));
    }

    [Fact]
    public async Task A_singer_already_past_sixty_days_collects_every_prize_at_once()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var user = Singer(h);
        await h.Db.SaveChangesAsync();

        var outcome = await Grant(h, user.Id, 61);

        Assert.Equal(new[] { "streak-7", "streak-14", "streak-30", "streak-60" }, outcome.Granted.Select(p => p.Key));
        Assert.Equal(new[] { "streak-14", "streak-30", "streak-60", "streak-7" }, Keys(h, user.Id));
        var sub = Assert.Single(h.Db.Subscriptions.AsNoTracking());
        Assert.True(sub.IsActiveAt(Now));
        Assert.Equal(Now.AddDays(14), sub.CurrentPeriodEndUtc);
        Assert.Equal(PlanId(ReferralRewards.ProGiftPlanCode), sub.PlanId);
        Assert.All(outcome.Granted.Where(p => p.Kind == "proDays"), p => Assert.Equal(Now.AddDays(14), p.ProUntilUtc));
        Assert.Contains("Pro until 1 Jan", outcome.Granted.Single(p => p.Key == "streak-60").Line);
        Assert.Empty(h.Db.LedgerEntries.AsNoTracking());
        Assert.Empty(h.Db.PaymentTransactions.AsNoTracking());
    }

    [Fact]
    public async Task A_prize_is_collected_once()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        await h.Db.SaveChangesAsync();
        await Grant(h, user.Id, 7);

        var again = await Grant(h, user.Id, 8, at: Now.AddDays(1));

        Assert.Empty(again.Granted);
        Assert.False(again.Waiting);
        Assert.Equal(new[] { "streak-7" }, Keys(h, user.Id));
    }

    [Fact]
    public async Task An_unverified_email_waits_then_collects()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h, verified: false);
        await h.Db.SaveChangesAsync();

        var waiting = await Grant(h, user.Id, 7);
        Assert.True(waiting.Waiting);
        Assert.Empty(waiting.Granted);
        Assert.Empty(Keys(h, user.Id));

        h.MarkEmailVerified(user);
        await h.Db.SaveChangesAsync();

        var collected = await Grant(h, user.Id, 8, at: Now.AddDays(1));
        Assert.False(collected.Waiting);
        Assert.Equal("streak-7", Assert.Single(collected.Granted).Key);
    }

    [Fact]
    public async Task An_unverified_email_with_nothing_due_is_not_told_to_wait()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h, verified: false);
        await h.Db.SaveChangesAsync();

        Assert.Same(PrizeOutcome.None, await Grant(h, user.Id, 3));
    }

    [Fact]
    public async Task A_shared_phone_never_collects()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        var other = Singer(h, "bola@example.com");
        h.Db.TranscriptionJobs.Add(TranscriptionJob.Record("job-ada", user.Id, Now.AddDays(-5), "phone-1"));
        h.Db.TranscriptionJobs.Add(TranscriptionJob.Record("job-bola", other.Id, Now.AddDays(-4), "phone-1"));
        await h.Db.SaveChangesAsync();

        var outcome = await Grant(h, user.Id, 7);

        Assert.Empty(outcome.Granted);
        Assert.False(outcome.Waiting);
        Assert.Empty(Keys(h, user.Id));
    }

    [Fact]
    public async Task A_shared_phone_on_an_unverified_account_is_not_told_to_wait()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h, verified: false);
        var other = Singer(h, "bola@example.com");
        h.Db.TranscriptionJobs.Add(TranscriptionJob.Record("job-ada", user.Id, Now.AddDays(-5), "phone-1"));
        h.Db.TranscriptionJobs.Add(TranscriptionJob.Record("job-bola", other.Id, Now.AddDays(-4), "phone-1"));
        await h.Db.SaveChangesAsync();

        var outcome = await Grant(h, user.Id, 7);

        Assert.Empty(outcome.Granted);
        Assert.False(outcome.Waiting);
    }

    [Fact]
    public async Task A_second_account_on_the_same_inbox_never_collects_the_same_prize()
    {
        using var h = new TestHarness(Now);
        var first = Singer(h, "ada.singer@gmail.com");
        var second = Singer(h, "adasinger+choir@gmail.com");
        await h.Db.SaveChangesAsync();
        Assert.Equal(first.CanonicalEmail, second.CanonicalEmail);

        Assert.Single((await Grant(h, first.Id, 7)).Granted);

        var outcome = await Grant(h, second.Id, 14);

        // The key the first account holds is never the second's; the next rung was nobody's yet.
        Assert.Equal("streak-14", Assert.Single(outcome.Granted).Key);
        Assert.Equal(new[] { "streak-14" }, Keys(h, second.Id));
        Assert.False(outcome.Waiting);
    }

    [Fact]
    public async Task A_throwaway_inbox_collects_nothing()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h, "ada@mailinator.com");
        await h.Db.SaveChangesAsync();

        Assert.Same(PrizeOutcome.None, await Grant(h, user.Id, 7));
        Assert.Empty(Keys(h, user.Id));
    }

    [Fact]
    public async Task Admins_and_team_accounts_collect_nothing()
    {
        using var h = new TestHarness(Now);
        var admin = User.CreateAdmin("Francis", "francis@notefusion.studio", "hash", Now.AddDays(-200));
        h.Db.Users.Add(admin);
        var team = Singer(h, "tester@example.com");
        team.SetInternal(true);
        var suspended = Singer(h, "gone@example.com");
        suspended.Suspend();
        await h.Db.SaveChangesAsync();

        Assert.Same(PrizeOutcome.None, await Grant(h, admin.Id, 7));
        Assert.Same(PrizeOutcome.None, await Grant(h, team.Id, 7));
        Assert.Same(PrizeOutcome.None, await Grant(h, suspended.Id, 7));
        Assert.Empty(h.Db.PracticePrizes.AsNoTracking());
    }

    [Fact]
    public async Task A_finished_grade_earns_a_free_transcription()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        await h.Db.SaveChangesAsync();

        var outcome = await Grant(h, user.Id, 1, Grade(2));

        var prize = Assert.Single(outcome.Granted);
        Assert.Equal("grade-2", prize.Key);
        Assert.Equal("transcription", prize.Kind);
        Assert.Contains(DrillSyllabus.For(2).Label, prize.Line);
    }

    [Fact]
    public async Task A_grade_prize_comes_at_most_once_in_thirty_days()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        await h.Db.SaveChangesAsync();

        Assert.Single((await Grant(h, user.Id, 1, Grade(2))).Granted);
        Assert.Same(PrizeOutcome.None, await Grant(h, user.Id, 1, Grade(3), Now.AddDays(10)));

        var later = await Grant(h, user.Id, 1, Grade(3), Now.AddDays(31));
        Assert.Equal("grade-3", Assert.Single(later.Granted).Key);
        Assert.Equal(new[] { "grade-2", "grade-3" }, Keys(h, user.Id));
    }

    [Fact]
    public async Task A_mastery_tier_earns_no_prize()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        await h.Db.SaveChangesAsync();

        Assert.Same(PrizeOutcome.None, await Grant(h, user.Id, 1, Grade(MasteryCatalogue.FirstTier)));
        Assert.Same(PrizeOutcome.None, await Grant(h, user.Id, 1,
            new PathMilestone(Guid.NewGuid(), MilestoneKind.Unit, new PathUnit(0, 2, 1, 1, 3, 5, false), null)));
        Assert.Empty(Keys(h, user.Id));
    }

    [Fact]
    public async Task Pro_days_stack_onto_a_google_play_membership_as_gift_days()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var user = Singer(h);
        h.Db.Subscriptions.Add(Subscription.Start(
            user.Id, PlanId(ReferralRewards.ProGiftPlanCode), PaymentProvider.GooglePlay,
            Now.AddDays(-10), Now.AddDays(20), "pro", Now.AddDays(-10)));
        await h.Db.SaveChangesAsync();

        var outcome = await Grant(h, user.Id, 30);

        Assert.Equal(new[] { "streak-7", "streak-14", "streak-30" }, outcome.Granted.Select(p => p.Key));
        var sub = Assert.Single(h.Db.Subscriptions.AsNoTracking());
        Assert.Equal(PaymentProvider.GooglePlay, sub.Provider);
        Assert.Equal(7, sub.StoreGiftDays);
        Assert.Equal(Now.AddDays(27), sub.CurrentPeriodEndUtc);
        Assert.Equal(Now.AddDays(27), outcome.Granted.Single(p => p.Key == "streak-30").ProUntilUtc);
    }

    [Fact]
    public async Task A_lifetime_account_is_given_no_pro_days()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var user = Singer(h);
        h.Db.Subscriptions.Add(Subscription.Grant(
            user.Id, PlanId(ReferralRewards.ProGiftPlanCode), Now.AddDays(-10), Subscription.LifetimeEndUtc, Now.AddDays(-10)));
        await h.Db.SaveChangesAsync();

        var outcome = await Grant(h, user.Id, 30);

        Assert.Equal(new[] { "streak-7", "streak-14" }, outcome.Granted.Select(p => p.Key));
        Assert.DoesNotContain("streak-30", Keys(h, user.Id));
    }

    [Fact]
    public async Task Without_the_gift_plan_pro_days_wait_and_transcriptions_still_come()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        await h.Db.SaveChangesAsync();

        var outcome = await Grant(h, user.Id, 30);

        Assert.Equal(new[] { "streak-7", "streak-14" }, outcome.Granted.Select(p => p.Key));
        Assert.Empty(h.Db.Subscriptions.AsNoTracking());

        SeedProPlan(h);
        await h.Db.SaveChangesAsync();
        var later = await Grant(h, user.Id, 31, at: Now.AddDays(1));
        Assert.Equal("streak-30", Assert.Single(later.Granted).Key);
    }

    [Fact]
    public async Task A_conflict_while_granting_leaves_no_prize_and_no_error()
    {
        using var h = new TestHarness(Now);
        var user = Singer(h);
        await h.Db.SaveChangesAsync();

        // Another take's grant lands the same key between this one's read and its save (the unique index's race).
        var race = new RaceInterceptor(h.Options, async other =>
        {
            other.PracticePrizes.Add(PracticePrize.Grant(user.Id, "streak-7", PracticePrizeKind.Transcription, 1, Now));
            await other.SaveChangesAsync();
        });
        await using var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>(h.Options).AddInterceptors(race).Options);

        var outcome = await PracticePrizes.GrantAsync(db, user.Id, 7, null, Now, default);

        Assert.Same(PrizeOutcome.None, outcome);
        Assert.Single(h.Db.PracticePrizes.AsNoTracking());
        Assert.DoesNotContain(db.ChangeTracker.Entries(), e => e.State != EntityState.Unchanged);
        await db.SaveChangesAsync(); // the shared context is still usable
    }

    [Fact]
    public async Task A_payment_landing_on_the_subscription_while_granting_leaves_the_prize_for_a_later_take()
    {
        using var h = new TestHarness(Now);
        SeedProPlan(h);
        var user = Singer(h);
        var start = Subscription.Start(
            user.Id, PlanId(ReferralRewards.ProGiftPlanCode), PaymentProvider.Paystack,
            Now.AddDays(-10), Now.AddDays(20), "ref-1", Now.AddDays(-10));
        var subId = start.Id;
        h.Db.Subscriptions.Add(start);
        await h.Db.SaveChangesAsync();
        Assert.Single((await Grant(h, user.Id, 14)).Granted, p => p.Key == "streak-14");

        // A payment stacks a period onto the row (its concurrency token moves) between the grant's read and its save.
        var race = new RaceInterceptor(h.Options, async other =>
        {
            var row = await other.Subscriptions.SingleAsync(s => s.Id == subId);
            row.ExtendTo(row.CurrentPeriodEndUtc.AddDays(30), Now);
            await other.SaveChangesAsync();
        });
        await using (var db = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>(h.Options).AddInterceptors(race).Options))
        {
            var outcome = await PracticePrizes.GrantAsync(db, user.Id, 30, null, Now, default);
            Assert.Same(PrizeOutcome.None, outcome);
            Assert.DoesNotContain(db.ChangeTracker.Entries(), e => e.State != EntityState.Unchanged);
        }

        Assert.DoesNotContain("streak-30", Keys(h, user.Id));
        Assert.Equal(Now.AddDays(50), h.Db.Subscriptions.AsNoTracking().Single().CurrentPeriodEndUtc);

        h.Db.ChangeTracker.Clear();
        var later = await Grant(h, user.Id, 31, at: Now.AddDays(1));
        Assert.Equal("streak-30", Assert.Single(later.Granted).Key);
        Assert.Equal(Now.AddDays(57), h.Db.Subscriptions.AsNoTracking().Single().CurrentPeriodEndUtc);
    }

    /// <summary>Runs <paramref name="race"/> on a second context once, just before the first save of the context it is on.</summary>
    private sealed class RaceInterceptor(DbContextOptions<ApplicationDbContext> options, Func<ApplicationDbContext, Task> race)
        : SaveChangesInterceptor
    {
        private bool _ran;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!_ran)
            {
                _ran = true;
                await using var other = new ApplicationDbContext(options);
                await race(other);
            }
            return result;
        }
    }
}
