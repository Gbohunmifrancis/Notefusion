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
/// Grants the prizes a recorded take has earned (<see cref="PracticePrizeRules"/>), read from the server's own rows and
/// guarded as the invite reward is: never the team's, a closed or suspended account, a throwaway inbox, an account on a
/// phone or browser another account used, or a key another account on the same inbox already collected. An unverified
/// email holds them back ("waiting") until a take after it is verified; nothing is written until a prize is granted.
/// A prize is a <see cref="PracticePrize"/> row and, for Pro days, the invite reward's grant: never a ledger entry or a
/// payment row.
/// </summary>
public static class PracticePrizes
{
    private const string GradePrefix = "grade-";

    /// <summary>
    /// Grants every prize due for <paramref name="streak"/> and <paramref name="milestone"/> in one save of its own, after
    /// the take's own save. A save that loses a race (the unique (account, key) index: another take granted it a moment
    /// ago; a payment moving the subscription's concurrency token) lets go of what it added and grants nothing now: the
    /// take stands, and a prize still due comes with a later take.
    /// </summary>
    public static async Task<PrizeOutcome> GrantAsync(
        IApplicationDbContext db, Guid userId, int streak, PathMilestone? milestone, DateTime utcNow, CancellationToken ct)
    {
        var account = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.Role, u.IsInternal, u.IsActive, u.ClosedAtUtc, u.EmailVerified, u.Email, u.CanonicalEmail })
            .FirstOrDefaultAsync(ct);
        if (account is null || account.Role == UserRole.Admin || account.IsInternal || !account.IsActive
            || account.ClosedAtUtc is not null)
            return PrizeOutcome.None;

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

        if (DisposableEmailDomains.IsDisposable(account.Email))
            return PrizeOutcome.None;

        // A key another account on this inbox (aliases folded) already collected is never this one's.
        if (account.CanonicalEmail is { } inbox)
        {
            var keys = rungs.Select(r => r.Key).ToList();
            if (gradeKey is not null)
                keys.Add(gradeKey);
            var taken = await db.PracticePrizes.AsNoTracking()
                .Where(p => p.UserId != userId && keys.Contains(p.Key)
                            && db.Users.Any(u => u.Id == p.UserId && u.CanonicalEmail == inbox))
                .Select(p => p.Key)
                .Distinct()
                .ToListAsync(ct);
            rungs.RemoveAll(r => taken.Contains(r.Key));
            if (gradeKey is not null && taken.Contains(gradeKey))
                gradeKey = null;
            if (rungs.Count == 0 && gradeKey is null)
                return PrizeOutcome.None;
        }

        if (await ReferralChecks.SharesADeviceAsync(db, userId, ct))
            return PrizeOutcome.None;

        // Only the email stands in the way: the prize waits, and the key is written once it is granted.
        if (!account.EmailVerified)
            return new PrizeOutcome(Array.Empty<PracticePrizeDto>(), true);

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
            return PrizeOutcome.None;

        db.PracticePrizes.AddRange(rows);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Let go of what this call added or moved so the shared context stays usable for the rest of the request.
            foreach (var row in rows)
                db.PracticePrizes.Entry(row).State = EntityState.Detached;
            if (sub is not null)
            {
                var entry = db.Subscriptions.Entry(sub);
                if (entry.State == EntityState.Added)
                    entry.State = EntityState.Detached;
                else
                    await entry.ReloadAsync(ct);
            }
            return PrizeOutcome.None;
        }

        var proUntil = sub?.CurrentPeriodEndUtc;
        var granted = rungs.Select(r => PracticePrizeRules.Describe(r, r.Kind == PracticePrizeKind.ProDays ? proUntil : null)).ToList();
        if (gradeKey is not null)
            granted.Add(PracticePrizeRules.DescribeGrade(gradeKey, milestone!.Unit.Grade.Label));
        return new PrizeOutcome(granted, false);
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
            // What the failed save left added must not ride along on a later save of the same request.
            foreach (var row in db.PracticePrizes.Local.ToList())
                if (db.PracticePrizes.Entry(row).State == EntityState.Added)
                    db.PracticePrizes.Entry(row).State = EntityState.Detached;
            logger?.LogWarning("Practice prize grant failed for user {UserId}: {Type}", userId, ex.GetType().Name);
            return PrizeOutcome.None;
        }
    }
}
