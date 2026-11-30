using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Feedback;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.Transcriptions.Tuning;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Transcriptions;

/// <summary>
/// "Help improve NoteFusion": an opted-in account's recordings are held after they are sent, kept a month when the result
/// is called off or close, and deleted when their time is up, on "spot on", or when the switch is turned off.
/// </summary>
public class EngineSampleTests
{
    private static readonly DateTime Now = new(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
    private static readonly byte[] Take = [1, 2, 3, 4, 5];

    private sealed class Rig : IDisposable
    {
        public TestHarness H { get; } = new(Now);
        public RecordingBackingStorage Store { get; } = new();
        public WorkerApi Api { get; } = new();
        public User Singer { get; }

        public Rig(bool helpImprove = true)
        {
            Singer = User.Create("Singer", "singer@example.com", H.Hasher.Hash("pass"), Now);
            Singer.SetHelpImprove(helpImprove, Now);
            H.Db.Users.Add(Singer);
            H.Db.SaveChanges();
        }

        public Task<Result<string>> Submit(string file = "take.m4a") => Submit(new MemoryStream(Take), file);

        public Task<Result<string>> Submit(Stream audio, string file = "take.m4a", long? sizeBytes = null)
            => new SubmitTranscriptionCommandHandler(Api, H.Db, new StubCurrentUser(Singer.Id), H.Clock,
                    new StubDeviceFingerprint(StubDeviceFingerprint.OwnPhone(Singer.Id)), H.DeviceRegister, H.Activity(Singer.Id), H.QuotaGate,
                    samples: Store)
                .Handle(new SubmitTranscriptionCommand(audio, file, TranscriptionMode.Melody, null, null, SizeBytes: sizeBytes), default);

        public Task Verdict(string jobId, int rating, string? issue = null)
            => new SubmitFeedbackCommandHandler(H.Db, new StubCurrentUser(Singer.Id), H.Clock, new StubClientApp("app", "Android app"))
                .Handle(new SubmitFeedbackCommand("transcription", Rating: rating, Category: issue, JobId: jobId, Client: "app"), default);

        public Task<int> Purge() => new PurgeEngineSamplesCommandHandler(H.Db, H.Clock, Store).Handle(new PurgeEngineSamplesCommand(), default);

        public void Dispose() => H.Dispose();
    }

    [Fact]
    public async Task An_opted_in_recording_is_held_and_one_called_off_is_kept_a_month_with_what_was_off()
    {
        using var rig = new Rig();
        var job = (await rig.Submit()).Value;

        Assert.Equal(Take, rig.Api.Audio); // the worker got the recording whole
        var held = Assert.Single(rig.H.Db.EngineSamples.AsNoTracking());
        Assert.Equal((job, "audio/mp4", 5L, Now + EngineSampleRules.Pending), (held.JobId, held.ContentType, held.Bytes, held.KeepUntilUtc));
        Assert.Equal(Take, rig.Store.Files[held.StorageKey]);
        Assert.StartsWith($"backing/{rig.Singer.Id:N}/", held.StorageKey); // the owner's folder: a closed account takes it

        await rig.Verdict(job, 1, "key");
        var kept = rig.H.Db.EngineSamples.AsNoTracking().Single();
        Assert.Equal((1, "key", Now + EngineSampleRules.Kept), (kept.Verdict, kept.Issue, kept.KeepUntilUtc));

        rig.H.Clock.UtcNow = Now.AddDays(3);
        Assert.Equal(0, await rig.Purge()); // still within its month
        rig.H.Clock.UtcNow = Now + EngineSampleRules.Kept + TimeSpan.FromMinutes(1);
        Assert.Equal(1, await rig.Purge());
        Assert.Empty(rig.H.Db.EngineSamples);
        Assert.Contains(held.StorageKey, rig.Store.Deleted);
    }

    [Theory]
    [InlineData(true, null)] // an upload as the API hands it over: seekable, its length known
    [InlineData(false, 3_000_000L)] // not seekable, its size as the client declared it
    [InlineData(false, null)] // no size at all: read as it comes
    [InlineData(false, 1_000L)] // a size that undersells it
    [InlineData(false, 9_000_000L)] // and one that oversells it
    public async Task A_large_recording_reaches_the_store_and_the_worker_byte_for_byte(bool seekable, long? declared)
    {
        using var rig = new Rig();
        var take = new byte[3_000_000];
        new Random(7).NextBytes(take);
        Stream upload = seekable ? new MemoryStream(take) : new OneWay(take);

        var job = (await rig.Submit(upload, sizeBytes: declared)).Value;

        Assert.Equal(take, rig.Api.Audio);
        var held = Assert.Single(rig.H.Db.EngineSamples.AsNoTracking());
        Assert.Equal((job, (long)take.Length), (held.JobId, held.Bytes));
        Assert.Equal(take, rig.Store.Files[held.StorageKey]); // exactly the recording: no slack from a buffer sized ahead
    }

    [Fact]
    public async Task With_the_switch_off_the_upload_goes_to_the_worker_as_it_came_unbuffered()
    {
        using var rig = new Rig(helpImprove: false);
        var upload = new OneWay(Take);
        await rig.Submit(upload, sizeBytes: Take.Length);
        Assert.Same(upload, rig.Api.Sent);
        Assert.Equal(Take, rig.Api.Audio);
    }

    [Fact]
    public void It_is_on_for_a_new_account_until_its_owner_turns_it_off()
    {
        var fresh = User.Create("New", "new@example.com", "hash", Now);
        Assert.True(fresh.HelpImprove);
        Assert.Null(fresh.HelpImproveChangedAtUtc); // never chosen: the default
        fresh.SetHelpImprove(false, Now);
        Assert.Equal((false, (DateTime?)Now), (fresh.HelpImprove, fresh.HelpImproveChangedAtUtc));
    }

    [Fact]
    public async Task A_submit_the_worker_refuses_keeps_no_copy()
    {
        using var rig = new Rig();
        rig.Api.Refuse = true;
        Assert.True((await rig.Submit()).IsFailure);
        Assert.Empty(rig.H.Db.EngineSamples);
        Assert.Empty(rig.Store.Files); // stored beside the submit, then deleted
        Assert.Single(rig.Store.Deleted);
    }

    [Fact]
    public async Task Spot_on_lets_a_recording_go_and_one_never_judged_goes_after_two_days()
    {
        using var rig = new Rig();
        var right = (await rig.Submit()).Value;
        await rig.Submit("take.webm");
        await rig.Verdict(right, 5);

        Assert.Equal(1, await rig.Purge()); // spot on: at once
        rig.H.Clock.UtcNow = Now + EngineSampleRules.Pending + TimeSpan.FromMinutes(1);
        Assert.Equal(1, await rig.Purge()); // never judged: after the 48 hours
        Assert.Empty(rig.Store.Files);
    }

    [Fact]
    public async Task Nothing_is_kept_without_the_switch_or_for_a_score_and_turning_it_off_deletes_what_was_kept()
    {
        using (var off = new Rig(helpImprove: false))
        {
            await off.Submit();
            Assert.Empty(off.H.Db.EngineSamples);
            Assert.Empty(off.Store.Files);
            Assert.Equal(Take, off.Api.Audio);
        }

        using var rig = new Rig();
        await rig.Submit("page.pdf");
        Assert.Empty(rig.H.Db.EngineSamples); // a photo or PDF of a page is not a recording
        var job = (await rig.Submit()).Value;
        await rig.Verdict(job, 3, "notes");

        var me = new GetHelpImproveQueryHandler(rig.H.Db, new StubCurrentUser(rig.Singer.Id));
        Assert.Equal(new HelpImproveDto(true, 1), (await me.Handle(new GetHelpImproveQuery(), default)).Value);
        var turnedOff = await new SetHelpImproveCommandHandler(rig.H.Db, new StubCurrentUser(rig.Singer.Id), rig.H.Clock, rig.Store)
            .Handle(new SetHelpImproveCommand(false), default);
        Assert.Equal(new HelpImproveDto(false, 0), turnedOff.Value);
        Assert.Empty(rig.Store.Files);
        await rig.Submit();
        Assert.Empty(rig.H.Db.EngineSamples);
    }

    [Fact]
    public async Task The_test_set_holds_only_kept_recordings_with_what_the_engine_wrote_and_what_was_kept_and_no_names()
    {
        using var rig = new Rig();
        var job = (await rig.Submit()).Value;
        await rig.Submit(); // held, never judged: not in the set
        var row = rig.H.Db.TranscriptionJobs.Single(j => j.JobId == job);
        row.Settle(TranscriptionResultCache.Serialize(new TranscriptionResultDto("C major", 0.8, 90, "4/4", "<score/>", "",
            [new NoteEventDto(60, 0, 1, 1, "d", "", 0.9), new NoteEventDto(62, 1, 1, 2, "r", "", 0.9)], [], 0.8)), Now);
        rig.H.Db.Transcriptions.Add(new Transcription(rig.Singer.Id, "My song", new NoteFusion.Core.Solfa.MusicalKey(7, NoteFusion.Core.Solfa.KeyMode.Major),
            90, "3/4", "<score/>", [new NoteEvent { PitchMidi = 67, StartBeat = 0, DurationBeats = 1, Confidence = 0.9 }], 0.8, job));
        rig.H.Db.SaveChanges();
        await rig.Verdict(job, 1, "key");

        var set = (await new ListEngineSamplesQueryHandler(rig.H.Db).Handle(new ListEngineSamplesQuery(), default)).Value;
        var sample = Assert.Single(set);
        Assert.Equal((1, "key"), (sample.Verdict, sample.Issue));
        Assert.Equal("C major", sample.Heard!.Key);
        Assert.Equal([60, 62], sample.Heard.Notes.Select(n => n.Pitch));
        Assert.Equal(("3/4", 67), (sample.Kept!.TimeSignature, sample.Kept.Notes.Single().Pitch));

        var audio = await new GetEngineSampleAudioQueryHandler(rig.H.Db, rig.Store).Handle(new GetEngineSampleAudioQuery(sample.Id), default);
        Assert.Equal(Take, audio.Value.Bytes);
        Assert.Equal("audio/mp4", audio.Value.ContentType);
        var held = rig.H.Db.EngineSamples.Single(s => s.Verdict == null).Id;
        Assert.False((await new GetEngineSampleAudioQueryHandler(rig.H.Db, rig.Store).Handle(new GetEngineSampleAudioQuery(held), default)).IsSuccess);
    }

    /// <summary>A request body read as it arrives: no length, no seeking.</summary>
    private sealed class OneWay(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }

    /// <summary>The worker as the submit sees it: what audio it was sent.</summary>
    private sealed class WorkerApi : ITranscriptionApi
    {
        private int _next;
        public byte[]? Audio { get; private set; }
        public Stream? Sent { get; private set; }
        public bool Refuse { get; set; }

        public async Task<Result<string>> SubmitAsync(Stream audio, string fileName, TranscribeOptions options, CancellationToken ct = default)
        {
            Sent = audio;
            using var copy = new MemoryStream();
            await audio.CopyToAsync(copy, ct);
            Audio = copy.ToArray();
            return Refuse ? Error.Failure("WORKER_FULL", "The worker is full.") : $"job-{++_next}";
        }

        public Task<Result<string>> SubmitScoreAsync(Stream score, string fileName, TranscribeOptions options, CancellationToken ct = default)
            => Task.FromResult(Result<string>.Success($"job-{++_next}"));

        public Task<Result<string>> SubmitLinkAsync(string url, TranscribeOptions options, CancellationToken ct = default)
            => Task.FromResult(Result<string>.Success($"job-{++_next}"));

        public Task<Result<TranscriptionJobDto>> GetJobAsync(string jobId, CancellationToken ct = default)
            => Task.FromResult(Result<TranscriptionJobDto>.Success(new TranscriptionJobDto(jobId, TranscriptionStatus.Pending, 0.5, null)));

        public Task<Result<HarmonyDto>> HarmoniseAsync(string key, int tempoBpm, string timeSignature, IReadOnlyList<NoteEventDto> notes, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<NoteFusion.Application.Hymns.Dtos.HymnIdentificationDto>> IdentifyHymnAsync(Stream audio, string fileName, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<GradeResultDto>> GradeAsync(Stream audio, string fileName, GradeTargetDto target, double? maxTakeSeconds = null, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<Result<SourceDto>> ResolveLinkAsync(string url, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<Result<int>> PingAsync(CancellationToken ct = default) => Task.FromResult(Result<int>.Success(1));
    }
}
