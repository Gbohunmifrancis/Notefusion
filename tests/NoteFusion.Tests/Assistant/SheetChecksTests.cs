using NoteFusion.Application.Assistant.Tools;

namespace NoteFusion.Tests.Assistant;

public class SheetChecksTests
{
    private static SummaryNote N(int pitch, string syl, double beats, string? word = null) => new(pitch, syl, "", beats, word);

    private static SheetSummary Sheet(IReadOnlyList<SummaryBar> bars, string time = "4/4", int? syllables = null,
        IReadOnlyList<string>? alternatives = null, HymnMatchSummary? book = null)
        => new("1", "T", "Doh is C", "C major", time, 90, bars.Count > 0 && bars[0].Number == 0, bars, [], alternatives ?? [], 0.9, book, syllables);

    private static SummaryBar Bar(int number, params SummaryNote[] notes) => new(number, notes);

    private static SummaryBar Full(int number, int pitch = 60) => Bar(number, N(pitch, "d", 2), N(pitch + 2, "r", 2));

    [Fact]
    public void A_clean_hymn_has_no_findings()
        => Assert.Empty(SheetChecks.Run(Sheet([Bar(0, N(60, "d", 1)), Full(1), Full(2), Bar(3, N(60, "d", 2))], syllables: 6)));

    [Fact]
    public void The_pickup_and_the_last_bar_may_be_short()
        => Assert.Empty(SheetChecks.Run(Sheet([Bar(0, N(60, "d", 1)), Full(1), Bar(2, N(60, "d", 1))])));

    [Fact]
    public void A_short_bar_in_the_middle_is_found()
    {
        var found = Assert.Single(SheetChecks.Run(Sheet([Full(1), Bar(2, N(60, "d", 3)), Full(3), Full(4)])));
        Assert.Equal("bar_length", found.Kind);
        Assert.Equal(2, found.Bar);
        Assert.Contains("3", found.Detail);
    }

    [Fact]
    public void Bar_length_follows_the_time_signature()
        => Assert.Empty(SheetChecks.Run(Sheet([Bar(1, N(60, "d", 1.5), N(62, "r", 1.5)), Bar(2, N(60, "d", 3)), Bar(3, N(60, "d", 3))], "3/4")));

    [Fact]
    public void An_octave_slip_is_a_note_far_from_both_neighbours_which_are_close()
    {
        var bars = new[] { Bar(1, N(60, "d", 1), N(62, "r", 1), N(74, "r", 1), N(62, "r", 1)), Full(2) };
        var found = Assert.Single(SheetChecks.Run(Sheet(bars)), f => f.Kind == "octave_slip");
        Assert.Equal(1, found.Bar);
    }

    [Fact]
    public void A_real_leap_or_an_end_note_is_not_a_slip()
    {
        var leap = new[] { Bar(1, N(60, "d", 1), N(72, "d", 1), N(84, "d", 2)), Full(2) };
        Assert.DoesNotContain(SheetChecks.Run(Sheet(leap)), f => f.Kind == "octave_slip");
        var ends = new[] { Bar(1, N(72, "d", 1), N(60, "d", 1), N(61, "d", 2)), Bar(2, N(60, "d", 2), N(48, "d", 2)) };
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
        var sheet = new[] { Bar(1, N(67, "s", 1), N(64, "m", 1), N(60, "d", 2)), Bar(2, N(60, "d", 2), N(62, "r", 2)) };
        var book = new HymnMatchSummary("x", "X", [
            Bar(1, N(67, "s", 1), N(64, "m", 1), N(62, "r", 2)), Bar(2, N(60, "d", 2), N(62, "r", 2))]);
        var found = Assert.Single(SheetChecks.Run(Sheet(sheet, book: book)));
        Assert.Equal("hymnbook_differs", found.Kind);
        Assert.Equal(1, found.Bar);
        Assert.Contains("the hymnbook has s m r, the sheet has s m d", found.Detail);
    }

    [Fact]
    public void A_different_length_is_a_difference_too()
    {
        var sheet = new[] { Bar(1, N(60, "d", 1), N(62, "r", 3)) };
        var book = new HymnMatchSummary("x", "X", [Bar(1, N(60, "d", 3), N(62, "r", 1))]);
        Assert.Contains(SheetChecks.Run(Sheet(sheet, book: book)), f => f.Kind == "hymnbook_differs" && f.Bar == 1);
    }

    [Fact]
    public void Key_alternatives_mean_the_doh_is_unsettled()
    {
        var found = Assert.Single(SheetChecks.Run(Sheet([Full(1), Full(2)], alternatives: ["D major"])));
        Assert.Equal("doh_unsettled", found.Kind);
        Assert.Contains("D major", found.Detail);
    }
}
