using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Assistant;

/// <summary>
/// One account's Notes credits as of now: the allowance (Pro's month, or a free account's once-ever taste), the bought
/// packs, and what the UTC day has used. Every "used" counts what answered turns were charged and what queued or running
/// ones hold; a failed turn counts nothing.
/// </summary>
/// <param name="Pro">Pro now, by its own subscription or a choir (<see cref="ProStatus"/>): the allowance is the month's.</param>
/// <param name="Allowance"><see cref="AssistantSettings.ProMonthly"/> for Pro, else <see cref="AssistantSettings.FreeOnce"/>.</param>
/// <param name="Bought">Bought credits still counted: every pack's, less what a refund took back unspent.</param>
/// <param name="BoughtTotal">
/// Every pack bought less every pack refunded, at <see cref="AssistantSettings.PackCredits"/> each: what has been bought, spent or
/// not, so a client can tell a new pack has landed (unlike <paramref name="Bought"/>, which keeps a refunded pack's spent part).
/// </param>
/// <param name="ResetsAtUtc">The first of next month (UTC) for Pro; null for a free account, whose credits never come back.</param>
public sealed record AssistantBalance(
    bool Pro, int Allowance, int AllowanceUsed, int Bought, int BoughtUsed, int BoughtTotal, int UsedToday, DateTime? ResetsAtUtc)
{
    public int AllowanceLeft => Math.Max(0, Allowance - AllowanceUsed);

    public int BoughtLeft => Math.Max(0, Bought - BoughtUsed);

    /// <summary>Credits left in every pool, whatever the day's ceiling allows.</summary>
    public int Remaining => AllowanceLeft + BoughtLeft;

    /// <summary>What the day's ceiling still lets this account spend today (UTC).</summary>
    public int DailyLeft(AssistantSettings s) => Math.Max(0, s.DailyCeiling - UsedToday);

    /// <summary>
    /// The one pool a turn costing <paramref name="credits"/> is held from: the allowance's (<c>Pro</c> or <c>Free</c>)
    /// while it covers the whole turn, else the bought credits when they do; a turn is never split across pools. Null when
    /// neither covers it, or when it would pass the day's ceiling (the send refuses that as <see cref="AssistantErrors.DailyLimit"/>
    /// before it asks for a pool).
    /// </summary>
    public AssistantCreditPool? PoolFor(int credits, AssistantSettings s)
    {
        if (credits > DailyLeft(s))
            return null;
        if (AllowanceLeft >= credits)
            return Pro ? AssistantCreditPool.Pro : AssistantCreditPool.Free;
        if (BoughtLeft >= credits)
            return AssistantCreditPool.Bought;
        return null;
    }
}

/// <summary>
/// Notes' credits, counted from the turn rows and the ledger rather than kept in a column, so the count cannot drift from
/// what happened (as <see cref="TrialUsage"/> counts transcriptions).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Pro: turns held from the <c>Pro</c> pool in the calendar month (UTC). Free credits spent before Pro do not count against it.</item>
/// <item>Free: turns held from the <c>Free</c> pool, ever, on this account, every account on its inbox
/// (<see cref="TrialUsage.MailboxAccountsAsync"/>) and, when one is named, the device under any account.</item>
/// <item>Bought: one <see cref="AssistantSettings.PackCredits"/> pack per <see cref="LedgerEntryReason.AssistantCredits"/> ledger
/// credit, per account; a refund takes back only what was unspent when it came (<see cref="BoughtAsync"/>).</item>
/// <item>Today: every pool, this account, the UTC day.</item>
/// </list>
/// </remarks>
public static class AssistantCredits
{
    /// <summary>What a turn holds when it is queued: a message (or a page) plus a possible lookup. Charged from what it did.</summary>
    public static int HoldFor(bool hasPage, AssistantSettings s)
        => (hasPage ? s.PageCredits : s.MessageCredits) + s.LookupCredits;

    public static async Task<AssistantBalance> ReadAsync(
        IApplicationDbContext db, IDateTimeProvider clock, AssistantSettings s, Guid userId, string? deviceFingerprint,
        CancellationToken ct)
    {
        var now = clock.UtcNow;
        var pro = (await ProStatus.ReadAsync(db, clock, userId, ct)).IsPro;

        int allowance, allowanceUsed;
        DateTime? resetsAtUtc;
        if (pro)
        {
            var month = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            var next = month.AddMonths(1);
            allowance = s.ProMonthly;
            allowanceUsed = await SumAsync(db.AssistantTurns.Where(
                t => t.UserId == userId && t.Pool == AssistantCreditPool.Pro && t.CreatedAtUtc >= month && t.CreatedAtUtc < next), ct);
            resetsAtUtc = next;
        }
        else
        {
            var accounts = await TrialUsage.MailboxAccountsAsync(db, userId, ct);
            var free = db.AssistantTurns.Where(t => t.Pool == AssistantCreditPool.Free);
            free = deviceFingerprint is null
                ? free.Where(t => accounts.Contains(t.UserId))
                : free.Where(t => accounts.Contains(t.UserId) || t.DeviceFingerprint == deviceFingerprint);
            allowance = s.FreeOnce;
            allowanceUsed = await SumAsync(free, ct);
            resetsAtUtc = null;
        }

        var (bought, boughtUsed, boughtTotal) = await BoughtAsync(db, s, userId, ct);

        var day = now.Date;
        var usedToday = await SumAsync(db.AssistantTurns.Where(
            t => t.UserId == userId && t.CreatedAtUtc >= day && t.CreatedAtUtc < day.AddDays(1)), ct);

        return new AssistantBalance(pro, allowance, allowanceUsed, bought, boughtUsed, boughtTotal, usedToday, resetsAtUtc);
    }

    /// <summary>What answered turns were charged plus what queued or running ones hold; failed ones are charged nothing.</summary>
    private static Task<int> SumAsync(IQueryable<AssistantTurn> turns, CancellationToken ct)
        => turns
            .Where(t => t.Status != AssistantTurnStatus.Failed)
            .SumAsync(t => t.Status == AssistantTurnStatus.Answered ? t.CreditsCharged : t.CreditsHeld, ct);

    /// <summary>
    /// The account's bought credits and what its <c>Bought</c> turns used of them. Refunds are paired with packs as
    /// <see cref="TrialUsage.CountBoughtAsync"/> pairs them with bought transcriptions: a <see cref="LedgerEntryReason.Refund"/>
    /// debit counts only against a pack's own payment, and replayed in order with the spends it takes back up to a pack of
    /// what was still unspent, so credits already spent stay spent and a later pack is never spent on them. <c>Total</c> is the
    /// packs bought less those refunded, whatever was spent of them.
    /// </summary>
    private static async Task<(int Bought, int Used, int Total)> BoughtAsync(
        IApplicationDbContext db, AssistantSettings s, Guid userId, CancellationToken ct)
    {
        var entries = await db.LedgerEntries
            .Where(e => e.UserId == userId
                        && ((e.Reason == LedgerEntryReason.AssistantCredits && e.Direction == LedgerDirection.Credit)
                            || (e.Reason == LedgerEntryReason.Refund && e.Direction == LedgerDirection.Debit)))
            .Select(e => new { e.PaymentTransactionId, e.Direction, e.CreatedAtUtc })
            .ToListAsync(ct);
        var packs = entries.Where(e => e.Direction == LedgerDirection.Credit).ToList();
        if (packs.Count == 0)
            return (0, 0, 0);

        var spends = await db.AssistantTurns
            .Where(t => t.UserId == userId && t.Pool == AssistantCreditPool.Bought && t.Status != AssistantTurnStatus.Failed)
            .Select(t => new
            {
                t.CreatedAtUtc,
                Credits = t.Status == AssistantTurnStatus.Answered ? t.CreditsCharged : t.CreditsHeld,
            })
            .ToListAsync(ct);
        var used = spends.Sum(x => x.Credits);

        var paid = packs.Select(e => e.PaymentTransactionId).ToHashSet();
        var refunds = entries
            .Where(e => e.Direction == LedgerDirection.Debit && paid.Contains(e.PaymentTransactionId))
            .Select(e => e.CreatedAtUtc)
            .ToList();
        var bought = packs.Count * s.PackCredits;
        var total = (packs.Count - refunds.Count) * s.PackCredits; // one refund a payment (the ledger's unique index)
        if (refunds.Count == 0)
            return (bought, used, total);

        const int Purchase = 0, Spend = 1, Refund = 2; // the order at one instant
        var replay = packs.Select(e => (At: e.CreatedAtUtc, Kind: Purchase, Credits: s.PackCredits))
            .Concat(spends.Select(x => (At: x.CreatedAtUtc, Kind: Spend, x.Credits)))
            .Concat(refunds.Select(at => (At: at, Kind: Refund, Credits: s.PackCredits)))
            .OrderBy(e => e.At)
            .ThenBy(e => e.Kind);
        int unspent = 0, takenBack = 0;
        foreach (var (_, kind, credits) in replay)
        {
            if (kind == Purchase)
                unspent += credits;
            else if (kind == Spend)
                unspent -= credits;
            else
            {
                var back = Math.Clamp(unspent, 0, credits);
                unspent -= back;
                takenBack += back;
            }
        }
        return (bought - takenBack, used, total);
    }
}
