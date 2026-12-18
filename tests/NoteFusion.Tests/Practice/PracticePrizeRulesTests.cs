using NoteFusion.Application.Practice;
using NoteFusion.Application.Practice.Prizes;
using NoteFusion.Core.Enums;

namespace NoteFusion.Tests.Practice;

/// <summary>The prize ladder: what a streak or a finished grade has earned, the grade cap, the track and the words.</summary>
public class PracticePrizeRulesTests
{
    private static readonly IReadOnlySet<string> None = new HashSet<string>();

    private static string[] Keys(IReadOnlyList<PrizeRung> rungs) => rungs.Select(r => r.Key).ToArray();

    private static PathMilestone Milestone(MilestoneKind kind, int tier)
        => new(Guid.NewGuid(), kind, new PathUnit(0, tier, 1, 1, 3, 5, true), null);

    [Fact]
    public void Streak_below_seven_is_due_nothing() => Assert.Empty(PracticePrizeRules.DueForStreak(6, None));

    [Fact]
    public void Streak_seven_is_due_the_first_rung()
        => Assert.Equal(new[] { "streak-7" }, Keys(PracticePrizeRules.DueForStreak(7, None)));

    [Fact]
    public void A_singer_past_every_rung_collects_all_in_order()
        => Assert.Equal(new[] { "streak-7", "streak-14", "streak-30", "streak-60" }, Keys(PracticePrizeRules.DueForStreak(61, None)));

    [Fact]
    public void Held_rungs_are_left_out()
        => Assert.Equal(new[] { "streak-30", "streak-60" },
            Keys(PracticePrizeRules.DueForStreak(61, new HashSet<string> { "streak-7", "streak-14" })));

    [Fact]
    public void The_ladder_is_as_the_rules_say()
    {
        Assert.Equal(new[] { 7, 14, 30, 60 }, PracticePrizeRules.StreakLadder.Select(r => r.Day).ToArray());
        Assert.Equal(new[] { PracticePrizeKind.Transcription, PracticePrizeKind.Transcription, PracticePrizeKind.ProDays, PracticePrizeKind.ProDays },
            PracticePrizeRules.StreakLadder.Select(r => r.Kind).ToArray());
        Assert.Equal(new[] { 1, 1, 7, 7 }, PracticePrizeRules.StreakLadder.Select(r => r.Amount).ToArray());
    }

    [Fact]
    public void A_finished_grade_is_keyed_by_its_tier()
        => Assert.Equal("grade-2", PracticePrizeRules.GradeKey(Milestone(MilestoneKind.Grade, 2)));

    [Fact]
    public void A_mastery_tier_has_no_grade_key()
    {
        var tier = Enumerable.Range(1, 500).First(MasteryCatalogue.IsMastery);
        Assert.Null(PracticePrizeRules.GradeKey(Milestone(MilestoneKind.Grade, tier)));
    }

    [Fact]
    public void A_unit_milestone_has_no_grade_key()
        => Assert.Null(PracticePrizeRules.GradeKey(Milestone(MilestoneKind.Unit, 2)));

    [Fact]
    public void Grade_cap_holds_within_thirty_days()
    {
        var now = new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
        Assert.False(PracticePrizeRules.GradeCapAllows(new[] { now.AddDays(-29) }, now));
        Assert.True(PracticePrizeRules.GradeCapAllows(new[] { now.AddDays(-31) }, now));
        Assert.True(PracticePrizeRules.GradeCapAllows(Array.Empty<DateTime>(), now));
    }

    [Fact]
    public void Track_marks_the_first_unheld_rung_next()
    {
        var track = PracticePrizeRules.Track(5, None, 0, false);
        Assert.Equal(new[] { "next", "ahead", "ahead", "ahead" }, track.Steps.Select(s => s.State).ToArray());
        Assert.Equal(2, track.DaysToNext);
        Assert.Equal("transcription", track.NextKind);
        Assert.Equal("transcription", track.Steps[0].Kind);
        Assert.Equal("proDays", track.Steps[2].Kind);
    }

    [Fact]
    public void Track_with_every_rung_held_has_no_next()
    {
        var all = new HashSet<string> { "streak-7", "streak-14", "streak-30", "streak-60" };
        var track = PracticePrizeRules.Track(64, all, 1, false);
        Assert.All(track.Steps, s => Assert.Equal("earned", s.State));
        Assert.Null(track.DaysToNext);
        Assert.Null(track.NextKind);
        Assert.Equal(1, track.UnusedTranscriptions);
    }

    [Fact]
    public void Track_says_a_rung_already_reached_and_not_held_is_due_now()
    {
        var track = PracticePrizeRules.Track(9, None, 0, true);
        Assert.Equal(0, track.DaysToNext);
        Assert.Equal("transcription", track.NextKind);
        Assert.True(track.Waiting);
    }

    [Fact]
    public void Track_skips_a_rung_that_can_never_be_collected()
    {
        // A lifetime account: the Pro rungs are never its; the next it can collect is the second song.
        var track = PracticePrizeRules.Track(20, new HashSet<string> { "streak-7" }, 0, false,
            r => r.Kind != NoteFusion.Core.Enums.PracticePrizeKind.ProDays);
        Assert.Equal(new[] { "earned", "next", "ahead", "ahead" }, track.Steps.Select(s => s.State).ToArray());
        Assert.Equal(0, track.DaysToNext);
        Assert.Equal("transcription", track.NextKind);

        var after = PracticePrizeRules.Track(20, new HashSet<string> { "streak-7", "streak-14" }, 0, false,
            r => r.Kind != NoteFusion.Core.Enums.PracticePrizeKind.ProDays);
        Assert.Null(after.DaysToNext);
        Assert.Null(after.NextKind);
        Assert.DoesNotContain(after.Steps, s => s.State == "next");
    }

    [Fact]
    public void Track_for_an_account_that_collects_nothing_names_no_next()
    {
        var track = PracticePrizeRules.Track(40, None, 0, false, _ => false);
        Assert.Null(track.DaysToNext);
        Assert.Null(track.NextKind);
        Assert.All(track.Steps, s => Assert.Equal("ahead", s.State));
    }

    [Fact]
    public void Pro_prize_words_name_the_day_it_runs_to()
    {
        var rung = PracticePrizeRules.StreakLadder.Single(r => r.Key == "streak-30");
        var dto = PracticePrizeRules.Describe(rung, new DateTime(2026, 12, 25, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal("7 days of Pro are yours", dto.Title);
        Assert.Equal("30 days in a row. Pro until 25 Dec.", dto.Line);
        Assert.Equal("proDays", dto.Kind);
        Assert.Equal(7, dto.Amount);
    }

    [Fact]
    public void Transcription_prize_words()
    {
        var dto = PracticePrizeRules.Describe(PracticePrizeRules.StreakLadder[0], null);
        Assert.Equal("A free transcription is yours", dto.Title);
        Assert.Equal("7 days in a row. Use it on any song or recording.", dto.Line);
        Assert.Equal("transcription", dto.Kind);
    }

    [Fact]
    public void Grade_prize_words()
    {
        var dto = PracticePrizeRules.DescribeGrade("grade-3", "Grade 3");
        Assert.Equal("grade-3", dto.Key);
        Assert.Equal("A free transcription is yours", dto.Title);
        Assert.Equal("You finished Grade 3. Use it on any song or recording.", dto.Line);
        Assert.Equal("transcription", dto.Kind);
        Assert.Equal(1, dto.Amount);
    }
}
