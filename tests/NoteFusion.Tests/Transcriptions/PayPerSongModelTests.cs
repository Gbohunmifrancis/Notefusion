using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Infrastructure.Api;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;
using NSubstitute;

namespace NoteFusion.Tests.Transcriptions;

/// <summary>
/// The pay-per-song model: what a job and a sheet know about how much of them a free account may see, the free part
/// banked beside the result, and the worker's two new submit fields. Nothing here decides who is charged or what a
/// client is shown: later tasks read this.
/// </summary>
public class PayPerSongModelTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 9, 0, 0, DateTimeKind.Utc);

    private static TranscriptionJob Job(SongAccess access)
    {
        var job = TranscriptionJob.Record("job-1", Guid.NewGuid(), Now, "phone-a");
        job.StampAccess(access);
        return job;
    }

    [Fact]
    public void Legacy_job_unlocks_as_today()
    {
        var plain = Job(SongAccess.Legacy);
        Assert.False(plain.Unlocked);

        plain.UnlockByReward(Now);
        Assert.True(plain.Unlocked);

        Assert.True(TranscriptionJob.Record("j", Guid.NewGuid(), Now, null, paidByCredit: true).Unlocked);
        Assert.True(Job(SongAccess.Whole).Unlocked);
        Assert.Throws<InvalidOperationException>(() => plain.UnlockWithCredit(Now));
        Assert.Throws<InvalidOperationException>(() => Job(SongAccess.Whole).UnlockWithCredit(Now));
    }

    [Theory]
    [InlineData(SongAccess.FreePart)]
    [InlineData(SongAccess.Locked)]
    public void FreePart_job_is_unlocked_only_by_a_credit(SongAccess access)
    {
        var job = Job(access);
        job.UnlockByReward(Now);
        Assert.False(job.Unlocked);

        job.UnlockWithCredit(Now);

        Assert.True(job.Unlocked);
        Assert.Equal(Now, job.CreditUnlockedAtUtc);
    }

    [Fact]
    public void UnlockWithCredit_twice_keeps_the_first_time()
    {
        var job = Job(SongAccess.FreePart);
        job.UnlockWithCredit(Now);
        job.UnlockWithCredit(Now.AddHours(1));

        Assert.Equal(Now, job.CreditUnlockedAtUtc);
    }

    [Fact]
    public void Locked_job_is_not_a_song()
    {
        var link = TranscriptionJob.RecordLink("j", Guid.NewGuid(), Now, "phone-a", wasPro: false);
        Assert.True(link.IsSong);

        link.StampAccess(SongAccess.Locked);
        Assert.False(link.IsSong);

        var part = TranscriptionJob.RecordLink("j2", Guid.NewGuid(), Now, "phone-a", wasPro: false);
        part.StampAccess(SongAccess.FreePart);
        Assert.False(part.IsSong);
    }

    [Fact]
    public void Reward_on_a_locked_job_opens_no_playback()
    {
        var job = Job(SongAccess.Locked);
        job.UnlockByReward(Now);

        Assert.False(job.PlaybackOpen);
        Assert.False(job.Unlocked);
    }

    [Fact]
    public void Reward_on_a_rough_locked_job_opens_playback()
    {
        var job = Job(SongAccess.Locked);
        Assert.True(job.WaiveLowAccuracy(Now));
        Assert.True(job.Rough);
        Assert.False(job.PlaybackOpen);

        job.UnlockByReward(Now);

        Assert.True(job.PlaybackOpen);
        Assert.False(job.Unlocked);
    }

    [Fact]
    public void Reward_on_a_free_part_opens_playback_but_not_the_sheet()
    {
        var job = Job(SongAccess.FreePart);
        Assert.False(job.PlaybackOpen);

        job.UnlockByReward(Now);

        Assert.True(job.PlaybackOpen);
        Assert.False(job.Unlocked);
    }

    [Fact]
    public void A_sheet_unlocked_becomes_whole_and_forgets_its_free_part_but_a_legacy_one_stays_legacy()
    {
        var part = Sheet("A");
        part.StampFreePart(SongAccess.FreePart, """{"seconds":30}""");
        Assert.Equal(SongAccess.FreePart, part.Access);

        part.Unlock();

        Assert.Equal((true, SongAccess.Whole, (string?)null), (part.Unlocked, part.Access, part.FreePartJson));

        var old = Sheet("B");
        old.Unlock();
        Assert.Equal((true, SongAccess.Legacy, (string?)null), (old.Unlocked, old.Access, old.FreePartJson));
    }

    [Fact]
    public void The_switch_is_off_unless_the_configuration_turns_it_on()
    {
        Assert.False(PayPerSong.On(new ConfigurationBuilder().Build()));
        Assert.True(PayPerSong.On(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Pricing:PayPerSong"] = "true" }).Build()));
        Assert.Equal((30, 3), (PayPerSong.FreeSeconds, PayPerSong.LockedPerDay));
    }

    [Fact]
    public async Task Completion_banks_the_free_part_beside_the_result()
    {
        using var h = new TestHarness(Now);
        var user = User.Create("Ada Obi", "ada@example.com", "hash", Now.AddDays(-30));
        h.Db.Users.Add(user);
        var job = TranscriptionJob.Record("job-1", user.Id, Now.AddMinutes(-2), "phone-a");
        job.StampAccess(SongAccess.FreePart);
        h.Db.TranscriptionJobs.Add(job);
        h.Db.SaveChanges();

        var reported = await WorkerJobUpdates.ReadEndedAsync("job-1", new MemoryStream(Encoding.UTF8.GetBytes(DoneBody(withFreePart: true))), default);
        Assert.Equal(30, reported!.Result!.FreePart!.Seconds);

        var api = Substitute.For<ITranscriptionApi>();
        var handler = new NotifyTranscriptionReadyCommandHandler(h.Db, api, h.Clock, h.Push, Substitute.For<ITranscriptionNotifier>(), h.WebPush, h.QuotaGate, h.Backing);
        await handler.Handle(new NotifyTranscriptionReadyCommand(job.Id, reported), default);

        var stored = h.Db.TranscriptionJobs.AsNoTracking().Single();
        var free = JsonSerializer.Deserialize<FreePartDto>(stored.FreePartJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal((30, 60, 1), (free.Seconds, free.HiddenSeconds, free.Notes.Count));
        Assert.Equal(["s"], free.SolfaLines);
        // The whole result stays as it was, whole.
        var whole = TranscriptionResultCache.Deserialize(stored.ResultJson!)!;
        Assert.Equal(2, whole.Notes.Count);
        Assert.Null(whole.FreePart);
    }

    [Fact]
    public async Task A_result_with_no_free_part_banks_none()
    {
        using var h = new TestHarness(Now);
        var user = User.Create("Ada Obi", "ada@example.com", "hash", Now.AddDays(-30));
        h.Db.Users.Add(user);
        var job = TranscriptionJob.Record("job-1", user.Id, Now.AddMinutes(-2), "phone-a");
        job.StampAccess(SongAccess.FreePart);
        h.Db.TranscriptionJobs.Add(job);
        h.Db.SaveChanges();

        var reported = await WorkerJobUpdates.ReadEndedAsync("job-1", new MemoryStream(Encoding.UTF8.GetBytes(DoneBody(withFreePart: false))), default);
        var handler = new NotifyTranscriptionReadyCommandHandler(h.Db, Substitute.For<ITranscriptionApi>(), h.Clock, h.Push, Substitute.For<ITranscriptionNotifier>(), h.WebPush, h.QuotaGate, h.Backing);
        await handler.Handle(new NotifyTranscriptionReadyCommand(job.Id, reported), default);

        // Fail closed: later code reads a null free part on a FreePart job as an empty one, never as the whole.
        Assert.Null(h.Db.TranscriptionJobs.AsNoTracking().Single().FreePartJson);
    }

    [Fact]
    public async Task Submit_sends_locked_lane_and_free_part_seconds()
    {
        var handler = new CapturingHandler();
        var http = new HttpClient(handler) { BaseAddress = new Uri("http://worker/") };
        var client = new TranscriptionApiClient(http, new ConfigurationBuilder().Build(), NullLogger<TranscriptionApiClient>.Instance);

        await client.SubmitAsync(new MemoryStream([1, 2, 3]), "a.wav",
            new TranscribeOptions { Priority = TranscribePriority.Locked, FreePartSeconds = 30 });

        Assert.Matches(@"name=priority\s+locked", handler.Body);
        Assert.Matches(@"name=free_part_seconds\s+30", handler.Body);

        var plain = new CapturingHandler();
        await new TranscriptionApiClient(new HttpClient(plain) { BaseAddress = new Uri("http://worker/") },
            new ConfigurationBuilder().Build(), NullLogger<TranscriptionApiClient>.Instance)
            .SubmitAsync(new MemoryStream([1]), "a.wav", new TranscribeOptions());
        Assert.DoesNotContain("free_part_seconds", plain.Body);
    }

    [Fact]
    public void The_worker_free_part_is_read_in_the_results_own_shapes()
    {
        var wire = JsonSerializer.Deserialize(DoneBody(withFreePart: true), ApiJsonContext.Default.JobResponse)!;
        var result = TranscriptionApiClient.MapJob("j", wire).Value.Result!;

        var free = result.FreePart!;
        Assert.Equal(("<fp/>", 60), (free.MusicXml, free.HiddenSeconds));
        Assert.Equal("s", free.Notes[0].Solfa);
        Assert.Equal("s", free.Words!.Underlay);
        Assert.Equal("G", free.Chords![0].Symbol);
    }

    private static Transcription Sheet(string title)
        => new(Guid.NewGuid(), title, KeyParser.Parse("G major").Value, 96, "4/4", "<s/>", [], 0.9);

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(System.Net.HttpStatusCode.Accepted) { Content = new StringContent("""{"jobId":"j1"}""") };
        }
    }

    private const string Head = """
        {"status":"done","progress":1.0,
         "result":{"key":"G major","keyConfidence":0.91,"tempo":96,"timeSignature":"4/4","musicxml":"<s/>","midiBase64":"",
           "notes":[{"pitchMidi":67,"startBeat":0.0,"durBeats":1.0,"degree":5,"solfa":"s","octaveMark":"","conf":0.9},
                    {"pitchMidi":69,"startBeat":60.0,"durBeats":1.0,"degree":6,"solfa":"l","octaveMark":"","conf":0.9}],
           "solfaLines":["s l"],"overallConfidence":0.9
        """;

    private const string FreePartBody = """
           ,"freePart":{"seconds":30.0,
             "notes":[{"pitchMidi":67,"startBeat":0.0,"durBeats":1.0,"degree":5,"solfa":"s","octaveMark":"","conf":0.9}],
             "solfaLines":["s"],"musicxml":"<fp/>",
             "words":{"underlay":"s","lines":[],"unheard":[],"source":"heard"},
             "chords":[{"startBeat":0.0,"durBeats":4.0,"root":7,"quality":"maj","bass":null,"symbol":"G","solfa":"d"}],
             "hiddenSeconds":60.0}
        """;

    private static string DoneBody(bool withFreePart) => Head + (withFreePart ? FreePartBody : "") + "}}";
}
