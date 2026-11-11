using NoteFusion.Application.Assistant.Tools;

namespace NoteFusion.Tests.Assistant;

public class SheetChecksTests
{
    private static SummaryNote N(int pitch, string syl, double beats, double at = 0, string? word = null) => new(pitch, syl, "", beats, at, word);

    private static SheetSummary Sheet(IReadOnlyList<SummaryBar> bars, string time = "4/4", int? syllables = null,
        IReadOnlyList<string>? alternatives = null, HymnMatchSummary? book = null)
        => new("1", "T", "Doh is C", "C major", time, 90, bars.Count > 0 && bars[0].Number == 0, bars, [], alternatives ?? [], 0.9, book, syllables);

    private static SummaryBar Bar(int number, params SummaryNote[] notes) => new(number, notes);

    private static SummaryBar Full(int number, int pitch = 60) => Bar(number, N(pitch, "d", 2), N(pitch + 2, "r", 2, 2));

    [Fact]
    public void A_clean_hymn_has_no_findings()
        => Assert.Empty(SheetChecks.Run(Sheet([Bar(0, N(60, "d", 1)), Full(1), Full(2), Bar(3, N(60, "d", 2))], syllables: 6)));

    [Fact]
    public void A_rest_is_a_gap_and_never_a_finding()
        => Assert.Empty(SheetChecks.Run(Sheet([Bar(0, N(60, "d", 1)), Bar(1, N(60, "d", 1), N(62, "r", 1, 3)), Full(2), Bar(3, N(60, "d", 1))])));

    [Fact]
    public void A_middle_bar_with_no_notes_is_found_but_not_the_pickup_or_last()
    {
        var found = Assert.Single(SheetChecks.Run(Sheet([Full(1), Full(2), Full(4), Full(5)])));
        Assert.Equal(new SheetFinding("bar_length", 3, "Bar 3 has no notes."), found);
        Assert.Empty(SheetChecks.Run(Sheet([Bar(0, N(60, "d", 1)), Full(1), Full(2)])));
    }

    [Fact]
    public void Notes_that_overlap_in_a_bar_are_found()
    {
        var found = Assert.Single(SheetChecks.Run(Sheet([Bar(1, N(60, "d", 3), N(62, "r", 1, 2)), Full(2), Full(3)])));
        Assert.Equal("bar_length", found.Kind);
        Assert.Equal(1, found.Bar);
        Assert.Equal("In bar 1 the note at beat 3 starts before the one before it ends.", found.Detail);
    }

    [Fact]
    public void An_octave_slip_is_a_note_far_from_both_neighbours_which_are_close()
    {
        var bars = new[] { Bar(1, N(60, "d", 1), N(62, "r", 1, 1), N(74, "r", 1, 2), N(62, "r", 1, 3)), Full(2) };
        var found = Assert.Single(SheetChecks.Run(Sheet(bars)), f => f.Kind == "octave_slip");
        Assert.Equal(1, found.Bar);
    }

    [Fact]
    public void A_real_leap_or_an_end_note_is_not_a_slip()
    {
        var leap = new[] { Bar(1, N(60, "d", 1), N(72, "d", 1, 1), N(84, "d", 2, 2)), Full(2) };
        Assert.DoesNotContain(SheetChecks.Run(Sheet(leap)), f => f.Kind == "octave_slip");
        var ends = new[] { Bar(1, N(72, "d", 1), N(60, "d", 1, 1), N(61, "d", 2, 2)), Bar(2, N(60, "d", 2), N(48, "d", 2, 2)) };
        Assert.DoesNotContain(SheetChecks.Run(Sheet(ends)), f => f.Kind == "octave_slip");
    }

    [Fact]
    public void Words_and_notes_that_differ_in_number_are_found_once()
    {
        var found = Assert.Single(SheetChecks.Run(Sheet([Full(1), Full(2)], syllables: 5)));
        Assert.Equal("words_count", found.Kind);
        Assert.Null(found.Bar);
        Assert.Empty(SheetChecks.Run(Sheet([Full(1), Full(2)], syllables: null)));
    }

    [Fact]
    public void A_bar_that_differs_from_the_hymnbook_is_found_with_what_the_book_has()
    {
        var sheet = new[] { Bar(1, N(67, "s", 1), N(64, "m", 1, 1), N(60, "d", 2, 2)), Bar(2, N(60, "d", 2), N(62, "r", 2, 2)) };
        var book = new HymnMatchSummary("x", "X", [
            Bar(1, N(67, "s", 1), N(64, "m", 1, 1), N(62, "r", 2, 2)), Bar(2, N(60, "d", 2), N(62, "r", 2, 2))]);
        var found = Assert.Single(SheetChecks.Run(Sheet(sheet, book: book)));
        Assert.Equal("hymnbook_differs", found.Kind);
        Assert.Equal(1, found.Bar);
        Assert.Contains("the hymnbook has s m r, the sheet has s m d", found.Detail);
    }

    [Fact]
    public void A_different_length_is_a_difference_too()
    {
        var sheet = new[] { Bar(1, N(60, "d", 1), N(62, "r", 3, 1)) };
        var book = new HymnMatchSummary("x", "X", [Bar(1, N(60, "d", 3), N(62, "r", 1, 3))]);
        Assert.Contains(SheetChecks.Run(Sheet(sheet, book: book)), f => f.Kind == "hymnbook_differs" && f.Bar == 1);
    }

    [Fact]
    public void A_lost_beat_says_the_notes_agree_and_how_each_holds_them()
    {
        // s m m r on the beats in the book's bar 5; the sheet lost half a beat of the second m, and the r kept its place.
        SummaryBar[] Around(SummaryBar five) => [Full(3), Full(4), five, Full(6)];
        var sheet = Around(Bar(5, N(67, "s", 1), N(64, "m", 1, 1), N(64, "m", 0.5, 2), N(62, "r", 1, 3)));
        var book = new HymnMatchSummary("x", "X", Around(Bar(5, N(67, "s", 1), N(64, "m", 1, 1), N(64, "m", 1, 2), N(62, "r", 1, 3))));

        var found = Assert.Single(SheetChecks.Run(Sheet(sheet, book: book)));

        Assert.Equal(new SheetFinding("hymnbook_differs", 5,
            "In bar 5 the hymnbook and the sheet have the same notes, s m m r, but held differently: the hymnbook 1 1 1 1 beats, the sheet 1 1 ½ 1."),
            found);

        // A beat and a half and three quarters are written as a player says them.
        var longer = SheetChecks.Run(Sheet(Around(Bar(5, N(60, "d", 1.5), N(62, "r", 0.75, 2))),
            book: new HymnMatchSummary("x", "X", Around(Bar(5, N(60, "d", 2), N(62, "r", 2, 2))))));
        Assert.EndsWith("the hymnbook 2 2 beats, the sheet 1½ ¾.", Assert.Single(longer).Detail);
    }

    [Fact]
    public void Key_alternatives_mean_the_doh_is_unsettled()
    {
        var found = Assert.Single(SheetChecks.Run(Sheet([Full(1), Full(2)], alternatives: ["D major"])));
        Assert.Equal("doh_unsettled", found.Kind);
        Assert.Contains("D major", found.Detail);
    }
}

public class SheetChecksHymnbookShiftTests
{
    private static SummaryNote N(int pitch, string syl, double at) => new(pitch, syl, "", 1, at, null);
    private static SummaryBar Bar(int number, params SummaryNote[] notes) => new(number, notes);
    private static SheetSummary Sheet(IReadOnlyList<SummaryBar> bars, HymnMatchSummary book)
        => new("1", "T", "Doh is C", "C major", "2/4", 90, bars[0].Number == 0, bars, [], [], 0.9, book, null);

    [Fact]
    public void A_pickup_read_on_one_side_only_is_at_most_one_finding()
    {
        var book = new HymnMatchSummary("x", "X", [Bar(1, N(60, "d", 0), N(62, "r", 1)), Bar(2, N(64, "m", 0), N(65, "f", 1)), Bar(3, N(67, "s", 0), N(69, "l", 1))]);
        var sheet = Sheet([Bar(0, N(55, "s,", 1)), .. book.Bars], book);
        Assert.True(SheetChecks.Run(sheet).Count(f => f.Kind == "hymnbook_differs") <= 1);
    }

    [Fact]
    public void Bar_lines_shifted_by_a_beat_give_one_summary_finding()
    {
        var book = new HymnMatchSummary("x", "X", [Bar(1, N(60, "d", 0), N(62, "r", 1)), Bar(2, N(64, "m", 0), N(65, "f", 1)), Bar(3, N(67, "s", 0), N(69, "l", 1))]);
        var sheet = Sheet([Bar(0, N(60, "d", 1)), Bar(1, N(62, "r", 0), N(64, "m", 1)), Bar(2, N(65, "f", 0), N(67, "s", 1)), Bar(3, N(69, "l", 0))], book);
        var found = Assert.Single(SheetChecks.Run(sheet), f => f.Kind == "hymnbook_differs");
        Assert.Equal(0, found.Bar);
        Assert.Equal("The sheet and the hymnbook disagree from bar 0 on; the bar lines may be shifted, for example a pickup read differently.", found.Detail);
    }
}
