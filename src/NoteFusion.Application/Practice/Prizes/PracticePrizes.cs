using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Auth.Services;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Practice.Dtos;
using NoteFusion.Application.Referrals;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Practice.Prizes;

/// <summary>
/// What a recorded take earned: the prizes granted now, and whether one is held back only until the email is verified.
/// </summary>
public sealed record PrizeOutcome(IReadOnlyList<PracticePrizeDto> Granted, bool Waiting)
{
    public static PrizeOutcome None { get; } = new(Array.Empty<PracticePrizeDto>(), false);
}

/// <summary>
/// What stands between an account and its prizes, read without writing anything (<see cref="PracticePrizes.EligibilityAsync"/>).
/// <c>Barred</c>: never any prize (the team's, a closed or suspended account, a throwaway inbox, a phone or browser
/// another account used). <c>TakenOnInbox</c>: keys another account on the same inbox already collected. <c>Lifetime</c>:
/// Pro days add nothing. <c>EmailVerified</c> false only holds a prize back: it waits until the email is verified.
/// </summary>
public sealed record PrizeEligibility(bool Barred, bool EmailVerified, IReadOnlySet<string> TakenOnInbox, bool Lifetime)
{
    public static PrizeEligibility Nobody { get; } = new(true, false, new HashSet<string>(StringComparer.Ordinal), false);

    /// <summary>Whether this key could ever be this account's (a verified email aside).</summary>
    public bool CanCollect(string key, PracticePrizeKind kind)
        => !Barred && !TakenOnInbox.Contains(key) && !(Lifetime && kind == PracticePrizeKind.ProDays);

    public bool CanCollect(PrizeRung rung) => CanCollect(rung.Key, rung.Kind);
}

/// <summary>
/// Grants the prizes a recorded take has earned (<see cref="PracticePrizeRules"/>), read from the server's own rows and
/// guarded as the invite reward is: never the team's, a closed or suspended account, a throwaway inbox, an account on a
/// phone or browser another account used, or a key another account on the same inbox already collected. An unverified
/// email holds a streak prize back ("waiting") until a take after it is verified; nothing is written until a prize is
/// granted. A prize is a <see cref="PracticePrize"/> row and, for Pro days, the invite reward's grant: never a ledger
/// entry or a payment row. The same checks (<see cref="EligibilityAsync"/>) decide what the track and the reminders name.
/// </summary>
public static class PracticePrizes
{
    private const string GradePrefix = "grade-";

    /// <summary>
    /// The read-only checks every prize is held to, for <paramref name="keys"/> (the inbox check reads only those).
    /// One place for the grant, the reward track and the reminders, so none names a prize the grant would refuse.
    /// </summary>
    public static async Task<PrizeEligibility> EligibilityAsync(
        IApplicationDbContext db, Guid userId, IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        var account = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.Role, u.IsInternal, u.IsActive, u.ClosedAtUtc, u.EmailVerified, u.Email, u.CanonicalEmail })
            .FirstOrDefaultAsync(ct);
        if (account is null || account.Role == UserRole.Admin || account.IsInternal || !account.IsActive
            || account.ClosedAtUtc is not null || DisposableEmailDomains.IsDisposable(account.Email))
            return PrizeEligibility.Nobody;

        // A key another account on this inbox (aliases folded) already collected is never this one's.
        var taken = new HashSet<string>(StringComparer.Ordinal);
        if (account.CanonicalEmail is { } inbox && keys.Count > 0)
        {
            var list = keys.ToList();
            taken.UnionWith(await db.PracticePrizes.AsNoTracking()
                .Where(p => p.UserId != userId && list.Contains(p.Key)
                            && db.Users.Any(u => u.Id == p.UserId && u.CanonicalEmail == inbox))
                .Select(p => p.Key)
                .Distinct()
                .ToListAsync(ct));
        }

        if (await ReferralChecks.SharesADeviceAsync(db, userId, ct))
            return PrizeEligibility.Nobody;

        var latest = await db.Subscriptions.AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderByDescending(s => s.CurrentPeriodEndUtc)
            .FirstOrDefaultAsync(ct);
        return new PrizeEligibility(false, account.EmailVerified, taken, latest?.IsLifetime == true);
    }

    /// <summary>
    /// The reward track as the account can collect it (<see cref="PracticePrizeRules.Track"/> under
    /// <see cref="EligibilityAsync"/>): a rung it can never collect is never next, and <c>Waiting</c> only when a streak
    /// prize is due and the unverified email is all that holds it back.
    /// </summary>
    public static async Task<PrizeTrackDto> TrackAsync(
        IApplicationDbContext db, Guid userId, int streak, int unusedTranscriptions, CancellationToken ct)
    {
        var held = (await db.PracticePrizes.AsNoTracking().Where(p => p.UserId == userId).Select(p => p.Key).ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);
        var open = PracticePrizeRules.StreakLadder.Where(r => !held.Contains(r.Key)).Select(r => r.Key).ToList();
        var eligibility = open.Count == 0 ? PrizeEligibility.Nobody : await EligibilityAsync(db, userId, open, ct);
        var waiting = !eligibility.EmailVerified
                      && PracticePrizeRules.DueForStreak(streak, held).Any(eligibility.CanCollect);
        return PracticePrizeRules.Track(streak, held, unusedTranscriptions, waiting, eligibility.CanCollect);
    }

    /// <summary>
    /// Grants every prize due for <paramref name="streak"/> and <paramref name="milestone"/> in one save of its own, after
    /// the take's own save. A save that loses a race (the unique (account, key) index: another take granted it a moment
    /// ago; a payment moving the subscription's concurrency token) lets go of what it added and grants nothing now: the
    /// take stands, and a prize still due comes with a later take. A save that fails any other way lets go the same and
    /// rethrows, for <see cref="PracticePrizeGrant"/> to log.
    /// </summary>
    public static async Task<PrizeOutcome> GrantAsync(
        IApplicationDbContext db, Guid userId, int streak, PathMilestone? milestone, DateTime utcNow, CancellationToken ct)
    {
        var held = await db.PracticePrizes.AsNoTracking()
            .Where(p => p.UserId == userId)
            .Select(p => new { p.Key, p.GrantedAtUtc })
            .ToListAsync(ct);
        var heldKeys = held.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);

        var rungs = PracticePrizeRules.DueForStreak(streak, heldKeys).ToList();
        var gradeKey = milestone is null ? null : PracticePrizeRules.GradeKey(milestone);
        if (gradeKey is not null
            && (heldKeys.Contains(gradeKey)
                || !PracticePrizeRules.GradeCapAllows(
                    held.Where(p => p.Key.StartsWith(GradePrefix, StringComparison.Ordinal)).Select(p => p.GrantedAtUtc), utcNow)))
            gradeKey = null;
        if (rungs.Count == 0 && gradeKey is null)
            return PrizeOutcome.None;

        var keys = rungs.Select(r => r.Key).ToList();
        if (gradeKey is not null)
            keys.Add(gradeKey);
        var eligibility = await EligibilityAsync(db, userId, keys, ct);
        rungs.RemoveAll(r => !eligibility.CanCollect(r));
        if (gradeKey is not null && !eligibility.CanCollect(gradeKey, PracticePrizeKind.Transcription))
            gradeKey = null;
        if (rungs.Count == 0 && gradeKey is null)
            return PrizeOutcome.None;

        // Only the email stands in the way: a streak prize waits (the streak still stands on a later take) and its key is
        // written once granted. A grade is reached once, so it is not promised.
        if (!eligibility.EmailVerified)
            return rungs.Count > 0 ? new PrizeOutcome(Array.Empty<PracticePrizeDto>(), true) : PrizeOutcome.None;

        Subscription? sub = null;
        var proRungs = rungs.Where(r => r.Kind == PracticePrizeKind.ProDays).ToList();
        if (proRungs.Count > 0)
        {
            var planId = await db.Plans.AsNoTracking()
                .Where(p => p.Code == ReferralRewards.ProGiftPlanCode)
                .Select(p => (Guid?)p.Id)
                .FirstOrDefaultAsync(ct);
            // No gift plan: the Pro days are left unwritten and come with a later take. A lifetime account: nothing.
            sub = planId is { } id
                ? await ReferralRewards.GrantProDaysAsync(db, userId, id, proRungs.Sum(r => r.Amount), utcNow, ct)
                : null;
            if (sub is null)
                rungs.RemoveAll(r => r.Kind == PracticePrizeKind.ProDays);
        }

        var rows = rungs.Select(r => PracticePrize.Grant(userId, r.Key, r.Kind, r.Amount, utcNow)).ToList();
        if (gradeKey is not null)
            rows.Add(PracticePrize.Grant(userId, gradeKey, PracticePrizeKind.Transcription, 1, utcNow));
        if (rows.Count == 0)
        {
            await LetGoAsync(db, rows, sub);
            return PrizeOutcome.None;
        }

        db.PracticePrizes.AddRange(rows);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Let go of what this call added or moved so the shared context stays usable for the rest of the request,
            // and no later save of it lands the Pro days without their prize row.
            await LetGoAsync(db, rows, sub);
            if (ex is DbUpdateException)
                return PrizeOutcome.None;
            throw;
        }

        var proUntil = sub?.CurrentPeriodEndUtc;
        var granted = rungs.Select(r => PracticePrizeRules.Describe(r, r.Kind == PracticePrizeKind.ProDays ? proUntil : null)).ToList();
        if (gradeKey is not null)
            granted.Add(PracticePrizeRules.DescribeGrade(gradeKey, milestone!.Unit.Grade.Label));
        return new PrizeOutcome(granted, false);
    }

    /// <summary>Detaches the rows this grant added and puts the subscription it moved back as stored (detached if it cannot be read).</summary>
    private static async Task LetGoAsync(IApplicationDbContext db, IEnumerable<PracticePrize> rows, Subscription? sub)
    {
        foreach (var row in rows)
            db.PracticePrizes.Entry(row).State = EntityState.Detached;
        if (sub is null)
            return;
        var entry = db.Subscriptions.Entry(sub);
        if (entry.State is EntityState.Added or EntityState.Detached)
        {
            entry.State = EntityState.Detached;
            return;
        }
        try
        {
            await entry.ReloadAsync(CancellationToken.None);
        }
        catch (Exception)
        {
            entry.State = EntityState.Detached;
        }
    }
}

/// <summary>
/// The grade handlers' guard around <see cref="PracticePrizes.GrantAsync"/>: a take's answer never fails because of a
/// prize, so anything but a cancellation is logged (the account's id only) and answered as no prize.
/// </summary>
public static class PracticePrizeGrant
{
    public static async Task<PrizeOutcome> TryAsync(
        IApplicationDbContext db, Guid userId, int streak, PathMilestone? milestone, DateTime utcNow,
        Microsoft.Extensions.Logging.ILogger? logger, CancellationToken ct)
    {
        try
        {
            return await PracticePrizes.GrantAsync(db, userId, streak, milestone, utcNow, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // What the failed grant left added or moved must not ride along on a later save of the same request (the
            // activity filter saves after the handler): no prize row, and no Pro days without one. The take's own save
            // came before the grant, so a pending prize or subscription change here can only be the grant's.
            foreach (var row in db.PracticePrizes.Local.ToList())
                if (db.PracticePrizes.Entry(row).State == EntityState.Added)
                    db.PracticePrizes.Entry(row).State = EntityState.Detached;
            foreach (var sub in db.Subscriptions.Local.ToList())
                if (db.Subscriptions.Entry(sub).State is EntityState.Added or EntityState.Modified)
                    db.Subscriptions.Entry(sub).State = EntityState.Detached;
            logger?.LogWarning("Practice prize grant failed for user {UserId}: {Type}", userId, ex.GetType().Name);
            return PrizeOutcome.None;
        }
    }
}
