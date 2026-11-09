using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Library.Dtos;
using NoteFusion.Application.Library.Queries;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Infrastructure.Persistence;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Library;

/// <summary>
/// <c>GET /api/library</c> reads only what a list row shows. It used to load every sheet whole (its scores, its parts
/// and all its notes, the notes joined to the row so the MusicXML came once per note) and drop most of it. These pin
/// that the answer is the one the whole sheet gives, and that the scores stay in the database: the rows without them,
/// then the notes on their own.
/// </summary>
public class LibraryListReadTests
{
    [Fact]
    public async Task The_list_is_what_the_whole_sheets_map_to_newest_first()
    {
        using var h = new TestHarness();
        var userId = Seed(h);

        var listed = (await new GetLibraryQueryHandler(h.Db, new StubCurrentUser(userId)).Handle(new GetLibraryQuery(), default)).Value;

        h.Db.ChangeTracker.Clear();
        var whole = h.Db.Transcriptions.AsNoTracking()
            .Where(t => t.UserId == userId)
            .OrderByDescending(t => t.CreatedAtUtc)
            .ToList()
            .Select(t => SavedTranscriptionMapper.ToDto(t, includeNotes: false))
            .ToList();

        Assert.Equal(3, listed.Count);
        Assert.Equal(["Plain", "Linked", "Everything"], listed.Select(s => s.Title));
        Assert.Equal(JsonSerializer.Serialize(whole), JsonSerializer.Serialize(listed));

        // The rich sheet is not an empty fixture: its row carries each thing the list shows.
        var rich = listed[2];
        Assert.Equal(SavedTranscriptionMapper.PreviewNotes, rich.Preview!.Count);
        Assert.Equal("ta", rich.Preview[3].Solfa);
        Assert.Equal("Abide with me", rich.Hymn!.Title);
        Assert.True(rich is { HasBacking: true, ProFeatures: true, SavedAutomatically: true, TransposedBy: 2, Folder: "Sunday" });
        Assert.NotNull(rich.ShareToken);
        Assert.NotNull(rich.OpenedAtUtc);
        Assert.Null(rich.Notes);
        Assert.Null(rich.MusicXml);
        Assert.Null(rich.Parts);
        Assert.Null(rich.Chords);
        Assert.Null(rich.BeatTimesSec);
    }

    [Fact]
    public async Task The_list_never_reads_the_scores_or_the_parts()
    {
        using var h = new TestHarness();
        var userId = Seed(h);

        var sql = new List<string>();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>(h.Options)
            .LogTo(sql.Add, [DbLoggerCategory.Database.Command.Name], LogLevel.Information)
            .Options;
        await using var db = new ApplicationDbContext(options);

        var listed = await new GetLibraryQueryHandler(db, new StubCurrentUser(userId)).Handle(new GetLibraryQuery(), default);

        Assert.True(listed.IsSuccess);
        Assert.Equal(2, sql.Count);
        Assert.All(sql, read =>
        {
            Assert.DoesNotContain("MusicXml", read);
            Assert.DoesNotContain("parts_music_xml", read);
            Assert.DoesNotContain("parts_json", read);
            Assert.DoesNotContain("chords_json", read);
            Assert.DoesNotContain("beat_times_json", read);
        });
        // The rows first, with no note joined to them; then the notes as their four numbers, this account's alone and
        // never numbered over the whole table (which is how a "first eight of each" is written).
        Assert.DoesNotContain("transcription_notes", sql[0]);
        Assert.Contains("\"transcription_notes\"", sql[1]);
        Assert.Contains("\"UserId\" = @", sql[1]);
        Assert.DoesNotContain("ROW_NUMBER", sql[1]);
        Assert.DoesNotContain("\"Title\"", sql[1]);
    }

    [Fact]
    public async Task An_account_with_no_sheets_reads_no_notes()
    {
        using var h = new TestHarness();
        var user = User.Create("New User", "new@example.com", h.Hasher.Hash("password123"), h.Clock.UtcNow);
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        var sql = new List<string>();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>(h.Options)
            .LogTo(sql.Add, [DbLoggerCategory.Database.Command.Name], LogLevel.Information)
            .Options;
        await using var db = new ApplicationDbContext(options);

        var listed = await new GetLibraryQueryHandler(db, new StubCurrentUser(user.Id)).Handle(new GetLibraryQuery(), default);

        Assert.Empty(listed.Value);
        Assert.Single(sql);
    }

    /// <summary>Three sheets for one account (and one of a stranger's): one with everything a sheet can carry.</summary>
    private static Guid Seed(TestHarness h)
    {
        var user = User.Create("Test User", "user@example.com", h.Hasher.Hash("password123"), h.Clock.UtcNow);
        var stranger = User.Create("Someone Else", "else@example.com", h.Hasher.Hash("password123"), h.Clock.UtcNow);
        h.Db.Users.AddRange(user, stranger);

        // Twelve notes in F major with a ta (E flat) among the first eight: the preview's labels depend on the notes
        // around each one and on where the opening sits, so a wrong cut or order would show.
        int[] pitches = [65, 67, 69, 75, 74, 72, 70, 69, 77, 79, 81, 84];
        var rich = new Transcription(
            user.Id, "Everything", new MusicalKey(5, KeyMode.Major, 0.8), 96, "3/4", "<score-partwise>everything</score-partwise>",
            pitches.Select((p, i) => new NoteEvent { PitchMidi = p, StartBeat = i, DurationBeats = 1, Confidence = 0.9 }), 0.87, "job-rich");
        rich.SetLyrics("Abide with me, fast falls the eventide");
        rich.SetParts(
            new Dictionary<string, List<NoteEvent>>
            {
                ["soprano"] = [new NoteEvent { PitchMidi = 77, StartBeat = 0, DurationBeats = 1, Confidence = 1 }],
                ["bass"] = [new NoteEvent { PitchMidi = 41, StartBeat = 0, DurationBeats = 1, Confidence = 1 }],
            },
            "<score-partwise>parts</score-partwise>");
        rich.SetChords([new ChordEvent { StartBeat = 0, DurationBeats = 3, Root = 5, Quality = "maj", Bass = 5 }]);
        rich.KeepTiming(0.42, [0.42, 1.05, 1.67]);
        rich.KeepBacking("backings/abc");
        rich.FileIn("Sunday");
        rich.Share("share-token-1", h.Clock.UtcNow);
        rich.CreditHymn("abide-with-me", "Abide with me", "/hymns/abide-with-me", "Words: H. F. Lyte. Tune: Eventide.");
        rich.MarkSavedAutomatically();
        rich.MarkOpened(h.Clock.UtcNow);
        rich.RecordTransposedBy(2);
        rich.Unlock();

        var linked = new Transcription(
            user.Id, "Linked", new MusicalKey(9, KeyMode.Minor, 0.6), 120, "4/4", "<score-partwise>linked</score-partwise>",
            [
                new NoteEvent { PitchMidi = 69, StartBeat = 0, DurationBeats = 1, Confidence = 0.7 },
                new NoteEvent { PitchMidi = 72, StartBeat = 1, DurationBeats = 1, Confidence = 0.7 },
                new NoteEvent { PitchMidi = 68, StartBeat = 2, DurationBeats = 2, Confidence = 0.7 },
            ],
            0.6, "job-link");
        linked.MarkFromLink();

        var plain = new Transcription(
            user.Id, "Plain", new MusicalKey(0, KeyMode.Major), 100, "4/4", "<score-partwise>plain</score-partwise>",
            [new NoteEvent { PitchMidi = 60, StartBeat = 0, DurationBeats = 4, Confidence = 1 }], 1.0);

        var theirs = new Transcription(
            stranger.Id, "Not mine", new MusicalKey(0, KeyMode.Major), 100, "4/4", "<score-partwise>theirs</score-partwise>",
            [new NoteEvent { PitchMidi = 62, StartBeat = 0, DurationBeats = 4, Confidence = 1 }], 1.0);

        h.Db.Transcriptions.AddRange(rich, linked, plain, theirs);
        var at = h.Clock.UtcNow.AddDays(-3);
        foreach (var sheet in new[] { rich, linked, plain, theirs })
        {
            h.Db.Entry(sheet).Property(t => t.CreatedAtUtc).CurrentValue = at;
            at = at.AddDays(1);
        }
        h.Db.SaveChanges();
        return user.Id;
    }
}
