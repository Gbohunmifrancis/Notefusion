using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Library;
using NoteFusion.Application.Library.Commands;
using NoteFusion.Application.Preview;
using NoteFusion.Application.Preview.Commands;
using NoteFusion.Application.Preview.Queries;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.Transcriptions.Queries;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;
using NSubstitute;

namespace NoteFusion.Tests.Transcriptions;

/// <summary>
/// Pay per song on the website (<see cref="PayPerSong"/>): a visitor's take is read whole but shown to nobody until an
/// account claims it. The claim makes it that account's take, the month's free part when the month's is still to be had,
/// else locked (the day's cap of locked takes never refuses a claim), filed and charged like any finished job, once.
/// With the switch off a preview reads as it always has.
/// </summary>
public class PayPerSongPreviewTests
{
    /// <summary>A Monday, 7 December 2026, noon UTC.</summary>
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    private const string Browser = "browser-a";
    private const int WholeNotes = 8;
    private const int FreeNotes = 3;

    private static readonly PricingSettings On = new() { PayPerSong = true };
    private static readonly PricingSettings Off = new() { PayPerSong = false };

    [Fact]
    public async Task Visitor_sees_progress_but_no_result()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();

        var submitted = await Upload(h, api, On).Handle(new SubmitPreviewCommand(Stream.Null, "song.mp3", Separate: true), default);

        // Read whole, cut to its free part beside it, in the visitors' lane.
        Assert.True(submitted.IsSuccess, submitted.IsFailure ? submitted.Error.Message : "");
        Assert.Equal(SongCredits.ProMaxSeconds, api.LastOptions!.MaxSeconds);
        Assert.Equal(PayPerSong.FreeSeconds, api.LastOptions.FreePartSeconds);
        Assert.Equal(TranscribePriority.Preview, api.LastOptions.Priority);

        // Waiting: where it is, never what it is.
        var waiting = await Poll(h, api, submitted.Value);
        Assert.Equal(TranscriptionStatus.Pending, waiting.Status);
        Assert.Equal("queued", waiting.Stage);
        Assert.Equal(2, waiting.QueuePosition);
        Assert.Null(waiting.Result);
        Assert.True(waiting.Hidden);

        // Done: still nothing of the sheet, and the whole result is banked for the account that claims it.
        api.Status = TranscriptionStatus.Done;
        var done = await Poll(h, api, submitted.Value);
        Assert.Equal(TranscriptionStatus.Done, done.Status);
        Assert.Null(done.Result);
        Assert.Null(done.Source);
        Assert.True(done.Hidden);
        var json = JsonSerializer.Serialize(done, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"hidden\":true", json);
        Assert.DoesNotContain("Doh is", json);
        Assert.DoesNotContain("<whole/>", json);

        var row = h.Db.PreviewJobs.Single();
        Assert.True(row.Succeeded);
        Assert.NotNull(row.ResultJson);
        Assert.NotNull(row.FreePartJson);

        // The live stream only ever says it ended; the visitor asks, and is answered as above.
        var events = Substitute.For<IJobEvents>();
        var second = await Upload(h, api, On, "browser-b").Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);
        var secondRow = h.Db.PreviewJobs.Single(p => p.JobId == second.Value);
        await new SettlePreviewJobCommandHandler(h.Db, api, h.Clock, events, h.QuotaGate, h.Backing)
            .Handle(new SettlePreviewJobCommand(secondRow.Id), default);
        events.Received(1).Publish(second.Value, Arg.Is<JobEvent>(e => e.Name == JobEvent.Ended && e.Job == null && e.Data == null));
    }

    [Fact]
    public async Task Claim_files_the_take_as_the_months_free_part()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi { Status = TranscriptionStatus.Done };
        var jobId = await FinishedPreview(h, api);
        var user = Seed(h);

        var claimed = await Claim(h, user, jobId);

        Assert.True(claimed.IsSuccess);
        Assert.Equal(jobId, claimed.Value!.JobId);
        var job = h.Db.TranscriptionJobs.AsNoTracking().Single();
        Assert.Equal(jobId, job.JobId);
        Assert.Equal(user.Id, job.UserId);
        Assert.Equal(SongAccess.FreePart, job.Access);
        Assert.Equal(Browser, job.DeviceFingerprint);
        Assert.Equal(TranscriptionJobKind.Upload, job.Kind);
        Assert.NotNull(job.SettledAtUtc);
        Assert.NotNull(job.FreePartJson);
        Assert.NotNull(job.TrialConsumedAtUtc); // the month's take is used by it
        Assert.False((await TrialUsage.ReadFreeTakeAsync(h.Db, user.Id, null, Now)).Available);

        // Filed like any finished job, and read as its owner may see it: the free part.
        var sheet = h.Db.Transcriptions.AsNoTracking().Single();
        Assert.Equal(jobId, sheet.SourceJobId);
        Assert.Equal(SongAccess.FreePart, sheet.Access);
        var read = await new GetTranscriptionJobQueryHandler(api, h.Db, new StubCurrentUser(user.Id), h.Clock, h.QuotaGate, h.Backing)
            .Handle(new GetTranscriptionJobQuery(jobId), default);
        Assert.Equal(SongView.FreePart, read.Value.Access!.State);
        Assert.Equal(FreeNotes, read.Value.Result!.Notes.Count);

        // The preview gave up its copy of the result to the job.
        var row = h.Db.PreviewJobs.AsNoTracking().Single();
        Assert.Equal(user.Id, row.ClaimedByUserId);
        Assert.Equal(job.Id, row.ClaimedJobId);
        Assert.Null(row.ResultJson);
        Assert.Null(row.FreePartJson);
    }

    [Fact]
    public async Task Claim_on_an_account_whose_month_is_used_is_locked()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi { Status = TranscriptionStatus.Done };
        var jobId = await FinishedPreview(h, api);
        var user = Seed(h);
        Charged(h, user, Now.AddDays(-2));
        // The day's locked takes are all used too: a claim is never refused for it.
        for (var i = 1; i <= PayPerSong.LockedPerDay; i++)
            Job(h, user, SongAccess.Locked, Now.AddHours(-i)).Settle("{}", Now.AddHours(-i).AddMinutes(2));
        h.Db.SaveChanges();

        var claimed = await Claim(h, user, jobId);

        Assert.True(claimed.IsSuccess);
        var job = h.Db.TranscriptionJobs.AsNoTracking().Single(j => j.JobId == jobId);
        Assert.Equal(SongAccess.Locked, job.Access);
        Assert.Null(job.TrialConsumedAtUtc);
        var read = await new GetTranscriptionJobQueryHandler(api, h.Db, new StubCurrentUser(user.Id), h.Clock, h.QuotaGate, h.Backing)
            .Handle(new GetTranscriptionJobQuery(jobId), default);
        Assert.Equal(SongView.Locked, read.Value.Access!.State);
        Assert.Empty(read.Value.Result!.Notes);
    }

    [Fact]
    public async Task Claim_twice_answers_one_job()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi { Status = TranscriptionStatus.Done };
        var jobId = await FinishedPreview(h, api);
        var user = Seed(h);
        var other = Seed(h, "other@example.com");

        var first = await Claim(h, user, jobId);
        var again = await Claim(h, user, jobId);
        var stranger = await Claim(h, other, jobId);

        Assert.Equal(jobId, first.Value!.JobId);
        Assert.Equal(jobId, again.Value!.JobId);
        Assert.True(stranger.IsSuccess);
        Assert.Null(stranger.Value); // someone else's take is not theirs to open
        var job = Assert.Single(h.Db.TranscriptionJobs.AsNoTracking());
        Assert.Equal(user.Id, job.UserId);
        Assert.Single(h.Db.Transcriptions.AsNoTracking());
    }

    [Fact]
    public async Task Claim_before_the_result_files_it_when_it_ends()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();
        var submitted = await Upload(h, api, On).Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);
        var user = Seed(h);

        // The phone claims at sign-up, before the worker is done: nothing to file yet.
        var early = await Claim(h, user, submitted.Value);
        Assert.True(early.IsSuccess);
        Assert.Null(early.Value);
        Assert.Empty(h.Db.TranscriptionJobs);

        // It ends: the preview is the account's take, filed as the claim would have filed it.
        api.Status = TranscriptionStatus.Done;
        var row = h.Db.PreviewJobs.Single();
        await new SettlePreviewJobCommandHandler(h.Db, api, h.Clock, Substitute.For<IJobEvents>(), h.QuotaGate, h.Backing)
            .Handle(new SettlePreviewJobCommand(row.Id), default);

        var job = h.Db.TranscriptionJobs.AsNoTracking().Single();
        Assert.Equal(SongAccess.FreePart, job.Access);
        Assert.Equal(user.Id, job.UserId);
        Assert.Single(h.Db.Transcriptions.AsNoTracking());
        Assert.Equal(submitted.Value, (await Claim(h, user, submitted.Value)).Value!.JobId);
    }

    [Fact]
    public async Task Failed_preview_claims_nothing()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi { Status = TranscriptionStatus.Failed };
        var submitted = await Upload(h, api, On).Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);
        await Poll(h, api, submitted.Value);
        var user = Seed(h);

        var claimed = await Claim(h, user, submitted.Value);

        Assert.True(claimed.IsSuccess);
        Assert.Null(claimed.Value);
        Assert.Empty(h.Db.TranscriptionJobs);
        Assert.Empty(h.Db.Transcriptions);
        Assert.Equal(user.Id, h.Db.PreviewJobs.Single().ClaimedByUserId); // the sign-up still counts for the funnel
        Assert.True((await TrialUsage.ReadFreeTakeAsync(h.Db, user.Id, Browser, Now)).Available);
    }

    [Fact]
    public async Task A_hidden_preview_is_not_opened_by_a_save()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi { Status = TranscriptionStatus.Done };
        var jobId = await FinishedPreview(h, api);
        var user = Seed(h);

        var saved = await new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(user.Id), h.QuotaGate, h.Clock)
            .Handle(new SaveTranscriptionCommand(
                "Stolen", "C major", 100, "4/4", "<score/>",
                [new NoteEventDto(60, 0, 1, 1, "d", "", 0.9)], 0.9, jobId), default);

        Assert.True(saved.IsFailure);
        Assert.Empty(h.Db.Transcriptions);
    }

    [Fact]
    public async Task Switch_off_previews_read_as_today()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();

        var submitted = await Upload(h, api, Off).Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);
        Assert.Equal(PreviewLimits.Seconds, api.LastOptions!.MaxSeconds);
        Assert.Null(api.LastOptions.FreePartSeconds);
        Assert.Equal(TranscribePriority.Preview, api.LastOptions.Priority);

        api.Status = TranscriptionStatus.Done;
        var done = await Poll(h, api, submitted.Value);
        Assert.Null(done.Hidden);
        Assert.Equal(WholeNotes, done.Result!.Notes.Count);
        Assert.Equal(string.Empty, done.Result.MidiBase64); // a free account's copy, as always
        var json = JsonSerializer.Serialize(done, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.DoesNotContain("hidden", json);
        var row = h.Db.PreviewJobs.Single();
        Assert.Null(row.ResultJson);

        var user = Seed(h);
        var claimed = await Claim(h, user, submitted.Value);
        Assert.True(claimed.IsSuccess);
        Assert.Null(claimed.Value);
        Assert.Empty(h.Db.TranscriptionJobs);
        Assert.Equal(user.Id, h.Db.PreviewJobs.Single().ClaimedByUserId);
    }

    [Fact]
    public async Task An_unclaimed_hidden_previews_result_is_cleared_after_30_days_and_the_row_kept()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi { Status = TranscriptionStatus.Done };
        var old = await FinishedPreview(h, api);
        h.Clock.UtcNow = Now.AddDays(20);
        var young = await FinishedPreview(h, api, "browser-b");
        var claimedEarly = await FinishedPreview(h, api, "browser-c");
        var user = Seed(h);
        Assert.Equal(claimedEarly, (await Claim(h, user, claimedEarly)).Value!.JobId);

        h.Clock.UtcNow = Now.AddDays(30).AddMinutes(1);
        var cleared = await new ForgetUnclaimedPreviewResultsCommandHandler(h.Db, h.Clock)
            .Handle(new ForgetUnclaimedPreviewResultsCommand(), default);

        Assert.Equal(1, cleared.Value);
        var rows = h.Db.PreviewJobs.AsNoTracking().ToDictionary(p => p.JobId);
        Assert.Equal(3, rows.Count); // the rows stay, for the counts and limits that read them
        Assert.Null(rows[old].ResultJson);
        Assert.Null(rows[old].FreePartJson);
        Assert.True(rows[old].Succeeded);
        Assert.NotNull(rows[young].ResultJson);
        Assert.NotNull(rows[young].FreePartJson);
        Assert.Single(h.Db.TranscriptionJobs.AsNoTracking()); // the claimed one's job is untouched
    }

    [Fact]
    public async Task A_claim_after_the_clearing_files_nothing()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi { Status = TranscriptionStatus.Done };
        var jobId = await FinishedPreview(h, api);
        h.Clock.UtcNow = Now.AddDays(31);
        await new ForgetUnclaimedPreviewResultsCommandHandler(h.Db, h.Clock).Handle(new ForgetUnclaimedPreviewResultsCommand(), default);
        h.Db.ChangeTracker.Clear(); // the sweep and the claim are separate requests
        var user = Seed(h);

        var claimed = await Claim(h, user, jobId);

        Assert.True(claimed.IsFailure);
        Assert.Equal("PREVIEW_NO_LONGER_AVAILABLE", claimed.Error.Code);
        Assert.Empty(h.Db.TranscriptionJobs);
        Assert.Empty(h.Db.Transcriptions);
        Assert.True((await TrialUsage.ReadFreeTakeAsync(h.Db, user.Id, Browser, h.Clock.UtcNow)).Available);
    }

    [Fact]
    public async Task A_hidden_preview_still_running_at_31_minutes_stays_open_and_banks_its_result()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();
        var submitted = await Upload(h, api, On).Handle(new SubmitPreviewCommand(Stream.Null, "song.mp3", Separate: true), default);
        var row = h.Db.PreviewJobs.Single();

        // A busy queue: the worker still has it at 31 minutes, so the sweep waits.
        h.Clock.UtcNow = Now.AddMinutes(31);
        await Settle(h, api, row);
        Assert.Null(h.Db.PreviewJobs.AsNoTracking().Single().CompletedAtUtc);

        // It finishes: banked for the account that claims it.
        api.Status = TranscriptionStatus.Done;
        h.Clock.UtcNow = Now.AddMinutes(50);
        await Settle(h, api, row);
        var settled = h.Db.PreviewJobs.AsNoTracking().Single();
        Assert.True(settled.Succeeded);
        Assert.NotNull(settled.ResultJson);
        Assert.Equal(submitted.Value, (await Claim(h, Seed(h), submitted.Value)).Value!.JobId);
    }

    [Fact]
    public async Task A_hidden_preview_still_running_past_the_hold_is_closed()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();
        await Upload(h, api, On).Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);
        var row = h.Db.PreviewJobs.Single();

        h.Clock.UtcNow = Now + PreviewOutcome.HiddenHeldFor - TimeSpan.FromMinutes(1);
        await Settle(h, api, row);
        Assert.Null(h.Db.PreviewJobs.AsNoTracking().Single().CompletedAtUtc);

        h.Clock.UtcNow = Now + PreviewOutcome.HiddenHeldFor + TimeSpan.FromMinutes(1);
        await Settle(h, api, row);
        var closed = h.Db.PreviewJobs.AsNoTracking().Single();
        Assert.NotNull(closed.CompletedAtUtc);
        Assert.False(closed.Succeeded);
        Assert.Null(closed.ResultJson);
    }

    [Fact]
    public async Task A_switch_off_preview_keeps_the_30_minutes()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi();
        await Upload(h, api, Off).Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);
        var row = h.Db.PreviewJobs.Single();

        h.Clock.UtcNow = Now.AddMinutes(29);
        await Settle(h, api, row);
        Assert.Null(h.Db.PreviewJobs.AsNoTracking().Single().CompletedAtUtc);

        h.Clock.UtcNow = Now.AddMinutes(31);
        await Settle(h, api, row);
        var closed = h.Db.PreviewJobs.AsNoTracking().Single();
        Assert.NotNull(closed.CompletedAtUtc);
        Assert.False(closed.Succeeded);
    }

    [Fact]
    public async Task A_worker_webhook_resent_after_the_claim_changes_nothing()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi { Status = TranscriptionStatus.Done };
        var jobId = await FinishedPreview(h, api);
        var user = Seed(h);
        Assert.Equal(jobId, (await Claim(h, user, jobId)).Value!.JobId);
        var before = h.Db.TranscriptionJobs.AsNoTracking().Single();
        var notifier = Substitute.For<ITranscriptionNotifier>();

        // The worker was never answered 2xx for its callback and sends it again, with the whole result: the webhook finds
        // the account's job now, settled and filed.
        var reported = (await api.GetJobAsync(jobId)).Value;
        var told = await Notify(h, api, notifier, before.Id, reported);

        Assert.True(told.IsSuccess);
        var after = h.Db.TranscriptionJobs.AsNoTracking().Single();
        Assert.Equal(SongAccess.FreePart, after.Access);
        Assert.Equal(before.TrialConsumedAtUtc, after.TrialConsumedAtUtc);
        Assert.Equal(before.SettledAtUtc, after.SettledAtUtc);
        Assert.Null(after.SongCreditConsumedAtUtc);
        Assert.Single(h.Db.Transcriptions.AsNoTracking());
        Assert.Empty(h.Push.Sent);
        await notifier.DidNotReceiveWithAnyArgs().NotifyJobCompletedAsync(default, default!, default);
    }

    [Fact]
    public async Task A_webhook_landing_between_the_claims_save_and_its_filing_files_and_tells_once()
    {
        using var h = new TestHarness(Now);
        var api = new FakeApi { Status = TranscriptionStatus.Done };
        var jobId = await FinishedPreview(h, api);
        var user = Seed(h);
        // The claim's save made the job; its filing has not run yet.
        var preview = h.Db.PreviewJobs.Single();
        var job = TranscriptionJob.FromPreview(user.Id, preview, SongAccess.FreePart, Now);
        job.ConsumeTrial(Now);
        h.Db.TranscriptionJobs.Add(job);
        preview.Claim(user.Id, Now);
        preview.ClaimedAs(job.Id);
        preview.KeepResult(null, null);
        h.Db.SaveChanges();
        var notifier = Substitute.For<ITranscriptionNotifier>();
        var reported = (await api.GetJobAsync(jobId)).Value;

        await Notify(h, api, notifier, job.Id, reported);
        await Notify(h, api, notifier, job.Id, reported); // and again
        // The claim goes on to file it, after the webhooks: it finds the sheet already there.
        h.Db.ChangeTracker.Clear();
        var made = h.Db.TranscriptionJobs.Single();
        await LibraryFiling.FileAsync(h.Db, h.QuotaGate, h.Clock, h.Backing, made,
            TranscriptionResultCache.Deserialize(made.ResultJson!)!, default);

        var after = h.Db.TranscriptionJobs.AsNoTracking().Single();
        Assert.Equal(SongAccess.FreePart, after.Access);
        Assert.Equal(Now, after.TrialConsumedAtUtc);
        Assert.Single(h.Db.Transcriptions.AsNoTracking());
        Assert.Single(h.Push.Sent);
    }

    // ---------------------------------------------------------------- helpers

    private static Task<Result> Settle(TestHarness h, FakeApi api, PreviewJob row)
    {
        h.Db.ChangeTracker.Clear(); // each sweep is a request of its own
        return new SettlePreviewJobCommandHandler(h.Db, api, h.Clock, Substitute.For<IJobEvents>(), h.QuotaGate, h.Backing)
            .Handle(new SettlePreviewJobCommand(row.Id), default);
    }

    private static Task<Result> Notify(
        TestHarness h, FakeApi api, ITranscriptionNotifier notifier, Guid jobRowId, TranscriptionJobDto reported)
    {
        h.Db.ChangeTracker.Clear();
        return new NotifyTranscriptionReadyCommandHandler(h.Db, api, h.Clock, h.Push, notifier, h.WebPush, h.QuotaGate, h.Backing)
            .Handle(new NotifyTranscriptionReadyCommand(jobRowId, reported), CancellationToken.None);
    }

    private static async Task<string> FinishedPreview(TestHarness h, FakeApi api, string device = Browser)
    {
        var submitted = await Upload(h, api, On, device).Handle(new SubmitPreviewCommand(Stream.Null, "hum.webm"), default);
        Assert.True(submitted.IsSuccess, submitted.IsFailure ? submitted.Error.Message : "");
        await Poll(h, api, submitted.Value);
        return submitted.Value;
    }

    private static async Task<TranscriptionJobDto> Poll(TestHarness h, FakeApi api, string jobId)
    {
        var poll = await new GetPreviewJobQueryHandler(api, h.Db, h.Clock, h.QuotaGate, h.Backing)
            .Handle(new GetPreviewJobQuery(jobId), default);
        Assert.True(poll.IsSuccess, poll.IsFailure ? poll.Error.Message : "");
        return poll.Value;
    }

    private static Task<Result<ClaimedPreviewDto?>> Claim(TestHarness h, User user, string jobId)
        => new ClaimPreviewCommandHandler(h.Db, new StubCurrentUser(user.Id), h.Clock, h.QuotaGate, h.Backing)
            .Handle(new ClaimPreviewCommand(jobId), default);

    private static SubmitPreviewCommandHandler Upload(TestHarness h, FakeApi api, PricingSettings pricing, string device = Browser)
        => new(api, h.Db, h.Clock, new StubDeviceFingerprint(device), h.ClientIp, h.Activity(), h.QuotaGate, pricing);

    private static User Seed(TestHarness h, string email = "free@example.com")
    {
        var user = User.Create("Free User", email, h.Hasher.Hash("password123"), Now.AddDays(-30));
        user.RecordCountry("NG");
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static TranscriptionJob Job(TestHarness h, User user, SongAccess access, DateTime at)
    {
        var job = TranscriptionJob.Record($"job-{Guid.NewGuid():N}", user.Id, at, StubDeviceFingerprint.OwnPhone(user.Id));
        job.StampAccess(access);
        h.Db.TranscriptionJobs.Add(job);
        return job;
    }

    private static void Charged(TestHarness h, User user, DateTime at)
    {
        var job = Job(h, user, SongAccess.FreePart, at);
        job.Settle("{}", at.AddMinutes(2));
        job.ConsumeTrial(at.AddMinutes(2));
        h.Db.SaveChanges();
    }

    /// <summary>The worker: queued second in line until told otherwise, then the whole sheet with its free part.</summary>
    private sealed class FakeApi : ITranscriptionApi
    {
        private int _next;
        public TranscriptionStatus Status { get; set; } = TranscriptionStatus.Pending;
        public TranscribeOptions? LastOptions { get; private set; }

        public Task<Result<string>> SubmitAsync(Stream audio, string fileName, TranscribeOptions options, CancellationToken ct = default)
        {
            LastOptions = options;
            return Task.FromResult(Result<string>.Success($"preview-{Guid.NewGuid():N}-{++_next}"));
        }

        public Task<Result<string>> SubmitScoreAsync(Stream score, string fileName, TranscribeOptions options, CancellationToken ct = default)
            => SubmitAsync(score, fileName, options, ct);

        public Task<Result<string>> SubmitLinkAsync(string url, TranscribeOptions options, CancellationToken ct = default)
            => SubmitAsync(Stream.Null, url, options, ct);

        public Task<Result<TranscriptionJobDto>> GetJobAsync(string jobId, CancellationToken ct = default)
        {
            var source = new SourceDto("youtube", "https://youtu.be/abc", "Way Maker", "Sinach", null);
            var job = Status switch
            {
                TranscriptionStatus.Done => new TranscriptionJobDto(jobId, Status, 1, Whole(source), Source: source),
                TranscriptionStatus.Failed => new TranscriptionJobDto(jobId, Status, 1, null, "No notes were heard."),
                _ => new TranscriptionJobDto(jobId, Status, 0.3, null, Stage: "queued", Source: source, QueuePosition: 2),
            };
            return Task.FromResult(Result<TranscriptionJobDto>.Success(job));
        }

        private static TranscriptionResultDto Whole(SourceDto source)
        {
            var notes = Enumerable.Range(0, WholeNotes).Select(i => new NoteEventDto(60, i * 4, 4, 1, "d", "", 0.9)).ToList();
            var part = new FreePartDto(30, notes.Take(FreeNotes).ToList(), ["Doh is C  4/4", "| part |"], "<part/>", null, null, 90);
            return new TranscriptionResultDto(
                "C major", 0.9, 60, "4/4", "<whole/>", "TUlESQ==", notes, ["Doh is C  4/4", "| whole |"], 0.9,
                Source: source, FreePart: part);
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
