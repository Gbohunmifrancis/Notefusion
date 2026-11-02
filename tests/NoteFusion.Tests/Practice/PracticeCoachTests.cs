using NoteFusion.Application.Practice.Coach;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Practice;
using NoteFusion.Tests.Ai;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Practice;

/// <summary>Doh's tip: what the coach is told of a take, who may ask, and the tip's length.</summary>
public sealed class PracticeCoachTests
{
    private static readonly DateTime Now = new(2026, 10, 17, 18, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Singer = Guid.NewGuid();

    private static CoachTake Take(bool playful = true) => CoachTake.From(
        Singer, playful ? PracticeTrack.Playful : PracticeTrack.Focused, "Five notes down", "Doh is C",
        new GradeResultDto(62, 2, 1, 1, 1, -28.4, 0.1, -1, "Good.",
        [
            new GradeNoteDto(0, 67, 66.7, -31.2, "near"),
            new GradeNoteDto(1, 65, 65.0, 2, "hit"),
            new GradeNoteDto(2, 64, 62.0, -200, "wrong"),
            new GradeNoteDto(3, 62, 62, 1, "hit"),
            new GradeNoteDto(4, 60, null, null, "missed"),
            new GradeNoteDto(9, 60, null, null, "missed"),   // no such note: left out
        ]),
        [Note("s", 67), Note("f", 65), Note("m", 64), Note("r", 62), Note("d", 60, ",")]);

    private static NoteEventDto Note(string solfa, int midi, string mark = "") => new(midi, 0, 1, 1, solfa, mark, 1);

    [Fact]
    public void The_coach_is_told_the_take_as_numbers_inside_its_tags_and_nothing_else()
    {
        var text = GetPracticeTipCommandHandler.Question(Take());

        Assert.StartsWith("<take>\nTrack: Playful\nExercise: Five notes down\nDoh: Doh is C\nScore: 62\nOverall lean: -28 cents\n", text);
        Assert.Contains("Sung an octave down (that is fine)", text);
        Assert.Contains("1. s: near -31 cents\n2. f: hit +2 cents\n3. m: wrong -200 cents\n4. r: hit +1 cents\n5. d,: missed\n</take>", text);
        Assert.DoesNotContain("6.", text);
        Assert.Contains("Track: Focused", GetPracticeTipCommandHandler.Question(Take(playful: false)));
    }

    [Fact]
    public async Task Only_the_singer_may_ask_and_only_while_claude_is_set_up()
    {
        var takes = new InMemoryPracticeCoachTakes(new FixedClock(Now));
        var id = takes.Keep(Take());
        var claude = new FakeClaude("""{"tip":"Your m sat low. Lift it."}""");

        Assert.Equal("PRACTICE_TIP_GONE", (await Ask(takes, claude, id, Guid.NewGuid())).Error.Code);
        Assert.Equal("AI_OFF", (await Ask(takes, new FakeClaude("{}", ready: false), id, Singer)).Error.Code);
        Assert.Equal("PRACTICE_TIP_GONE", (await Ask(takes, claude, "nope", Singer)).Error.Code);
        Assert.Empty(claude.Asks);

        // A failed answer keeps the take, so a second tap can still have its tip.
        Assert.Equal("AI_FAILED", (await Ask(takes, new FakeClaude("not json"), id, Singer)).Error.Code);
        var tip = await Ask(takes, claude, id, Singer);
        Assert.Equal("Your m sat low. Lift it.", tip.Value.Tip);
        Assert.Equal("low", Assert.Single(claude.Asks).Effort);
        Assert.Contains("You are Doh", claude.Asks[0].System);
    }

    [Fact]
    public void A_take_is_kept_for_half_an_hour()
    {
        var clock = new FixedClock(Now);
        var takes = new InMemoryPracticeCoachTakes(clock);
        var id = takes.Keep(Take());

        clock.UtcNow = Now.AddMinutes(29);
        Assert.NotNull(takes.Find(id));
        clock.UtcNow = Now.AddMinutes(31);
        Assert.Null(takes.Find(id));
    }

    [Fact]
    public void A_long_tip_is_cut_at_its_last_whole_sentence_or_its_last_word()
    {
        var two = "Your m's sat a little flat, so lift them as if smiling on the note. " + new string('x', 10) + " " + new string('y', 160);
        Assert.Equal("Your m's sat a little flat, so lift them as if smiling on the note.", GetPracticeTipCommandHandler.Fit(two));
        var words = string.Join(' ', Enumerable.Repeat("lift", 60));
        var cut = GetPracticeTipCommandHandler.Fit(words);
        Assert.True(cut.Length <= GetPracticeTipCommandHandler.TipMaxLength + 1);
        Assert.EndsWith("lift…", cut);
        Assert.Equal("Short.", GetPracticeTipCommandHandler.Fit("Short."));
    }

    private static Task<NoteFusion.Shared.Results.Result<PracticeTipDto>> Ask(IPracticeCoachTakes takes, FakeClaude claude, string id, Guid caller)
        => new GetPracticeTipCommandHandler(takes, new StubCurrentUser(caller), claude).Handle(new GetPracticeTipCommand(id), default);
}
