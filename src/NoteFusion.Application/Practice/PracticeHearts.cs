using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Practice.Dtos;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Practice;

/// <summary>
/// A free singer's hearts, read off rows and never stored as a count: the takes that spent one
/// (<see cref="Core.Entities.PracticeSession.HeartSpent"/>) and the rewarded ads that gave one back
/// (<see cref="Core.Entities.RewardedAdGrant"/>, target <see cref="HeartsTarget"/>), replayed in time order from full.
/// </summary>
/// <remarks>
/// The rules (numbers in <see cref="PracticeRules"/>): five at most; a take of an allowance kind marked under 50 spends
/// one, never on Pro and never in the account's first week (<see cref="Costs"/>); one comes back every four hours, the
/// clock starting when the count first drops below full and not restarting on further losses, each return starting the
/// next four hours, stopping at full; an ad's heart never moves that clock and never lifts the count past five.
/// </remarks>
public static class PracticeHearts
{
    /// <summary>A rewarded ad watched for a heart names this as its target.</summary>
    public const string HeartsTarget = "hearts";

    /// <summary>A rewarded ad watched to double a take's XP names <c>xp:{sessionId}</c>.</summary>
    public const string DoubleXpTargetPrefix = "xp:";

    private static readonly TimeSpan Refill = TimeSpan.FromHours(PracticeRules.HeartRefillHours);
    private static readonly TimeSpan Day = TimeSpan.FromHours(24);

    /// <summary>The hearts as of <paramref name="nowUtc"/>, from the losses and the granted heart ads up to then.</summary>
    public static HeartsDto Read(
        IReadOnlyList<DateTime> lossesUtc,
        IReadOnlyList<DateTime> heartAdsUtc,
        int doubleXpAdsLast24h,
        DateTime nowUtc,
        bool unlimited,
        DateTime accountCreatedUtc)
    {
        const int max = PracticeRules.MaxHearts;
        var firstWeekEnds = accountCreatedUtc.AddDays(PracticeRules.FirstWeekDays);
        var firstWeekUntil = nowUtc < firstWeekEnds ? firstWeekEnds : (DateTime?)null;
        var heartAdsLeft = Math.Max(0, PracticeRules.HeartAdsPerDay - heartAdsUtc.Count(t => t > nowUtc - Day && t <= nowUtc));
        var doubleXpAdsLeft = Math.Max(0, PracticeRules.DoubleXpAdsPerDay - doubleXpAdsLast24h);

        if (unlimited)
            return new HeartsDto(max, max, null, true, heartAdsLeft, doubleXpAdsLeft, firstWeekUntil);

        // A loss before an ad at the same moment: the ad was watched for the heart that take spent.
        var events = lossesUtc.Where(t => t <= nowUtc).Select(t => (At: t, Change: -1))
            .Concat(heartAdsUtc.Where(t => t <= nowUtc).Select(t => (At: t, Change: +1)))
            .OrderBy(e => e.At).ThenBy(e => e.Change);

        var hearts = max;
        DateTime? clock = null; // when the period running towards the next heart began; null while full

        void ReturnUntil(DateTime at)
        {
            while (clock is { } started && started + Refill <= at)
            {
                hearts++;
                clock = hearts >= max ? null : started + Refill;
            }
        }

        foreach (var (at, change) in events)
        {
            ReturnUntil(at);
            if (change < 0)
            {
                if (hearts == max)
                    clock = at;
                hearts = Math.Max(0, hearts - 1);
            }
            else
            {
                hearts = Math.Min(max, hearts + 1);
                if (hearts == max)
                    clock = null;
            }
        }
        ReturnUntil(nowUtc);

        return new HeartsDto(hearts, max, clock + Refill, false, heartAdsLeft, doubleXpAdsLeft, firstWeekUntil);
    }

    /// <summary>
    /// Whether a take marked <paramref name="score"/> spends a heart: an allowance kind (<see cref="PracticeRules.UsesDrillAllowance"/>),
    /// under <see cref="PracticeRules.HeartLossBelow"/>, on a free account, and <see cref="PracticeRules.FirstWeekDays"/> or
    /// more after sign-up.
    /// </summary>
    public static bool Costs(PracticeKind kind, int score, bool pro, DateTime takeUtc, DateTime accountCreatedUtc)
        => PracticeRules.UsesDrillAllowance(kind)
           && score < PracticeRules.HeartLossBelow
           && !pro
           && takeUtc >= accountCreatedUtc.AddDays(PracticeRules.FirstWeekDays);

    /// <summary>
    /// Whether a marked take of an allowance kind is refused: none left, on a free account past its first week (a first
    /// week's or Pro's hearts never run out).
    /// </summary>
    public static bool Refuses(HeartsDto hearts)
        => hearts is { Hearts: <= 0, Unlimited: false, FirstWeekUntilUtc: null };

    /// <summary>What decides an account's hearts besides its rows: Pro now (its own or a choir seat, <see cref="ProStatus"/>) and when it was made.</summary>
    public static async Task<(bool Pro, DateTime CreatedUtc)> AccountAsync(
        IApplicationDbContext db, IDateTimeProvider clock, Guid userId, CancellationToken ct)
    {
        var created = await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.CreatedAt).FirstOrDefaultAsync(ct);
        return (await ProStatus.IsProAsync(db, clock, userId, ct), created);
    }

    /// <summary>An account's hearts as of <paramref name="nowUtc"/>, read from its rows (Pro is unlimited).</summary>
    public static async Task<HeartsDto> ReadAsync(
        IApplicationDbContext db, Guid userId, bool pro, DateTime accountCreatedUtc, DateTime nowUtc, CancellationToken ct)
    {
        var losses = await db.PracticeSessions.AsNoTracking()
            .Where(s => s.UserId == userId && s.HeartSpent)
            .Select(s => s.CreatedAtUtc)
            .ToListAsync(ct);
        var heartAds = await db.RewardedAdGrants.AsNoTracking()
            .Where(g => g.UserId == userId && g.Granted && g.Target == HeartsTarget)
            .Select(g => g.CreatedAtUtc)
            .ToListAsync(ct);
        var since = nowUtc - Day;
        var doubleXpAds = await db.RewardedAdGrants.AsNoTracking()
            .CountAsync(g => g.UserId == userId && g.Granted && g.Target.StartsWith(DoubleXpTargetPrefix)
                             && g.CreatedAtUtc > since && g.CreatedAtUtc <= nowUtc, ct);

        return Read(losses, heartAds, doubleXpAds, nowUtc, pro, accountCreatedUtc);
    }
}
