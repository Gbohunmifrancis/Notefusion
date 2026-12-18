using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions;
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
        // Legacy rows only: a pay-per-song take (SongAccess) is counted by ReadFreeTakeAsync, so the switch turned off
        // never counts the month's take as this week's free one too.
        var spent = db.TranscriptionJobs.Where(
            j => j.Kind == TranscriptionJobKind.Upload
                 && j.Access == SongAccess.Legacy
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
                 && j.Access == SongAccess.Legacy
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
        // A pay-per-song preview is not: claimed, it is the account's take, counted by ReadFreeTakeAsync.
        var previews = db.PreviewJobs.Where(p => p.Succeeded && !p.HiddenUntilClaimed && p.CreatedAtUtc >= week);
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
    /// Song credits <paramref name="userId"/> has bought, ever: each fulfilled purchase gives its plan's
    /// <see cref="Core.Entities.Billing.Plan.Songs"/> (one for a one-song purchase, five for a pack; one when the plan row is
    /// not there), counted from the ledger (<see cref="LedgerEntryReason.TranscriptionPurchase"/>) so a payment fulfilled twice
    /// over — a webhook and the sweep — cannot grant twice. Per account, not per device: it was paid for. A bought
    /// transcription from before pay per song is one credit, so those carry over one for one.
    /// </summary>
    /// <remarks>
    /// A refund (a <see cref="LedgerEntryReason.Refund"/> debit against a purchase) takes back that purchase's songs still
    /// unspent when it came, replayed in order with the spends (<see cref="BoughtSpent"/>), which draw on the newest purchase
    /// with songs left: one already spent stays spent, and another purchase's songs, earlier or later, are never taken. Every refund stays in the ledger as money either way.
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

        // A practice prize's transcriptions are bought ones in every count: a purchase of its Amount at the moment it was
        // granted, keyed by the prize's own id, which no refund debit ever names, so nothing takes it back.
        var prizes = await db.PracticePrizes
            .Where(p => p.UserId == userId && p.Kind == PracticePrizeKind.Transcription)
            .Select(p => new { p.Id, p.Amount, p.GrantedAtUtc })
            .ToListAsync(ct);
        var prizeSongs = prizes.ToDictionary(p => p.Id, p => p.Amount);
        if (credits.Count == 0)
            return prizeSongs.Values.Sum();

        var payments = credits.Select(e => e.PaymentTransactionId).ToHashSet();
        var planSongs = await db.PaymentTransactions
            .Where(t => payments.Contains(t.Id))
            .Join(db.Plans, t => t.PlanId, p => p.Id, (t, p) => new { t.Id, p.Songs })
            .ToDictionaryAsync(x => x.Id, x => x.Songs, ct);
        int SongsOf(Guid payment) => prizeSongs.TryGetValue(payment, out var prize) ? prize
            : planSongs.TryGetValue(payment, out var n) && n > 0 ? n : 1;

        var bought = credits.Sum(e => SongsOf(e.PaymentTransactionId)) + prizeSongs.Values.Sum();
        var refunds = entries
            .Where(e => e.Direction == LedgerDirection.Debit && payments.Contains(e.PaymentTransactionId))
            .ToList();
        if (refunds.Count == 0)
            return bought;

        // Each purchase keeps its own songs left: a spend draws on the newest purchase with one left, and a refund takes back
        // only what is left of its own purchase, never another purchase's songs. So a pack bought, spent and refunded takes
        // nothing from a single bought before or after it, and of two singles bought, one spent and one refunded, the spent
        // one is the earlier. A spend with nothing left to draw on (it should not happen) is owed by the next purchase.
        const int Purchase = 0, Spend = 1, Refund = 2; // the order at one instant
        var spends = await BoughtSpent(db, userId, utcNow).ToListAsync(ct);
        var replay = credits.Select(e => (At: e.CreatedAtUtc, Kind: Purchase, Payment: e.PaymentTransactionId))
            .Concat(prizes.Select(p => (At: p.GrantedAtUtc, Kind: Purchase, Payment: p.Id)))
            .Concat(spends.Select(at => (At: at, Kind: Spend, Payment: Guid.Empty)))
            .Concat(refunds.Select(e => (At: e.CreatedAtUtc, Kind: Refund, Payment: e.PaymentTransactionId)))
            .OrderBy(e => e.At)
            .ThenBy(e => e.Kind);
        var left = new List<(Guid Payment, int Songs)>(); // purchases in the order they came, with their songs left
        int owed = 0, takenBack = 0;
        foreach (var (_, kind, payment) in replay)
        {
            if (kind == Purchase)
            {
                var songs = SongsOf(payment);
                var paid = Math.Min(owed, songs);
                owed -= paid;
                left.Add((payment, songs - paid));
            }
            else if (kind == Spend)
            {
                var i = left.FindLastIndex(p => p.Songs > 0);
                if (i < 0)
                    owed++;
                else
                    left[i] = (left[i].Payment, left[i].Songs - 1);
            }
            else
            {
                var i = left.FindIndex(p => p.Payment == payment && p.Songs > 0);
                if (i >= 0)
                {
                    takenBack += left[i].Songs;
                    left[i] = (payment, 0);
                }
            }
        }
        return bought - takenBack;
    }

    /// <summary>
    /// Song credits (pay per song): what <paramref name="userId"/> has bought (<see cref="CountBoughtAsync"/>) and spent or is
    /// holding (<see cref="CountBoughtSpentAsync"/>), the same two counts the legacy allowance reads as bought transcriptions.
    /// </summary>
    public static async Task<SongCreditBalance> CountSongCreditsAsync(
        IApplicationDbContext db, Guid userId, DateTime utcNow, CancellationToken ct = default)
    {
        var bought = await CountBoughtAsync(db, userId, utcNow, ct);
        var spent = await CountBoughtSpentAsync(db, userId, utcNow, ct);
        return new SongCreditBalance(bought, spent);
    }

    /// <summary>
    /// Bought transcriptions (song credits) <paramref name="userId"/> has spent or is holding: its own jobs paid for with
    /// one, charged, or still running within <see cref="HeldFor"/> (a failed one settles uncharged and
    /// gives it back), and its pay-per-song jobs unlocked with one (<see cref="Core.Entities.TranscriptionJob.CreditUnlockedAtUtc"/>)
    /// that have a result and did not read rough, or are still running within <see cref="HeldFor"/>: a credit spent on a job
    /// whose read came back under the floor, failed or was lost comes back by itself.
    /// Per account only, unlike the free count: a purchase is never used up by another account on the same phone.
    /// </summary>
    public static Task<int> CountBoughtSpentAsync(
        IApplicationDbContext db, Guid userId, DateTime utcNow, CancellationToken ct = default)
        => BoughtSpent(db, userId, utcNow).CountAsync(ct);

    /// <summary>When each credit was spent: a legacy job's at its submit, an unlock at the unlock.</summary>
    private static IQueryable<DateTime> BoughtSpent(IApplicationDbContext db, Guid userId, DateTime utcNow)
    {
        var since = utcNow - HeldFor;
        return db.TranscriptionJobs
            .Where(j => j.UserId == userId
                        && ((j.PaidByCredit
                             && (j.TrialConsumedAtUtc != null || (j.SettledAtUtc == null && j.CreatedAtUtc >= since)))
                            || (j.CreditUnlockedAtUtc != null
                                && j.LowAccuracyWaivedAtUtc == null
                                && (j.ResultJson != null || (j.SettledAtUtc == null && j.CreatedAtUtc >= since)))))
            .Select(j => j.CreditUnlockedAtUtc ?? j.CreatedAtUtc);
    }

    /// <summary>
    /// Pay per song (<see cref="PayPerSong"/>): whether the month's free part is still to be had by <paramref name="userId"/>,
    /// and how many locked takes it has sent in the last day. Both counted per account, inbox and device, like the week's
    /// free one: the month's take is a <see cref="SongAccess.FreePart"/> job made since <see cref="FreeTier.MonthStart"/>
    /// that was charged (<see cref="Core.Entities.TranscriptionJob.TrialConsumedAtUtc"/>, a take that came out well) or is
    /// still running within <see cref="HeldFor"/>; a failed one, a rough one (waived) or one lost past its hold does not use
    /// it. A locked take counts for a day after it was sent unless it failed (settled with no result), was lost, or was answered
    /// with the store's preview standing in for the song (<see cref="JobCharge.StoodIn"/>).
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
        // A locked link the store's preview stood in for (JobCharge.StoodIn) is not the song asked for and does not count
        // either. Its cached result says "preview":true; only such a row's result is read back, to be sure.
        var sent = await mine
            .Where(j => j.Access == SongAccess.Locked
                        && j.CreatedAtUtc >= day
                        && ((j.SettledAtUtc == null && j.CreatedAtUtc >= held)
                            || (j.SettledAtUtc != null && j.ResultJson != null)))
            .Select(j => new
            {
                j.CreatedAtUtc,
                Maybe = j.ResultJson != null && j.ResultJson.Contains("\"preview\":true") ? j.ResultJson : null
            })
            .ToListAsync(ct);
        var locked = sent
            .Where(j => j.Maybe is null || TranscriptionResultCache.Deserialize(j.Maybe) is not { } r || !JobCharge.StoodIn(r))
            .Select(j => j.CreatedAtUtc)
            .Order()
            .ToList();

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
/// An account's song credits (<see cref="TrialUsage.CountSongCreditsAsync"/>): bought, ever, and spent or held.
/// Not named <c>SongCredits</c>, which is Pro's monthly song allowance.
/// </summary>
public sealed record SongCreditBalance(int Bought, int Spent)
{
    /// <summary>Credits left, floored at zero.</summary>
    public int Remaining => Math.Max(0, Bought - Spent);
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
