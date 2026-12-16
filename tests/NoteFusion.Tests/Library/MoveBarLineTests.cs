using NoteFusion.Application.Library.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Notation;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Library;

/// <summary>
/// "Move the bar line" (<c>PUT api/library/{id}/bar-line</c>, <see cref="BarLine"/>): every note moved by one and the
/// same beats so bar 1 starts where the owner hears it, the meter set, the parts, chords and beat clock moved with them.
/// Free for every owner: no note is corrected. The clients' rule is web-site/assets/bar-line.js ↔ mobile/src/lib/barLine.ts.
/// </summary>
public class MoveBarLineTests
{
    // d r m | f: a tune that starts on bar 1 in 4/4.
    private static readonly IReadOnlyList<NoteEventDto> Tune =
    [
        new(60, 0.0, 1.0, 1, "d", "", 0.9),
        new(62, 1.0, 1.0, 2, "r", "", 0.8),
        new(64, 2.0, 2.0, 3, "m", "", 0.7),
        new(65, 4.0, 1.0, 4, "f", "", 0.6),
    ];

    [Fact]
    public void Beats_in_a_bar_are_quarter_notes()
    {
        Assert.Equal(4, BarLine.BeatsPerBar("4/4"));
        Assert.Equal(3, BarLine.BeatsPerBar("3/4"));
        Assert.Equal(3, BarLine.BeatsPerBar("6/8"));
        Assert.Equal(6, BarLine.BeatsPerBar("12/8"));
        Assert.Equal(4, BarLine.BeatsPerBar("nonsense"));
    }

    [Fact]
    public void A_move_must_leave_the_first_note_in_the_first_bar_on_whole_sixteenths()
    {
        double[] starts = [0, 1, 2, 4];
        Assert.True(BarLine.IsMove(starts, "4/4", 3.5));   // bar line later by half a beat: a half-beat pickup
        Assert.True(BarLine.IsMove(starts, "4/4", 0));
        Assert.True(BarLine.IsMove(starts, "3/4", 2));
        Assert.False(BarLine.IsMove(starts, "4/4", -0.5)); // a note before beat 0
        Assert.False(BarLine.IsMove(starts, "4/4", 4));    // a whole empty bar before the tune
        Assert.False(BarLine.IsMove(starts, "3/4", 3));
        Assert.False(BarLine.IsMove(starts, "4/4", 0.1));  // off the grid
        Assert.False(BarLine.IsMove(starts, "4/4", double.NaN));
    }

    [Fact]
    public void The_clock_moves_with_the_notes()
    {
        // No beat times: beat 0 moves by the tempo's beats (120 BPM: half a second a beat).
        var (origin, times) = BarLine.MoveClock(1.0, null, 120, 1.5);
        Assert.Equal(0.25, origin);
        Assert.Null(times);

        // Beat times: notation beat j is what beat j − move was, carried on past either end.
        var (o2, t2) = BarLine.MoveClock(2.0, [2.0, 2.5, 3.0, 3.6], 120, 1);
        Assert.Equal(1.5, o2);
        Assert.Equal([1.5, 2.0, 2.5, 3.0, 3.6], t2!);
        var (o3, t3) = BarLine.MoveClock(2.0, [2.0, 2.5, 3.0, 3.6], 120, -0.5);
        Assert.Equal(2.25, o3);
        Assert.Equal([2.25, 2.75, 3.3, 3.9], t3!);
    }

    [Fact]
    public async Task A_free_owner_moves_the_bar_line_and_every_note_part_and_chord_moves_with_it()
    {
        using var h = new TestHarness();
        var userId = await NoteFixingTests_Seed(h);
        var id = await SaveSheet(h, userId);
        var sheet = h.Db.Transcriptions.Single();
        sheet.SetParts(new Dictionary<string, List<NoteEvent>>
        {
            ["soprano"] = [new NoteEvent { PitchMidi = 72, StartBeat = 0, DurationBeats = 4, Confidence = 1 }],
            ["bass"] = [new NoteEvent { PitchMidi = 48, StartBeat = 0, DurationBeats = 4, Confidence = 1 }],
        }, "<parts/>");
        sheet.SetChords([new ChordEvent { StartBeat = 0, DurationBeats = 4, Root = 0, Quality = "maj" }]);
        sheet.KeepTiming(1.0, [1.0, 1.5, 2.0, 2.5, 3.0, 3.5]);
        await h.Db.SaveChangesAsync();

        // The bar line half a beat later: the tune now starts half a beat before bar 1.
        var result = await Move(h, userId, id, "4/4", 3.5, "<moved/>");

        Assert.True(result.IsSuccess);
        var moved = h.Db.Transcriptions.Single();
        Assert.Equal([3.5, 4.5, 5.5, 7.5], moved.Notes.Select(n => n.StartBeat));
        Assert.Equal([60, 62, 64, 65], moved.Notes.Select(n => n.PitchMidi));
        Assert.Equal([1.0, 1.0, 2.0, 1.0], moved.Notes.Select(n => n.DurationBeats));
        Assert.Equal(3.5, moved.Parts!["bass"][0].StartBeat);
        Assert.Equal(3.5, moved.Chords![0].StartBeat);
        Assert.Equal("<moved/>", moved.MusicXml);
        Assert.Null(moved.PartsMusicXml); // the parts' score was barred as it was; none was sent
        Assert.Equal(-0.75, moved.BeatOriginSec);
        Assert.Equal(-0.75, moved.BeatTimesSec![0]);
        Assert.Equal(1.25, moved.BeatTimesSec![4]); // old beat 0.5 is now beat 4
        Assert.Equal(0.6, moved.OverallConfidence);       // nothing was corrected
        Assert.Equal(3.5, result.Value.Notes![0].StartBeat);
    }

    [Fact]
    public async Task The_meter_changes_with_it_and_the_old_route_still_works()
    {
        using var h = new TestHarness();
        var userId = await NoteFixingTests_Seed(h);
        var id = await SaveSheet(h, userId);

        var result = await Move(h, userId, id, "3/4", 0);

        Assert.True(result.IsSuccess);
        Assert.Equal("3/4", result.Value.TimeSignature);
        Assert.Equal([0.0, 1.0, 2.0, 4.0], h.Db.Transcriptions.Single().Notes.Select(n => n.StartBeat));
        Assert.Equal("<score/>", h.Db.Transcriptions.Single().MusicXml); // no staff sent: the stored one is kept
    }

    [Fact]
    public async Task A_move_the_clients_never_make_is_refused_and_the_sheet_kept()
    {
        using var h = new TestHarness();
        var userId = await NoteFixingTests_Seed(h);
        var id = await SaveSheet(h, userId);

        var result = await Move(h, userId, id, "4/4", -1);

        Assert.True(result.IsFailure);
        Assert.Equal("LIBRARY_INVALID_BAR_LINE", result.Error.Code);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.Equal([0.0, 1.0, 2.0, 4.0], h.Db.Transcriptions.Single().Notes.Select(n => n.StartBeat));
    }

    [Fact]
    public async Task Someone_elses_sheet_is_not_theirs_to_move()
    {
        using var h = new TestHarness();
        var userId = await NoteFixingTests_Seed(h);
        var id = await SaveSheet(h, userId);
        var other = await NoteFixingTests_Seed(h, "other@example.com");

        var result = await Move(h, other, id, "4/4", 3.5);

        Assert.True(result.IsFailure);
        Assert.Equal([0.0, 1.0, 2.0, 4.0], h.Db.Transcriptions.Single().Notes.Select(n => n.StartBeat));
    }

    [Fact]
    public async Task After_a_move_a_free_owner_still_saves_the_moved_notes_and_another_doh()
    {
        using var h = new TestHarness();
        var userId = await NoteFixingTests_Seed(h);
        var heard = new TranscriptionResultDto("C major", 0.4, 100, "4/4", "<s/>", "", Tune, ["Doh is C"], 0.6,
            KeyAlternatives: [new KeyAlternativeDto("G major", [59, 62, 64, 66])]);
        var job = TranscriptionJob.Record("job-1", userId, h.Clock.UtcNow.AddMinutes(-5));
        job.Settle(Application.Transcriptions.TranscriptionResultCache.Serialize(heard), h.Clock.UtcNow.AddMinutes(-4));
        h.Db.TranscriptionJobs.Add(job);
        await h.Db.SaveChangesAsync();
        var id = await SaveSheet(h, userId, "job-1");
        Assert.True((await Move(h, userId, id, "4/4", 3.5)).IsSuccess);

        // The doh question answered on the moved sheet: the alternative's pitches at the moved places.
        var otherDoh = Tune.Select((n, i) => n with { PitchMidi = new[] { 59, 62, 64, 66 }[i], StartBeat = n.StartBeat + 3.5 }).ToList();
        var put = await new UpdateTranscriptionNotesCommandHandler(h.Db, new StubCurrentUser(userId), h.Clock)
            .Handle(new UpdateTranscriptionNotesCommand(id, otherDoh), default);
        Assert.True(put.IsSuccess);

        // And a hand correction is still Pro's.
        var fixedOne = otherDoh.Select((n, i) => i == 1 ? n with { PitchMidi = 63 } : n).ToList();
        var refused = await new UpdateTranscriptionNotesCommandHandler(h.Db, new StubCurrentUser(userId), h.Clock)
            .Handle(new UpdateTranscriptionNotesCommand(id, fixedOne), default);
        Assert.Equal("PRO_REQUIRED_FIX_NOTES", refused.Error.Code);
    }

    private static Task<Result<Application.Library.Dtos.SavedTranscriptionDto>> Move(
        TestHarness h, Guid userId, Guid id, string meter, double beats, string? musicXml = null)
        => new MoveBarLineCommandHandler(h.Db, new StubCurrentUser(userId), h.Clock)
            .Handle(new MoveBarLineCommand(id, meter, beats, musicXml), default);

    private static async Task<Guid> SaveSheet(TestHarness h, Guid userId, string? jobId = null)
    {
        var saved = await new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(userId), h.QuotaGate, h.Clock)
            .Handle(new SaveTranscriptionCommand("Tune", "C", 120, "4/4", "<score/>", Tune, 0.6, jobId), default);
        return saved.Value.Id;
    }

    private static async Task<Guid> NoteFixingTests_Seed(TestHarness h, string email = "free@example.com")
    {
        var user = User.Create("Free Singer", email, h.Hasher.Hash("password123"), h.Clock.UtcNow);
        h.Db.Users.Add(user);
        await h.Db.SaveChangesAsync();
        return user.Id;
    }
}
