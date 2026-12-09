using System.Text.RegularExpressions;

namespace NoteFusion.Application.Music;

/// <summary>Claude's draft of a song: a title, the words in sections, a tempo, a key and the styles it describes.</summary>
public sealed record SongDraft(string Title, IReadOnlyList<SongSection> Sections, int Bpm, string Key, IReadOnlyList<string> Styles);

public sealed record SongSection(string Name, IReadOnlyList<string> Lines);

/// <summary>
/// Turns a draft (or a groove's feel) into the plan ElevenLabs is sent. Pure: the fixed styles and negatives that worked,
/// the tempo clamp and the chunk durations are all here, never Claude's.
/// </summary>
public static class MusicPlanner
{
    public const int ShortMs = 60_000, FullMs = 150_000, MaxTotalMs = 180_000, GrooveMs = 30_000;
    public const int MaxCharsPerSecond = 14, MinChunkMs = 3_000, MaxChunkMs = 120_000, MaxChunks = 30, MaxStyleLength = 60;

    public static readonly string[] SongNegatives =
        ["choir", "backing vocals", "harmonies", "ad-libs", "extra lyrics", "swing", "triplet feel"];

    public static readonly string[] GrooveNegatives = ["melody", "chords", "bass", "vocals", "intro", "fade out"];

    // Names of artists are never sent (the licence forbids them): comparisons and "in the style of" are dropped.
    private static readonly Regex Denied = new(
        @"(in\s+the\s+(style|manner|voice|vein)\s+of)|(\bstyle\s+of\b)|(type\s+beat)|(vibes?\s+of)|([A-ZÀ-Ý][\w']*\s+style\b)|(sounds?\s+like)|(inspired)|(reminiscent\s+of)|(à\s+la\b)|(\bfeat\.?\b)|(\bfeaturing\b)|(\bcover\s+of\b)|(\bremix\s+of\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // "like Wizkid", "by Fela": a capitalised word after like or by (case-sensitive, so "like rain" is kept).
    private static readonly Regex NamedAfter = new(@"\b(like|by|from|ala)\s+[A-ZÀ-Ý]", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static MusicPlan Song(SongDraft draft, SongRequestDto req)
    {
        var bpm = ClampBpm(draft.Bpm, req.Pace);
        var key = CleanKey(draft.Key);
        var preset = req.Style == MusicPresets.Custom ? null : MusicPresets.Song(req.Style);
        var styles = Clean(preset is not null ? preset.Styles : draft.Styles);

        var fixedStyles = SongFixed(req.Voice, req.Meter, bpm, key);
        var positive = styles.Concat(fixedStyles).ToList();

        var sections = draft.Sections.Select(s => s.Lines.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim()).ToList())
            .Where(l => l.Count > 0).ToList();
        var chars = sections.Sum(s => s.Sum(l => l.Length));
        var total = req.Length == "full" ? FullMs : ShortMs;
        // The words must fit the time: past 14 characters a second the song is stretched, up to 180 s.
        total = Math.Min(MaxTotalMs, Math.Max(total, (int)Math.Ceiling(chars / (double)MaxCharsPerSecond) * 1000));
        var texts = Merge(sections, Math.Min(MaxChunks, total / MinChunkMs));
        var durations = Durations(texts.Select(t => Math.Max(1, t.Sum(l => l.Length))).ToList(), total);
        var chunks = texts.Select((lines, i) => new MusicChunk(string.Join("\n", lines), durations[i], positive, SongNegatives)).ToList();
        return new MusicPlan(chunks, Instrumental: false, fixedStyles);
    }

    public static MusicPlan Groove(IReadOnlyList<string> feelStyles, int bpm, string meter)
    {
        var fixedStyles = GrooveFixed(bpm, meter);
        var positive = Clean(feelStyles).Concat(fixedStyles).ToList();
        return new MusicPlan([new MusicChunk("", GrooveMs, positive, GrooveNegatives)], Instrumental: true, fixedStyles);
    }

    /// <summary>The styles every song is sent with, whatever its feel: one lead voice, one syllable a note, its meter, tempo and key.</summary>
    public static IReadOnlyList<string> SongFixed(string voice, string meter, int bpm, string key)
        => [$"solo {voice} vocalist", "one syllable per note", "clear simple melody", $"straight {meter} at {bpm} BPM", key];

    /// <summary>The styles every groove is sent with, whatever its feel: percussion alone, at the sheet's tempo and meter.</summary>
    public static IReadOnlyList<string> GrooveFixed(int bpm, string meter)
        =>
        [
            "instrumental only", "percussion only", "no melody", "no chords", "no bass", "no vocals", $"exactly {bpm} BPM", meter,
            "starts on beat one", "no intro", "no fade",
        ];

    public static int ClampBpm(int bpm, string pace)
    {
        var (lo, hi) = pace switch { "slow" => (60, 80), "lively" => (110, 130), _ => (85, 105) };
        return Math.Clamp(bpm, Math.Max(lo, 60), Math.Min(hi, 150));
    }

    private static readonly Regex KeyName = new(@"^[A-G][#♯♭b]?\s+(major|minor)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>A pitch name and "major" or "minor", else "C major".</summary>
    public static string CleanKey(string? key)
    {
        var k = key?.Trim();
        return k is { Length: <= 20 } && KeyName.IsMatch(k) ? k : "C major";
    }

    /// <summary>Style strings fit to send: trimmed, unique, at most 60 characters, naming no artist, song or "style of".</summary>
    public static IReadOnlyList<string> Clean(IEnumerable<string> styles)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in styles)
        {
            var s = raw?.Trim();
            if (string.IsNullOrEmpty(s) || s.Length > MaxStyleLength || Denied.IsMatch(s) || NamedAfter.IsMatch(s) || !seen.Add(s))
                continue;
            result.Add(s);
        }
        return result;
    }

    /// <summary>Sections as chunks, at most <paramref name="max"/>: the extra ones join the last, never dropped.</summary>
    private static List<List<string>> Merge(List<List<string>> sections, int max)
    {
        max = Math.Max(1, max);
        if (sections.Count <= max)
            return sections;
        var head = sections.Take(max - 1).ToList();
        head.Add(sections.Skip(max - 1).SelectMany(s => s).ToList());
        return head;
    }

    /// <summary>Durations that follow the sections' line counts, each within bounds, adding up to the target.</summary>
    private static int[] Durations(IReadOnlyList<int> weights, int total)
    {
        var n = weights.Count;
        if (n == 0)
            return [];
        var sum = weights.Sum();
        var d = weights.Select(w => Math.Clamp((int)((long)total * w / sum), MinChunkMs, MaxChunkMs)).ToArray();
        var diff = total - d.Sum();
        for (var guard = 0; diff != 0 && guard < 100_000; guard++)
        {
            var moved = false;
            for (var i = 0; i < n && diff != 0; i++)
            {
                var step = diff > 0 ? Math.Min(diff, 500) : Math.Max(diff, -500);
                var next = Math.Clamp(d[i] + step, MinChunkMs, MaxChunkMs);
                if (next == d[i])
                    continue;
                diff -= next - d[i];
                d[i] = next;
                moved = true;
            }
            if (!moved)
                break;
        }
        return d;
    }
}
