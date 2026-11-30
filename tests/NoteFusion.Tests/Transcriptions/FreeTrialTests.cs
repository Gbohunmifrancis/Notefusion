using NoteFusion.Application.Billing.Queries;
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
/// The trial (<see cref="FreeTrial"/>): a free account's first two transcriptions run with everything Pro has and only
/// those that came out well count; after them, one a week, the sheet alone. Shared by every account on a phone or an
/// inbox, refused to a farm of accounts on one address, and a noisy recording forgiven only a few times.
/// </summary>
public class FreeTrialTests
{
    private static readonly DateTime Now = new(2026, 11, 4, 12, 0, 0, DateTimeKind.Utc);
    private const string Link = "https://www.youtube.com/watch?v=dQw4w9WgXcQ";

    [Fact]
    public async Task The_first_two_run_as_pro_then_one_a_week_the_sheet_alone_then_a_refusal()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeApi();

        for (var i = 0; i < FreeTrial.Transcriptions; i++)
        {
            var trial = await Submit(h, user, api);
            Assert.True(trial.IsSuccess, trial.IsFailure ? trial.Error.Message : null);
            Assert.Equal(SongCredits.ProMaxSeconds, api.LastOptions!.MaxSeconds);
            Assert.Equal(TranscribePriority.High, api.LastOptions.Priority);
            var finished = await Poll(h, user, trial.Value, api);
            Assert.True(finished.Value.ProFeatures);
            Assert.NotEmpty(finished.Value.Result!.MidiBase64);
            Assert.NotNull(finished.Value.Result.Parts);
        }
        Assert.All(h.Db.TranscriptionJobs, j => Assert.True(j.IsTrial));
        Assert.All(h.Db.Transcriptions, t => Assert.True(t.Unlocked));
        Assert.Equal(0, (await Shown(h, user)).FreeTrialRemaining);

        var week = await Submit(h, user, api);
        Assert.True(week.IsSuccess);
        Assert.Equal(FreeTier.UploadSeconds, api.LastOptions!.MaxSeconds);
        Assert.Equal(TranscribePriority.Normal, api.LastOptions.Priority);
        var sheet = await Poll(h, user, week.Value, api);
        Assert.False(sheet.Value.ProFeatures);
        Assert.Empty(sheet.Value.Result!.MidiBase64);
        Assert.Null(sheet.Value.Result.Parts);
        Assert.False(h.Db.TranscriptionJobs.Single(j => j.JobId == week.Value).IsTrial);
        Assert.False(h.Db.Transcriptions.Single(t => t.SourceJobId == week.Value).Unlocked);

        var refused = await Submit(h, user, api);
        Assert.Equal("BILLING_FREE_TIER_LIMIT", refused.Error.Code);
    }

    [Fact]
    public async Task A_preview_claimed_at_sign_up_leaves_the_trial_and_is_the_weeks_free_one()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var preview = PreviewJob.Record("preview-1", "upload", "some-other-browser", null, Now.AddMinutes(-20));
        preview.Complete(true, null, Now.AddMinutes(-19));
        preview.Claim(user.Id, Now.AddMinutes(-10));
        h.Db.PreviewJobs.Add(preview);
        h.Db.SaveChanges();
        var api = new FakeApi();

        var shown = await Shown(h, user);
        Assert.Equal(FreeTrial.Transcriptions, shown.FreeTrialRemaining);
        Assert.Equal(0, shown.FreeTranscriptionsRemaining);

        // The newcomer's first transcription as an account is the trial: it plays.
        var trial = await Submit(h, user, api);
        Assert.True(trial.IsSuccess, trial.IsFailure ? trial.Error.Message : null);
        Assert.True(h.Db.TranscriptionJobs.Single(j => j.JobId == trial.Value).IsTrial);
        Assert.True((await Poll(h, user, trial.Value, api)).Value.ProFeatures);

        // The preview was this week's free one, so the next waits for Friday: never three at once.
        var refused = await Submit(h, user, api);
        Assert.Equal("BILLING_FREE_TIER_LIMIT", refused.Error.Code);

        // Next week the free one is back.
        h.Clock.UtcNow = FreeTier.NextReset(Now).AddHours(1);
        Assert.True((await Submit(h, user, api)).IsSuccess);
    }

    [Fact]
    public async Task A_preview_made_on_the_same_device_unclaimed_leaves_the_trial_and_spends_the_week()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var preview = PreviewJob.Record("preview-1", "link", StubDeviceFingerprint.OwnPhone(user.Id), null, Now.AddMinutes(-20));
        preview.Complete(true, null, Now.AddMinutes(-19));
        h.Db.PreviewJobs.Add(preview);
        h.Db.SaveChanges();

        var shown = await Shown(h, user);
        Assert.Equal(FreeTrial.Transcriptions, shown.FreeTrialRemaining);
        Assert.Equal(0, shown.FreeTranscriptionsRemaining);
    }

    [Fact]
    public async Task A_preview_kept_at_sign_up_keeps_playback_on_its_saved_sheet()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var preview = PreviewJob.Record("preview-1", "upload", StubDeviceFingerprint.OwnPhone(user.Id), null, Now.AddMinutes(-20));
        preview.Complete(true, null, Now.AddMinutes(-19));
        h.Db.PreviewJobs.Add(preview);
        h.Db.SaveChanges();

        // The phone sends its claim beside the save without waiting: the save claims it if the claim has not landed.
        var saved = await new Application.Library.Commands.SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(user.Id), h.QuotaGate, h.Clock)
            .Handle(new Application.Library.Commands.SaveTranscriptionCommand(
                "My tune", "C", 100, "4/4", "<score/>", [new NoteEventDto(60, 0, 1, 1, "", "", 1)], 0.9, "preview-1"), default);

        Assert.True(saved.IsSuccess, saved.IsFailure ? saved.Error.Message : null);
        Assert.True(h.Db.Transcriptions.Single().Unlocked);
        Assert.Equal(user.Id, h.Db.PreviewJobs.Single().ClaimedByUserId);
    }

    [Fact]
    public async Task Someone_elses_preview_never_unlocks_a_saved_sheet()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var preview = PreviewJob.Record("preview-1", "upload", "another-browser", null, Now.AddMinutes(-20));
        preview.Complete(true, null, Now.AddMinutes(-19));
        preview.Claim(Guid.NewGuid(), Now.AddMinutes(-10));
        h.Db.PreviewJobs.Add(preview);
        h.Db.SaveChanges();

        await new Application.Library.Commands.SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(user.Id), h.QuotaGate, h.Clock)
            .Handle(new Application.Library.Commands.SaveTranscriptionCommand(
                "My tune", "C", 100, "4/4", "<score/>", [new NoteEventDto(60, 0, 1, 1, "", "", 1)], 0.9, "preview-1"), default);

        Assert.False(h.Db.Transcriptions.Single().Unlocked);
    }

    [Fact]
    public async Task A_preview_that_failed_leaves_the_trial()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var preview = PreviewJob.Record("preview-1", "link", StubDeviceFingerprint.OwnPhone(user.Id), null, Now.AddMinutes(-20));
        preview.Complete(false, null, Now.AddMinutes(-19));
        preview.Claim(user.Id, Now.AddMinutes(-10));
        h.Db.PreviewJobs.Add(preview);
        h.Db.SaveChanges();

        Assert.Equal(FreeTrial.Transcriptions, (await Shown(h, user)).FreeTrialRemaining);
    }

    [Fact]
    public async Task A_new_account_is_shown_its_trial_and_the_week_after_it()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);

        var shown = await Shown(h, user);

        Assert.Equal(FreeTrial.Transcriptions, shown.FreeTrialRemaining);
        Assert.Equal(FreeTrial.Transcriptions, shown.FreeTrialTotal);
        Assert.Equal(FreeTier.TrialGenerations, shown.FreeTranscriptionsPerWeek);
        Assert.Equal(FreeTrial.Transcriptions + FreeTier.TrialGenerations, shown.TrialGenerationsRemaining);
    }

    [Fact]
    public async Task One_under_the_floor_costs_nothing_three_times_then_counts()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeApi { Confidence = 0.2 };

        for (var i = 0; i < FreeTrial.LowAccuracyPasses; i++)
        {
            var job = await Submit(h, user, api);
            await Poll(h, user, job.Value, api);
            Assert.Equal(FreeTrial.Transcriptions, (await Shown(h, user)).FreeTrialRemaining);
        }
        Assert.Equal(FreeTrial.LowAccuracyPasses, h.Db.TranscriptionJobs.Count(j => j.LowAccuracyWaivedAtUtc != null));

        var fourth = await Submit(h, user, api);
        await Poll(h, user, fourth.Value, api);
        Assert.Equal(FreeTrial.Transcriptions - 1, (await Shown(h, user)).FreeTrialRemaining);
        Assert.NotNull(h.Db.TranscriptionJobs.Single(j => j.JobId == fourth.Value).TrialConsumedAtUtc);
    }

    [Fact]
    public async Task One_at_the_floor_counts_and_polling_again_never_changes_the_verdict()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeApi { Confidence = FreeTrial.MinConfidence };

        var job = await Submit(h, user, api);
        await Poll(h, user, job.Value, api);
        await Poll(h, user, job.Value, api);

        var row = h.Db.TranscriptionJobs.Single();
        Assert.NotNull(row.TrialConsumedAtUtc);
        Assert.Null(row.LowAccuracyWaivedAtUtc);

        api.Confidence = 0.1;
        var low = await Submit(h, user, api);
        await Poll(h, user, low.Value, api);
        var lowRead = await Poll(h, user, low.Value, api);
        var lowRow = h.Db.TranscriptionJobs.Single(j => j.JobId == low.Value);
        Assert.Null(lowRow.TrialConsumedAtUtc);
        Assert.NotNull(lowRow.LowAccuracyWaivedAtUtc);
        // The sheet says it was handed back; the one that counted says nothing of the kind.
        Assert.True(lowRead.Value.Result!.NotCounted);
        Assert.False((await Poll(h, user, job.Value, api)).Value.Result!.NotCounted);
    }

    [Fact]
    public async Task A_trial_linked_song_is_the_whole_song_and_counts_only_over_the_link_floor()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeApi { Confidence = 0.50 };

        var link = await SubmitLink(h, user, api);
        Assert.True(link.IsSuccess, link.IsFailure ? link.Error.Message : null);
        Assert.Equal(SongCredits.ProMaxSeconds, api.LastOptions!.MaxSeconds);
        Assert.Equal(TranscribePriority.High, api.LastOptions.Priority);
        await Poll(h, user, link.Value, api);

        var row = h.Db.TranscriptionJobs.Single();
        Assert.True(row.IsTrial);
        Assert.Null(row.TrialConsumedAtUtc); // 50% is at the link floor: free
        Assert.Null(row.SongCreditConsumedAtUtc); // and never the free preview
        Assert.Equal(FreeTrial.Transcriptions, (await Shown(h, user)).FreeTrialRemaining);
        Assert.Equal(SongCredits.FreePreviews, (await Shown(h, user)).SongCreditsRemaining);

        api.Confidence = 0.51;
        var good = await SubmitLink(h, user, api);
        await Poll(h, user, good.Value, api);
        Assert.Equal(FreeTrial.Transcriptions - 1, (await Shown(h, user)).FreeTrialRemaining);
    }

    [Fact]
    public async Task A_link_youtube_refused_with_the_store_preview_standing_in_costs_nothing()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeApi { Confidence = 0.9, StoodIn = true };

        var link = await SubmitLink(h, user, api);
        await Poll(h, user, link.Value, api);

        var row = h.Db.TranscriptionJobs.Single();
        Assert.Null(row.TrialConsumedAtUtc);
        Assert.Null(row.LowAccuracyWaivedAtUtc); // not a low-accuracy pass either
        Assert.Equal(FreeTrial.Transcriptions, (await Shown(h, user)).FreeTrialRemaining);
    }

    [Fact]
    public async Task A_trial_song_upload_has_its_voice_isolated_and_spends_no_song_credit()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeApi();

        var song = await Submit(h, user, api, separate: true);
        Assert.True(song.IsSuccess, song.IsFailure ? song.Error.Message : null);
        Assert.True(api.LastOptions!.Separate);
        await Poll(h, user, song.Value, api);

        var row = h.Db.TranscriptionJobs.Single();
        Assert.Equal(TranscriptionJobKind.Song, row.Kind);
        Assert.True(row.IsTrial);
        Assert.False(row.WasPro);
        Assert.NotNull(row.TrialConsumedAtUtc);
        Assert.Null(row.SongCreditConsumedAtUtc);
    }

    [Fact]
    public async Task Another_account_on_the_same_phone_or_the_same_inbox_has_no_trial_of_its_own()
    {
        using var h = new TestHarness(Now);
        var first = Seed(h, "ada@gmail.com");
        var api = new FakeApi();
        const string phone = "shared-phone";
        for (var i = 0; i < FreeTrial.Transcriptions; i++)
            await Poll(h, first, (await Submit(h, first, api, phone)).Value, api);

        var samePhone = Seed(h, "someone.else@example.com");
        var alias = Seed(h, "a.d.a+again@gmail.com");

        Assert.Equal(0, (await Shown(h, samePhone, phone)).FreeTrialRemaining);
        Assert.Equal(0, (await Shown(h, alias, "another-phone")).FreeTrialRemaining);
        var next = await Submit(h, samePhone, api, phone);
        Assert.True(next.IsSuccess);
        Assert.False(h.Db.TranscriptionJobs.Single(j => j.JobId == next.Value).IsTrial);
        Assert.Equal(FreeTier.UploadSeconds, api.LastOptions!.MaxSeconds);
    }

    [Fact]
    public async Task The_weeks_free_one_reads_the_first_minute_and_a_bought_one_six()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeApi();
        for (var i = 0; i < FreeTrial.Transcriptions; i++)
            await Poll(h, user, (await Submit(h, user, api)).Value, api);

        await Poll(h, user, (await Submit(h, user, api)).Value, api);   // the week's free one
        Assert.Equal(60, api.LastOptions!.MaxSeconds);

        var tx = PaymentTransaction.Create(user.Id, Guid.NewGuid(), PaymentProvider.Paystack, "checkout:one", "one", 300_000, "NGN", Now.AddDays(-1));
        h.Db.PaymentTransactions.Add(tx);
        h.Db.LedgerEntries.Add(LedgerEntry.Create(
            user.Id, tx.Id, LedgerDirection.Credit, LedgerEntryReason.TranscriptionPurchase, 300_000, "NGN", "One song", Now.AddDays(-1)));
        h.Db.SaveChanges();
        Assert.True((await Submit(h, user, api)).IsSuccess);   // a bought one, a plain recording
        Assert.Equal(SongCredits.ProMaxSeconds, api.LastOptions!.MaxSeconds);
    }

    [Fact]
    public async Task Without_a_device_there_is_no_trial()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);

        var refused = await Submit(h, user, new FakeApi(), noDevice: true);

        Assert.Equal("TRANS_DEVICE_REQUIRED", refused.Error.Code);
        Assert.Equal(0, (await Shown(h, user, noDevice: true)).FreeTrialRemaining);
    }

    [Fact]
    public async Task Once_three_other_accounts_have_started_a_trial_from_an_address_a_new_one_there_starts_on_the_week()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();
        const string address = "102.89.1.7";
        for (var i = 0; i < FreeTrial.PerAddress; i++)
        {
            var other = Seed(h, $"farm{i}@example.com");
            var job = await Submit(h, other, api, ip: address);
            Assert.True(h.Db.TranscriptionJobs.Single(j => j.JobId == job.Value).IsTrial);
        }

        var next = Seed(h, "next@example.com");
        Assert.Equal(0, (await Shown(h, next, ip: address)).FreeTrialRemaining);
        var week = await Submit(h, next, api, ip: address);
        Assert.True(week.IsSuccess);
        var row = h.Db.TranscriptionJobs.Single(j => j.JobId == week.Value);
        Assert.False(row.IsTrial);

        // Elsewhere the same account has its trial, and the address is never kept as it is.
        Assert.Equal(FreeTrial.Transcriptions, (await Shown(h, next, ip: "41.58.9.9")).FreeTrialRemaining);
        Assert.DoesNotContain(h.Db.TranscriptionJobs, j => j.TrialAddress == address);
        Assert.Equal(FreeTrial.HashAddress(address), h.Db.TranscriptionJobs.First(j => j.IsTrial).TrialAddress);
    }

    [Fact]
    public async Task Several_started_at_once_are_not_all_trials()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeApi();

        var jobs = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Submit(h, user, api)));

        Assert.Equal(FreeTrial.Transcriptions, h.Db.TranscriptionJobs.Count(j => j.IsTrial));
        Assert.Equal(FreeTrial.Transcriptions + FreeTier.TrialGenerations, jobs.Count(j => j.IsSuccess));
    }

    [Fact]
    public async Task A_failed_trial_transcription_costs_nothing()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h);
        var api = new FakeApi { Status = TranscriptionStatus.Failed };

        var job = await Submit(h, user, api);
        await Poll(h, user, job.Value, api);

        Assert.Equal(FreeTrial.Transcriptions, (await Shown(h, user)).FreeTrialRemaining);
        Assert.Null(h.Db.TranscriptionJobs.Single().LowAccuracyWaivedAtUtc);
    }

    // ---------------------------------------------------------------- fixtures

    private static User Seed(TestHarness h, string email = "free@example.com")
    {
        var user = User.Create("Free User", email, h.Hasher.Hash("password123"), Now.AddDays(-3));
        user.RecordCountry("NG");
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static Task<Result<string>> Submit(
        TestHarness h, User user, FakeApi api, string? device = null, bool noDevice = false, string? ip = null,
        bool separate = false)
        => new SubmitTranscriptionCommandHandler(
                api, h.Db, new StubCurrentUser(user.Id), h.Clock,
                new StubDeviceFingerprint(noDevice ? null : device ?? StubDeviceFingerprint.OwnPhone(user.Id)),
                h.DeviceRegister, h.Activity(user.Id), h.QuotaGate, ip: new StubClientIpAddress(ip))
            .Handle(
                new SubmitTranscriptionCommand(new MemoryStream([1, 2, 3]), "clip.m4a", TranscriptionMode.Melody, null, null,
                    Separate: separate),
                CancellationToken.None);

    private static Task<Result<string>> SubmitLink(TestHarness h, User user, FakeApi api)
        => new SubmitLinkTranscriptionCommandHandler(
                api, h.Db, new StubCurrentUser(user.Id), h.Clock, new StubDeviceFingerprint(StubDeviceFingerprint.OwnPhone(user.Id)),
                h.Activity(user.Id), h.QuotaGate)
            .Handle(new SubmitLinkTranscriptionCommand(Link, TranscriptionMode.Melody, null, null), CancellationToken.None);

    private static async Task<Result<TranscriptionJobDto>> Poll(TestHarness h, User user, string jobId, FakeApi api)
        => await new GetTranscriptionJobQueryHandler(api, h.Db, new StubCurrentUser(user.Id), h.Clock, h.QuotaGate, h.Backing)
            .Handle(new GetTranscriptionJobQuery(jobId), CancellationToken.None);

    private static async Task<Application.Billing.Dtos.SubscriptionDto> Shown(
        TestHarness h, User user, string? device = null, bool noDevice = false, string? ip = null)
        => (await new GetMySubscriptionQueryHandler(
                h.Db, new StubCurrentUser(user.Id), h.Clock,
                new StubDeviceFingerprint(noDevice ? null : device ?? StubDeviceFingerprint.OwnPhone(user.Id)),
                new StubClientIpAddress(ip))
            .Handle(new GetMySubscriptionQuery(), CancellationToken.None))
            .Value;

    /// <summary>A worker that finishes every job at once, at the accuracy the test sets, with MIDI and parts.</summary>
    private sealed class FakeApi : ITranscriptionApi
    {
        private int _next;

        public double Confidence { get; set; } = 0.8;
        public bool StoodIn { get; set; }
        public TranscriptionStatus Status { get; set; } = TranscriptionStatus.Done;
        public TranscribeOptions? LastOptions { get; private set; }

        public Task<Result<string>> SubmitAsync(Stream audio, string fileName, TranscribeOptions options, CancellationToken ct = default)
        {
            LastOptions = options;
            return Task.FromResult(Result<string>.Success($"job-{Interlocked.Increment(ref _next)}"));
        }

        public Task<Result<string>> SubmitScoreAsync(Stream score, string fileName, TranscribeOptions options, CancellationToken ct = default)
            => SubmitAsync(score, fileName, options, ct);

        public Task<Result<string>> SubmitLinkAsync(string url, TranscribeOptions options, CancellationToken ct = default)
            => SubmitAsync(Stream.Null, "link", options, ct);

        public Task<Result<TranscriptionJobDto>> GetJobAsync(string jobId, CancellationToken ct = default)
        {
            if (Status != TranscriptionStatus.Done)
                return Task.FromResult(Result<TranscriptionJobDto>.Success(
                    new TranscriptionJobDto(jobId, Status, 1, null, Error: "We could not hear a tune.")));
            var notes = new List<NoteEventDto> { new(60, 0, 1, 1, "d", "", 0.9), new(62, 1, 1, 2, "r", "", 0.9) };
            var parts = new Dictionary<string, PartDto> { ["soprano"] = new(notes, ["d r"]) };
            var result = new TranscriptionResultDto("C major", 0.9, 100, "4/4", "<score-partwise/>", "TVRoZA==", notes, ["d r"],
                Confidence, Source: StoodIn ? new SourceDto("youtube", Link, "Way Maker", "Sinach", null, Preview: true) : null,
                Parts: parts, PartsMusicXml: "<parts/>");
            return Task.FromResult(Result<TranscriptionJobDto>.Success(new TranscriptionJobDto(jobId, TranscriptionStatus.Done, 1, result)));
        }

        public Task<Result<HarmonyDto>> HarmoniseAsync(string key, int tempoBpm, string timeSignature, IReadOnlyList<NoteEventDto> notes, CancellationToken ct = default)
            => Task.FromResult(Result<HarmonyDto>.Success(new HarmonyDto(null, null)));

        public Task<Result<NoteFusion.Application.Hymns.Dtos.HymnIdentificationDto>> IdentifyHymnAsync(Stream audio, string fileName, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<GradeResultDto>> GradeAsync(Stream audio, string fileName, GradeTargetDto target, double? maxTakeSeconds = null, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<SourceDto>> ResolveLinkAsync(string url, CancellationToken ct = default)
            => Task.FromResult(Result<SourceDto>.Success(new SourceDto("youtube", url, "Way Maker", "Sinach", null)));

        public Task<Result<int>> PingAsync(CancellationToken ct = default) => Task.FromResult(Result<int>.Success(1));
    }
}
