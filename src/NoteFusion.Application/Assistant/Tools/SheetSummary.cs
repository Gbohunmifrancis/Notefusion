using NoteFusion.Application.Library.Dtos;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Solfa;

namespace NoteFusion.Application.Assistant.Tools;

/// <summary>One note as the sheet writes it: its syllable and octave mark, how long, where in its bar it starts (beats, 0-based), and the word sung on it.</summary>
public sealed record SummaryNote(int PitchMidi, string Syllable, string OctaveMark, double Beats, double At, string? Word);

/// <summary>A bar and its notes; the pickup is bar 0 (see <see cref="SheetBars"/>).</summary>
public sealed record SummaryBar(int Number, IReadOnlyList<SummaryNote> Notes);

/// <summary>The published version a job's tune matched, in the same bar numbering as the sheet.</summary>
public sealed record HymnMatchSummary(string Slug, string Title, IReadOnlyList<SummaryBar> Bars);

/// <summary>A sheet or a job's result in the compact shape Notes reads: solfa from the engine, bars, the words under the notes.</summary>
public sealed record SheetSummary(
    string Id,
    string Title,
    string Doh,
    string Key,
    string TimeSignature,
    int Tempo,
    bool HasPickup,
    IReadOnlyList<SummaryBar> Bars,
    IReadOnlyList<string> Parts,
    IReadOnlyList<string> KeyAlternatives,
    double Confidence,
    HymnMatchSummary? Hymnbook,
    int? Syllables = null)
{
    /// <summary>
    /// A saved sheet: its notes labelled for its key, its lyrics one syllable to a note, as <paramref name="viewer"/> may see
    /// it (pay per song, <see cref="SongView"/>): a sheet shown only in part gives its free part alone, a rough one no parts.
    /// </summary>
    public static SheetSummary FromSheet(Transcription sheet, SheetViewer? viewer = null)
    {
        var state = SongView.SheetStateOf(sheet, viewer);
        if (state is SongView.FreePart or SongView.Locked)
        {
            var part = state == SongView.Locked ? null : SongView.SheetPart(sheet);
            var words = part?.Words?.Underlay;
            var cut = BarsOf(part?.Notes ?? [], sheet.TimeSignature, words);
            return new SheetSummary(
                sheet.Id.ToString(), sheet.Title, sheet.Key.DohHeader(), sheet.Key.ToString(), sheet.TimeSignature, sheet.TempoBpm,
                cut.Count > 0 && cut[0].Number == 0, cut, [], [], sheet.OverallConfidence, null, SyllableCount(words));
        }
        var bars = BarsOf(SolfaLabels.Label(sheet.Notes, sheet.Key), sheet.TimeSignature, sheet.Lyrics);
        return new SheetSummary(
            sheet.Id.ToString(), sheet.Title, sheet.Key.DohHeader(), sheet.Key.ToString(), sheet.TimeSignature, sheet.TempoBpm,
            bars.Count > 0 && bars[0].Number == 0, bars,
            state == SongView.Rough ? [] : [.. sheet.Parts?.Keys ?? Enumerable.Empty<string>()], [], sheet.OverallConfidence, null,
            SyllableCount(sheet.Lyrics));
    }

    /// <summary>
    /// A job's result, and the hymnbook version it was offered, if any: as its owner may see it, which the callers hand in
    /// (<see cref="SongView.Result"/>).
    /// </summary>
    public static SheetSummary FromJob(TranscriptionJob job, TranscriptionResultDto result)
    {
        var key = KeyParser.Parse(result.Key);
        var bars = BarsOf(result.Notes, result.TimeSignature, null);
        HymnMatchSummary? hymnbook = result.HymnMatch is { Kind: "score", Notes: { Count: > 0 } published } match
            ? new HymnMatchSummary(match.Slug, match.ShownTitle(),
                BarsOf(published, match.TimeSignature ?? result.TimeSignature, match.Lyrics))
            : null;
        return new SheetSummary(
            job.JobId, "", key.IsSuccess ? key.Value.DohHeader() : result.Key, key.IsSuccess ? key.Value.ToString() : result.Key,
            result.TimeSignature, result.Tempo, bars.Count > 0 && bars[0].Number == 0, bars,
            [.. result.Parts?.Keys ?? Enumerable.Empty<string>()], [.. result.KeyAlternatives?.Select(a => a.Key) ?? []],
            result.OverallConfidence, hymnbook, null);
    }

    /// <summary>Lyric syllables (words split on whitespace and hyphens) before they are laid on notes; null when there are none.</summary>
    private static readonly char[] LyricSeparators = [' ', '\t', '\r', '\n', '-'];

    internal static int? SyllableCount(string? lyrics)
    {
        var n = string.IsNullOrWhiteSpace(lyrics) ? 0 : lyrics.Split(LyricSeparators, StringSplitOptions.RemoveEmptyEntries).Length;
        return n == 0 ? null : n;
    }

    /// <summary>Bars of labelled notes in time order. Words are the lyrics split on whitespace and hyphens, one per note; none once they run out.</summary>
    internal static List<SummaryBar> BarsOf(IReadOnlyList<NoteEventDto> notes, string timeSignature, string? lyrics)
    {
        string[] words = string.IsNullOrWhiteSpace(lyrics)
            ? []
            : lyrics.Split(LyricSeparators, StringSplitOptions.RemoveEmptyEntries);
        var ordered = notes.OrderBy(n => n.StartBeat).ToList();
        var perBar = SheetBars.BeatsPerBar(timeSignature);
        var barOf = SheetBars.Counter([.. ordered.Select(n => n.StartBeat)], perBar);
        return [.. ordered
            .Select((n, i) => (Bar: barOf(n.StartBeat), Note: new SummaryNote(n.PitchMidi, n.Solfa, n.OctaveMark, n.DurBeats, n.StartBeat - Math.Floor(n.StartBeat / perBar + 1e-9) * perBar, i < words.Length ? words[i] : null)))
            .GroupBy(x => x.Bar)
            .Select(g => new SummaryBar(g.Key, [.. g.Select(x => x.Note)]))];
    }
}
