using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Billing.Commands;
using NoteFusion.Application.Billing.Dtos;
using NoteFusion.Application.Billing.Queries;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Application.Library;
using NoteFusion.Application.Library.Queries;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.Transcriptions.Queries;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Billing;
using NoteFusion.Infrastructure.Common;
using NoteFusion.Infrastructure.Persistence;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;
using NSubstitute;

namespace NoteFusion.Tests.Billing;

/// <summary>
/// Pay per song's unlock: a song credit opens one take's whole sheet, tapped in the app (<see cref="UnlockSongCommand"/>) or
/// bought at a checkout that names the take (<c>unlockJobId</c>), one credit per take however the two race; the five-song
/// pack; the naira song at ₦1,500; and the one Trim an unlocked song gets on a free account.
/// </summary>
public class UnlockSongTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>Notes every 4 s over two minutes; the free part holds the 8 that start in its first 30 s.</summary>
    private const int WholeNotes = 30;
    private const int FreeNotes = 8;

    // ---------------------------------------------------------------- the tap

    [Fact]
    public async Task Unlock_spends_one_credit_and_shows_the_whole_sheet()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        AddJob(h, user, "job-a", SongAccess.FreePart);
        Assert.Equal("freePart", (await JobGet(h, user, "job-a")).Access!.State); // filed as its free part
        Buy(h, user, songs: 1);
        Assert.Equal(1, await Remaining(h, user));

        var unlocked = await Unlock(h, user, "job-a");

        Assert.True(unlocked.IsSuccess, unlocked.IsFailure ? unlocked.Error.Code : "");
        Assert.Equal("whole", unlocked.Value.Access!.State);
        Assert.Equal(WholeNotes, unlocked.Value.Result!.Notes.Count);
        Assert.True(unlocked.Value.ProFeatures);
        Assert.Equal(0, await Remaining(h, user));
        Assert.NotNull(h.Db.TranscriptionJobs.AsNoTracking().Single(j => j.JobId == "job-a").CreditUnlockedAtUtc);

        var sheet = h.Db.Transcriptions.AsNoTracking().Single(t => t.SourceJobId == "job-a");
        Assert.True(sheet.Unlocked);
        Assert.Equal(SongAccess.Whole, sheet.Access);
        var saved = (await new GetTranscriptionQueryHandler(h.Db, new StubCurrentUser(user.Id), h.Clock)
            .Handle(new GetTranscriptionQuery(sheet.Id), default)).Value;
        Assert.Equal("whole", saved.Access!.State);
        Assert.Equal(WholeNotes, saved.Notes!.Count);

        // The unlocked take's backing is served, the sheet's and the job's.
        h.Backing.Refuse = false;
        Assert.True((await new GetJobBackingQueryHandler(h.Db, new StubCurrentUser(user.Id), h.Clock, Api(), h.Backing)
            .Handle(new GetJobBackingQuery("job-a"), default)).IsSuccess);
    }

    [Fact]
    public async Task Unlock_without_a_credit_is_refused()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        AddJob(h, user, "job-a", SongAccess.Locked);

        var refused = await Unlock(h, user, "job-a");

        Assert.Equal("BILLING_NO_SONG_CREDITS", refused.Error.Code);
        Assert.Equal(ErrorType.Forbidden, refused.Error.Type);
        Assert.Equal("Buy this song to unlock it.", refused.Error.Message);
        Assert.Null(h.Db.TranscriptionJobs.AsNoTracking().Single(j => j.JobId == "job-a").CreditUnlockedAtUtc);
    }

    [Fact]
    public async Task Unlock_before_the_take_is_done_or_of_a_failed_take_is_refused_and_spends_nothing()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        Buy(h, user, songs: 1);
        AddJob(h, user, "job-running", SongAccess.Locked, settle: false);
        var failed = AddJob(h, user, "job-failed", SongAccess.Locked, settle: false);
        failed.Settle(null, Now.AddMinutes(-1), "worker_failed");
        h.Db.SaveChanges();

        Assert.Equal("TRANS_JOB_NOT_DONE", (await Unlock(h, user, "job-running")).Error.Code);
        Assert.Equal("TRANS_JOB_NOT_DONE", (await Unlock(h, user, "job-failed")).Error.Code);
        Assert.Equal(1, await Remaining(h, user));
    }

    [Fact]
    public async Task Unlock_of_another_accounts_take_is_not_found()
    {
        using var h = new TestHarness(Now);
        var owner = SeedUser(h);
        var stranger = SeedUser(h, "bola@example.com");
        Buy(h, stranger, songs: 1);
        AddJob(h, owner, "job-a", SongAccess.Locked);

        Assert.Equal("TRANS_JOB_NOT_FOUND", (await Unlock(h, stranger, "job-a")).Error.Code);
        Assert.Equal(1, await Remaining(h, stranger));
        Assert.Null(h.Db.TranscriptionJobs.AsNoTracking().Single(j => j.JobId == "job-a").CreditUnlockedAtUtc);
    }

    [Fact]
    public async Task Double_unlock_spends_once()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        AddJob(h, user, "job-a", SongAccess.Locked);
        Buy(h, user, songs: 2);

        var first = await Unlock(h, user, "job-a");
        var second = await Unlock(h, user, "job-a");

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess); // not locked any more: answered as it is, nothing spent
        Assert.Equal("whole", second.Value.Access!.State);
        Assert.Equal(1, await Remaining(h, user));
    }

    [Fact]
    public async Task Unlock_of_a_rough_read_opens_it_and_keeps_the_credit()
    {
        // R8: a paid unlock whose whole read is under the floor (past its low-accuracy passes, so it settled charged) is
        // stamped rough as it is unlocked, and a rough take spends no credit.
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        var job = AddJob(h, user, "job-a", SongAccess.FreePart, confidence: 0.1);
        job.ConsumeTrial(Now.AddMinutes(-1));
        h.Db.SaveChanges();
        Buy(h, user, songs: 1);

        var unlocked = await Unlock(h, user, "job-a");

        Assert.True(unlocked.IsSuccess);
        Assert.Equal(WholeNotes, unlocked.Value.Result!.Notes.Count);
        var row = h.Db.TranscriptionJobs.AsNoTracking().Single(j => j.JobId == "job-a");
        Assert.NotNull(row.CreditUnlockedAtUtc);
        Assert.NotNull(row.LowAccuracyWaivedAtUtc);
        Assert.Equal(1, await Remaining(h, user));
    }

    [Fact]
    public async Task A_store_preview_standing_in_cannot_be_unlocked_by_tap_or_checkout()
    {
        // YouTube refused the song and the store's 30-second preview stood in: not the song asked for, never opened.
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        AddJob(h, user, "job-preview", SongAccess.Locked, preview: true);
        Buy(h, user, songs: 1);
        var plan = AddPlan(h, "one_song_ngn_v3", 150_000, songs: 1);
        var payments = h.Db.PaymentTransactions.Count();

        var tapped = await Unlock(h, user, "job-preview");
        var checkout = await Checkout(h, user, plan, "job-preview");

        Assert.Equal("TRANS_PREVIEW_NOT_UNLOCKABLE", tapped.Error.Code);
        Assert.Equal(ErrorType.Conflict, tapped.Error.Type);
        Assert.Contains("Record the song or upload its audio file instead", tapped.Error.Message);
        Assert.Equal("TRANS_PREVIEW_NOT_UNLOCKABLE", checkout.Error.Code);
        Assert.Equal(payments, h.Db.PaymentTransactions.Count());
        Assert.Null(h.Db.TranscriptionJobs.AsNoTracking().Single(j => j.JobId == "job-preview").CreditUnlockedAtUtc);
        Assert.Equal(1, await Remaining(h, user));
    }

    // ---------------------------------------------------------------- a payment and a filing crossing

    [Fact]
    public async Task A_sheet_filed_cut_reads_whole_once_its_take_is_opened()
    {
        // The filed row missed the unlock (a payment and the filing crossing): its owner reads it whole all the same.
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        AddJob(h, user, "job-a", SongAccess.Locked);
        h.Backing.Refuse = false; // the upload's backing is kept with its sheet
        await JobGet(h, user, "job-a"); // filed cut
        var sheetId = h.Db.Transcriptions.AsNoTracking().Single(t => t.SourceJobId == "job-a").Id;
        h.Db.TranscriptionJobs.Single(j => j.JobId == "job-a").UnlockWithCredit(Now); // the take only
        h.Db.SaveChanges();
        Assert.False(h.Db.Transcriptions.AsNoTracking().Single(t => t.Id == sheetId).Unlocked);
        var owner = new StubCurrentUser(user.Id);

        var one = (await new GetTranscriptionQueryHandler(h.Db, owner, h.Clock).Handle(new GetTranscriptionQuery(sheetId), default)).Value;
        var row = (await new GetLibraryQueryHandler(h.Db, owner, h.Clock).Handle(new GetLibraryQuery(), default)).Value.Single();

        Assert.Equal("whole", one.Access!.State);
        Assert.Equal(WholeNotes, one.Notes!.Count);
        Assert.True(one.ProFeatures);
        Assert.Equal("whole", row.Access!.State);
        Assert.True(one.HasBacking);
        Assert.True((await new GetSheetBackingQueryHandler(h.Db, owner, h.Backing, h.Clock)
            .Handle(new GetSheetBackingQuery(sheetId), default)).IsSuccess);
    }

    [Fact]
    public async Task A_payment_and_a_filing_that_cross_leave_the_sheet_whole_for_everyone()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);

        // The filing commits second: it read the take before the payment opened it, and looks again after its save.
        var job = AddJob(h, user, "job-a", SongAccess.Locked);
        await using (var payment = new ApplicationDbContext(h.Options))
        {
            payment.TranscriptionJobs.Single(j => j.JobId == "job-a").UnlockWithCredit(Now);
            await payment.SaveChangesAsync();
        }
        Assert.Null(job.CreditUnlockedAtUtc); // the filing's copy is stale
        var (filed, _) = await LibraryFiling.FileOnceAsync(h.Db, h.QuotaGate, h.Clock, h.Backing, job, Whole(0.9), default);
        Assert.True(await SharedWhole(h, filed!.Id, "share-a"));

        // The payment commits second: the sheet was filed cut after the payment looked for it, and the payment looks again.
        AddJob(h, user, "job-b", SongAccess.Locked);
        await JobGet(h, user, "job-b"); // filed cut
        var plan = AddPlan(h, "one_song_ngn_v3", 150_000, songs: 1);
        var tx = PaymentTransaction.Create(user.Id, plan.Id, PaymentProvider.Paystack, "checkout:NF_b", "NF_b", 150_000, "NGN", Now.AddMinutes(-5));
        tx.AttachCheckout("ps_b", "https://checkout.paystack.com/b", "{}", Now.AddMinutes(-5));
        tx.OpensJob("job-b");
        h.Db.PaymentTransactions.Add(tx);
        h.Db.TranscriptionJobs.Single(j => j.JobId == "job-b").UnlockWithCredit(Now); // opened, its sheet not seen
        h.Db.SaveChanges();
        var sheetB = h.Db.Transcriptions.AsNoTracking().Single(t => t.SourceJobId == "job-b").Id;
        Assert.False(await SharedWhole(h, sheetB, "share-b"));

        await Fulfil(h, tx);

        Assert.True(await SharedWhole(h, sheetB, "share-b"));
    }

    // ---------------------------------------------------------------- the checkout that names a take

    [Fact]
    public async Task Paying_with_unlockJobId_unlocks_that_job()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        AddJob(h, user, "job-a", SongAccess.Locked);
        await JobGet(h, user, "job-a"); // filed, locked
        var plan = AddPlan(h, "one_song_ngn_v3", 150_000, songs: 1);

        var session = await Checkout(h, user, plan, "job-a");
        Assert.True(session.IsSuccess, session.IsFailure ? session.Error.Code : "");
        var tx = h.Db.PaymentTransactions.Single();
        Assert.Equal("job-a", tx.UnlockJobId);

        await Fulfil(h, tx);

        var row = h.Db.TranscriptionJobs.AsNoTracking().Single(j => j.JobId == "job-a");
        Assert.NotNull(row.CreditUnlockedAtUtc);
        Assert.True(h.Db.Transcriptions.AsNoTracking().Single(t => t.SourceJobId == "job-a").Unlocked);
        Assert.Equal(0, await Remaining(h, user));
        Assert.Equal("whole", (await JobGet(h, user, "job-a")).Access!.State);

        // The receipt is one song's, and says the song chosen is unlocked.
        var receipt = Assert.Single(h.Email.Receipts);
        Assert.Equal((1, true), (receipt.Songs, receipt.SongUnlocked));
    }

    [Fact]
    public async Task A_failed_reopen_of_the_sheet_after_the_payment_still_sends_the_receipt()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        // The race the second save is for: the take opened (a tap), its sheet filed cut, then the payment naming it lands.
        AddJob(h, user, "job-b", SongAccess.Locked);
        await JobGet(h, user, "job-b"); // filed cut
        var plan = AddPlan(h, "one_song_ngn_v3", 150_000, songs: 1);
        var tx = PaymentTransaction.Create(user.Id, plan.Id, PaymentProvider.Paystack, "checkout:NF_b", "NF_b", 150_000, "NGN", Now.AddMinutes(-5));
        tx.AttachCheckout("ps_b", "https://checkout.paystack.com/b", "{}", Now.AddMinutes(-5));
        tx.OpensJob("job-b");
        h.Db.PaymentTransactions.Add(tx);
        h.Db.TranscriptionJobs.Single(j => j.JobId == "job-b").UnlockWithCredit(Now);
        var e = WebhookEvent.Receive(PaymentProvider.Paystack, "evt_NF_b", "charge.success", tx.Reference, "{}", Now);
        h.Db.WebhookEvents.Add(e);
        h.Db.SaveChanges();

        // The payment commits; the sheet's own save after it fails.
        await using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>(h.Options)
            .AddInterceptors(new FailSheetOnlySave()).Options);
        var result = await new ProcessWebhookEventCommandHandler(db, new FakeGateway(Paid(150_000)), h.Clock, h.Email)
            .Handle(new ProcessWebhookEventCommand(e.Id), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(PaymentStatus.Completed, h.Db.PaymentTransactions.AsNoTracking().Single().Status);
        Assert.Single(h.Email.Receipts);
        // R14: the take reads whole all the same.
        Assert.Equal("whole", (await JobGet(h, user, "job-b")).Access!.State);
    }

    /// <summary>Fails a save that changes sheets and no payment: the reopen that runs after a payment's commit.</summary>
    private sealed class FailSheetOnlySave : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var changed = eventData.Context!.ChangeTracker.Entries()
                .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList();
            if (changed.Count > 0 && changed.All(x => x.Entity is Transcription))
                throw new DbUpdateException("The database went away.");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task UnlockJobId_of_another_account_is_refused_at_checkout()
    {
        using var h = new TestHarness(Now);
        var owner = SeedUser(h);
        var stranger = SeedUser(h, "bola@example.com");
        AddJob(h, owner, "job-a", SongAccess.Locked);
        AddJob(h, stranger, "job-done", SongAccess.Locked);
        h.Db.TranscriptionJobs.Single(j => j.JobId == "job-done").UnlockWithCredit(Now);
        h.Db.SaveChanges();
        var plan = AddPlan(h, "one_song_ngn_v3", 150_000, songs: 1);

        Assert.Equal("TRANS_JOB_NOT_FOUND", (await Checkout(h, stranger, plan, "job-a")).Error.Code);
        Assert.Equal("SONG_NOT_LOCKED", (await Checkout(h, stranger, plan, "job-done")).Error.Code);
        Assert.Empty(h.Db.PaymentTransactions);
    }

    [Fact]
    public async Task Pack_buys_five_and_unlocks_the_named_job_with_one()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        AddJob(h, user, "job-a", SongAccess.FreePart);
        var pack = AddPlan(h, "songs_5_ngn", 600_000, songs: 5);

        Assert.True((await Checkout(h, user, pack, "job-a")).IsSuccess);
        await Fulfil(h, h.Db.PaymentTransactions.Single());

        Assert.NotNull(h.Db.TranscriptionJobs.AsNoTracking().Single(j => j.JobId == "job-a").CreditUnlockedAtUtc);
        var credits = await TrialUsage.CountSongCreditsAsync(h.Db, user.Id, h.Clock.UtcNow);
        Assert.Equal((5, 1, 4), (credits.Bought, credits.Spent, credits.Remaining));
        Assert.Single(h.Db.LedgerEntries);

        // The receipt and the admins' push name five songs, not one.
        var receipt = Assert.Single(h.Email.Receipts);
        Assert.Equal((5, true), (receipt.Songs, receipt.SongUnlocked));
        var facts = Assert.Single(await NoteFusion.Application.Admin.PaymentAlerts.PaymentAlertFactsReader.ReadAsync(
            h.Db, [h.Db.PaymentTransactions.Single().Id], default));
        Assert.Equal(5, facts.Songs);
        Assert.EndsWith("just bought 5 songs.", NoteFusion.Application.Admin.PaymentAlerts.PaymentPushCopy.Single(facts, hideNames: false).Body);
    }

    [Fact]
    public async Task Checkout_fulfilment_and_tap_at_once_spend_once()
    {
        using var world = new FileWorld();
        var (userId, txId, eventId) = world.Seed();

        // The webhook's fulfilment, naming the take, and the owner tapping Unlock on it again and again, all at once.
        var gate = new InProcessQuotaGate();
        var tasks = new List<Task>();
        using var start = new ManualResetEventSlim();
        tasks.Add(Task.Run(async () =>
        {
            start.Wait();
            await using var db = world.Open();
            var result = await new ProcessWebhookEventCommandHandler(db, new FakeGateway(Paid(150_000)), world.Clock, new RecordingEmailSender())
                .Handle(new ProcessWebhookEventCommand(eventId), default);
            Assert.True(result.IsSuccess);
        }));
        var taps = Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
        {
            start.Wait();
            await using var db = world.Open();
            return await new UnlockSongCommandHandler(Api(), db, new StubCurrentUser(userId), world.Clock, gate, new RecordingBackingStorage())
                .Handle(new UnlockSongCommand("job-a"), default);
        })).ToList();
        start.Set();
        await Task.WhenAll(tasks.Concat(taps));

        Assert.All(taps, t => Assert.True(t.Result.IsSuccess || t.Result.Error.Code == "BILLING_NO_SONG_CREDITS"));
        await using var check = world.Open();
        Assert.Equal(PaymentStatus.Completed, check.PaymentTransactions.Single(t => t.Id == txId).Status);
        Assert.NotNull(check.TranscriptionJobs.Single(j => j.JobId == "job-a").CreditUnlockedAtUtc);
        var credits = await TrialUsage.CountSongCreditsAsync(check, userId, world.Clock.UtcNow);
        Assert.Equal((1, 1, 0), (credits.Bought, credits.Spent, credits.Remaining));
        Assert.Equal(0, gate.ActiveKeys);
    }

    // ---------------------------------------------------------------- the plans, by the switch

    [Fact]
    public async Task Naira_one_song_is_1500_and_the_old_code_is_retired()
    {
        // Pay per song on: the ₦1,500 song and the packs; the ₦3,000 code off sale, its row kept for its buyers' receipts.
        using var h = new TestHarness(Now);
        await Seed(h, payPerSong: false); // today's catalogue, as deployed

        await Seed(h, payPerSong: true);

        var plans = await h.Db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code);
        Assert.False(plans["one_song_ngn_v2"].IsActive);
        Assert.Equal(300_000, plans["one_song_ngn_v2"].AmountMinor);
        Assert.Equal((150_000L, "NGN", BillingInterval.Single, 1, true),
            (plans["one_song_ngn_v3"].AmountMinor, plans["one_song_ngn_v3"].Currency, plans["one_song_ngn_v3"].Interval,
             plans["one_song_ngn_v3"].Songs, plans["one_song_ngn_v3"].IsActive));
        Assert.Equal((600_000L, 5, true), (plans["songs_5_ngn"].AmountMinor, plans["songs_5_ngn"].Songs, plans["songs_5_ngn"].IsActive));
        Assert.Equal((799L, 5, true), (plans["songs_5_usd"].AmountMinor, plans["songs_5_usd"].Songs, plans["songs_5_usd"].IsActive));
        Assert.Equal((199L, 1, true), (plans["one_song_usd"].AmountMinor, plans["one_song_usd"].Songs, plans["one_song_usd"].IsActive));

        // The ₦3,000 code is not sold while the switch is on.
        var buyer = SeedUser(h);
        Assert.Equal("BILLING_PLAN_NOT_FOUND", (await Checkout(h, buyer, plans["one_song_ngn_v2"], null)).Error.Code);
        Assert.True((await Checkout(h, buyer, plans["one_song_ngn_v3"], null)).IsSuccess);
    }

    [Fact]
    public async Task Price_list_and_checkout_are_todays_while_the_switch_is_off()
    {
        using var h = new TestHarness(Now);
        await Seed(h, payPerSong: false);
        var naira = SeedUser(h);
        var dollars = SeedUser(h, "kate@example.com", "GB");

        // Deployed off: no pay-per-song row exists, and the lists are today's.
        Assert.DoesNotContain(h.Db.Plans.AsNoTracking(), p => p.Code == "one_song_ngn_v3" || p.Code.StartsWith("songs_5"));
        Assert.Equal([("one_song_ngn_v2", 300_000L)], (await Singles(h, naira)).Select(p => (p.Code, p.AmountMinor)));
        Assert.Equal([("one_song_usd", 199L)], (await Singles(h, dollars)).Select(p => (p.Code, p.AmountMinor)));
        var publicSingle = (await new GetPublicPricingQueryHandler(h.Db, new StubCountryResolver()).Handle(new GetPublicPricingQuery(), default))
            .Value.Single;
        Assert.Equal("one_song_usd", publicSingle!.Code);

        // Turned on and off again: the ₦3,000 song is back on sale, the ₦1,500 one and the packs off, their rows kept.
        await Seed(h, payPerSong: true);
        await Seed(h, payPerSong: false);
        var plans = await h.Db.Plans.AsNoTracking().ToDictionaryAsync(p => p.Code);
        Assert.Equal([("one_song_ngn_v2", 300_000L)], (await Singles(h, naira)).Select(p => (p.Code, p.AmountMinor)));
        Assert.Equal(["one_song_usd"], (await Singles(h, dollars)).Select(p => p.Code));
        Assert.Equal("BILLING_PLAN_NOT_FOUND", (await Checkout(h, naira, plans["songs_5_ngn"], null)).Error.Code);
        Assert.Equal("BILLING_PLAN_NOT_FOUND", (await Checkout(h, naira, plans["one_song_ngn_v3"], null)).Error.Code);
        Assert.Equal("BILLING_PLAN_NOT_FOUND", (await Checkout(h, dollars, plans["songs_5_usd"], null)).Error.Code);
        Assert.Empty(h.Db.PaymentTransactions);
        Assert.True((await Checkout(h, naira, plans["one_song_ngn_v2"], null)).IsSuccess);
        Assert.Equal(300_000, h.Db.PaymentTransactions.Single().AmountMinor);
    }

    [Fact]
    public async Task Single_plans_list_the_pack_only_to_a_client_that_asks_and_never_to_pro()
    {
        using var h = new TestHarness(Now);
        await Seed(h, payPerSong: true);
        var naira = SeedUser(h);
        var dollars = SeedUser(h, "kate@example.com", "GB");
        var member = SeedUser(h, "pro@example.com");
        var pro = h.Db.Plans.Single(p => p.Code == "pro_monthly_ngn");
        h.Db.Subscriptions.Add(Subscription.Start(member.Id, pro.Id, PaymentProvider.Paystack, Now.AddDays(-1), Now.AddDays(29), null, Now.AddDays(-1)));
        h.Db.SaveChanges();

        // ?packs=true: the one song and the pack.
        Assert.Equal([("one_song_ngn_v3", 150_000L, 1), ("songs_5_ngn", 600_000L, 5)],
            (await Singles(h, naira, packs: true)).Select(p => (p.Code, p.AmountMinor, p.Songs)));
        Assert.Equal([("one_song_usd", 199L, 1), ("songs_5_usd", 799L, 5)],
            (await Singles(h, dollars, packs: true)).Select(p => (p.Code, p.AmountMinor, p.Songs)));
        Assert.Empty(await Singles(h, member, packs: true));

        // No flag (a build in people's hands, which labels every plan here "Just this song"): the one song alone.
        Assert.Equal([("one_song_ngn_v3", 150_000L, 1)], (await Singles(h, naira)).Select(p => (p.Code, p.AmountMinor, p.Songs)));
        Assert.Equal([("one_song_usd", 199L, 1)], (await Singles(h, dollars)).Select(p => (p.Code, p.AmountMinor, p.Songs)));
        Assert.Empty(await Singles(h, member));

        // The pack's checkout is open all the same.
        var pack = h.Db.Plans.Single(p => p.Code == "songs_5_ngn");
        var session = await Checkout(h, naira, pack, null);
        Assert.True(session.IsSuccess, session.IsFailure ? session.Error.Code : "");

        // The main list never carries either.
        var main = await new GetPlansQueryHandler(h.Db, new StubCurrentUser(naira.Id), h.Clock).Handle(new GetPlansQuery(), default);
        Assert.DoesNotContain(main.Value, p => p.Interval == BillingInterval.Single);
        Assert.All(main.Value, p => Assert.Equal(1, p.Songs));
    }

    // ---------------------------------------------------------------- Trim, once

    [Fact]
    public async Task Unlocked_song_may_be_trimmed_once()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        AddJob(h, user, "job-a", SongAccess.Locked);
        Buy(h, user, songs: 1);
        Assert.True((await Unlock(h, user, "job-a")).IsSuccess);
        var api = Api();
        api.SubmitAsync(Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<TranscribeOptions>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success("job-trim"));

        var trimmed = await Trim(h, user, api, "job-a");

        Assert.True(trimmed.IsSuccess, trimmed.IsFailure ? trimmed.Error.Code : "");
        await api.Received(1).SubmitAsync(Arg.Any<Stream>(), Arg.Any<string>(),
            Arg.Is<TranscribeOptions>(o => o.StartSeconds == 10 && o.EndSeconds == 40 && o.FreePartSeconds == null),
            Arg.Any<CancellationToken>());
        var job = h.Db.TranscriptionJobs.AsNoTracking().Single(j => j.JobId == "job-trim");
        Assert.Equal((SongAccess.Whole, "job-a"), (job.Access, job.TrimOfJobId));
        Assert.NotNull(h.Db.TranscriptionJobs.AsNoTracking().Single(j => j.JobId == "job-a").TrimUsedAtUtc);

        // Done, it is read whole and costs nothing: no credit, no month's take, no locked slot.
        var done = await JobGet(h, user, "job-trim", api);
        Assert.Equal("whole", done.Access!.State);
        var row = h.Db.TranscriptionJobs.AsNoTracking().Single(j => j.JobId == "job-trim");
        Assert.Null(row.TrialConsumedAtUtc);
        Assert.Null(row.CreditUnlockedAtUtc);
        Assert.Equal(0, await Remaining(h, user));
        Assert.True((await TrialUsage.ReadFreeTakeAsync(h.Db, user.Id, Phone(user), h.Clock.UtcNow)).Available);
    }

    [Fact]
    public async Task Second_trim_is_Pro_only()
    {
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        AddJob(h, user, "job-a", SongAccess.Locked);
        AddJob(h, user, "job-b", SongAccess.Locked);
        Buy(h, user, songs: 1);
        Assert.True((await Unlock(h, user, "job-a")).IsSuccess);
        var api = Api();
        api.SubmitAsync(Arg.Any<Stream>(), Arg.Any<string>(), Arg.Any<TranscribeOptions>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success("job-trim-1"), Result.Success("job-trim-2"));
        Assert.True((await Trim(h, user, api, "job-a")).IsSuccess);

        Assert.Equal("PRO_REQUIRED_TRIM", (await Trim(h, user, api, "job-a")).Error.Code);   // its one Trim is spent
        Assert.Equal("PRO_REQUIRED_TRIM", (await Trim(h, user, api, "job-b")).Error.Code);   // never unlocked
        Assert.Equal("PRO_REQUIRED_TRIM", (await Trim(h, user, api, null)).Error.Code);      // no song named
        Assert.Equal("PRO_REQUIRED_TRIM", (await Trim(h, SeedUser(h, "bola@example.com"), api, "job-a")).Error.Code);
        Assert.Single(h.Db.TranscriptionJobs.AsNoTracking().Where(j => j.TrimOfJobId != null));
    }

    [Fact]
    public async Task Trim_of_an_unlocked_song_with_its_voice_lifted_out_spends_no_song()
    {
        // Both clients resend the take's "separate" on a Trim: the unlock paid for it, so no song credit is asked for
        // (it used to answer BILLING_SONG_CREDITS_EXHAUSTED) and none is spent.
        using var h = new TestHarness(Now);
        var user = SeedUser(h);
        AddJob(h, user, "job-a", SongAccess.Locked);
        Buy(h, user, songs: 2);
        Assert.True((await Unlock(h, user, "job-a")).IsSuccess);
        Assert.Equal(1, await Remaining(h, user));
        var api = Api();
        TranscribeOptions? sent = null;
        api.SubmitAsync(Arg.Any<Stream>(), Arg.Any<string>(), Arg.Do<TranscribeOptions>(o => sent = o), Arg.Any<CancellationToken>())
            .Returns(Result.Success("job-trim-1"), Result.Success("job-trim-2"));

        var trim = await Trim(h, user, api, "job-a", separate: true);
        Assert.True(trim.IsSuccess, trim.IsFailure ? trim.Error.Code : "");
        Assert.True(sent!.Separate);
        Assert.Equal(1, await Remaining(h, user));
        Assert.NotEqual(TranscriptionJobKind.Song, h.Db.TranscriptionJobs.AsNoTracking().Single(j => j.JobId == "job-trim-1").Kind);

        Assert.Equal("PRO_REQUIRED_TRIM", (await Trim(h, user, api, "job-a", separate: true)).Error.Code);   // its one Trim is spent
        Assert.Equal(1, await Remaining(h, user));
    }

    // ---------------------------------------------------------------- fixtures

    private static User SeedUser(TestHarness h, string email = "ada@example.com", string country = "NG")
    {
        var user = User.Create("Ada Singer", email, "hash", Now.AddDays(-30));
        user.RecordCountry(country);
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static string Phone(User user) => StubDeviceFingerprint.OwnPhone(user.Id);

    /// <summary>A free account's finished take, settled with its free part banked beside it.</summary>
    private static TranscriptionJob AddJob(
        TestHarness h, User user, string jobId, SongAccess access, bool settle = true, double confidence = 0.9,
        bool preview = false)
    {
        var job = TranscriptionJob.Record(jobId, user.Id, Now.AddMinutes(-5), Phone(user));
        job.StampAccess(access);
        if (settle)
        {
            var whole = Whole(confidence);
            if (preview)
                whole = whole with { Source = new SourceDto("youtube", "https://youtu.be/x", "Song", "Artist", null, Preview: true) };
            job.Settle(TranscriptionResultCache.Serialize(whole), Now.AddMinutes(-1),
                freePartJson: TranscriptionResultCache.SerializeFreePart(whole));
        }
        h.Db.TranscriptionJobs.Add(job);
        h.Db.SaveChanges();
        return job;
    }

    private static Plan AddPlan(TestHarness h, string code, long amountMinor, int songs)
    {
        var plan = Plan.Create(Guid.NewGuid(), code, songs == 1 ? "One song" : $"{songs} songs", amountMinor, "NGN",
            BillingInterval.Single, songs: songs);
        h.Db.Plans.Add(plan);
        h.Db.SaveChanges();
        return plan;
    }

    /// <summary>A fulfilled purchase of <paramref name="songs"/> song credits, as the ledger records it.</summary>
    private static void Buy(TestHarness h, User user, int songs)
    {
        var plan = AddPlan(h, $"songs_{Guid.NewGuid():N}", 150_000, songs);
        var reference = $"NF_{Guid.NewGuid():N}";
        var tx = PaymentTransaction.Create(user.Id, plan.Id, PaymentProvider.Paystack, $"checkout:{reference}", reference, 150_000, "NGN", Now.AddMinutes(-2));
        h.Db.PaymentTransactions.Add(tx);
        h.Db.LedgerEntries.Add(LedgerEntry.Create(
            user.Id, tx.Id, LedgerDirection.Credit, LedgerEntryReason.TranscriptionPurchase, 150_000, "NGN", plan.Name, Now.AddMinutes(-2)));
        h.Db.SaveChanges();
    }

    private static async Task<int> Remaining(TestHarness h, User user)
        => (await TrialUsage.CountSongCreditsAsync(h.Db, user.Id, h.Clock.UtcNow)).Remaining;

    private static Task<Result<TranscriptionJobDto>> Unlock(TestHarness h, User user, string jobId)
        => new UnlockSongCommandHandler(Api(), h.Db, new StubCurrentUser(user.Id), h.Clock, h.QuotaGate, h.Backing)
            .Handle(new UnlockSongCommand(jobId), default);

    private static async Task<TranscriptionJobDto> JobGet(TestHarness h, User user, string jobId, ITranscriptionApi? api = null)
    {
        var read = await new GetTranscriptionJobQueryHandler(api ?? Api(), h.Db, new StubCurrentUser(user.Id), h.Clock, h.QuotaGate, h.Backing)
            .Handle(new GetTranscriptionJobQuery(jobId), default);
        Assert.True(read.IsSuccess, read.IsFailure ? read.Error.Code : "");
        return read.Value;
    }

    private static Task<Result<CheckoutSessionDto>> Checkout(TestHarness h, User user, Plan plan, string? unlockJobId)
        => new InitiateCheckoutCommandHandler(h.Db, new StubCurrentUser(user.Id), new FakeGateway(), h.Clock, new BillingSettings(), h.Email)
            .Handle(new InitiateCheckoutCommand(plan.Id, UnlockJobId: unlockJobId), default);

    private static async Task Fulfil(TestHarness h, PaymentTransaction tx)
    {
        var e = WebhookEvent.Receive(PaymentProvider.Paystack, $"evt_{tx.Reference}", "charge.success", tx.Reference, "{}", Now);
        h.Db.WebhookEvents.Add(e);
        await h.Db.SaveChangesAsync();
        var result = await new ProcessWebhookEventCommandHandler(h.Db, new FakeGateway(Paid(tx.AmountMinor)), h.Clock, h.Email)
            .Handle(new ProcessWebhookEventCommand(e.Id), default);
        Assert.True(result.IsSuccess);
    }

    private static GatewayVerification Paid(long amountMinor) => new(
        Succeeded: true, AmountMinor: amountMinor, Currency: "NGN", ProviderReference: "ps_song",
        ProviderSubscriptionRef: null, Raw: "{}", Terminal: true);

    private static Task<Result<string>> Trim(TestHarness h, User user, ITranscriptionApi api, string? trimOf, bool separate = false)
        => new SubmitTranscriptionCommandHandler(
                api, h.Db, new StubCurrentUser(user.Id), h.Clock, new StubDeviceFingerprint(Phone(user)),
                h.DeviceRegister, h.Activity(user.Id), h.QuotaGate, pricing: new PricingSettings { PayPerSong = true })
            .Handle(new SubmitTranscriptionCommand(new MemoryStream([1, 2, 3]), "take.m4a", TranscriptionMode.Melody, null, null,
                Separate: separate, StartSeconds: 10, EndSeconds: 40, TrimOfJobId: trimOf), default);

    private static async Task<IReadOnlyList<PlanDto>> Singles(TestHarness h, User user, bool packs = false)
        => (await new GetPlansQueryHandler(h.Db, new StubCurrentUser(user.Id), h.Clock).Handle(new GetPlansQuery(Single: true, Packs: packs), default)).Value;

    /// <summary>Whether a sheet's share link hands out the whole sheet (its owner shares it under <paramref name="token"/>).</summary>
    private static async Task<bool> SharedWhole(TestHarness h, Guid sheetId, string token)
    {
        var sheet = h.Db.Transcriptions.Single(t => t.Id == sheetId);
        if (sheet.ShareToken is null)
        {
            sheet.Share(token, Now);
            h.Db.SaveChanges();
        }
        var shared = await new GetSharedTranscriptionQueryHandler(h.Db).Handle(new GetSharedTranscriptionQuery(sheet.ShareToken!), default);
        return shared.Value.Notes.Count == WholeNotes;
    }

    private static async Task Seed(TestHarness h, bool payPerSong)
    {
        var services = new ServiceCollection();
        services.AddSingleton(h.Db);
        services.AddSingleton<IDateTimeProvider>(h.Clock);
        services.AddSingleton(new PricingSettings { PayPerSong = payPerSong });
        await new BillingSeeder(services.BuildServiceProvider(), NullLogger<BillingSeeder>.Instance).StartAsync(default);
    }

    /// <summary>The worker: every job done with the whole result and its free part.</summary>
    private static ITranscriptionApi Api()
    {
        var api = Substitute.For<ITranscriptionApi>();
        api.GetJobAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(c => Result.Success(new TranscriptionJobDto(c.Arg<string>(), TranscriptionStatus.Done, 1, Whole(0.9))));
        return api;
    }

    private static TranscriptionResultDto Whole(double confidence)
    {
        var notes = Enumerable.Range(0, WholeNotes).Select(i => new NoteEventDto(60, i * 4, 4, 1, "d", "", 0.9)).ToList();
        var part = new FreePartDto(30, notes.Take(FreeNotes).ToList(), ["Doh is C  4/4", "| part |"], "<part/>", null, null, 90);
        return new TranscriptionResultDto(
            "C major", 0.9, 60, "4/4", "<whole/>", "TUlESQ==", notes, ["Doh is C  4/4", "| whole |"], confidence,
            BeatTimesSec: Enumerable.Range(0, 121).Select(i => (double)i).ToList(),
            Separated: true,
            BackingAudioBase64: "QkFDSw==",
            HasBacking: true,
            FreePart: part);
    }

    /// <summary>A gateway that opens every checkout and confirms every payment with the given answer.</summary>
    private sealed class FakeGateway(GatewayVerification? answer = null) : IPaymentGatewayFactory, IPaymentGateway
    {
        public PaymentProvider Provider => PaymentProvider.Paystack;
        public IReadOnlyCollection<string> SupportedCurrencies { get; } = ["NGN", "USD"];
        public IPaymentGateway Resolve(PaymentProvider provider) => this;
        public Result<IPaymentGateway> SelectForCurrency(string currency) => Result.Success<IPaymentGateway>(this);

        public Task<Result<GatewayInitiation>> InitiateAsync(GatewayInitiationRequest request, CancellationToken ct)
            => Task.FromResult(Result.Success(new GatewayInitiation("https://checkout.paystack.com/s", "ps_1", "{}")));

        public Task<Result<GatewayVerification>> VerifyAsync(GatewayVerificationRequest request, CancellationToken ct)
            => Task.FromResult(Result.Success(answer!));
    }

    /// <summary>
    /// One database on disk, opened by each request as its own context, as the API's requests each have: the fulfilment and
    /// the taps really overlap.
    /// </summary>
    private sealed class FileWorld : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"nf-unlock-{Guid.NewGuid():N}.db");

        public FixedClock Clock { get; } = new(Now);

        public FileWorld()
        {
            using var db = Open();
            db.Database.EnsureCreated();
            db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
        }

        public ApplicationDbContext Open()
            => new(new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseSqlite($"Data Source={_path};Default Timeout=30")
                .Options);

        /// <summary>A free account, its locked take settled and filed, and a paid checkout for one song naming it.</summary>
        public (Guid User, Guid Transaction, Guid Event) Seed()
        {
            using var db = Open();
            var user = User.Create("Ada Singer", "ada@example.com", "hash", Now.AddDays(-30));
            user.RecordCountry("NG");
            db.Users.Add(user);
            var job = TranscriptionJob.Record("job-a", user.Id, Now.AddMinutes(-5), StubDeviceFingerprint.OwnPhone(user.Id));
            job.StampAccess(SongAccess.Locked);
            var whole = Whole(0.9);
            job.Settle(TranscriptionResultCache.Serialize(whole), Now.AddMinutes(-20), freePartJson: TranscriptionResultCache.SerializeFreePart(whole));
            db.TranscriptionJobs.Add(job);
            var plan = Plan.Create(Guid.NewGuid(), "one_song_ngn_v3", "One song", 150_000, "NGN", BillingInterval.Single);
            db.Plans.Add(plan);
            var tx = PaymentTransaction.Create(user.Id, plan.Id, PaymentProvider.Paystack, "checkout:NF_a", "NF_a", 150_000, "NGN", Now.AddMinutes(-5));
            tx.AttachCheckout("ps_song", "https://checkout.paystack.com/x", "{}", Now.AddMinutes(-5));
            tx.OpensJob("job-a");
            db.PaymentTransactions.Add(tx);
            var e = WebhookEvent.Receive(PaymentProvider.Paystack, "evt_paid", "charge.success", tx.Reference, "{}", Now);
            db.WebhookEvents.Add(e);
            db.SaveChanges();
            return (user.Id, tx.Id, e.Id);
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            foreach (var file in new[] { _path, _path + "-wal", _path + "-shm" })
            {
                try { File.Delete(file); } catch (IOException) { /* a temp file */ }
            }
        }
    }
}
