using NoteFusion.Application.Library;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;

namespace NoteFusion.Tests.Library;

/// <summary>An uploaded song is filed under the name it gives itself, never one a phone or a download site made up.</summary>
public sealed class SongNamesTests
{
    [Theory]
    [InlineData("Burna Boy - Last Last (Official Audio).mp3", "Burna Boy - Last Last")]
    [InlineData("Davido_-_Unavailable_ft._Musa_Keys_[TrendyBeatz.com].mp3", "Davido - Unavailable ft. Musa Keys")]
    [InlineData("Asake-Lonely-At-The-Top-(JustNaija.com).mp3", "Asake Lonely At The Top")]
    [InlineData("Rema - Calm Down | NaijaLoaded.mp3", "Rema - Calm Down")]
    [InlineData("01. Ayra Starr - Rush 320kbps.mp3", "Ayra Starr - Rush")]
    [InlineData("Wizkid ft. 2Baba - Show You.m4a", "Wizkid ft. 2Baba - Show You")]
    [InlineData("21 Savage - Redrum.mp3", "21 Savage - Redrum")]
    [InlineData("Abide with me.wav", "Abide with me")]
    [InlineData("C:\\Users\\ada\\Music\\Ye.mp3", "Ye")]
    public void A_songs_file_name_is_tidied_into_its_name(string file, string expected)
        => Assert.Equal(expected, SongNames.FromFileName(file));

    [Theory]
    [InlineData("AUD-20261119-WA0003.mp3")]
    [InlineData("PTT-20261119-WA0001.opus")]
    [InlineData("WhatsApp Audio 2026-11-19 at 10.22.33.mp4")]
    [InlineData("Recording 12.m4a")]
    [InlineData("New Recording 5.m4a")]
    [InlineData("take.mp4")]
    [InlineData("take-1763548000000-melody.m4a")]
    [InlineData("kept-take-1763548000000-chords.m4a")]
    [InlineData("imported-audio.m4a")]
    [InlineData("3f2a9c1e-6b5d-4e2a-9f1c-2b3d4e5f6a7b.m4a")]
    [InlineData("Voice 001.m4a")]
    [InlineData("")]
    [InlineData(null)]
    public void A_name_a_phone_or_recorder_made_up_names_nothing(string? file)
        => Assert.Null(SongNames.FromFileName(file));

    [Fact]
    public void Tags_name_the_song_and_its_artist_tidied()
    {
        Assert.Equal("Last Last — Burna Boy", SongNames.FromTags("Last Last", "Burna Boy"));
        Assert.Equal("Lonely At The Top — Asake", SongNames.FromTags("Lonely At The Top | NaijaLoaded.com.ng", "Asake [TooXclusive.com]"));
        Assert.Equal("Calm Down", SongNames.FromTags("Calm Down", "Unknown Artist"));
        Assert.Equal("Burna Boy - Last Last", SongNames.FromTags("Burna Boy - Last Last", "Burna Boy"));
        Assert.Null(SongNames.FromTags("Track 01", "Burna Boy"));
        Assert.Null(SongNames.FromTags(null, "Burna Boy"));
    }

    private static readonly DateTime Sent = new(2026, 11, 19, 16, 10, 0, DateTimeKind.Utc);

    private static TranscriptionResultDto Result(FileTagsDto? tags) => new(
        "C major", 0.9, 100, "4/4", "<score/>", "", [], [], 0.9, FileTags: tags);

    [Fact]
    public void A_filed_upload_takes_its_tags_then_its_file_name_then_the_time()
    {
        var job = TranscriptionJob.Record("job-1", Guid.NewGuid(), Sent);
        job.NameFromPage(SongNames.FromFileName("Burna_Boy_-_Last_Last_(TrendyBeatz.com).mp3"));

        Assert.Equal("Last Last — Burna Boy", LibraryFiling.TitleFor(job, Result(new FileTagsDto("Last Last", "Burna Boy")), TimeZoneInfo.Utc));
        Assert.Equal("Burna Boy - Last Last", LibraryFiling.TitleFor(job, Result(new FileTagsDto("Track 01", null)), TimeZoneInfo.Utc));
        Assert.Equal("Burna Boy - Last Last", LibraryFiling.TitleFor(job, Result(null), TimeZoneInfo.Utc));

        var take = TranscriptionJob.Record("job-2", Guid.NewGuid(), Sent);
        take.NameFromPage(SongNames.FromFileName("take.mp4"));
        Assert.Equal("Recording · Thu 16:10", LibraryFiling.TitleFor(take, Result(null), TimeZoneInfo.Utc));
    }
}
