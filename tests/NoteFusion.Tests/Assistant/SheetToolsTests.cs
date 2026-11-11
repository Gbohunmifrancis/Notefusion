using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Assistant.Tools;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Tests.Practice;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Assistant;

/// <summary>The sheets Notes can read: numbered as Fix a note numbers them, only the caller's own or their choir's.</summary>
public class SheetToolsTests
{
    private static readonly DateTime Now = new(2026, 11, 11, 12, 0, 0, DateTimeKind.Utc);
    private static MusicalKey G => new(7, KeyMode.Major);

    [Fact]
    public void Bars_are_numbered_exactly_as_Fix_a_note_numbers_them()
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(CarolPathTests.RepoRoot(), "web-site", "tests", "fixtures", "bar-numbers.json")));
        var cases = fixture.RootElement.EnumerateArray().ToList();
        Assert.True(cases.Count >= 5);
        foreach (var c in cases)
        {
            var starts = c.GetProperty("starts").EnumerateArray().Select(e => e.GetDouble()).ToList();
            var bar = SheetBars.Counter(starts, SheetBars.BeatsPerBar(c.GetProperty("timeSignature").GetString()));
            Assert.True(c.GetProperty("bars").EnumerateArray().Select(e => e.GetInt32()).SequenceEqual(starts.Select(bar)),
                c.GetProperty("name").GetString());
        }
    }

    [Fact]
    public async Task A_sheet_summary_has_solfa_from_the_engine_and_words_under_notes()
    {
        using var h = new TestHarness(Now);
        var owner = Account(h, "ada@example.com");
        // G major, 3/4, a two-beat pickup: G3 is the doh at or below the tune's middle, so the notes read d s m.
        var sheet = Sheet(h, owner, "Grace", [(55, 2), (62, 3), (59, 4)], "3/4", lyrics: "A-ma zing");
        h.Db.SaveChanges();

        var got = await new SheetTools(h.Db, h.Clock).GetSheetAsync(owner, sheet.Id);

        Assert.True(got.IsSuccess);
        var json = got.Value;
        Assert.Equal("Doh is G", (string?)json["doh"]);
        Assert.True((bool?)json["hasPickup"]);
        Assert.Equal(3, (int?)json["syllables"]);
        Assert.Equal(55, (int?)json["bars"]![0]!["notes"]![0]!["pitchMidi"]);
        var bars = json["bars"]!.AsArray();
        Assert.Equal(0, (int?)bars[0]!["number"]);
        Assert.Equal("d", (string?)bars[0]!["notes"]![0]!["syllable"]);
        Assert.Equal("", (string?)bars[0]!["notes"]![0]!["octaveMark"]);
        Assert.Equal("A", (string?)bars[0]!["notes"]![0]!["word"]);
        Assert.Equal("ma", (string?)bars[1]!["notes"]![0]!["word"]);
        Assert.Equal("zing", (string?)bars[1]!["notes"]![1]!["word"]);

        var tooFew = Sheet(h, owner, "Short", [(55, 0), (60, 1)], "4/4", lyrics: "One");
        h.Db.SaveChanges();
        var short_ = (await new SheetTools(h.Db, h.Clock).GetSheetAsync(owner, tooFew.Id)).Value;
        Assert.Null(short_["bars"]![0]!["notes"]![1]!["word"]);

        var list = await new SheetTools(h.Db, h.Clock).ListAsync(owner, "gra", 5);
        Assert.Single(list["sheets"]!.AsArray());
        Assert.Equal("d", (string?)list["sheets"]![0]!["opening"]);
    }

    [Fact]
    public async Task Another_members_sheet_cannot_be_read()
    {
        using var h = new TestHarness(Now);
        var ada = Account(h, "ada@example.com");
        var bola = Account(h, "bola@example.com");
        var sheet = Sheet(h, ada, "Mine", [(60, 0)], "4/4");
        var job = Job(h, ada, "job-1", Result("G major", "4/4", 90));
        h.Db.SaveChanges();
        var tools = new SheetTools(h.Db, h.Clock);

        Assert.Equal(AssistantErrors.NotFound, (await tools.GetSheetAsync(bola, sheet.Id)).Error);
        Assert.Equal(AssistantErrors.NotFound, (await tools.GetJobAsync(bola, job.JobId)).Error);
        Assert.Equal(AssistantErrors.NotFound, (await tools.GetSheetAsync(ada, Guid.NewGuid())).Error);
        Assert.Empty((await tools.ListAsync(bola, null, 20))["sheets"]!.AsArray());
    }

    [Fact]
    public async Task A_choir_member_can_read_a_sheet_shared_with_the_choir()
    {
        using var h = new TestHarness(Now);
        var director = Account(h, "dir@example.com");
        var singer = Account(h, "singer@example.com");
        var stranger = Account(h, "stranger@example.com");
        var choir = Choir.Start(director, "St Mary's", "ABCDEFGH", Guid.NewGuid(), 25, PaymentProvider.Paystack,
            Now.AddDays(-5), Now.AddDays(25), Now.AddDays(-5));
        h.Db.Choirs.Add(choir);
        h.Db.ChoirMembers.Add(ChoirMember.Create(choir.Id, singer, Now.AddDays(-4)));
        var sheet = Sheet(h, director, "Anthem", [(60, 0)], "4/4");
        sheet.ShareWithChoir(choir.Id);
        h.Db.SaveChanges();
        var tools = new SheetTools(h.Db, h.Clock);

        Assert.True((await tools.GetSheetAsync(singer, sheet.Id)).IsSuccess);
        Assert.Equal(AssistantErrors.NotFound, (await tools.GetSheetAsync(stranger, sheet.Id)).Error);
    }

    [Fact]
    public async Task A_deleted_sheet_or_a_left_choir_is_not_found_not_an_exception()
    {
        using var h = new TestHarness(Now);
        var director = Account(h, "dir@example.com");
        var singer = Account(h, "singer@example.com");
        var choir = Choir.Start(director, "St Mary's", "ABCDEFGH", Guid.NewGuid(), 25, PaymentProvider.Paystack,
            Now.AddDays(-5), Now.AddDays(25), Now.AddDays(-5));
        h.Db.Choirs.Add(choir);
        var member = ChoirMember.Create(choir.Id, singer, Now.AddDays(-4));
        h.Db.ChoirMembers.Add(member);
        var shared = Sheet(h, director, "Anthem", [(60, 0)], "4/4");
        shared.ShareWithChoir(choir.Id);
        var own = Sheet(h, singer, "Own", [(60, 0)], "4/4");
        h.Db.SaveChanges();
        var tools = new SheetTools(h.Db, h.Clock);
        Assert.True((await tools.GetSheetAsync(singer, shared.Id)).IsSuccess);

        h.Db.ChoirMembers.Remove(member);
        h.Db.SaveChanges();
        h.Db.Transcriptions.Where(t => t.Id == own.Id).ExecuteDelete();

        Assert.Equal(AssistantErrors.NotFound, (await tools.GetSheetAsync(singer, shared.Id)).Error);
        Assert.Equal(AssistantErrors.NotFound, (await tools.GetSheetAsync(singer, own.Id)).Error);
    }

    [Fact]
    public async Task A_job_summary_carries_the_hymnbook_version_in_the_same_bar_numbers()
    {
        using var h = new TestHarness(Now);
        var ada = Account(h, "ada@example.com");
        var heard = Result("G major", "3/4", 90) with
        {
            HymnMatch = new HymnMatchDto("amazing-grace", "Amazing Grace", "NEW BRITAIN", "/hymns/amazing-grace", "src", "PD", "credit",
                "score", 0.9, "G major", "3/4", 90, 1,
                [new NoteEventDto(55, 2, 1, 5, "s", ",", 1), new NoteEventDto(60, 3, 2, 1, "d", "", 1), new NoteEventDto(64, 5, 1, 3, "m", "", 1)],
                Lyrics: "A-ma zing")
        };
        var job = Job(h, ada, "job-1", heard);
        h.Db.SaveChanges();

        var got = await new SheetTools(h.Db, h.Clock).GetJobAsync(ada, job.JobId);

        Assert.True(got.IsSuccess);
        var book = got.Value["hymnbook"]!;
        Assert.Equal("amazing-grace", (string?)book["slug"]);
        var bars = book["bars"]!.AsArray();
        Assert.Equal([0, 1], bars.Select(b => (int)b!["number"]!));
        Assert.Equal("ma", (string?)bars[1]!["notes"]![0]!["word"]);
        Assert.Equal("Doh is G", (string?)got.Value["doh"]);
        // The notes as heard have no words of their own.
        Assert.Null(got.Value["bars"]![0]!["notes"]![0]!["word"]);
    }

    [Fact]
    public async Task A_job_still_running_or_failed_reads_as_such_not_as_missing()
    {
        using var h = new TestHarness(Now);
        var ada = Account(h, "ada@example.com");
        h.Db.TranscriptionJobs.Add(TranscriptionJob.Record("job-run", ada, Now));
        var failed = TranscriptionJob.Record("job-fail", ada, Now);
        failed.Settle(null, Now, "TRANS_NOT_SOLFA");
        h.Db.TranscriptionJobs.Add(failed);
        var sheet = Sheet(h, ada, "Mine", [(60, 0)], "4/4");
        h.Db.SaveChanges();
        var tools = new SheetTools(h.Db, h.Clock);

        Assert.Equal("running", (string?)(await tools.GetJobAsync(ada, "job-run")).Value["status"]);
        Assert.Equal("failed", (string?)(await tools.GetJobAsync(ada, "job-fail")).Value["status"]);
        Assert.Equal(AssistantErrors.StillReading, (await tools.SummaryAsync(ada, null, "job-run")).Error);
        Assert.Equal(AssistantErrors.NotRead, (await tools.SummaryAsync(ada, null, "job-fail")).Error);
        Assert.Equal(sheet.Id.ToString(), (await tools.SummaryAsync(ada, sheet.Id, null)).Value.Id);
        Assert.Equal(AssistantErrors.NotFound, (await tools.SummaryAsync(ada, null, null)).Error);
    }

    [Fact]
    public async Task A_job_names_the_library_sheet_it_was_filed_as()
    {
        using var h = new TestHarness(Now);
        var ada = Account(h, "ada@example.com");
        var job = Job(h, ada, "job-1", Result("G major", "4/4", 90));
        var filed = new Transcription(ada, "Recording · Wed 12:00", G, 90, "4/4", "<score/>",
            [new NoteEvent { PitchMidi = 55, StartBeat = 0, DurationBeats = 1, Confidence = 0.9 }], 0.8, sourceJobId: job.JobId);
        h.Db.Transcriptions.Add(filed);
        Job(h, ada, "job-2", Result("G major", "4/4", 90));
        h.Db.SaveChanges();
        var tools = new SheetTools(h.Db, h.Clock);

        Assert.Equal(filed.Id.ToString(), (string?)(await tools.GetJobAsync(ada, "job-1")).Value["savedSheetId"]);
        Assert.Null((await tools.GetJobAsync(ada, "job-2")).Value["savedSheetId"]);
    }

    private static Guid Account(TestHarness h, string email)
    {
        var user = User.Create("Ada", email, "hash", Now);
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user.Id;
    }

    private static Transcription Sheet(TestHarness h, Guid owner, string title, (int Pitch, double Start)[] notes, string time, string lyrics = "")
    {
        var sheet = new Transcription(owner, title, G, 90, time, "<score/>",
            notes.Select(n => new NoteEvent { PitchMidi = n.Pitch, StartBeat = n.Start, DurationBeats = 1, Confidence = 0.9 }), 0.8);
        if (lyrics.Length > 0) sheet.SetLyrics(lyrics);
        h.Db.Transcriptions.Add(sheet);
        return sheet;
    }

    private static TranscriptionJob Job(TestHarness h, Guid owner, string jobId, TranscriptionResultDto result)
    {
        var job = TranscriptionJob.Record(jobId, owner, Now);
        job.Settle(TranscriptionResultCache.Serialize(result), Now);
        h.Db.TranscriptionJobs.Add(job);
        return job;
    }

    private static TranscriptionResultDto Result(string key, string time, int tempo)
        => new(key, 0.9, tempo, time, "<score/>", "",
            [new NoteEventDto(55, 2, 1, 5, "s", ",", 0.9), new NoteEventDto(60, 3, 1, 1, "d", "", 0.9)], [], 0.8);
}
