using System.Globalization;

namespace NoteFusion.Application.Assistant.Tools;

/// <summary>One thing wrong (or worth a look) on a sheet. <see cref="Kind"/> is bar_length, octave_slip, words_count, hymnbook_differs or doh_unsettled.</summary>
public sealed record SheetFinding(string Kind, int? Bar, string Detail);

/// <summary>Notes' <c>check_sheet</c>: the sheet's faults found in code, never by Claude.</summary>
public static class SheetChecks
{
    private const double Tolerance = 1e-6;
    private const int SlipSemitones = 12;
    private const int NeighboursWithin = 2;

    public static IReadOnlyList<SheetFinding> Run(SheetSummary sheet)
    {
        var found = new List<SheetFinding>();
        BarLengths(sheet, found);
        OctaveSlips(sheet, found);
        WordsCount(sheet, found);
        if (sheet.Hymnbook is { } book)
            Hymnbook(sheet, book, found);
        if (sheet.KeyAlternatives.Count > 0)
            found.Add(new SheetFinding("doh_unsettled", null,
                $"The doh is not certain; it could also be {string.Join(" or ", sheet.KeyAlternatives)}."));
        return found;
    }

    // The engine writes a rest as a gap between notes, so a bar is never "short"; what is wrong is a bar with no notes in
    // the middle of the sheet, or notes that overlap.
    private static void BarLengths(SheetSummary sheet, List<SheetFinding> found)
    {
        if (sheet.Bars.Count == 0)
            return;
        var last = sheet.Bars.Max(b => b.Number);
        var have = sheet.Bars.Where(b => b.Notes.Count > 0).Select(b => b.Number).ToHashSet();
        for (var number = Math.Max(1, sheet.Bars.Min(b => b.Number)); number < last; number++)
            if (!have.Contains(number))
                found.Add(new SheetFinding("bar_length", number, $"Bar {number} has no notes."));

        foreach (var bar in sheet.Bars)
        {
            var ordered = bar.Notes.OrderBy(n => n.At).ToList();
            for (var i = 1; i < ordered.Count; i++)
                if (ordered[i].At < ordered[i - 1].At + ordered[i - 1].Beats - Tolerance)
                {
                    found.Add(new SheetFinding("bar_length", bar.Number,
                        $"In bar {bar.Number} the note at beat {Beats(ordered[i].At + 1)} starts before the one before it ends."));
                    break;
                }
        }
    }

    private static void OctaveSlips(SheetSummary sheet, List<SheetFinding> found)
    {
        var all = sheet.Bars.SelectMany(b => b.Notes.Select(n => (Bar: b.Number, Note: n))).ToList();
        for (var i = 1; i < all.Count - 1; i++)
        {
            int prev = all[i - 1].Note.PitchMidi, here = all[i].Note.PitchMidi, next = all[i + 1].Note.PitchMidi;
            if (Math.Abs(here - prev) >= SlipSemitones && Math.Abs(here - next) >= SlipSemitones
                && Math.Abs(prev - next) <= NeighboursWithin)
                found.Add(new SheetFinding("octave_slip", all[i].Bar,
                    $"The note {all[i].Note.Syllable}{all[i].Note.OctaveMark} in bar {all[i].Bar} sits an octave or more from the notes either side of it."));
        }
    }

    private static void WordsCount(SheetSummary sheet, List<SheetFinding> found)
    {
        if (sheet.Syllables is not { } syllables)
            return;
        var notes = sheet.Bars.Sum(b => b.Notes.Count);
        if (syllables != notes)
            found.Add(new SheetFinding("words_count", null, $"The words have {syllables} syllables but the tune has {notes} notes."));
    }

    private static void Hymnbook(SheetSummary sheet, HymnMatchSummary book, List<SheetFinding> found)
    {
        var mine = sheet.Bars.ToDictionary(b => b.Number);
        var theirs = book.Bars.ToDictionary(b => b.Number);
        var numbers = mine.Keys.Union(theirs.Keys).Order().ToList();
        var differing = numbers.Where(n => !Same(mine.GetValueOrDefault(n), theirs.GetValueOrDefault(n))).ToList();
        if (differing.Count * 2 > numbers.Count)
        {
            found.Add(new SheetFinding("hymnbook_differs", differing[0],
                $"The sheet and the hymnbook disagree from bar {differing[0]} on; the bar lines may be shifted, for example a pickup read differently."));
            return;
        }
        foreach (var number in differing)
        {
            SummaryBar? printed = theirs.GetValueOrDefault(number), ours = mine.GetValueOrDefault(number);
            // The same notes held for different lengths read alike as syllables, so the lengths say where they differ.
            found.Add(new SheetFinding("hymnbook_differs", number, Read(printed) == Read(ours) && printed is { Notes.Count: > 0 }
                ? $"In bar {number} the hymnbook and the sheet have the same notes, {Read(printed)}, but held differently: " +
                  $"the hymnbook {Lengths(printed)} beats, the sheet {Lengths(ours!)}."
                : $"In bar {number} the hymnbook has {Read(printed)}, the sheet has {Read(ours)}."));
        }
    }

    private static bool Same(SummaryBar? a, SummaryBar? b)
    {
        if (a is null || b is null)
            return a is null && b is null;
        return a.Notes.Count == b.Notes.Count && a.Notes.Zip(b.Notes).All(p =>
            p.First.Syllable == p.Second.Syllable && p.First.OctaveMark == p.Second.OctaveMark
            && Math.Abs(p.First.Beats - p.Second.Beats) <= Tolerance);
    }

    private static string Read(SummaryBar? bar)
        => bar is null || bar.Notes.Count == 0 ? "no notes" : string.Join(' ', bar.Notes.Select(n => n.Syllable + n.OctaveMark));

    private static string Beats(double beats) => beats.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Lengths(SummaryBar bar) => string.Join(' ', bar.Notes.Select(n => Length(n.Beats)));

    // A length as a hymn book's player says it: 1, ½, 1½, ¾; anything else in figures.
    private static string Length(double beats)
    {
        var whole = Math.Floor(beats + Tolerance);
        var part = beats - whole;
        var fraction = Math.Abs(part) <= Tolerance ? ""
            : Math.Abs(part - 0.25) <= Tolerance ? "¼"
            : Math.Abs(part - 0.5) <= Tolerance ? "½"
            : Math.Abs(part - 0.75) <= Tolerance ? "¾"
            : null;
        return fraction is null ? Beats(beats) : whole == 0 && fraction.Length > 0 ? fraction : Beats(whole) + fraction;
    }
}
