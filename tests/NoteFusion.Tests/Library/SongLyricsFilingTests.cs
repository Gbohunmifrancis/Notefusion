using NoteFusion.Application.Library;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;

namespace NoteFusion.Tests.Library;

/// <summary>A song's words, heard by the worker, are a filed sheet's lyrics until its owner changes them.</summary>
public sealed class SongLyricsFilingTests
{
    private static readonly DateTime Now = new(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc);

    private static TranscriptionResultDto Song(SongLyricsDto? lyrics) => new(
        "F# minor", 0.8, 110, "4/4", "<score/>", "",
        [new NoteEventDto(66, 0, 1, 1, "l", "", 0.9), new NoteEventDto(69, 1, 1, 3, "d", "", 0.9)],
        ["Doh is A"], 0.8, Separated: true,
        Singing: new SingingDto(90, "Very melodic", 25, 0, [new SingingSectionDto(0, 25, "sung")]),
        Words: lyrics);

    [Fact]
    public void A_songs_heard_words_are_its_sheets_lyrics()
    {
        var job = TranscriptionJob.Record("job-1", Guid.NewGuid(), Now);
        var words = new SongLyricsDto("ba-by", [new LyricLineDto(1, 2, "baby", "sung")], []);

        var sheet = LibraryFiling.ToSheet(job, Song(words), TimeZoneInfo.Utc)!;

        Assert.Equal("ba-by", sheet.Lyrics);
    }

    [Fact]
    public void A_song_with_no_words_heard_files_with_none_and_overlong_words_are_left_out()
    {
        var job = TranscriptionJob.Record("job-2", Guid.NewGuid(), Now);

        Assert.Equal("", LibraryFiling.ToSheet(job, Song(null), TimeZoneInfo.Utc)!.Lyrics);
        Assert.Equal("", LibraryFiling.ToSheet(job, Song(new SongLyricsDto("", [], [new UnheardWordsDto(0, 9)])), TimeZoneInfo.Utc)!.Lyrics);
        Assert.Equal("", LibraryFiling.ToSheet(job, Song(new SongLyricsDto(new string('a', 20_001), [], [])), TimeZoneInfo.Utc)!.Lyrics);
    }
}
