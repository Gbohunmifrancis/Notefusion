using System.Globalization;
using NoteFusion.Application.Practice.Dtos;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Practice.Prizes;

/// <summary>One rung of the streak ladder: its key, the streak day it falls due on, and what it gives.</summary>
public sealed record PrizeRung(string Key, int Day, PracticePrizeKind Kind, int Amount);

/// <summary>
/// The prizes for practising: what a streak or a finished grade has earned, the grade cap, the reward track and the
/// words. Pure; the grant itself (eligibility, rows, Pro days) lives elsewhere.
/// </summary>
public static class PracticePrizeRules
{
    public const int GradeCapDays = 30;
    public const int ProDays = 7;

    public static readonly IReadOnlyList<PrizeRung> StreakLadder = new[]
    {
        new PrizeRung("streak-7", 7, PracticePrizeKind.Transcription, 1),
        new PrizeRung("streak-14", 14, PracticePrizeKind.Transcription, 1),
        new PrizeRung("streak-30", 30, PracticePrizeKind.ProDays, ProDays),
        new PrizeRung("streak-60", 60, PracticePrizeKind.ProDays, ProDays),
    };

    /// <summary>Every rung the streak has reached and the account does not hold, in ladder order.</summary>
    public static IReadOnlyList<PrizeRung> DueForStreak(int streak, IReadOnlySet<string> held)
        => StreakLadder.Where(r => r.Day <= streak && !held.Contains(r.Key)).ToList();

    /// <summary>The prize key of a finished grade; null for a unit or a Mastery tier.</summary>
    public static string? GradeKey(PathMilestone milestone)
        => milestone.Kind == MilestoneKind.Grade && !MasteryCatalogue.IsMastery(milestone.Unit.Tier)
            ? "grade-" + milestone.Unit.Tier
            : null;

    /// <summary>At most one grade prize in any 30 days.</summary>
    public static bool GradeCapAllows(IEnumerable<DateTime> gradePrizesGrantedUtc, DateTime utcNow)
    {
        var since = utcNow.AddDays(-GradeCapDays);
        return !gradePrizesGrantedUtc.Any(g => g > since);
    }

    /// <summary>
    /// The reward track: held rungs earned, the first rung the account can still collect next, the rest ahead. A rung
    /// <paramref name="canCollect"/> says is never this account's (the team's, a shared phone, an inbox where another
    /// account holds it, Pro days for a lifetime account) is never next, so nobody is told a prize they cannot have is
    /// coming. <c>DaysToNext</c> is 0 for a rung already reached and not yet collected: the next take collects it.
    /// </summary>
    public static PrizeTrackDto Track(
        int streak, IReadOnlySet<string> held, int unusedTranscriptions, bool waiting, Func<PrizeRung, bool>? canCollect = null)
    {
        var steps = new List<PrizeStepDto>();
        PrizeRung? next = null;
        foreach (var rung in StreakLadder)
        {
            string state;
            if (held.Contains(rung.Key)) state = "earned";
            else if (next is null && (canCollect?.Invoke(rung) ?? true)) { next = rung; state = "next"; }
            else state = "ahead";
            steps.Add(new PrizeStepDto(rung.Key, rung.Day, Wire(rung.Kind), rung.Amount, state));
        }

        return new PrizeTrackDto(
            steps,
            next is null ? null : Math.Max(0, next.Day - streak),
            next is null ? null : Wire(next.Kind),
            unusedTranscriptions,
            waiting);
    }

    public static PracticePrizeDto Describe(PrizeRung rung, DateTime? proUntilUtc)
    {
        if (rung.Kind == PracticePrizeKind.ProDays)
        {
            var until = proUntilUtc?.ToString("d MMM", CultureInfo.InvariantCulture);
            return new PracticePrizeDto(rung.Key, Wire(rung.Kind), rung.Amount,
                "7 days of Pro are yours", $"{rung.Day} days in a row. Pro until {until}.", proUntilUtc);
        }

        return new PracticePrizeDto(rung.Key, Wire(rung.Kind), rung.Amount,
            "A free transcription is yours", $"{rung.Day} days in a row. Use it on any song or recording.", null);
    }

    public static PracticePrizeDto DescribeGrade(string key, string gradeLabel)
        => new(key, Wire(PracticePrizeKind.Transcription), 1,
            "A free transcription is yours", $"You finished {gradeLabel}. Use it on any song or recording.", null);

    private static string Wire(PracticePrizeKind kind) => kind == PracticePrizeKind.ProDays ? "proDays" : "transcription";
}
