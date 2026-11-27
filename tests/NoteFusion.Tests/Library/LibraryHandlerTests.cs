using NoteFusion.Application.Library.Commands;
using NoteFusion.Application.Library.Dtos;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Library;

/// <summary>
/// Library handler tests. The important one is <see cref="Key_override_relabels_without_touching_notes"/>:
/// it locks in the solfa engine's core promise (F-03) at the persistence boundary.
/// </summary>
public class LibraryHandlerTests
{
    private static readonly IReadOnlyList<NoteEventDto> SampleNotes =
    [
        new(60, 0.0, 1.0, 0, "", "", 0.99), // C
        new(64, 1.0, 1.0, 0, "", "", 0.98), // E
        new(67, 2.0, 1.0, 0, "", "", 0.97)  // G
    ];

    [Fact]
    public async Task Save_persists_a_transcription_for_the_current_user()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        var handler = new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(userId), h.QuotaGate, h.Clock);

        var result = await handler.Handle(SaveCommand(), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("My Song", result.Value.Title);
        Assert.Equal(3, result.Value.Notes!.Count);
    }

    [Fact]
    public async Task Get_returns_forbidden_for_a_transcription_owned_by_another_user()
    {
        using var h = new TestHarness();
        var ownerId = await SeedUser(h, "owner@example.com");
        var saved = await new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(ownerId), h.QuotaGate, h.Clock)
            .Handle(SaveCommand(), default);

        var otherId = await SeedUser(h, "intruder@example.com");
        var query = new NoteFusion.Application.Library.Queries.GetTranscriptionQueryHandler(
            h.Db, new StubCurrentUser(otherId));

        var result = await query.Handle(
            new NoteFusion.Application.Library.Queries.GetTranscriptionQuery(saved.Value.Id), default);

        Assert.True(result.IsFailure);
        Assert.Equal("LIBRARY_NOT_OWNED", result.Error.Code);
    }

    [Fact]
    public async Task Key_override_relabels_without_touching_notes()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        var saved = await new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(userId), h.QuotaGate, h.Clock)
            .Handle(SaveCommand(key: "C"), default);
        var notesBefore = saved.Value.Notes!.Select(n => n.PitchMidi).ToArray();

        var handler = new UpdateTranscriptionKeyCommandHandler(h.Db, new StubCurrentUser(userId));
        var result = await handler.Handle(new UpdateTranscriptionKeyCommand(saved.Value.Id, "G major"), default);

        Assert.True(result.IsSuccess);
        Assert.StartsWith("G", result.Value.Key); // key was re-labelled
        // The note list — the source of truth for both notation views — is byte-for-byte unchanged.
        Assert.Equal(notesBefore, result.Value.Notes!.Select(n => n.PitchMidi).ToArray());
    }

    // ── Solfa on the wire ─────────────────────────────────────────────────────
    // Solfa is never persisted, so every read has to derive it. These expectations
    // come from server/app/pipeline/solfa.py run over the same three pitches — the
    // worker's output and a library read must agree character for character.

    [Fact]
    public async Task Saved_notes_carry_solfa_derived_from_the_current_key()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);

        var saved = await new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(userId), h.QuotaGate, h.Clock)
            .Handle(SaveCommand(key: "C"), default);

        var notes = saved.Value.Notes!;
        Assert.Equal(["d", "m", "s"], notes.Select(n => n.Solfa));
        Assert.Equal([1, 3, 5], notes.Select(n => n.Degree));
        Assert.All(notes, n => Assert.Equal("", n.OctaveMark)); // all in the unmarked register
    }

    [Fact]
    public async Task Key_override_moves_the_reference_octave_with_the_doh()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        var saved = await new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(userId), h.QuotaGate, h.Clock)
            .Handle(SaveCommand(key: "C"), default);

        var result = await new UpdateTranscriptionKeyCommandHandler(h.Db, new StubCurrentUser(userId))
            .Handle(new UpdateTranscriptionKeyCommand(saved.Value.Id, "G major"), default);

        // Doh moves to G, so the reference doh becomes G3 (55), the G at or below the middle
        // note E4: C4/E4 sit in its octave and G4 is the doh above.
        var notes = result.Value.Notes!;
        Assert.Equal(["f", "l", "d"], notes.Select(n => n.Solfa));
        Assert.Equal([4, 6, 1], notes.Select(n => n.Degree));
        Assert.Equal(["", "", "'"], notes.Select(n => n.OctaveMark));
    }

    [Fact]
    public async Task Minor_keys_label_notes_against_the_relative_major_doh()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);

        var saved = await new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(userId), h.QuotaGate, h.Clock)
            .Handle(SaveCommand(key: "A minor"), default);

        // La-based minor: A minor's doh is C, so the labels match C major's.
        Assert.Equal(["d", "m", "s"], saved.Value.Notes!.Select(n => n.Solfa));
    }

    // ── MusicXML for export ───────────────────────────────────────────────────

    [Fact]
    public async Task Detail_read_returns_music_xml_for_export()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        var saved = await new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(userId), h.QuotaGate, h.Clock)
            .Handle(SaveCommand(), default);

        var result = await new NoteFusion.Application.Library.Queries.GetTranscriptionQueryHandler(
                h.Db, new StubCurrentUser(userId))
            .Handle(new NoteFusion.Application.Library.Queries.GetTranscriptionQuery(saved.Value.Id), default);

        Assert.Equal("<score/>", result.Value.MusicXml);
    }

    [Fact]
    public async Task List_read_omits_music_xml()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        await new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(userId), h.QuotaGate, h.Clock)
            .Handle(SaveCommand(), default);

        var result = await new NoteFusion.Application.Library.Queries.GetLibraryQueryHandler(
            h.Db, new StubCurrentUser(userId)).Handle(new NoteFusion.Application.Library.Queries.GetLibraryQuery(), default);

        // A list of full scores would dominate the payload; export reads the detail route.
        Assert.Null(Assert.Single(result.Value).MusicXml);
    }

    [Fact]
    public async Task List_read_carries_the_opening_notes_labelled()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        await new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(userId), h.QuotaGate, h.Clock)
            .Handle(SaveCommand(), default);

        var result = await new NoteFusion.Application.Library.Queries.GetLibraryQueryHandler(
            h.Db, new StubCurrentUser(userId)).Handle(new NoteFusion.Application.Library.Queries.GetLibraryQuery(), default);

        var row = Assert.Single(result.Value);
        // No full note list on the list route, but enough of the opening for a row to show it.
        Assert.Null(row.Notes);
        Assert.NotNull(row.Preview);
        Assert.Equal(Math.Min(SampleNotes.Count, SavedTranscriptionMapper.PreviewNotes), row.Preview!.Count);
        Assert.All(row.Preview, n => Assert.False(string.IsNullOrEmpty(n.Solfa)));
    }

    [Fact]
    public async Task Key_override_rejects_an_unparseable_key()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        var saved = await new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(userId), h.QuotaGate, h.Clock)
            .Handle(SaveCommand(), default);

        var handler = new UpdateTranscriptionKeyCommandHandler(h.Db, new StubCurrentUser(userId));
        var result = await handler.Handle(new UpdateTranscriptionKeyCommand(saved.Value.Id, "H#"), default);

        Assert.True(result.IsFailure);
        Assert.Equal("LIBRARY_INVALID_KEY", result.Error.Code);
    }

    [Fact]
    public async Task Tempo_override_updates_tempo_successfully()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        var saved = await new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(userId), h.QuotaGate, h.Clock)
            .Handle(SaveCommand(), default);

        var handler = new UpdateTranscriptionTempoCommandHandler(h.Db, new StubCurrentUser(userId));
        var result = await handler.Handle(new UpdateTranscriptionTempoCommand(saved.Value.Id, 140), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(140, result.Value.TempoBpm);
    }

    [Fact]
    public async Task Tempo_override_rejects_out_of_range_tempo()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        var saved = await new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(userId), h.QuotaGate, h.Clock)
            .Handle(SaveCommand(), default);

        var handler = new UpdateTranscriptionTempoCommandHandler(h.Db, new StubCurrentUser(userId));
        var result = await handler.Handle(new UpdateTranscriptionTempoCommand(saved.Value.Id, 500), default);

        Assert.True(result.IsFailure);
        Assert.Equal("LIBRARY_INVALID_TEMPO", result.Error.Code);
    }

    [Fact]
    public async Task Time_signature_override_updates_time_signature_successfully()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        var saved = await new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(userId), h.QuotaGate, h.Clock)
            .Handle(SaveCommand(), default);

        var handler = new UpdateTranscriptionTimeSignatureCommandHandler(h.Db, new StubCurrentUser(userId));
        var result = await handler.Handle(new UpdateTranscriptionTimeSignatureCommand(saved.Value.Id, "3/4"), default);

        Assert.True(result.IsSuccess);
        Assert.Equal("3/4", result.Value.TimeSignature);
    }

    [Fact]
    public async Task Time_signature_override_rejects_invalid_format()
    {
        using var h = new TestHarness();
        var userId = await SeedUser(h);
        var saved = await new SaveTranscriptionCommandHandler(h.Db, new StubCurrentUser(userId), h.QuotaGate, h.Clock)
            .Handle(SaveCommand(), default);

        var handler = new UpdateTranscriptionTimeSignatureCommandHandler(h.Db, new StubCurrentUser(userId));
        var result = await handler.Handle(new UpdateTranscriptionTimeSignatureCommand(saved.Value.Id, "invalid_ts"), default);

        Assert.True(result.IsFailure);
        Assert.Equal("LIBRARY_INVALID_TIME_SIGNATURE", result.Error.Code);
    }

    private static SaveTranscriptionCommand SaveCommand(string key = "C") =>
        new("My Song", key, 120, "4/4", "<score/>", SampleNotes, 0.95, SourceJobId: "job-1");
    private static async Task<Guid> SeedUser(TestHarness h, string email = "user@example.com")
    {
        var user = User.Create("Test User", email, h.Hasher.Hash("password123"), h.Clock.UtcNow);
        h.Db.Users.Add(user);
        await h.Db.SaveChangesAsync();
        return user.Id;
    }
}
