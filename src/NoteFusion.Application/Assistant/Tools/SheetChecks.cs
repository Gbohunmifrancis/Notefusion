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

    private static void BarLengths(SheetSummary sheet, List<SheetFinding> found)
    {
        var perBar = SheetBars.BeatsPerBar(sheet.TimeSignature);
        var last = sheet.Bars.Count == 0 ? -1 : sheet.Bars.Max(b => b.Number);
        foreach (var bar in sheet.Bars)
        {
            if (bar.Number == 0 || bar.Number == last)
                continue;
            var beats = bar.Notes.Sum(n => n.Beats);
            if (Math.Abs(beats - perBar) > Tolerance)
                found.Add(new SheetFinding("bar_length", bar.Number,
                    $"Bar {bar.Number} has {Beats(beats)} beats, but {sheet.TimeSignature} wants {Beats(perBar)}."));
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
        foreach (var number in mine.Keys.Union(theirs.Keys).Order())
        {
            mine.TryGetValue(number, out var have);
            theirs.TryGetValue(number, out var want);
            if (Same(have, want))
                continue;
            found.Add(new SheetFinding("hymnbook_differs", number,
                $"In bar {number} the hymnbook has {Read(want)}, the sheet has {Read(have)}."));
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
}
