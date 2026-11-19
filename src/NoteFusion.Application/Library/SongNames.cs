using System.Text.RegularExpressions;

namespace NoteFusion.Application.Library;

/// <summary>
/// The name an uploaded song gives itself, for its filed sheet: its title and artist tags, else its file's name,
/// tidied of what download sites add ("(TrendyBeatz.com)", "| NaijaLoaded", "[Official Audio]", "320kbps", a track
/// number, underscores, "Asake-Lonely-At-The-Top") and never a name a phone or recorder makes up ("AUD-20261119-WA0003",
/// "Recording 12", "take-1731….m4a", a random id): those name nothing, and the sheet keeps its "Recording · Sun 17:10".
/// </summary>
public static partial class SongNames
{
    /// <summary>The longest name kept (a job's title hint and a sheet's title are at most 120).</summary>
    public const int MaxLength = 120;

    /// <summary>"Title — Artist" from a file's tags, or the title alone; null when the title names nothing.</summary>
    public static string? FromTags(string? title, string? artist)
    {
        var song = Tidy(title);
        if (song is null)
            return null;
        var by = Tidy(artist);
        var name = by is null || song.Contains(by, StringComparison.OrdinalIgnoreCase) ? song : song + " — " + by;
        return Cut(name);
    }

    /// <summary>A file's name without its extension, tidied; null for a name that names nothing.</summary>
    public static string? FromFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return null;
        var name = Path.GetFileNameWithoutExtension(fileName.Replace('\\', '/').Split('/')[^1]);
        var tidy = Tidy(name);
        return tidy is null ? null : Cut(tidy);
    }

    /// <summary>The words with what download sites and recorders add taken out; null when nothing that names a song is left.</summary>
    public static string? Tidy(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var s = new string(text.Where(c => !char.IsControl(c)).ToArray()).Replace('_', ' ');
        s = Bracketed().Replace(s, m => IsNoise(m.Value) ? " " : m.Value);
        // "Song | NaijaLoaded": a part after a bar that is only a site's name goes (never the whole name).
        var parts = s.Split('|');
        if (parts.Length > 1)
            s = string.Join(" | ", parts.Where((part, i) => i == 0 || !IsNoise(part)));
        s = Domain().Replace(s, " ");
        s = Bitrate().Replace(s, " ");
        // "Asake-Lonely-At-The-Top": a name with no spaces whose words are joined by hyphens or dots.
        var bare = s.Trim();
        if (!bare.Contains(' ') && Regex.Matches(bare, "[-.]").Count >= 2)
            s = bare.Replace('-', ' ').Replace('.', ' ');
        s = TrackNumber().Replace(s, "");
        s = Spaces().Replace(s, " ").Trim(' ', '-', '–', '—', '.', '|', ',', ':', '_');
        s = Spaces().Replace(s.Replace("( )", " ").Replace("()", " ").Replace("[]", " "), " ").Trim(' ', '-', '–', '—', '|');
        return NamesSomething(s) ? s : null;
    }

    /// <summary>Letters left once the words recorders and phones name files with, and every token with a digit, are set aside.</summary>
    private static bool NamesSomething(string s)
    {
        var words = Word().Matches(s).Select(m => m.Value.ToLowerInvariant())
            .Where(w => !w.Any(char.IsDigit) && !Generic.Contains(w));
        return words.Sum(w => w.Count(char.IsLetter)) >= 2;
    }

    private static bool IsNoise(string part)
    {
        var p = part.ToLowerInvariant();
        return Domain().IsMatch(part) || Bitrate().IsMatch(part) || NoiseWords.Any(w => Regex.IsMatch(p, $@"\b{w}\b"));
    }

    private static string Cut(string s) => s.Length <= MaxLength ? s : s[..MaxLength].TrimEnd();

    /// <summary>What a download site, a video or a recorder adds, never a song's own words (in brackets or after a bar).</summary>
    private static readonly string[] NoiseWords =
    [
        "official", "audio", "video", "lyrics?", "lyric video", "visuali[sz]er", "mp3", "download", "free", "hq", "hd",
        "naija\\w*", "trendybeatz", "justnaija", "tooxclusive", "netnaija", "notjustok", "loaded", "fakaza", "waploaded",
        "tubidy", "y2mate", "savefrom", "musicpleer", "www",
    ];

    /// <summary>Words phones, recorders and our own apps name files with, and words a tag uses for "no idea".</summary>
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "recording", "record", "rec", "new", "take", "kept", "audio", "voice", "note", "memo", "sound", "track", "song",
        "file", "imported", "untitled", "unknown", "artist", "title", "listen", "clip", "sample", "music", "mic", "output",
        "input", "hum", "test", "ptt", "aud", "whatsapp", "wa", "vn", "melody", "poly", "chords", "instrument", "singing",
        "at", "am", "pm", "notefusion", "preview", "drill", "range", "blob", "media", "a", "the", "my", "of", "and",
    };

    [GeneratedRegex(@"[\(\[\{][^\)\]\}]*[\)\]\}]")]
    private static partial Regex Bracketed();

    [GeneratedRegex(@"\b(?:www\.)?[a-z0-9-]+(?:\.[a-z0-9-]+)*\.(?:com|net|org|ng|co|info|io|me|tv|xyz|biz|us|uk|za|gh|ke)(?:\.[a-z]{2})?\b", RegexOptions.IgnoreCase)]
    private static partial Regex Domain();

    [GeneratedRegex(@"\b\d{2,3}\s?kbps\b", RegexOptions.IgnoreCase)]
    private static partial Regex Bitrate();

    [GeneratedRegex(@"^\s*\d{1,3}\s*[-.)]\s+|^\s*0\d\s+")]
    private static partial Regex TrackNumber();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[\p{L}\p{N}']+")]
    private static partial Regex Word();
}
