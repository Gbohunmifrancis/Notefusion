using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Library;
using NoteFusion.Application.Library.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Solfa;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Library;

/// <summary>A song's sheet knows who the song is by, so its PDF can credit them ("By …").</summary>
public sealed class SheetArtistTests
{
    private static readonly DateTime Now = new(2026, 11, 23, 12, 0, 0, DateTimeKind.Utc);

    private static TranscriptionResultDto Result(SourceDto? source = null, FileTagsDto? tags = null, HymnMatchDto? hymn = null) => new(
        "C major", 0.9, 100, "4/4", "<score/>", "",
        [new NoteEventDto(60, 0, 1, 1, "d", "", 0.9)], [], 0.9, Source: source, FileTags: tags, HymnMatch: hymn);

    [Fact]
    public void A_linked_songs_artist_and_an_uploads_artist_tag_are_kept_on_its_filed_sheet()
    {
        var job = TranscriptionJob.Record("job-1", Guid.NewGuid(), Now);

        var linked = LibraryFiling.ToSheet(job, Result(source: new SourceDto("youtube", "https://youtu.be/x", "Lonely At The Top", " Asake ", null)), TimeZoneInfo.Utc)!;
        var uploaded = LibraryFiling.ToSheet(job, Result(tags: new FileTagsDto("Last Last", "Burna Boy [TooXclusive.com]")), TimeZoneInfo.Utc)!;
        var hummed = LibraryFiling.ToSheet(job, Result(), TimeZoneInfo.Utc)!;
        var unknown = LibraryFiling.ToSheet(job, Result(tags: new FileTagsDto("Calm Down", "Unknown Artist")), TimeZoneInfo.Utc)!;

        Assert.Equal("Asake", linked.Artist);
        Assert.Equal("Burna Boy", uploaded.Artist);
        Assert.Null(hummed.Artist);
        Assert.Null(unknown.Artist);
    }

    [Fact]
    public void An_artist_is_trimmed_cut_to_the_column_and_cleared_by_blank()
    {
        var sheet = Sheet(Guid.NewGuid());

        sheet.SetArtist("  Olamide  ");
        Assert.Equal("Olamide", sheet.Artist);
        sheet.SetArtist(new string('a', Transcription.ArtistMaxLength + 20));
        Assert.Equal(Transcription.ArtistMaxLength, sheet.Artist!.Length);
        sheet.SetArtist("   ");
        Assert.Null(sheet.Artist);
    }

    [Fact]
    public async Task The_owner_sets_and_clears_the_artist_and_nobody_else_can()
    {
        using var h = new TestHarness();
        var owner = Guid.NewGuid();
        var sheet = Sheet(owner);
        h.Db.Transcriptions.Add(sheet);
        await h.Db.SaveChangesAsync();

        var set = await new SetSheetArtistCommandHandler(h.Db, new StubCurrentUser(owner))
            .Handle(new SetSheetArtistCommand(sheet.Id, " Olamide, Asake "), default);
        Assert.True(set.IsSuccess);
        Assert.Equal("Olamide, Asake", set.Value.Artist);

        var stranger = await new SetSheetArtistCommandHandler(h.Db, new StubCurrentUser(Guid.NewGuid()))
            .Handle(new SetSheetArtistCommand(sheet.Id, "Someone"), default);
        Assert.True(stranger.IsFailure);
        Assert.Equal(LibraryErrors.NotOwnedByUser, stranger.Error);

        var cleared = await new SetSheetArtistCommandHandler(h.Db, new StubCurrentUser(owner))
            .Handle(new SetSheetArtistCommand(sheet.Id, ""), default);
        Assert.Null(cleared.Value.Artist);
    }

    [Fact]
    public void A_save_that_replaces_the_filed_copy_keeps_its_artist_unless_it_typed_its_own()
    {
        var owner = Guid.NewGuid();
        var filed = Sheet(owner);
        filed.SetArtist("Asake");

        var saved = Sheet(owner);
        saved.TakePlaybackFrom(filed);
        Assert.Equal("Asake", saved.Artist);

        var typed = Sheet(owner);
        typed.SetArtist("Olamide");
        typed.TakePlaybackFrom(filed);
        Assert.Equal("Olamide", typed.Artist);
    }

    private static Transcription Sheet(Guid owner) => new(
        owner, "Lonely At The Top — Asake", new MusicalKey(0, KeyMode.Major), 105, "4/4", "<score/>",
        [new NoteEvent { PitchMidi = 60, StartBeat = 0, DurationBeats = 1, Confidence = 0.9 }], 0.9, "job-1");
}
