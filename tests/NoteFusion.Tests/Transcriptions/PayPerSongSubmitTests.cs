using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.Transcriptions.Queries;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Transcriptions;

/// <summary>
/// Pay per song at submit (<see cref="PayPerSong"/>, <c>Pricing__PayPerSong</c>): a free account's first take of the UTC month
/// is its free part, every other take is locked, at most <see cref="PayPerSong.LockedPerDay"/> of those a day; every take is
/// read whole, up to Pro's fifteen minutes, links and songs included. Pro is shown whole, and with the switch off nothing changes.
/// </summary>
public class PayPerSongSubmitTests
{
    /// <summary>A Monday, 7 December 2026, noon UTC.</summary>
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    private const string Link = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";

    private static readonly PricingSettings On = new() { PayPerSong = true };

    // ---------------------------------------------------------------- the month's take

    [Fact]
    public async Task First_take_of_the_month_is_the_free_part()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h); // a fresh account: no trial is given while the switch is on
        var api = new FakeTranscriptionApi();

        var result = await Submit(h, user, api);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : "");
        var job = Assert.Single(h.Db.TranscriptionJobs);
        Assert.Equal(SongAccess.FreePart, job.Access);
        Assert.False(job.IsTrial);
        Assert.False(job.PaidByCredit);
        Assert.Equal(TranscribePriority.Normal, api.LastOptions!.Priority);
        Assert.Equal(PayPerSong.FreeSeconds, api.LastOptions.FreePartSeconds);
        Assert.Equal(SongCredits.ProMaxSeconds, api.LastOptions.MaxSeconds);
    }

    [Fact]
    public async Task Second_take_is_locked_in_the_locked_lane()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeTranscriptionApi();

        Assert.True((await Submit(h, user, api)).IsSuccess); // the month's take, still running: it holds its place
        var second = await Submit(h, user, api);

        Assert.True(second.IsSuccess, second.IsFailure ? second.Error.Message : "");
        var job = h.Db.TranscriptionJobs.Single(j => j.JobId == second.Value);
        Assert.Equal(SongAccess.Locked, job.Access);
        Assert.Equal(TranscribePriority.Locked, api.LastOptions!.Priority);
        Assert.Equal(PayPerSong.FreeSeconds, api.LastOptions.FreePartSeconds);
        Assert.Equal(SongCredits.ProMaxSeconds, api.LastOptions.MaxSeconds);
    }

    [Fact]
    public async Task A_failed_or_rough_free_part_does_not_use_the_month()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var failed = Job(h, user, SongAccess.FreePart, Now.AddDays(-2));
        failed.Settle(null, Now.AddDays(-2).AddMinutes(3));
        var rough = Job(h, user, SongAccess.FreePart, Now.AddDays(-1));
        rough.Settle("{}", Now.AddDays(-1).AddMinutes(3));
        rough.WaiveLowAccuracy(Now.AddDays(-1).AddMinutes(3));
        Job(h, user, SongAccess.FreePart, Now - TrialUsage.HeldFor - TimeSpan.FromMinutes(1)); // never settled, past its hold
        h.Db.SaveChanges();

        var result = await Submit(h, user);

        Assert.Equal(SongAccess.FreePart, AccessOf(h, result));
    }

    [Fact]
    public async Task Fourth_locked_take_in_a_day_is_refused()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        await h.Db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.TimeZone, "America/New_York"));
        Charged(h, user, Now.AddDays(-3));
        // Three locked takes in the last day: one done 20 hours ago, one done, one still running.
        var oldest = Job(h, user, SongAccess.Locked, Now.AddHours(-20));
        oldest.Settle("{}", Now.AddHours(-20).AddMinutes(2));
        var done = Job(h, user, SongAccess.Locked, Now.AddHours(-5));
        done.Settle("{}", Now.AddHours(-5).AddMinutes(2));
        Job(h, user, SongAccess.Locked, Now.AddMinutes(-10));
        // Not counted: one that failed, and one from more than a day ago.
        Job(h, user, SongAccess.Locked, Now.AddHours(-2)).Settle(null, Now.AddHours(-2).AddMinutes(1));
        Job(h, user, SongAccess.Locked, Now.AddHours(-25)).Settle("{}", Now.AddHours(-25).AddMinutes(1));
        h.Db.SaveChanges();
        var before = h.Db.TranscriptionJobs.Count();

        var result = await Submit(h, user);

        Assert.True(result.IsFailure);
        Assert.Equal("BILLING_LOCKED_TAKES_LIMIT", result.Error.Code);
        // The oldest of the three frees its place 24 hours after it was sent: Monday 16:00 UTC, 11am in New York.
        Assert.Contains("Monday at 11am", result.Error.Message);
        Assert.Equal(before, h.Db.TranscriptionJobs.Count());
    }

    [Fact]
    public async Task Third_locked_take_in_a_day_is_still_taken()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        Charged(h, user, Now.AddDays(-3));
        Job(h, user, SongAccess.Locked, Now.AddHours(-3)).Settle("{}", Now.AddHours(-3).AddMinutes(2));
        Job(h, user, SongAccess.Locked, Now.AddHours(-1));
        h.Db.SaveChanges();

        var result = await Submit(h, user);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : "");
        Assert.Equal(SongAccess.Locked, h.Db.TranscriptionJobs.Single(j => j.JobId == result.Value).Access);
    }

    [Fact]
    public async Task Free_take_used_on_one_account_is_used_for_the_same_device_and_inbox()
    {
        using var h = new TestHarness(Now);
        var first = Seed(h, "ada@gmail.com");
        var samePhone = Seed(h, "other@example.com");
        var sameInbox = Seed(h, "a.da+choir@gmail.com");
        var stranger = Seed(h, "stranger@example.com");
        Charged(h, first, Now.AddDays(-2), device: "phone-a");

        var onThePhone = await Submit(h, samePhone, device: "phone-a");
        var onTheInbox = await Submit(h, sameInbox, device: "phone-c");
        var elsewhere = await Submit(h, stranger, device: "phone-d");

        Assert.Equal(SongAccess.Locked, AccessOf(h, onThePhone));
        Assert.Equal(SongAccess.Locked, AccessOf(h, onTheInbox));
        Assert.Equal(SongAccess.FreePart, AccessOf(h, elsewhere));
    }

    [Fact]
    public async Task Month_turns_at_midnight_UTC_on_the_first()
    {
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), FreeTier.MonthStart(Now));
        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), FreeTier.NextMonth(Now));
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            FreeTier.MonthStart(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)));
        Assert.Equal(new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc),
            FreeTier.MonthStart(new DateTime(2026, 11, 30, 23, 59, 59, DateTimeKind.Utc)));

        var lastMinute = new DateTime(2026, 11, 30, 23, 59, 0, DateTimeKind.Utc);
        using var h = new TestHarness(lastMinute);
        var user = Seed(h);
        Charged(h, user, new DateTime(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc));

        var november = await Submit(h, user);
        h.Clock.UtcNow = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var december = await Submit(h, user);

        Assert.Equal(SongAccess.Locked, AccessOf(h, november));
        Assert.Equal(SongAccess.FreePart, AccessOf(h, december));
        var take = await TrialUsage.ReadFreeTakeAsync(h.Db, user.Id, StubDeviceFingerprint.OwnPhone(user.Id), h.Clock.UtcNow);
        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), take.ResetsAtUtc);
    }

    // ---------------------------------------------------------------- what every take may be

    [Fact]
    public async Task A_link_and_a_separated_upload_are_allowed_and_read_to_fifteen_minutes()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        // Its one free link preview long gone, and no transcription bought: today both would be refused.
        var preview = TranscriptionJob.RecordLink("old-preview", user.Id, Now.AddDays(-40), StubDeviceFingerprint.OwnPhone(user.Id), wasPro: false);
        preview.ConsumeSongCredit(Now.AddDays(-40));
        h.Db.TranscriptionJobs.Add(preview);
        h.Db.SaveChanges();
        var api = new FakeTranscriptionApi();

        var song = await Submit(h, user, api, separate: true);
        Assert.True(song.IsSuccess, song.IsFailure ? song.Error.Message : "");
        Assert.True(api.LastOptions!.Separate);
        Assert.Equal(SongCredits.ProMaxSeconds, api.LastOptions.MaxSeconds);
        var songJob = h.Db.TranscriptionJobs.Single(j => j.JobId == song.Value);
        Assert.Equal(SongAccess.FreePart, songJob.Access);
        Assert.False(songJob.IsSong);

        var link = await SubmitLink(h, user, api);
        Assert.True(link.IsSuccess, link.IsFailure ? link.Error.Message : "");
        Assert.Equal(SongCredits.ProMaxSeconds, api.LastOptions.MaxSeconds);
        Assert.Equal(TranscribePriority.Locked, api.LastOptions.Priority);
        Assert.Equal(PayPerSong.FreeSeconds, api.LastOptions.FreePartSeconds);
        var linkJob = h.Db.TranscriptionJobs.Single(j => j.JobId == link.Value);
        Assert.Equal(SongAccess.Locked, linkJob.Access);
        Assert.False(linkJob.PaidByCredit);
        Assert.False(linkJob.IsTrial);

        var info = await new GetLinkInfoQueryHandler(api, h.Db, new StubCurrentUser(user.Id), h.Clock,
                new StubDeviceFingerprint(StubDeviceFingerprint.OwnPhone(user.Id)), pricing: On)
            .Handle(new GetLinkInfoQuery(Link), CancellationToken.None);
        Assert.Equal(SongCredits.ProMaxSeconds, info.Value.MaxSeconds);
    }

    [Fact]
    public async Task A_free_take_without_a_device_is_refused()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);

        var upload = await Submit(h, user, noDevice: true);
        var link = await SubmitLink(h, user, noDevice: true);

        Assert.Equal("TRANS_DEVICE_REQUIRED", upload.Error.Code);
        Assert.Equal("TRANS_DEVICE_REQUIRED", link.Error.Code);
        Assert.Empty(h.Db.TranscriptionJobs);
    }

    [Fact]
    public async Task The_fast_lane_ad_still_lifts_a_free_take()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        Charged(h, user, Now.AddDays(-1));
        h.Db.RewardedAdGrants.Add(RewardedAdGrant.Record(user.Id, "fast-1", "fast", true, Now.AddMinutes(-1)));
        h.Db.SaveChanges();
        var api = new FakeTranscriptionApi();

        var result = await Submit(h, user, api);

        Assert.Equal(SongAccess.Locked, AccessOf(h, result));
        Assert.Equal(TranscribePriority.High, api.LastOptions!.Priority);
    }

    [Fact]
    public async Task Pro_submit_is_whole_and_unchanged()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        GoPro(h, user);
        var api = new FakeTranscriptionApi();

        var upload = await Submit(h, user, api);
        Assert.Equal(TranscribePriority.High, api.LastOptions!.Priority);
        Assert.Null(api.LastOptions.FreePartSeconds);
        Assert.Equal(SongCredits.ProMaxSeconds, api.LastOptions.MaxSeconds);
        var song = await Submit(h, user, api, separate: true);
        Assert.Null(api.LastOptions.FreePartSeconds);
        var link = await SubmitLink(h, user, api);
        Assert.Null(api.LastOptions.FreePartSeconds);
        Assert.Equal(TranscribePriority.High, api.LastOptions.Priority);

        Assert.Equal(SongAccess.Whole, AccessOf(h, upload));
        var songJob = h.Db.TranscriptionJobs.Single(j => j.JobId == song.Value);
        Assert.Equal(SongAccess.Whole, songJob.Access);
        Assert.True(songJob.WasPro);
        Assert.True(songJob.IsSong);
        var linkJob = h.Db.TranscriptionJobs.Single(j => j.JobId == link.Value);
        Assert.Equal(SongAccess.Whole, linkJob.Access);
        Assert.True(linkJob.WasPro);
    }

    // ---------------------------------------------------------------- the switch and what came before

    [Fact]
    public async Task Switch_off_keeps_todays_trial_and_week()
    {
        using var h = new TestHarness(Now);
        var fresh = Seed(h, "fresh@example.com");
        var api = new FakeTranscriptionApi();

        var trial = await Submit(h, fresh, api, switchOn: false);
        var trialJob = h.Db.TranscriptionJobs.Single(j => j.JobId == trial.Value);
        Assert.True(trialJob.IsTrial);
        Assert.Equal(SongAccess.Legacy, trialJob.Access);
        Assert.Equal(TranscribePriority.High, api.LastOptions!.Priority);
        Assert.Null(api.LastOptions.FreePartSeconds);

        var weekly = Seed(h, "weekly@example.com");
        TrialFixtures.SpendTrial(h, weekly.Id);
        var week = await Submit(h, weekly, api, switchOn: false);
        Assert.Equal(SongAccess.Legacy, AccessOf(h, week));
        Assert.Equal(FreeTier.UploadSeconds, api.LastOptions.MaxSeconds);
        Assert.Equal(TranscribePriority.Normal, api.LastOptions.Priority);
        Assert.Null(api.LastOptions.FreePartSeconds);

        var again = await Submit(h, weekly, api, switchOn: false);
        Assert.Equal("BILLING_FREE_TIER_LIMIT", again.Error.Code);
        var song = await Submit(h, weekly, api, switchOn: false, separate: true);
        Assert.Equal("BILLING_SONG_NOT_FREE", song.Error.Code);
        var link = await SubmitLink(h, weekly, api, switchOn: false);
        Assert.True(link.IsSuccess); // the one free link preview, as ever
        Assert.Equal(SongCredits.FreePreviewSeconds, api.LastOptions.MaxSeconds);
        Assert.Equal(SongAccess.Legacy, AccessOf(h, link));

        var info = await new GetLinkInfoQueryHandler(api, h.Db, new StubCurrentUser(weekly.Id), h.Clock,
                new StubDeviceFingerprint(StubDeviceFingerprint.OwnPhone(weekly.Id)))
            .Handle(new GetLinkInfoQuery(Link), CancellationToken.None);
        Assert.Equal(SongCredits.FreePreviewSeconds, info.Value.MaxSeconds);
    }

    [Fact]
    public async Task Repeat_by_Idempotency_Key_spends_nothing_new()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeTranscriptionApi();

        var first = await Submit(h, user, api, idempotencyKey: "take-1");
        var repeat = await Submit(h, user, api, idempotencyKey: "take-1");
        Assert.Equal(first.Value, repeat.Value);
        Assert.Single(h.Db.TranscriptionJobs);
        Assert.Equal(SongAccess.FreePart, AccessOf(h, first));

        // Three locked takes fill the day; a repeat of the third is still handed its job, never refused or charged again.
        var locked = new List<string>();
        for (var i = 2; i <= 4; i++)
            locked.Add((await Submit(h, user, api, idempotencyKey: $"take-{i}")).Value);
        var lockedRepeat = await Submit(h, user, api, idempotencyKey: "take-4");

        Assert.True(lockedRepeat.IsSuccess, lockedRepeat.IsFailure ? lockedRepeat.Error.Message : "");
        Assert.Equal(locked[^1], lockedRepeat.Value);
        Assert.Equal(4, h.Db.TranscriptionJobs.Count());
        Assert.Equal(3, h.Db.TranscriptionJobs.Count(j => j.Access == SongAccess.Locked));
        Assert.Equal("BILLING_LOCKED_TAKES_LIMIT", (await Submit(h, user, api, idempotencyKey: "take-5")).Error.Code);
    }

    [Fact]
    public async Task Job_submitted_before_the_switch_stays_legacy()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        TrialFixtures.SpendTrial(h, user.Id);
        var api = new FakeTranscriptionApi();

        var before = await Submit(h, user, api, switchOn: false); // the week's free one, still running
        var after = await Submit(h, user, api);

        // A job from before the switch is not the month's take: the first one after it is.
        Assert.Equal(SongAccess.Legacy, AccessOf(h, before));
        Assert.Equal(SongAccess.FreePart, AccessOf(h, after));
    }

    // ---------------------------------------------------------------- fixtures

    private static User Seed(TestHarness h, string email = "free@example.com")
    {
        var user = User.Create("Free User", email, h.Hasher.Hash("password123"), Now.AddDays(-30));
        user.RecordCountry("NG");
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static void GoPro(TestHarness h, User user)
    {
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly", "NoteFusion Pro", 499, "USD", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        h.Db.Subscriptions.Add(Subscription.Start(
            user.Id, plan.Id, PaymentProvider.Paystack, Now.AddDays(-3), Now.AddDays(27), "prov-sub-1", Now.AddDays(-3)));
        h.Db.SaveChanges();
    }

    /// <summary>A take of <paramref name="access"/> sent at <paramref name="at"/>, unsettled until the test settles it.</summary>
    private static TranscriptionJob Job(TestHarness h, User user, SongAccess access, DateTime at, string? device = null)
    {
        var job = TranscriptionJob.Record($"seed-{Guid.NewGuid():N}", user.Id, at, device ?? StubDeviceFingerprint.OwnPhone(user.Id));
        job.StampAccess(access);
        h.Db.TranscriptionJobs.Add(job);
        h.Db.SaveChanges();
        return job;
    }

    /// <summary>The month's take, finished and charged at <paramref name="at"/>.</summary>
    private static void Charged(TestHarness h, User user, DateTime at, string? device = null)
    {
        var job = Job(h, user, SongAccess.FreePart, at, device);
        job.Settle("{}", at.AddMinutes(2));
        job.ConsumeTrial(at.AddMinutes(2));
        h.Db.SaveChanges();
    }

    private static SongAccess AccessOf(TestHarness h, Result<string> submitted)
    {
        Assert.True(submitted.IsSuccess, submitted.IsFailure ? submitted.Error.Message : "");
        return h.Db.TranscriptionJobs.AsNoTracking().Single(j => j.JobId == submitted.Value).Access;
    }

    /// <param name="switchOn">Pay per song; on unless a test turns it off.</param>
    private static Task<Result<string>> Submit(
        TestHarness h, User user, FakeTranscriptionApi? api = null, string? device = null, bool noDevice = false,
        bool separate = false, string? idempotencyKey = null, bool switchOn = true)
        => new SubmitTranscriptionCommandHandler(
                api ?? new FakeTranscriptionApi(), h.Db, new StubCurrentUser(user.Id), h.Clock,
                new StubDeviceFingerprint(noDevice ? null : device ?? StubDeviceFingerprint.OwnPhone(user.Id)),
                h.DeviceRegister, h.Activity(user.Id), h.QuotaGate,
                pricing: Pricing(switchOn))
            .Handle(
                new SubmitTranscriptionCommand(new MemoryStream([1, 2, 3]), "clip.m4a", TranscriptionMode.Melody, null, null,
                    Separate: separate, IdempotencyKey: idempotencyKey),
                CancellationToken.None);

    private static Task<Result<string>> SubmitLink(
        TestHarness h, User user, FakeTranscriptionApi? api = null, bool noDevice = false, bool switchOn = true)
        => new SubmitLinkTranscriptionCommandHandler(
                api ?? new FakeTranscriptionApi(), h.Db, new StubCurrentUser(user.Id), h.Clock,
                new StubDeviceFingerprint(noDevice ? null : StubDeviceFingerprint.OwnPhone(user.Id)),
                h.Activity(user.Id), h.QuotaGate, pricing: Pricing(switchOn))
            .Handle(new SubmitLinkTranscriptionCommand(Link, TranscriptionMode.Melody, null, null), CancellationToken.None);

    private static PricingSettings Pricing(bool on) => on ? On : new PricingSettings { PayPerSong = false };

    private sealed class FakeTranscriptionApi : ITranscriptionApi
    {
        public Task<Result<HarmonyDto>> HarmoniseAsync(string key, int tempoBpm, string timeSignature, IReadOnlyList<NoteEventDto> notes, CancellationToken ct = default)
            => Task.FromResult(Result<HarmonyDto>.Success(new HarmonyDto(null, null)));

        private int _next;

        public TranscribeOptions? LastOptions { get; private set; }

        public Task<Result<string>> SubmitAsync(Stream audio, string fileName, TranscribeOptions options, CancellationToken ct = default)
        {
            LastOptions = options;
            return Task.FromResult(Result<string>.Success($"job-{Guid.NewGuid():N}-{++_next}"));
        }

        public Task<Result<string>> SubmitScoreAsync(Stream score, string fileName, TranscribeOptions options, CancellationToken ct = default)
            => SubmitAsync(score, fileName, options, ct);

        public Task<Result<string>> SubmitLinkAsync(string url, TranscribeOptions options, CancellationToken ct = default)
            => SubmitAsync(Stream.Null, url, options, ct);

        public Task<Result<TranscriptionJobDto>> GetJobAsync(string jobId, CancellationToken ct = default)
            => Task.FromResult(Result<TranscriptionJobDto>.Success(
                new TranscriptionJobDto(jobId, TranscriptionStatus.Pending, 0.5, null, null, null, null)));

        public Task<Result<NoteFusion.Application.Hymns.Dtos.HymnIdentificationDto>> IdentifyHymnAsync(Stream audio, string fileName, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<Result<GradeResultDto>> GradeAsync(Stream audio, string fileName, GradeTargetDto target, double? maxTakeSeconds = null, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<SourceDto>> ResolveLinkAsync(string url, CancellationToken ct = default)
            => Task.FromResult(Result<SourceDto>.Success(new SourceDto("youtube", url, "Way Maker", "Sinach", null)));

        public Task<Result<int>> PingAsync(CancellationToken ct = default) => Task.FromResult(Result<int>.Success(1));
    }
}
