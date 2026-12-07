using NoteFusion.Application.Common;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Transcriptions;

/// <summary>
/// Pay per song when a take finishes (<see cref="JobCharge.ApplyAsync"/>): the month's free part above the floor uses the
/// month, a locked take costs nothing until it is unlocked, and a take under the floor is rough (whole, free) while a pass is
/// left. Song credits (<see cref="TrialUsage.CountSongCreditsAsync"/>): a purchase gives its plan's songs, an unlock spends
/// one, a rough job gives its credit back, a refund takes back only what is unspent.
/// </summary>
public class PayPerSongChargeTests
{
    /// <summary>A Monday, 7 December 2026, noon UTC.</summary>
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    private const string Phone = "phone-a";

    // ---------------------------------------------------------------- what a finished take costs

    [Fact]
    public async Task Rough_free_part_does_not_use_the_month()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var job = Job(h, user, SongAccess.FreePart);
        job.Settle(Json(0.1), Now);

        var counts = await JobCharge.ApplyAsync(h.Db, job, Result(0.1), isPro: false, Now);
        h.Db.SaveChanges();

        Assert.False(counts);
        Assert.True(job.Rough);
        Assert.Null(job.TrialConsumedAtUtc);
        Assert.True((await TrialUsage.ReadFreeTakeAsync(h.Db, user.Id, Phone, Now)).Available);
    }

    [Fact]
    public async Task Fourth_rough_take_is_charged_as_its_kind()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        // Three passes used already, on new-model takes.
        for (var i = 0; i < FreeTrial.LowAccuracyPasses; i++)
        {
            var rough = Job(h, user, SongAccess.Locked, Now.AddDays(-2 - i));
            rough.Settle(Json(0.1), Now.AddDays(-2 - i));
            rough.WaiveLowAccuracy(Now.AddDays(-2 - i));
        }
        h.Db.SaveChanges();
        var freePart = Job(h, user, SongAccess.FreePart);
        freePart.Settle(Json(0.1), Now);
        var locked = Job(h, user, SongAccess.Locked);
        locked.Settle(Json(0.1), Now);

        await JobCharge.ApplyAsync(h.Db, freePart, Result(0.1), isPro: false, Now);
        await JobCharge.ApplyAsync(h.Db, locked, Result(0.1), isPro: false, Now);
        h.Db.SaveChanges();

        Assert.False(freePart.Rough);
        Assert.NotNull(freePart.TrialConsumedAtUtc); // the month's take, used
        Assert.False((await TrialUsage.ReadFreeTakeAsync(h.Db, user.Id, Phone, Now)).Available);
        Assert.False(locked.Rough);
        Assert.Null(locked.TrialConsumedAtUtc);
        Assert.Null(locked.SongCreditConsumedAtUtc);
        Assert.False(locked.Unlocked);
    }

    [Fact]
    public async Task Locked_take_settles_uncharged()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var upload = Job(h, user, SongAccess.Locked);
        upload.Settle(Json(0.9), Now);
        var link = TranscriptionJob.RecordLink("link-1", user.Id, Now, Phone, wasPro: false);
        link.StampAccess(SongAccess.Locked);
        link.Settle(Json(0.9), Now);
        h.Db.TranscriptionJobs.Add(link);
        h.Db.SaveChanges();

        var counts = await JobCharge.ApplyAsync(h.Db, upload, Result(0.9), isPro: false, Now);
        await JobCharge.ApplyAsync(h.Db, link, Result(0.9), isPro: false, Now);
        await JobCharge.ApplyAsync(h.Db, upload, Result(0.9), isPro: false, Now); // the other finish path, a moment later
        h.Db.SaveChanges();

        Assert.False(counts); // a locked take does not count for a referral (R11)
        foreach (var job in new[] { upload, link })
        {
            Assert.Null(job.TrialConsumedAtUtc);
            Assert.Null(job.SongCreditConsumedAtUtc);
            Assert.Null(job.LowAccuracyWaivedAtUtc);
            Assert.False(job.Unlocked);
        }
        Assert.Equal(0, (await TrialUsage.CountSongCreditsAsync(h.Db, user.Id, Now)).Spent);
    }

    [Fact]
    public async Task A_free_part_of_any_kind_above_the_floor_uses_the_month()
    {
        foreach (var kind in new[] { TranscriptionJobKind.Link, TranscriptionJobKind.Song })
        {
            using var h = new TestHarness(Now);
            var user = Seed(h);
            var job = kind == TranscriptionJobKind.Link
                ? TranscriptionJob.RecordLink("job-1", user.Id, Now, Phone, wasPro: false)
                : TranscriptionJob.RecordSong("job-1", user.Id, Now, Phone, wasPro: false);
            job.StampAccess(SongAccess.FreePart);
            job.Settle(Json(0.9), Now);
            h.Db.TranscriptionJobs.Add(job);
            h.Db.SaveChanges();

            var counts = await JobCharge.ApplyAsync(h.Db, job, Result(0.9), isPro: false, Now);
            var again = await JobCharge.ApplyAsync(h.Db, job, Result(0.9), isPro: false, Now); // the other finish path
            h.Db.SaveChanges();

            Assert.True(counts); // the month's free part that came out well counts for a referral, once
            Assert.False(again);
            Assert.NotNull(job.TrialConsumedAtUtc);
            Assert.Null(job.SongCreditConsumedAtUtc);
            Assert.False((await TrialUsage.ReadFreeTakeAsync(h.Db, user.Id, Phone, Now)).Available);
        }
    }

    [Fact]
    public async Task A_stand_in_locked_take_costs_nothing_and_does_not_count_toward_the_day()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var standIn = TranscriptionJob.RecordLink("link-1", user.Id, Now.AddHours(-2), Phone, wasPro: false);
        standIn.StampAccess(SongAccess.Locked);
        standIn.Settle(TranscriptionResultCache.Serialize(Result(0.9, standIn: true)), Now.AddHours(-2));
        h.Db.TranscriptionJobs.Add(standIn);
        var song = Job(h, user, SongAccess.Locked, Now.AddHours(-1));
        song.Settle(Json(0.9), Now.AddHours(-1));
        h.Db.SaveChanges();

        Assert.False(await JobCharge.ApplyAsync(h.Db, standIn, Result(0.9, standIn: true), isPro: false, Now));
        var day = await TrialUsage.ReadFreeTakeAsync(h.Db, user.Id, Phone, Now);

        Assert.Null(standIn.TrialConsumedAtUtc);
        Assert.Null(standIn.LowAccuracyWaivedAtUtc);
        Assert.Equal(1, day.LockedToday);
    }

    [Fact]
    public async Task Legacy_pools_never_count_new_model_takes()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var charged = Job(h, user, SongAccess.FreePart, Now.AddHours(-3)); // the month's take, charged this week
        charged.Settle(Json(0.9), Now.AddHours(-3));
        charged.ConsumeTrial(Now.AddHours(-3));
        Job(h, user, SongAccess.Locked, Now.AddMinutes(-5)); // running
        foreach (var access in new[] { SongAccess.FreePart, SongAccess.Locked })
        {
            var link = TranscriptionJob.RecordLink($"link-{access}", user.Id, Now.AddMinutes(-5), Phone, wasPro: false);
            link.StampAccess(access);
            h.Db.TranscriptionJobs.Add(link); // running
        }
        h.Db.SaveChanges();

        Assert.Equal(0, await TrialUsage.CountUsedAsync(h.Db, user.Id, Phone, Now));
        Assert.Equal(0, await SongCredits.CountPreviewsUsedAsync(h.Db, user.Id, Phone, Now));
    }

    // ---------------------------------------------------------------- song credits

    [Fact]
    public async Task Pack_of_five_gives_five_credits()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        Buy(h, user, songs: 5, Now.AddDays(-1));
        var unlocked = Job(h, user, SongAccess.Locked, Now.AddHours(-2));
        unlocked.Settle(Json(0.9), Now.AddHours(-2));
        unlocked.UnlockWithCredit(Now.AddHours(-1));
        h.Db.SaveChanges();

        var credits = await TrialUsage.CountSongCreditsAsync(h.Db, user.Id, Now);

        Assert.Equal((5, 1, 4), (credits.Bought, credits.Spent, credits.Remaining));
    }

    [Fact]
    public async Task Credit_spent_on_a_rough_job_comes_back()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        Buy(h, user, songs: 1, Now.AddDays(-1));
        var job = Job(h, user, SongAccess.Locked, Now.AddMinutes(-10));
        job.UnlockWithCredit(Now.AddMinutes(-5)); // spent before the read settled
        h.Db.SaveChanges();
        Assert.Equal(0, (await TrialUsage.CountSongCreditsAsync(h.Db, user.Id, Now)).Remaining);

        job.Settle(Json(0.1), Now);
        await JobCharge.ApplyAsync(h.Db, job, Result(0.1), isPro: false, Now);
        h.Db.SaveChanges();

        Assert.True(job.Rough);
        var credits = await TrialUsage.CountSongCreditsAsync(h.Db, user.Id, Now);
        Assert.Equal((1, 0, 1), (credits.Bought, credits.Spent, credits.Remaining));
    }

    [Fact]
    public async Task Refund_of_a_pack_takes_back_only_unspent_songs()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var pack = Buy(h, user, songs: 5, Now.AddDays(-5));
        for (var i = 0; i < 2; i++)
        {
            var job = Job(h, user, SongAccess.Locked, Now.AddDays(-4 + i));
            job.Settle(Json(0.9), Now.AddDays(-4 + i));
            job.UnlockWithCredit(Now.AddDays(-4 + i).AddMinutes(5));
        }
        h.Db.LedgerEntries.Add(LedgerEntry.Create(
            user.Id, pack.Id, LedgerDirection.Debit, LedgerEntryReason.Refund, pack.AmountMinor, pack.Currency, "Refund", Now.AddDays(-1)));
        h.Db.SaveChanges();

        var afterRefund = await TrialUsage.CountSongCreditsAsync(h.Db, user.Id, Now);
        Buy(h, user, songs: 1, Now.AddHours(-1)); // a song bought after it is never taken back
        var afterNext = await TrialUsage.CountSongCreditsAsync(h.Db, user.Id, Now);

        Assert.Equal((2, 2, 0), (afterRefund.Bought, afterRefund.Spent, afterRefund.Remaining));
        Assert.Equal((3, 2, 1), (afterNext.Bought, afterNext.Spent, afterNext.Remaining));
    }

    [Fact]
    public async Task Refund_of_a_spent_pack_never_takes_a_single_bought_after_it()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var pack = Buy(h, user, songs: 5, Now.AddDays(-10));
        Unlock(h, user, 5, Now.AddDays(-9));
        Buy(h, user, songs: 1, Now.AddDays(-3));
        RefundOf(h, user, pack, Now.AddDays(-1));

        var credits = await TrialUsage.CountSongCreditsAsync(h.Db, user.Id, Now);

        Assert.Equal((6, 5, 1), (credits.Bought, credits.Spent, credits.Remaining));
    }

    [Fact]
    public async Task Refund_of_a_spent_pack_never_takes_a_single_bought_before_it()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        Buy(h, user, songs: 1, Now.AddDays(-10));
        var pack = Buy(h, user, songs: 5, Now.AddDays(-9));
        Unlock(h, user, 5, Now.AddDays(-8));
        RefundOf(h, user, pack, Now.AddDays(-1));

        var credits = await TrialUsage.CountSongCreditsAsync(h.Db, user.Id, Now);

        Assert.Equal((6, 5, 1), (credits.Bought, credits.Spent, credits.Remaining));
    }

    [Fact]
    public async Task Credit_on_a_job_that_fails_or_is_lost_comes_back()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        Buy(h, user, songs: 5, Now.AddDays(-1));
        var failing = Job(h, user, SongAccess.Locked, Now.AddMinutes(-10));
        failing.UnlockWithCredit(Now.AddMinutes(-9)); // unlocked while it runs: held
        var lost = Job(h, user, SongAccess.Locked, Now - TrialUsage.HeldFor - TimeSpan.FromMinutes(5));
        lost.UnlockWithCredit(Now - TrialUsage.HeldFor); // never answered, past its hold
        h.Db.SaveChanges();
        Assert.Equal(1, (await TrialUsage.CountSongCreditsAsync(h.Db, user.Id, Now)).Spent);

        failing.Settle(null, Now);
        h.Db.SaveChanges();

        var credits = await TrialUsage.CountSongCreditsAsync(h.Db, user.Id, Now);
        Assert.Equal((5, 0, 5), (credits.Bought, credits.Spent, credits.Remaining));
    }

    [Fact]
    public async Task Legacy_bought_transcriptions_carry_over_one_for_one()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        Buy(h, user, songs: 1, Now.AddDays(-20));
        BuyWithoutPlan(h, user, Now.AddDays(-10)); // a payment whose plan row is not there: one, as before
        var spent = TranscriptionJob.Record("legacy-1", user.Id, Now.AddDays(-9), Phone, paidByCredit: true);
        spent.Settle(Json(0.9), Now.AddDays(-9));
        spent.ConsumeTrial(Now.AddDays(-9));
        h.Db.TranscriptionJobs.Add(spent);
        h.Db.SaveChanges();

        var credits = await TrialUsage.CountSongCreditsAsync(h.Db, user.Id, Now);
        var allowance = await TrialUsage.ReadAsync(h.Db, user.Id, Phone, "NG", Now);

        Assert.Equal((2, 1, 1), (credits.Bought, credits.Spent, credits.Remaining));
        Assert.Equal((2, 1), (allowance.Bought, allowance.BoughtUsed));
    }

    // ---------------------------------------------------------------- helpers

    private static User Seed(TestHarness h, string email = "free@example.com")
    {
        var user = User.Create("Free User", email, h.Hasher.Hash("password123"), Now.AddDays(-30));
        user.RecordCountry("NG");
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    /// <summary>An upload of <paramref name="access"/> sent at <paramref name="at"/> (now when none), unsettled.</summary>
    private static TranscriptionJob Job(TestHarness h, User user, SongAccess access, DateTime? at = null)
    {
        var job = TranscriptionJob.Record($"seed-{Guid.NewGuid():N}", user.Id, at ?? Now, Phone);
        job.StampAccess(access);
        h.Db.TranscriptionJobs.Add(job);
        h.Db.SaveChanges();
        return job;
    }

    /// <summary>A fulfilled purchase of a single plan buying <paramref name="songs"/>, as the ledger records it.</summary>
    private static PaymentTransaction Buy(TestHarness h, User user, int songs, DateTime at)
    {
        var plan = Plan.Create(Guid.NewGuid(), $"songs_{songs}_{Guid.NewGuid():N}", $"{songs} songs", 150_000, "NGN", BillingInterval.Single);
        h.Db.Plans.Add(plan);
        h.Db.Entry(plan).Property(p => p.Songs).CurrentValue = songs;
        return Pay(h, user, plan.Id, at);
    }

    /// <summary><paramref name="count"/> locked takes, read and unlocked with a credit from <paramref name="at"/>, a minute apart.</summary>
    private static void Unlock(TestHarness h, User user, int count, DateTime at)
    {
        for (var i = 0; i < count; i++)
        {
            var job = Job(h, user, SongAccess.Locked, at.AddMinutes(i));
            job.Settle(Json(0.9), at.AddMinutes(i));
            job.UnlockWithCredit(at.AddMinutes(i).AddSeconds(30));
        }
        h.Db.SaveChanges();
    }

    private static void RefundOf(TestHarness h, User user, PaymentTransaction tx, DateTime at)
    {
        h.Db.LedgerEntries.Add(LedgerEntry.Create(
            user.Id, tx.Id, LedgerDirection.Debit, LedgerEntryReason.Refund, tx.AmountMinor, tx.Currency, "Refund", at));
        h.Db.SaveChanges();
    }

    private static PaymentTransaction BuyWithoutPlan(TestHarness h, User user, DateTime at) => Pay(h, user, Guid.NewGuid(), at);

    private static PaymentTransaction Pay(TestHarness h, User user, Guid planId, DateTime at)
    {
        var reference = $"NF_{Guid.NewGuid():N}";
        var tx = PaymentTransaction.Create(user.Id, planId, PaymentProvider.Paystack, $"checkout:{reference}", reference, 150_000, "NGN", at);
        h.Db.PaymentTransactions.Add(tx);
        h.Db.LedgerEntries.Add(LedgerEntry.Create(
            user.Id, tx.Id, LedgerDirection.Credit, LedgerEntryReason.TranscriptionPurchase, 150_000, "NGN", "Songs", at));
        h.Db.SaveChanges();
        return tx;
    }

    private static string Json(double confidence) => TranscriptionResultCache.Serialize(Result(confidence));

    private static TranscriptionResultDto Result(double confidence, bool standIn = false) => new(
        "G major", 0.9, 96, "4/4", "<score-partwise version=\"4.0\" />", "",
        [new NoteEventDto(67, 0, 1, 5, "s", "", 0.95)], ["s"], confidence, "")
    {
        Source = standIn
            ? new SourceDto("youtube", "https://youtu.be/x", "Abide with me", "Choir", null,
                Preview: true, Notice: "Only a 30-second preview was available for this song.")
            : null
    };
}
