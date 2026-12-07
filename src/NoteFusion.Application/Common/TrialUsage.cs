using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;
using NoteFusion.Core.ValueObjects;

namespace NoteFusion.Application.Common;

/// <summary>
/// How much of this week's allowance <see cref="FreeTier.TrialGenerationsFor"/> grants is already gone. One
/// query in one place, for the same reason <see cref="FreeTier"/> resolves the ceiling and the week in one
/// place: the submit gate and the count the app displays must never disagree, and two copies of a predicate
/// this fiddly would eventually drift.
/// </summary>
/// <remarks>
/// <para>
/// The free ones are hums and recordings only: plain uploads (<see cref="TranscriptionJobKind.Upload"/>) not
/// paid for with a bought transcription, submitted in the current free week (<see cref="FreeTier.WeekStart"/>).
/// A job counts in the week it was submitted, the week whose gate let it through.
/// </para>
/// <para>
/// The allowance is spent per account <em>and</em> per device. Per account alone was avoidable in four
/// taps — sign out, add another Google account, five more free generations — and the device is the only
/// signal that survives that, since both accounts share an address and a country.
/// </para>
/// <para>
/// And per inbox: every account whose address delivers to the same mailbox (<see cref="MailboxAccountsAsync"/>)
/// shares one free pool, since <c>you+1@gmail.com</c> and a private window was otherwise a fresh three.
/// </para>
/// <para>
/// Counted from the job rows rather than kept in a column, because a derived count cannot drift from the
/// ledger it is derived from. Jobs are stamped with the device at submit and charged at poll, so this
/// counts what a device actually generated, never what an account merely asked for.
/// </para>
/// </remarks>
public static class TrialUsage
{
    /// <summary>
    /// Free generations this week charged to <paramref name="userId"/> or any account on its inbox
    /// (<see cref="MailboxAccountsAsync"/>), or to <paramref name="deviceFingerprint"/> under any account,
    /// plus the free transcriptions still running on any of them. One predicate, so a job that matches two
    /// ways (the same alias on the same phone) is counted once. Transcriptions paid
    /// for with a bought one (<see cref="Core.Entities.TranscriptionJob.PaidByCredit"/>) are not free ones
    /// and are counted per account by <see cref="CountBoughtSpentAsync"/> instead.
    /// </summary>
    /// <param name="deviceFingerprint">
    /// The caller's device, or null when the client sent none. Null counts the account and its inbox only:
    /// what such an install is shown. The submits never let a free one through on that count, since without a
    /// handset every new account on the phone would get a fresh three (<c>TRANS_DEVICE_REQUIRED</c>, unless a
    /// bought one pays).
    /// </param>
    /// <remarks>
    /// A running job is held against the allowance until it settles: it is charged only when it finishes,
    /// so counting finished jobs alone let an account with one left start any number at once and have
    /// every one pass the gate. A job that fails settles uncharged and frees its place, and so does one the
    /// sweep finds lost; one never settled at all stops counting after <see cref="HeldFor"/>. Held on the
    /// handset as well as the account, like the charged ones: otherwise a second account on the phone could
    /// start while the first one's last free transcription was still running.
    /// </remarks>
    /// <param name="accounts">
    /// <see cref="MailboxAccountsAsync"/> for <paramref name="userId"/> when the caller has already read it, so one
    /// request asks once; null reads it here.
    /// </param>
    public static async Task<int> CountUsedAsync(
        IApplicationDbContext db, Guid userId, string? deviceFingerprint, DateTime utcNow, CancellationToken ct = default,
        IReadOnlyCollection<Guid>? accounts = null)
    {
        // Successful generations, not saved rows. Counting Transcriptions meant deleting one handed the
        // free slot back, so the limit was avoidable by anyone who noticed.
        // This week's only: the free ones come back every Friday evening (FreeTier.WeekStart).
        var week = FreeTier.WeekStart(utcNow);
        var spent = db.TranscriptionJobs.Where(
            j => j.Kind == TranscriptionJobKind.Upload
                 && j.TrialConsumedAtUtc != null
                 && !j.PaidByCredit
                 && !j.IsTrial // the trial is its own pool (FreeTrial)
                 && j.CreatedAtUtc >= week);
        accounts ??= await MailboxAccountsAsync(db, userId, ct);
        var charged = deviceFingerprint is null
            ? await spent.CountAsync(j => accounts.Contains(j.UserId), ct)
            : await spent.CountAsync(j => accounts.Contains(j.UserId) || j.DeviceFingerprint == deviceFingerprint, ct);

        var since = utcNow - HeldFor > week ? utcNow - HeldFor : week;
        var open = db.TranscriptionJobs.Where(
            j => j.Kind == TranscriptionJobKind.Upload
                 && !j.PaidByCredit
                 && !j.IsTrial
                 && j.SettledAtUtc == null
                 && j.TrialConsumedAtUtc == null
                 && j.CreatedAtUtc >= since);
        var running = deviceFingerprint is null
            ? await open.CountAsync(j => accounts.Contains(j.UserId), ct)
            : await open.CountAsync(j => accounts.Contains(j.UserId) || j.DeviceFingerprint == deviceFingerprint, ct);

        // The free preview made before signing up is the week's free one (never the trial, FreeTrial.CountUsedAsync): one
        // that came out this week, claimed by one of these accounts or made on this device. So a newcomer has the preview
        // and the trial now, and the next free one on Friday, never three at once.
        var previews = db.PreviewJobs.Where(p => p.Succeeded && p.CreatedAtUtc >= week);
        var preview = deviceFingerprint is null
            ? await previews.AnyAsync(p => p.ClaimedByUserId != null && accounts.Contains(p.ClaimedByUserId.Value), ct)
            : await previews.AnyAsync(
                p => (p.ClaimedByUserId != null && accounts.Contains(p.ClaimedByUserId.Value)) || p.DeviceFingerprint == deviceFingerprint, ct);

        return charged + running + (preview ? 1 : 0);
    }

    /// <summary>
    /// The inbox <paramref name="userId"/>'s address delivers to (<see cref="Mailbox.Canonical"/>), or null
    /// for an account that does not exist. Worked out from the address rather than read from the column,
    /// so a row the startup backfill has not reached yet still finds the accounts that have one.
    /// </summary>
    public static async Task<string?> MailboxOfAsync(IApplicationDbContext db, Guid userId, CancellationToken ct = default)
    {
        var email = await db.Users.Where(u => u.Id == userId).Select(u => u.Email).FirstOrDefaultAsync(ct);
        return email is null ? null : Mailbox.Canonical(email);
    }

    /// <summary>
    /// <paramref name="userId"/> and every other account on the same inbox (<see cref="Core.Entities.User.CanonicalEmail"/>):
    /// the accounts whose free transcriptions are one pool, the way every account on a handset shares one.
    /// <c>you+2@gmail.com</c> passes verification through the same inbox as <c>you@gmail.com</c>, so a new
    /// alias is not a new allowance. Always holds <paramref name="userId"/> itself.
    /// </summary>
    public static async Task<List<Guid>> MailboxAccountsAsync(IApplicationDbContext db, Guid userId, CancellationToken ct = default)
    {
        var mailbox = await MailboxOfAsync(db, userId, ct);
        if (mailbox is null)
            return [userId];

        var ids = await db.Users
            .Where(u => u.Id != userId && u.CanonicalEmail == mailbox)
            .Select(u => u.Id)
            .ToListAsync(ct);
        ids.Add(userId);
        return ids;
    }

    /// <summary>
    /// How long a job may go without an answer from the worker before the sweep closes it as lost
    /// (<c>NotifyTranscriptionReadyCommand.GiveUpAfter</c>). Not how long a job is held: one the worker says
    /// is still queued or running is waited for, and held, up to <see cref="HeldFor"/>.
    /// </summary>
    public static readonly TimeSpan RunningFor = TimeSpan.FromMinutes(30);

    /// <summary>
    /// The longest an unsettled job holds its place in an allowance, and the longest the sweep waits for one
    /// the worker still reports as queued or running (<c>NotifyTranscriptionReadyCommand.GiveUpOnRunningAfter</c>).
    /// Hours, not minutes: the worker runs one job at a time and queues up to fifty, so on a busy evening a
    /// normal-lane job waits well past half an hour. Holding it for only that long let the account start
    /// another, and both were charged when they finished. A job the worker has lost is settled by the sweep
    /// long before this (at once on a 404, after <see cref="RunningFor"/> without an answer).
    /// </summary>
    public static readonly TimeSpan HeldFor = TimeSpan.FromHours(4);

    /// <summary>What is left of the allowance, bought transcriptions included, floored at zero.</summary>
    /// <param name="country">The account's country, passed to <see cref="FreeTier.TrialGenerationsFor"/>.</param>
    public static async Task<int> CountRemainingAsync(
        IApplicationDbContext db, Guid userId, string? deviceFingerprint, string? country, DateTime utcNow,
        CancellationToken ct = default)
        => (await ReadAsync(db, userId, deviceFingerprint, country, utcNow, ct)).Remaining;

    /// <summary>
    /// Transcriptions <paramref name="userId"/> has bought, ever: one per fulfilled one-song payment, counted
    /// from the ledger (<see cref="LedgerEntryReason.TranscriptionPurchase"/>) so a payment fulfilled twice
    /// over — a webhook and the sweep — cannot grant two. Per account, not per device: it was paid for.
    /// </summary>
    /// <remarks>
    /// A refund (a <see cref="LedgerEntryReason.Refund"/> debit against a purchase) takes one back only if one was
    /// still unspent when it came, replayed in order with the spends: one already spent stays spent, and a later
    /// purchase is never spent on it. Every refund stays in the ledger as money either way.
    /// </remarks>
    public static async Task<int> CountBoughtAsync(
        IApplicationDbContext db, Guid userId, DateTime utcNow, CancellationToken ct = default)
    {
        var entries = await db.LedgerEntries
            .Where(e => e.UserId == userId
                        && ((e.Reason == LedgerEntryReason.TranscriptionPurchase && e.Direction == LedgerDirection.Credit)
                            || (e.Reason == LedgerEntryReason.Refund && e.Direction == LedgerDirection.Debit)))
            .Select(e => new { e.PaymentTransactionId, e.Direction, e.CreatedAtUtc })
            .ToListAsync(ct);
        var credits = entries.Where(e => e.Direction == LedgerDirection.Credit).ToList();
        var purchases = credits.Select(e => e.PaymentTransactionId).ToHashSet();
        var refunds = entries
            .Where(e => e.Direction == LedgerDirection.Debit && purchases.Contains(e.PaymentTransactionId))
            .Select(e => e.CreatedAtUtc)
            .ToList();
        if (refunds.Count == 0)
            return credits.Count;

        const int Purchase = 0, Spend = 1, Refund = 2; // the order at one instant
        var spends = await BoughtSpent(db, userId, utcNow).Select(j => j.CreatedAtUtc).ToListAsync(ct);
        var replay = credits.Select(e => (At: e.CreatedAtUtc, Kind: Purchase))
            .Concat(spends.Select(at => (At: at, Kind: Spend)))
            .Concat(refunds.Select(at => (At: at, Kind: Refund)))
            .OrderBy(e => e.At)
            .ThenBy(e => e.Kind);
        int unspent = 0, takenBack = 0;
        foreach (var (_, kind) in replay)
        {
            if (kind == Purchase)
                unspent++;
            else if (kind == Spend)
                unspent--;
            else if (unspent > 0)
            {
                unspent--;
                takenBack++;
            }
        }
        return credits.Count - takenBack;
    }

    /// <summary>
    /// Bought transcriptions <paramref name="userId"/> has spent or is holding: its own jobs paid for with
    /// one, charged, or still running within <see cref="HeldFor"/> (a failed one settles uncharged and
    /// gives it back). Per account only, unlike the free count: a purchase is never used up by another
    /// account on the same phone.
    /// </summary>
    public static Task<int> CountBoughtSpentAsync(
        IApplicationDbContext db, Guid userId, DateTime utcNow, CancellationToken ct = default)
        => BoughtSpent(db, userId, utcNow).CountAsync(ct);

    private static IQueryable<Core.Entities.TranscriptionJob> BoughtSpent(IApplicationDbContext db, Guid userId, DateTime utcNow)
    {
        var since = utcNow - HeldFor;
        return db.TranscriptionJobs.Where(
            j => j.UserId == userId
                 && j.PaidByCredit
                 && (j.TrialConsumedAtUtc != null || (j.SettledAtUtc == null && j.CreatedAtUtc >= since)));
    }

    /// <summary>
    /// Pay per song (<see cref="PayPerSong"/>): whether the month's free part is still to be had by <paramref name="userId"/>,
    /// and how many locked takes it has sent in the last day. Both counted per account, inbox and device, like the week's
    /// free one: the month's take is a <see cref="SongAccess.FreePart"/> job made since <see cref="FreeTier.MonthStart"/>
    /// that was charged (<see cref="Core.Entities.TranscriptionJob.TrialConsumedAtUtc"/>, a take that came out well) or is
    /// still running within <see cref="HeldFor"/>; a failed one, a rough one (waived) or one lost past its hold does not use
    /// it. A locked take counts for a day after it was sent unless it failed (settled with no result) or was lost.
    /// </summary>
    /// <param name="deviceFingerprint">The caller's device; null counts the account and its inbox only.</param>
    /// <param name="accounts"><see cref="MailboxAccountsAsync"/> when the caller has already read it; null reads it here.</param>
    public static async Task<FreeTakeAllowance> ReadFreeTakeAsync(
        IApplicationDbContext db, Guid userId, string? deviceFingerprint, DateTime utcNow, CancellationToken ct = default,
        IReadOnlyCollection<Guid>? accounts = null)
    {
        accounts ??= await MailboxAccountsAsync(db, userId, ct);
        var mine = deviceFingerprint is null
            ? db.TranscriptionJobs.Where(j => accounts.Contains(j.UserId))
            : db.TranscriptionJobs.Where(j => accounts.Contains(j.UserId) || j.DeviceFingerprint == deviceFingerprint);

        var month = FreeTier.MonthStart(utcNow);
        var held = utcNow - HeldFor;
        var taken = await mine.AnyAsync(
            j => j.Access == SongAccess.FreePart
                 && j.CreatedAtUtc >= month
                 && (j.TrialConsumedAtUtc != null
                     || (j.SettledAtUtc == null && j.CreatedAtUtc >= held)),
            ct);

        var day = utcNow - LockedDay;
        var locked = await mine
            .Where(j => j.Access == SongAccess.Locked
                        && j.CreatedAtUtc >= day
                        && ((j.SettledAtUtc == null && j.CreatedAtUtc >= held)
                            || (j.SettledAtUtc != null && j.ResultJson != null)))
            .OrderBy(j => j.CreatedAtUtc)
            .Select(j => j.CreatedAtUtc)
            .ToListAsync(ct);

        // The day is rolling: the cap lifts when enough of the counted ones are a day old.
        DateTime? next = locked.Count >= PayPerSong.LockedPerDay
            ? locked[locked.Count - PayPerSong.LockedPerDay] + LockedDay
            : null;
        return new FreeTakeAllowance(!taken, FreeTier.NextMonth(utcNow), locked.Count, next);
    }

    /// <summary>How long a locked take counts against <see cref="PayPerSong.LockedPerDay"/>: a rolling day.</summary>
    public static readonly TimeSpan LockedDay = TimeSpan.FromDays(1);

    /// <summary>
    /// The whole allowance as one account on one handset sees it: the free ones (per account, inbox and device)
    /// and the bought ones (per account), each with what is spent or held. One read for the submit gates,
    /// the link lookup and the app's count, so none of them can disagree about what is left.
    /// </summary>
    /// <param name="addressHash">
    /// The caller's network address as <see cref="FreeTrial.HashAddress"/> keeps it, so the trial shown is the trial the
    /// submit would give (none from an address other accounts have spent it from); null skips that check.
    /// </param>
    /// <param name="accounts">
    /// <see cref="MailboxAccountsAsync"/> for <paramref name="userId"/> when the caller has already read it; null reads
    /// it here, once for both pools.
    /// </param>
    public static async Task<TrialAllowance> ReadAsync(
        IApplicationDbContext db, Guid userId, string? deviceFingerprint, string? country, DateTime utcNow,
        CancellationToken ct = default, string? addressHash = null, IReadOnlyCollection<Guid>? accounts = null)
    {
        accounts ??= await MailboxAccountsAsync(db, userId, ct);
        var used = await CountUsedAsync(db, userId, deviceFingerprint, utcNow, ct, accounts);
        var bought = await CountBoughtAsync(db, userId, utcNow, ct);
        var boughtSpent = bought == 0 ? 0 : await CountBoughtSpentAsync(db, userId, utcNow, ct);
        // The trial needs a device named, as a free one does: without one only the inbox could be counted.
        var trial = deviceFingerprint is null
            ? 0
            : await FreeTrial.RemainingAsync(db, accounts, deviceFingerprint, addressHash, utcNow, ct);

        return new TrialAllowance(FreeTier.TrialGenerationsFor(country), used, bought, boughtSpent, FreeTier.NextReset(utcNow), trial);
    }
}

/// <summary>
/// A free account's pay-per-song allowance (<see cref="TrialUsage.ReadFreeTakeAsync"/>).
/// </summary>
/// <param name="Available">The month's free part is still to be had: the next take is shown its first seconds.</param>
/// <param name="ResetsAtUtc">When the month's free part comes back (<see cref="FreeTier.NextMonth"/>).</param>
/// <param name="LockedToday">Locked takes sent in the last day that still count against <see cref="PayPerSong.LockedPerDay"/>.</param>
/// <param name="NextLockedAtUtc">With the day's locked takes all used, when the next one may be sent; null otherwise.</param>
public sealed record FreeTakeAllowance(bool Available, DateTime ResetsAtUtc, int LockedToday, DateTime? NextLockedAtUtc = null);

/// <summary>
/// One account's free-tier allowance, in two pools: <see cref="Free"/> hummed or recorded transcriptions a
/// week, metered per account, per inbox and per device, and one for every transcription bought (a
/// <c>Single</c> plan), metered per account. Bought ones never expire and are spent like free ones — charged
/// when a transcription finishes, nothing for one that fails. The submit spends a free one while any is left
/// and a bought one after that, except that only a bought one pays for a song (a whole linked song, or an
/// upload with the voice isolated).
/// </summary>
/// <param name="FreeUsed">Free ones charged or running this week (<see cref="TrialUsage.CountUsedAsync"/>).</param>
/// <param name="BoughtUsed">Bought ones charged or running (<see cref="TrialUsage.CountBoughtSpentAsync"/>).</param>
/// <param name="FreeResetsAtUtc">When this week's free ones come back (<see cref="FreeTier.NextReset"/>).</param>
/// <param name="TrialRemaining">
/// Trial transcriptions left (<see cref="FreeTrial"/>): spent before the week's free one, each with everything Pro has.
/// </param>
public sealed record TrialAllowance(int Free, int FreeUsed, int Bought, int BoughtUsed, DateTime FreeResetsAtUtc, int TrialRemaining = 0)
{
    /// <summary>Everything this account may transcribe on the free tier: the trial left, the week's and the bought ones.</summary>
    public int Total => TrialRemaining + Free + Bought;

    /// <summary>Free ones left, floored at zero.</summary>
    public int FreeRemaining => Math.Max(0, Free - FreeUsed);

    /// <summary>Bought ones left, floored at zero. What pays for a whole linked song on a free account.</summary>
    public int BoughtRemaining => Math.Max(0, Bought - BoughtUsed);

    /// <summary>Everything left: the trial, this week's free ones and the bought ones.</summary>
    public int Remaining => TrialRemaining + FreeRemaining + BoughtRemaining;
}
