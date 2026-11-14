using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Practice;

/// <summary>A rung of the ladder: its name and the XP it starts at.</summary>
public sealed record PracticeLevel(int Index, string Name, int MinXp);

/// <summary>
/// Every number practice is scored by, in one place: XP per take, the daily cap, the level ladder, the weekly goal,
/// the streak freeze, the hearts and the daily ceiling on marked takes. <see cref="PracticeMath"/> applies them; the tests pin them.
/// </summary>
/// <remarks>
/// Gamified practice, not transcription: nothing here is earned by transcribing, bought, or boosted. XP rewards a
/// take being marked at all (turning up is the habit), then singing it well.
/// </remarks>
public static class PracticeRules
{
    /// <summary>A drill marked, whatever the score.</summary>
    public const int DrillXp = 10;

    /// <summary>On top of <see cref="DrillXp"/> for a drill marked <see cref="GoodScore"/> or better.</summary>
    public const int DrillGoodBonus = 5;

    /// <summary>On top of both for a drill marked 100.</summary>
    public const int DrillPerfectBonus = 5;

    /// <summary>A part of a sheet sung back and marked, whatever the score.</summary>
    public const int PartXp = 15;

    /// <summary>On top of <see cref="PartXp"/> for a part marked <see cref="GoodScore"/> or better.</summary>
    public const int PartGoodBonus = 10;

    /// <summary>A quick game that counts (Which note?, Staff to solfa, Name that hymn), whatever the score: tapping is lighter work than singing.</summary>
    public const int GameXp = 5;

    /// <summary>On top of <see cref="GameXp"/> for a game scored <see cref="GoodScore"/> or better.</summary>
    public const int GameGoodBonus = 3;

    /// <summary>Quick games a local day that earn XP and count as practice; more are played for fun.</summary>
    public const int GamesPerDay = 6;

    public const int GoodScore = 80;
    public const int PerfectScore = 100;

    /// <summary>The most XP one local day can earn, so singing the same three notes all night levels nobody up.</summary>
    public const int DailyXpCap = 150;

    /// <summary>The day's chest: all three of the day's quests done (<see cref="DailyQuests"/>), on top of the cap.</summary>
    public const int QuestChestXp = 20;

    /// <summary>Practice days a week the goal ring asks for (Monday to Sunday).</summary>
    public const int WeeklyGoalDays = 5;

    /// <summary>
    /// Takes of the kinds that spend the allowance (<see cref="UsesDrillAllowance"/>) any account may have marked in one
    /// local day, free or Pro: a ceiling that guards the marking server, never shown as a game rule. Hearts are the free
    /// singer's rule now (<see cref="MaxHearts"/>). (It was 10 free and 20 Pro before hearts.) The daily XP cap still
    /// bounds levelling.
    /// </summary>
    public const int MarkedTakesPerDay = 40;

    // ── Hearts ──────────────────────────────────────────────────────────────
    // A free singer's hearts (PracticeHearts): replayed from the takes that spent one and the ads that gave one back,
    // never stored as a count.

    /// <summary>The most hearts a singer holds; a free account with no losses is full.</summary>
    public const int MaxHearts = 5;

    /// <summary>A marked take of an allowance kind under this spends a heart (the same as <see cref="StepBackScore"/>).</summary>
    public const int HeartLossBelow = StepBackScore;

    /// <summary>Hours for one heart to come back by itself, the clock starting when the count first dropped below full.</summary>
    public const int HeartRefillHours = 4;

    /// <summary>Rewarded ads for a heart in any 24 hours.</summary>
    public const int HeartAdsPerDay = 10;

    /// <summary>Rewarded ads that double a good take's XP in any 24 hours.</summary>
    public const int DoubleXpAdsPerDay = 5;

    /// <summary>Days after sign-up during which no take spends a heart.</summary>
    public const int FirstWeekDays = 7;

    /// <summary>Seconds of a drill take kept after its last note; the worker cuts the rest.</summary>
    public const double DrillTakeTailSeconds = 4;

    /// <summary>The ladder, Doh to Choir-ready. Names are the sol-fa degrees a singer climbs.</summary>
    public static readonly IReadOnlyList<PracticeLevel> Levels =
    [
        new(0, "Doh", 0),
        new(1, "Ray", 100),
        new(2, "Me", 250),
        new(3, "Fah", 500),
        new(4, "Soh", 900),
        new(5, "Lah", 1400),
        new(6, "Te", 2000),
        new(7, "Choir-ready", 3000),
    ];

    // ── Tracks ──────────────────────────────────────────────────────────────
    // A track (Core.Enums.PracticeTrack) chooses the path's drills and how a marked take is shown. Nothing above reads
    // it: XP, the cap, the ladder, streaks and badges are the same on both, so switching never loses progress.

    /// <summary>The most notes a Playful drill has (every drill has at least three).</summary>
    public const int PlayfulMaxNotes = 5;

    /// <summary>
    /// The highest grade (tier) Playful's path reaches: Grade 7's first chromatic steps, after low lah in the doh key.
    /// Playful never sings minor.
    /// </summary>
    public const int PlayfulTopTier = 6;

    /// <summary>The first grade (tier) whose chromatic notes Playful sings: none before it.</summary>
    public const int PlayfulChromaticTier = 6;

    /// <summary>Playful's units per grade: the first three, the gentlest (shorter, plainer rhythms).</summary>
    public const int PlayfulTopStep = 3;

    /// <summary>Beats a minute slower than the tier's own tempo for a Playful drill.</summary>
    public const int PlayfulTempoDrop = 12;

    /// <summary>Grades above the singer's level that Focused's path starts on, so a beginner who wants the work starts on scales.</summary>
    public const int FocusedTierLead = 2;

    // ── The path ────────────────────────────────────────────────────────────
    // Practice is an ordered path (PracticePath): grades → units → drills. Where a singer is on it is read off their
    // marked drills, in order, every time; nothing about it is stored or reported by a client.

    /// <summary>Drills to pass in each unit (no track and Focused).</summary>
    public const int DrillsPerUnit = 4;

    /// <summary>Drills to pass in each of Playful's units: shorter sessions.</summary>
    public const int PlayfulDrillsPerUnit = 3;

    /// <summary>A take marked this or more passes the drill and moves the singer on (the same as <see cref="GoodScore"/>).</summary>
    public const int PassScore = GoodScore;

    /// <summary>A pass this good counts towards skipping ahead.</summary>
    public const int SkipAheadScore = 90;

    /// <summary>Passes of <see cref="SkipAheadScore"/> or more in a row (the same day) that skip the next drill of the unit.</summary>
    public const int SkipAheadRun = 2;

    /// <summary>A take marked under this counts towards stepping back.</summary>
    public const int StepBackScore = 50;

    /// <summary>Takes under <see cref="StepBackScore"/> in a row (the same day) that step back to the unit's previous drill.</summary>
    public const int StepBackRun = 2;

    /// <summary>
    /// Takes under <see cref="PassScore"/> at one drill before an easier variant is offered: the first miss brings the
    /// same drill back once.
    /// </summary>
    public const int RetriesBeforeEasier = 1;

    /// <summary>Beats a minute each unit of a grade is quicker than the one before.</summary>
    public const int TempoPerStep = 2;

    /// <summary>
    /// The shortest note any drill has, at its tempo: the worker judges a note on the pitch sung while it was due, less
    /// its attack and release, and below this that is too few pitch frames to judge fairly (no semiquavers).
    /// </summary>
    public const double ShortestNoteSeconds = 0.3;

    /// <summary>XP for one marked take before the daily cap. A practice mode's take earns as a drill does.</summary>
    public static int BaseXp(PracticeKind kind, int score) => kind switch
    {
        PracticeKind.Part => PartXp + (score >= GoodScore ? PartGoodBonus : 0),
        PracticeKind.Game => GameXp + (score >= GoodScore ? GameGoodBonus : 0),
        _ when UsesDrillAllowance(kind) => DrillXp
            + (score >= GoodScore ? DrillGoodBonus : 0)
            + (score >= PerfectScore ? DrillPerfectBonus : 0),
        _ => 0
    };

    /// <summary>
    /// The XP a double-XP ad would add to this take (its <see cref="BaseXp"/> again, on top of the day's cap): only for a
    /// kind that spends the drill allowance marked <see cref="PassScore"/> or more, else null. What the phone's "Watch an
    /// ad · double +N XP" names; never the take's <c>XpGained</c>, which the day's cap holds and the quest chest adds to.
    /// </summary>
    public static int? DoubleXpFor(PracticeKind kind, int score)
        => UsesDrillAllowance(kind) && score >= PassScore ? BaseXp(kind, score) : null;

    /// <summary>
    /// Whether a take of this kind spends one of the day's marked drills: a drill and every practice mode's take (a
    /// pitch-match set or a run is one take, so one); a part sung back (Pro) does not.
    /// </summary>
    public static bool UsesDrillAllowance(PracticeKind kind) => kind is PracticeKind.Drill
        or PracticeKind.PitchMatch or PracticeKind.Interval or PracticeKind.Harmony or PracticeKind.Run or PracticeKind.Rhythm
        or PracticeKind.Scale;

    /// <summary>The kinds that spend the day's marked drills, for a database count (<see cref="UsesDrillAllowance"/>).</summary>
    public static readonly PracticeKind[] DrillAllowanceKinds =
        Enum.GetValues<PracticeKind>().Where(UsesDrillAllowance).ToArray();
}
