using System.Text;
using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using NoteFusion.Api.Controllers;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.Transcriptions.Queries;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Api;
using NoteFusion.Infrastructure.Persistence;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;
using NSubstitute;

namespace NoteFusion.Tests.Transcriptions;

/// <summary>
/// The worker's completion webhook, end to end. Three things that used to go wrong or to waste: a request the worker
/// hung up on (it allows ten seconds) after the job was settled lost the sheet, the stream's <c>ended</c> and the push
/// for good, since its retry found the job settled and stopped; the webhook's body, which is the job's whole answer,
/// was thrown away and the worker asked again; and the client's one GET after <c>ended</c> asked it a third time.
/// </summary>
public class CompletionWebhookTests
{
    private static readonly DateTime Now = new(2026, 11, 9, 9, 0, 0, DateTimeKind.Utc);
    private static readonly byte[] Mp3 = [0x49, 0x44, 0x33, 1, 2, 3, 4, 5];

    // ── The webhook's body ───────────────────────────────────────────────────

    [Fact]
    public async Task The_webhooks_body_is_read_as_the_workers_GET_answer_is()
    {
        var read = await WorkerJobUpdates.ReadEndedAsync("job-1", Stream(DoneBody()), default);

        Assert.NotNull(read);
        Assert.Equal(("job-1", TranscriptionStatus.Done), (read.JobId, read.Status));
        var result = read.Result!;
        Assert.Equal(("G major", 96, "4/4", "<score-partwise version=\"4.0\" />"), (result.Key, result.Tempo, result.TimeSignature, result.MusicXml));
        Assert.Equal([67, 69], result.Notes.Select(n => n.PitchMidi));
        Assert.Equal(["s", "l"], result.Notes.Select(n => n.Solfa));
        Assert.True(result is { Separated: true, HasBacking: true, BeatOriginSec: 1.25 });
        Assert.Equal(Convert.ToBase64String(Mp3), result.BackingAudioBase64);
        Assert.Equal("<score-partwise>parts</score-partwise>", result.PartsMusicXml);
    }

    [Fact]
    public async Task A_failure_in_the_body_keeps_its_reason_and_codes()
    {
        var body = """{"status":"failed","progress":0.4,"error":"YouTube refused to hand this song over.","failureStage":"download","failureCode":"refused"}""";

        var read = await WorkerJobUpdates.ReadEndedAsync("job-1", Stream(body), default);

        Assert.Equal(TranscriptionStatus.Failed, read!.Status);
        Assert.Equal("YouTube refused to hand this song over.", read.Error);
        Assert.Equal((JobFailures.LinkRefusedCode, "download", "refused"), (read.ErrorCode, read.FailureStage, read.FailureCode));
    }

    [Theory]
    [InlineData("")]                                        // no body
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{"status":"processing","progress":0.5}""")] // still running
    [InlineData("""{"status":"done","progress":1}""")]          // done, with nothing to bank
    [InlineData("""{"status":"done","result":{}}""")]           // a result that is not one
    [InlineData("""{"status":"weird"}""")]
    [InlineData("""{"status":"done","result":{"key":"G major","notes":[""")] // cut off mid-way
    public async Task A_body_that_is_not_an_ended_job_is_no_answer(string body)
        => Assert.Null(await WorkerJobUpdates.ReadEndedAsync("job-1", Stream(body), default));

    [Fact]
    public async Task The_controller_hands_the_body_to_the_command_on_a_token_the_caller_cannot_cancel()
    {
        using var h = new TestHarness(Now);
        var (_, job) = Seed(h);
        var hungUp = new CancellationTokenSource();
        NotifyTranscriptionReadyCommand? sent = null;
        var cancellable = true;
        var sender = Substitute.For<ISender>();
        sender.Send(Arg.Any<NotifyTranscriptionReadyCommand>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            // The worker gives up while the command works: the command's token must not go with it.
            hungUp.Cancel();
            sent = call.Arg<NotifyTranscriptionReadyCommand>();
            cancellable = call.Arg<CancellationToken>().CanBeCanceled;
            return Result.Success();
        });

        var answer = await Webhooks(h, sender, DoneBody()).TranscriptionReady(job.JobId, hungUp.Token);

        Assert.IsType<OkResult>(answer);
        Assert.False(cancellable);
        Assert.Equal(job.Id, sent!.JobRowId);
        Assert.Equal(TranscriptionStatus.Done, sent.Reported!.Status);
        Assert.Equal("G major", sent.Reported.Result!.Key);
    }

    [Fact]
    public async Task A_webhook_with_no_body_still_sends_the_command_which_asks_the_worker()
    {
        using var h = new TestHarness(Now);
        var (_, job) = Seed(h);
        NotifyTranscriptionReadyCommand? sent = null;
        var sender = Substitute.For<ISender>();
        sender.Send(Arg.Do<NotifyTranscriptionReadyCommand>(c => sent = c), Arg.Any<CancellationToken>()).Returns(Result.Success());

        Assert.IsType<OkResult>(await Webhooks(h, sender, "").TranscriptionReady(job.JobId, default));
        Assert.Null(sent!.Reported);

        Assert.IsType<UnauthorizedResult>(await Webhooks(h, sender, DoneBody(), key: "wrong").TranscriptionReady(job.JobId, default));
        Assert.IsType<NotFoundResult>(await Webhooks(h, sender, DoneBody()).TranscriptionReady("no-such-job", default));
    }

    // ── Banking the result the webhook carries ───────────────────────────────

    [Fact]
    public async Task The_result_the_webhook_carries_is_banked_filed_and_pushed_without_asking_the_worker()
    {
        using var h = new TestHarness(Now);
        var (user, job) = Seed(h, TranscriptionJobKind.Song);
        var api = Worker(job, Song());
        var notifier = new RecordingNotifier();

        var done = await Notify(h, job, api, notifier, Done(job, Song()));

        Assert.True(done.IsSuccess);
        await api.DidNotReceiveWithAnyArgs().GetJobAsync(default!, default);
        var stored = h.Db.TranscriptionJobs.AsNoTracking().Single();
        Assert.Equal(Now, stored.SettledAtUtc);
        Assert.Equal("G major", TranscriptionResultCache.Deserialize(stored.ResultJson!)!.Key);
        Assert.NotNull(stored.SongCreditConsumedAtUtc); // charged as the GET's answer charges
        // The upload's backing is kept from the body: it is the one moment the bytes are in hand.
        var sheet = h.Db.Transcriptions.AsNoTracking().Single(t => t.UserId == user.Id);
        Assert.True(sheet.HasBacking);
        Assert.Equal(Mp3, Assert.Single(h.Backing.Files).Value);
        Assert.Equal([job.JobId], notifier.Ended);
        Assert.Equal(job.JobId, Assert.Single(h.Push.Sent).Message.Data?["jobId"]);
    }

    [Fact]
    public async Task A_failure_the_webhook_carries_closes_the_job_without_asking_the_worker()
    {
        using var h = new TestHarness(Now);
        var (_, job) = Seed(h);
        var api = Worker(job, Hum());

        await Notify(h, job, api, new RecordingNotifier(),
            new TranscriptionJobDto(job.JobId, TranscriptionStatus.Failed, 0.4, null, "No confident notes detected."));

        await api.DidNotReceiveWithAnyArgs().GetJobAsync(default!, default);
        var stored = h.Db.TranscriptionJobs.AsNoTracking().Single();
        Assert.NotNull(stored.SettledAtUtc);
        Assert.Null(stored.ResultJson);
        Assert.Null(stored.TrialConsumedAtUtc);
        Assert.Equal("No confident notes detected.", Assert.Single(h.Push.Sent).Message.Body);
    }

    [Fact]
    public async Task Word_that_the_job_is_still_running_is_no_answer_and_the_worker_is_asked()
    {
        using var h = new TestHarness(Now);
        var (_, job) = Seed(h);
        var api = Worker(job, Hum());

        await Notify(h, job, api, new RecordingNotifier(), new TranscriptionJobDto(job.JobId, TranscriptionStatus.Processing, 0.5, null));

        await api.Received(1).GetJobAsync(job.JobId, Arg.Any<CancellationToken>());
        Assert.NotNull(h.Db.TranscriptionJobs.AsNoTracking().Single().SettledAtUtc);
    }

    // ── A webhook cut short, and its retry ───────────────────────────────────

    [Theory]
    [InlineData(true)]   // the retry carries the result again, as the worker's does
    [InlineData(false)]  // the sweep's way in: nothing carried, the banked copy is filed
    public async Task A_job_settled_and_then_cut_short_is_filed_told_and_pushed_by_the_retry(bool retryCarriesTheResult)
    {
        using var h = new TestHarness(Now);
        var (user, job) = Seed(h, TranscriptionJobKind.Song);
        var api = Worker(job, Song());
        var notifier = new RecordingNotifier();

        // The first delivery is stopped as it goes to file the sheet: the job is settled and charged by then.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Notify(h, job, api, notifier, Done(job, Song()), new StopsBeforeFiling(h.QuotaGate)));
        Assert.NotNull(h.Db.TranscriptionJobs.AsNoTracking().Single().SettledAtUtc);
        Assert.Empty(h.Db.Transcriptions.AsNoTracking());
        Assert.Empty(notifier.Ended);
        Assert.Empty(h.Push.Sent);

        h.Db.ChangeTracker.Clear(); // the retry is another request
        var retried = await Notify(h, job, api, notifier, retryCarriesTheResult ? Done(job, Song()) : null);

        Assert.True(retried.IsSuccess);
        var sheet = h.Db.Transcriptions.AsNoTracking().Single(t => t.UserId == user.Id);
        Assert.Equal(job.JobId, sheet.SourceJobId);
        // The backing only when the retry brought it: the banked copy holds none.
        Assert.Equal(retryCarriesTheResult, sheet.HasBacking);
        Assert.Equal([job.JobId], notifier.Ended);
        Assert.Equal(sheet.Id, Assert.Single(notifier.Sent).SavedId);
        Assert.Equal("Hey Ada, your transcription is ready!", Assert.Single(h.Push.Sent).Message.Title);
        await api.DidNotReceiveWithAnyArgs().GetJobAsync(default!, default);

        // And once only: a third delivery finds nothing left to do.
        h.Db.ChangeTracker.Clear();
        await Notify(h, job, api, notifier, Done(job, Song()));
        Assert.Single(h.Push.Sent);
        Assert.Single(notifier.Ended);
        Assert.Single(h.Db.Transcriptions.AsNoTracking());
        Assert.Single(h.Db.TranscriptionJobs.AsNoTracking(), j => j.SongCreditConsumedAtUtc != null);
    }

    [Fact]
    public async Task A_job_the_clients_own_GET_settled_and_filed_is_still_left_alone()
    {
        using var h = new TestHarness(Now);
        var (user, job) = Seed(h);
        var api = Worker(job, Hum());
        await Poll(h, user, api, job);
        var notifier = new RecordingNotifier();

        await Notify(h, job, api, notifier, Done(job, Hum()));

        // They are looking at it: nothing is said, as before.
        Assert.Empty(notifier.Ended);
        Assert.Empty(h.Push.Sent);
        Assert.Single(h.Db.Transcriptions.AsNoTracking());
    }

    [Fact]
    public async Task Two_deliveries_of_one_job_at_once_are_worked_one_after_the_other_and_tell_the_owner_once()
    {
        using var h = new TestHarness(Now);
        var (_, job) = Seed(h);
        var notifier = new RecordingNotifier();
        var workerAnswers = new TaskCompletionSource<Result<TranscriptionJobDto>>();
        var api = Substitute.For<ITranscriptionApi>();
        api.GetJobAsync(job.JobId, Arg.Any<CancellationToken>()).Returns(_ => workerAnswers.Task);

        // The first is held at the worker; the second (the worker's retry, or the sweep) arrives meanwhile.
        await using var firstDb = new ApplicationDbContext(h.Options);
        await using var secondDb = new ApplicationDbContext(h.Options);
        var first = Handler(h, firstDb, api, notifier).Handle(new NotifyTranscriptionReadyCommand(job.Id), default);
        var second = Handler(h, secondDb, api, notifier).Handle(new NotifyTranscriptionReadyCommand(job.Id), default);
        Assert.False(second.IsCompleted);

        workerAnswers.SetResult(Done(job, Hum()));
        Assert.True((await first).IsSuccess);
        Assert.True((await second).IsSuccess);

        await api.Received(1).GetJobAsync(job.JobId, Arg.Any<CancellationToken>());
        Assert.Single(h.Push.Sent);
        Assert.Single(notifier.Ended);
        Assert.Single(h.Db.Transcriptions.AsNoTracking());
        Assert.Equal(0, h.QuotaGate.ActiveKeys);
    }

    // ── The client's GET after the webhook ───────────────────────────────────

    [Fact]
    public async Task The_GET_after_the_webhook_is_answered_from_the_row_as_the_worker_would_have_answered_it()
    {
        // The same job twice: answered by the worker (the client's poll first), and from the row (the webhook first).
        using var polled = new TestHarness(Now);
        var (pollUser, pollJob) = Seed(polled, TranscriptionJobKind.Link);
        var byWorker = await Poll(polled, pollUser, Worker(pollJob, Linked()), pollJob, includeBacking: false);

        using var h = new TestHarness(Now);
        var (user, job) = Seed(h, TranscriptionJobKind.Link);
        var api = Worker(job, Linked());
        await Notify(h, job, api, new RecordingNotifier(), Done(job, Linked()));
        h.Db.ChangeTracker.Clear();
        h.Clock.UtcNow = Now.AddSeconds(2);

        var fromRow = await Poll(h, user, api, job, includeBacking: false);

        await api.DidNotReceiveWithAnyArgs().GetJobAsync(default!, default);
        Assert.Equal(TranscriptionStatus.Done, fromRow.Value.Status);
        Assert.Equal(h.Db.Transcriptions.AsNoTracking().Single().Id, fromRow.Value.SavedId);
        Assert.Equal("Abide with me", fromRow.Value.Source!.Title);
        // The same answer, but for the sheet's own id and the preview audio nobody plays (the clients' own piano does).
        Assert.NotEmpty(byWorker.Value.Result!.AudioPreviewBase64);
        Assert.Equal(
            Json(byWorker.Value with { SavedId = null, Result = byWorker.Value.Result with { AudioPreviewBase64 = "" } }),
            Json(fromRow.Value with { SavedId = null }));
    }

    [Fact]
    public async Task An_uploads_kept_backing_needs_no_worker_but_bytes_wanted_in_the_answer_still_come_from_it()
    {
        using var h = new TestHarness(Now);
        var (user, job) = Seed(h, TranscriptionJobKind.Song);
        var api = Worker(job, Song());
        await Notify(h, job, api, new RecordingNotifier(), Done(job, Song()));
        h.Db.ChangeTracker.Clear();

        // A client that fetches the backing apart: the sheet keeps it, so our copy says all there is to say.
        var lean = await Poll(h, user, api, job, includeBacking: false);
        Assert.True(lean.Value.Result!.HasBacking);
        Assert.Equal("", lean.Value.Result.BackingAudioBase64);
        await api.DidNotReceiveWithAnyArgs().GetJobAsync(default!, default);

        // A shipped app that wants the bytes in the answer is handed them, by the worker, as before.
        var whole = await Poll(h, user, api, job);
        Assert.Equal(Convert.ToBase64String(Mp3), whole.Value.Result!.BackingAudioBase64);
        await api.Received(1).GetJobAsync(job.JobId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_links_backing_is_the_workers_alone_so_it_is_still_asked_while_it_holds_the_job()
    {
        using var h = new TestHarness(Now);
        var (user, job) = Seed(h, TranscriptionJobKind.Link);
        var separated = Linked() with { Separated = true, BackingAudioBase64 = Convert.ToBase64String(Mp3), HasBacking = true };
        var api = Worker(job, separated);
        await Notify(h, job, api, new RecordingNotifier(), Done(job, separated));
        h.Db.ChangeTracker.Clear();

        var lean = await Poll(h, user, api, job, includeBacking: false);

        // A link's sheet never keeps the backing, so "there is one" can only come from the worker's answer.
        Assert.False(h.Db.Transcriptions.AsNoTracking().Single().HasBacking);
        Assert.True(lean.Value.Result!.HasBacking);
        await api.Received(1).GetJobAsync(job.JobId, Arg.Any<CancellationToken>());
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static (User User, TranscriptionJob Job) Seed(TestHarness h, TranscriptionJobKind kind = TranscriptionJobKind.Upload)
    {
        var user = User.Create("Ada Obi", "ada@example.com", "hash", Now.AddDays(-30));
        h.Db.Users.Add(user);
        var job = kind switch
        {
            TranscriptionJobKind.Link => TranscriptionJob.RecordLink("job-1", user.Id, Now.AddMinutes(-2), "phone-a", wasPro: true),
            TranscriptionJobKind.Song => TranscriptionJob.RecordSong("job-1", user.Id, Now.AddMinutes(-2), "phone-a"),
            _ => TranscriptionJob.Record("job-1", user.Id, Now.AddMinutes(-2), "phone-a"),
        };
        h.Db.TranscriptionJobs.Add(job);
        h.Db.SaveChanges();
        return (user, job);
    }

    /// <summary>A hummed take: nothing separated, no backing.</summary>
    private static TranscriptionResultDto Hum() => new(
        "G major", 0.91, 96, "4/4", "<score-partwise version=\"4.0\" />", "TVRoZAAAAAY=",
        [new NoteEventDto(67, 0, 1, 5, "s", "", 0.95), new NoteEventDto(69, 1, 1, 6, "l", "", 0.88)],
        ["s l"], 0.9, "UklGRiQAAABXQVZF");

    /// <summary>The owner's own upload of a song: the voice separated, the backing with it.</summary>
    private static TranscriptionResultDto Song() => Hum() with
    {
        Separated = true,
        BeatOriginSec = 1.25,
        BackingAudioBase64 = Convert.ToBase64String(Mp3),
        HasBacking = true,
    };

    /// <summary>A pasted link read whole (chords or polyphonic mode): its song named, nothing separated.</summary>
    private static TranscriptionResultDto Linked() => Hum() with
    {
        Source = new SourceDto("youtube", "https://youtu.be/x", "Abide with me", "Choir", null),
    };

    private static TranscriptionJobDto Done(TranscriptionJob job, TranscriptionResultDto result)
        => new(job.JobId, TranscriptionStatus.Done, 1, result, Source: result.Source);

    private static ITranscriptionApi Worker(TranscriptionJob job, TranscriptionResultDto result)
    {
        var api = Substitute.For<ITranscriptionApi>();
        api.GetJobAsync(job.JobId, Arg.Any<CancellationToken>()).Returns(Result<TranscriptionJobDto>.Success(Done(job, result)));
        return api;
    }

    private static NotifyTranscriptionReadyCommandHandler Handler(
        TestHarness h, IApplicationDbContext db, ITranscriptionApi api, ITranscriptionNotifier notifier, IQuotaGate? gate = null)
        => new(db, api, h.Clock, h.Push, notifier, h.WebPush, gate ?? h.QuotaGate, h.Backing);

    private static Task<Result> Notify(
        TestHarness h, TranscriptionJob job, ITranscriptionApi api, ITranscriptionNotifier notifier, TranscriptionJobDto? reported,
        IQuotaGate? gate = null)
        => Handler(h, h.Db, api, notifier, gate).Handle(new NotifyTranscriptionReadyCommand(job.Id, reported), CancellationToken.None);

    private static Task<Result<TranscriptionJobDto>> Poll(
        TestHarness h, User user, ITranscriptionApi api, TranscriptionJob job, bool includeBacking = true)
        => new GetTranscriptionJobQueryHandler(api, h.Db, new StubCurrentUser(user.Id), h.Clock, h.QuotaGate, h.Backing)
            .Handle(new GetTranscriptionJobQuery(job.JobId, includeBacking), default);

    private static WebhookController Webhooks(TestHarness h, ISender sender, string body, string key = "worker-key")
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["TranscriptionApi:ApiKey"] = "worker-key" })
            .Build();
        var env = Substitute.For<IWebHostEnvironment>();
        env.EnvironmentName.Returns(Environments.Production);
        var http = new DefaultHttpContext();
        http.Request.Body = Stream(body);
        http.Request.Headers["X-Api-Key"] = key;
        return new WebhookController(sender, h.Db, config, env) { ControllerContext = new ControllerContext { HttpContext = http } };
    }

    private static MemoryStream Stream(string body) => new(Encoding.UTF8.GetBytes(body));

    private static string Json(TranscriptionJobDto dto) => JsonSerializer.Serialize(dto);

    /// <summary>The worker's <c>JobResponse</c> for a finished song, in the camelCase its webhook and its GET both send.</summary>
    private static string DoneBody() => $$"""
        {
          "status": "done",
          "progress": 1.0,
          "result": {
            "key": "G major", "keyConfidence": 0.91, "tempo": 96, "timeSignature": "4/4",
            "musicxml": "<score-partwise version=\"4.0\" />", "midiBase64": "TVRoZAAAAAY=",
            "notes": [
              {"pitchMidi": 67, "startBeat": 0.0, "durBeats": 1.0, "degree": 5, "solfa": "s", "octaveMark": "", "conf": 0.95},
              {"pitchMidi": 69, "startBeat": 1.0, "durBeats": 1.0, "degree": 6, "solfa": "l", "octaveMark": "", "conf": 0.88}
            ],
            "solfaLines": ["s l"], "overallConfidence": 0.9, "audioPreviewBase64": "UklGRiQAAABXQVZF",
            "pitchRefined": true, "chromaticSpelling": "direction", "songDurationSec": 12.5, "truncated": false,
            "separated": true, "partsMusicxml": "<score-partwise>parts</score-partwise>", "beatOriginSec": 1.25,
            "backingAudioBase64": "{{Convert.ToBase64String(Mp3)}}"
          }
        }
        """;

    private sealed class RecordingNotifier : ITranscriptionNotifier
    {
        public List<TranscriptionJobDto> Sent { get; } = [];
        public List<string> Ended { get; } = [];

        public Task NotifyJobCompletedAsync(Guid userId, TranscriptionJobDto job, CancellationToken cancellationToken = default)
        {
            Sent.Add(job);
            return Task.CompletedTask;
        }

        public int JobEnded(string jobId)
        {
            Ended.Add(jobId);
            return 0;
        }
    }

    /// <summary>The request's lock, except that taking the library's save lock is where the caller is cut off.</summary>
    private sealed class StopsBeforeFiling(IQuotaGate inner) : IQuotaGate
    {
        public Task<IAsyncDisposable> AcquireAsync(string key, CancellationToken ct = default)
            => key.StartsWith("save:", StringComparison.Ordinal)
                ? Task.FromException<IAsyncDisposable>(new OperationCanceledException())
                : inner.AcquireAsync(key, ct);
    }
}
