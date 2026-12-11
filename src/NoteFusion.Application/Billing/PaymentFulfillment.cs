using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Choirs;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Billing;

/// <summary>
/// The single place that turns a verified payment into its business effects: the completed status, the
/// immutable ledger credit, and the started-or-renewed subscription — or, for a one-song purchase
/// (<see cref="BillingInterval.Single"/>), a Notes pack (<see cref="BillingInterval.NotesPack"/>) or the Christmas carol pack
/// (<see cref="BillingInterval.CarolPack"/>), the ledger credit alone, which is the bought transcription, the 100 credits or
/// the carols. Both the webhook worker and the
/// reconciliation job call this, so a payment is fulfilled identically whether we heard about it by
/// push (webhook) or by poll (reconciliation). It stages entity changes only — the caller commits them
/// through <see cref="SaveAsync(IApplicationDbContext, IReadOnlyList{Fulfillment}, CancellationToken, ILogger)"/>
/// so every write, plus the caller's own bookkeeping, commits in ONE transaction. A verified success on a
/// row we had already failed reopens it first, so every path can rescue it. Fulfilling an
/// already-completed payment is a safe no-op (it returns null); a truly concurrent double-apply is
/// prevented by a unique (PaymentTransactionId, Reason) index on the ledger, and two different payments
/// extending one membership at once are serialised by the subscription's concurrency token.
/// </summary>
internal static class PaymentFulfillment
{
    /// <summary>How many times a save that lost a race on a subscription row is attempted in all.</summary>
    internal const int MaxSaveAttempts = 4;

    /// <summary>
    /// Stages the fulfilment and returns it, for the caller to commit through <see cref="SaveAsync"/> and
    /// read the receipt from afterwards. Building the receipt here, where the plan and the computed renewal
    /// date already live, keeps every fulfilment path sending the same one. Null when the payment was
    /// already fulfilled. The send itself is the caller's job, deliberately after the commit: a receipt
    /// must never be sent for a fulfilment that failed to commit.
    /// </summary>
    public static async Task<Fulfillment?> ApplyAsync(
        IApplicationDbContext db, PaymentTransaction tx, GatewayVerification verification, DateTime now, CancellationToken ct)
    {
        // Idempotent by contract: an already-completed payment was fulfilled by an earlier call (a
        // redelivered webhook, or the reconciliation sweep arriving after the webhook), so do nothing and
        // signal "no receipt to send". A genuinely simultaneous double-apply — two callers that both read
        // this tx as not-yet-completed — is stopped at the database by the unique (PaymentTransactionId,
        // Reason) index on the ledger, whose second insert rolls its transaction back.
        if (tx.Status == PaymentStatus.Completed)
            return null;

        // The provider's word on settlement outranks our own earlier verdict: a checkout we closed (a sweep,
        // an answer that later proved wrong) can still have been paid, and that customer is owed Pro.
        if (tx.Status == PaymentStatus.Failed)
            tx.Reopen(now);

        tx.MarkVerified(verification.ProviderReference, verification.Raw, now);
        tx.MarkCompleted(now);

        // The admins' "someone just paid" push, claimed in this same unit of work: it exists exactly when the
        // payment completed, and its unique payment id refuses a second one. The payment-alert worker sends it.
        db.AdminPaymentAlerts.Add(AdminPaymentAlert.Claim(tx.Id, now));

        // A checkout with "Renew automatically" ticked opened a Bachs subscription: tie it to the account now, in this
        // same unit of work, so its renewals find who they are for (BachsRenewals).
        await BachsRenewals.LinkAsync(db, tx, verification.ProviderSubscriptionRef, now, ct);

        var plan = await db.Plans.FirstOrDefaultAsync(p => p.Id == tx.PlanId, ct);

        // A naira checkout made to renew keeps the card Paystack may charge again, and a renewal charge marks its renewal
        // charged (PaystackRenewals), in this same unit of work.
        await PaystackRenewals.LinkAsync(db, tx, verification.Raw, plan?.IsChoir == true, now, ct);

        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == tx.UserId, ct);

        // One transcription bought: the ledger row is the whole effect. It records the money and is the credit
        // the free-tier gate counts (TrialUsage.CountBoughtAsync), so the unique (transaction, reason) index
        // that stops a double credit also stops a double grant. No membership is started or extended.
        // Pay per song: the same row is plan.Songs song credits (the five-song pack, five), and a checkout that named a take
        // (UnlockJobId, checked as the caller's own locked take when it opened) opens it with one of them here, in this same
        // unit of work: one credit per take whatever else opens it (SongUnlock), so a tap racing this spends once.
        if (plan?.Interval == BillingInterval.Single)
        {
            db.LedgerEntries.Add(LedgerEntry.Create(
                tx.UserId, tx.Id, LedgerDirection.Credit, LedgerEntryReason.TranscriptionPurchase,
                tx.AmountMinor, tx.Currency, plan.Name, now));

            var songUnlocked = false;
            if (tx.UnlockJobId is { } unlockJobId)
            {
                var job = await db.TranscriptionJobs
                    .FirstOrDefaultAsync(j => j.JobId == unlockJobId && j.UserId == tx.UserId, ct);
                // Open already (a tap with an earlier credit), with no sheet, or the store's preview standing in for the
                // song (refused at checkout): the credit stays on the account to spend.
                if (job is not null && Transcriptions.SongUnlock.IsLocked(job) && Transcriptions.SongUnlock.HasSheet(job)
                    && !Transcriptions.SongUnlock.IsStandIn(job))
                {
                    await Transcriptions.SongUnlock.ApplyAsync(db, job, now, ct);
                    songUnlocked = true;
                }
            }

            return new Fulfillment(tx, verification, BillingInterval.Single, plan.Name, now)
            {
                Recipient = user is null ? null : new EmailRecipient(user.Email, user.FullName),
                OpenedTake = tx.UnlockJobId is { } opened ? (tx.UserId, opened) : null,
                Songs = plan.Songs,
                SongUnlocked = songUnlocked,
            };
        }

        // A Notes pack, the same way: the ledger row is the whole effect and the credit AssistantCredits counts as a pack.
        // Whether the buyer is still Pro when the money lands is not asked: the checkout was Pro's, the money was taken, and
        // bought credits are spent after any allowance, free or Pro.
        if (plan?.Interval == BillingInterval.NotesPack)
        {
            db.LedgerEntries.Add(LedgerEntry.Create(
                tx.UserId, tx.Id, LedgerDirection.Credit, LedgerEntryReason.AssistantCredits,
                tx.AmountMinor, tx.Currency, plan.Name, now));

            return new Fulfillment(tx, verification, BillingInterval.NotesPack, plan.Name, now)
            {
                Recipient = user is null ? null : new EmailRecipient(user.Email, user.FullName)
            };
        }

        // The Christmas carol pack, the same way: the ledger row is the whole effect and is the access itself (CarolAccess),
        // for good. Whether the buyer turned Pro before the money landed is not asked: the money was taken for the pack.
        if (plan?.Interval == BillingInterval.CarolPack)
        {
            db.LedgerEntries.Add(LedgerEntry.Create(
                tx.UserId, tx.Id, LedgerDirection.Credit, LedgerEntryReason.CarolPack,
                tx.AmountMinor, tx.Currency, plan.Name, now));

            return new Fulfillment(tx, verification, BillingInterval.CarolPack, plan.Name, now)
            {
                Recipient = user is null ? null : new EmailRecipient(user.Email, user.FullName)
            };
        }

        db.LedgerEntries.Add(LedgerEntry.Create(
            tx.UserId, tx.Id, LedgerDirection.Credit, LedgerEntryReason.SubscriptionCharge,
            tx.AmountMinor, tx.Currency, plan?.Name ?? "Subscription charge", now));

        // A choir plan opens or extends the payer's choir, never their own Pro row: the two are bought and run
        // separately, so time paid for one is never converted into the other.
        if (plan?.ChoirSeats is { } seats)
            return await ApplyChoirAsync(db, tx, verification, plan, seats, user, now, ct);

        var fulfillment = new Fulfillment(tx, verification, plan?.Interval ?? BillingInterval.Monthly, plan?.Name, now);

        // A row this unit of work has already started (two payments for one member in one sweep) is not in
        // the database yet, so the change tracker is asked first; otherwise a second Start would trip the
        // unique index on UserId.
        var sub = db.Subscriptions.Local.FirstOrDefault(s => s.UserId == tx.UserId)
                  ?? await db.Subscriptions.FirstOrDefaultAsync(s => s.UserId == tx.UserId, ct);
        if (sub is null)
        {
            var renewsAtUtc = verification.StorePeriodEndUtc ?? BillingPeriod.Advance(now, fulfillment.Interval);
            fulfillment.RenewsAtUtc = renewsAtUtc;
            // A store order whose access has already run out (read late, after a hold) is recorded and starts nothing.
            if (renewsAtUtc > now)
            {
                sub = Subscription.Start(
                    tx.UserId, tx.PlanId, tx.Provider, now, renewsAtUtc, verification.ProviderSubscriptionRef, now);
                db.Subscriptions.Add(sub);
                fulfillment.Subscription = sub;
            }
        }
        else
        {
            fulfillment.Subscription = sub;
            fulfillment.Extend();
        }

        if (user is not null)
            fulfillment.Recipient = new EmailRecipient(user.Email, user.FullName);

        return fulfillment;
    }

    /// <summary>
    /// A choir plan paid for: the director's choir starts (named after them, with a fresh invite code) or its
    /// period stacks after the time it has left, exactly as a Pro renewal does. A director is in one choir:
    /// a seat they held in someone else's choir is given up, since they now lead their own.
    /// </summary>
    private static async Task<Fulfillment> ApplyChoirAsync(
        IApplicationDbContext db, PaymentTransaction tx, GatewayVerification verification, Plan plan, int seats,
        Core.Entities.User? user, DateTime now, CancellationToken ct)
    {
        var fulfillment = new Fulfillment(tx, verification, plan.Interval, plan.Name, now, seats)
        {
            Recipient = user is null ? null : new EmailRecipient(user.Email, user.FullName)
        };

        // The change tracker first, for two payments from one director in one sweep (see the Pro path).
        var choir = db.Choirs.Local.FirstOrDefault(c => c.OwnerId == tx.UserId)
                    ?? await db.Choirs.FirstOrDefaultAsync(c => c.OwnerId == tx.UserId, ct);
        if (choir is null)
        {
            var endsAtUtc = verification.StorePeriodEndUtc ?? BillingPeriod.Advance(now, plan.Interval);
            // As for Pro: a store order whose access has already run out starts no choir.
            if (endsAtUtc <= now)
                return fulfillment;
            choir = Choir.Start(
                tx.UserId, DefaultChoirName(user?.FullName), ChoirAccess.NewInviteCode(), plan.Id, seats, tx.Provider,
                now, endsAtUtc, now);
            db.Choirs.Add(choir);
            fulfillment.Choir = choir;
            fulfillment.RenewsAtUtc = endsAtUtc;
        }
        else
        {
            fulfillment.Choir = choir;
            fulfillment.Extend();
        }

        var seat = await db.ChoirMembers.FirstOrDefaultAsync(m => m.UserId == tx.UserId, ct);
        if (seat is not null)
            await ChoirAccess.DetachAsync(db, seat, ct);

        return fulfillment;
    }

    internal static string DefaultChoirName(string? directorName)
    {
        var first = ChoirAccess.FirstName(directorName);
        return string.IsNullOrWhiteSpace(directorName) ? "My choir" : $"{first}'s choir";
    }

    /// <summary>
    /// Commits the caller's unit of work, fulfilment included. See the list overload.
    /// </summary>
    public static Task SaveAsync(IApplicationDbContext db, Fulfillment? fulfillment, CancellationToken ct, ILogger? logger = null)
        => SaveAsync(db, fulfillment is null ? [] : [fulfillment], ct, logger);

    /// <summary>
    /// Commits the caller's unit of work, fulfilments included. When the save loses a race on a
    /// subscription row — another payment for the same member committed after this one read the row — the
    /// row is reloaded, every fulfilment staged on it is applied again from the fresh period end, and the
    /// save is retried, a bounded number of times. Nothing else is re-run: the transaction and ledger
    /// changes are still staged, and the ledger's unique index still refuses a second credit for one
    /// payment, so a retry can never fulfil the same payment twice.
    /// </summary>
    public static async Task SaveAsync(
        IApplicationDbContext db, IReadOnlyList<Fulfillment> fulfillments, CancellationToken ct, ILogger? logger = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.SaveChangesAsync(ct);
                break;
            }
            catch (DbUpdateConcurrencyException ex)
                when (attempt < MaxSaveAttempts && ex.Entries.Count > 0 && ex.Entries.All(e => e.Entity is Subscription or Choir))
            {
                var reloaded = new HashSet<object>();
                foreach (var entry in ex.Entries)
                {
                    await entry.ReloadAsync(ct);

                    // Deleted under us: there is no row left to extend, so this is not a race to retry.
                    if (entry.State == EntityState.Detached)
                        throw;

                    reloaded.Add(entry.Entity);
                }

                // In the order they were staged, so two payments in one sweep still stack one after the other.
                foreach (var f in fulfillments)
                {
                    if ((f.Subscription is not null && reloaded.Contains(f.Subscription))
                        || (f.Choir is not null && reloaded.Contains(f.Choir)))
                        f.Extend();
                }
            }
        }

        // A take a payment opened: its sheets filed cut while the payment landed are opened too (SongUnlock.OpenSheetsAsync),
        // after the commit, so a filing that missed the payment is seen here. The payment is already committed, so a failure
        // here is logged and never stops the caller's receipt: the take reads whole all the same (SongView.OwnerAsync).
        foreach (var (userId, jobId) in fulfillments.Select(f => f.OpenedTake).OfType<(Guid, string)>())
        {
            try
            {
                await Transcriptions.SongUnlock.OpenSheetsAsync(db, userId, jobId, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Not left staged for the caller's next save to trip over.
                foreach (var sheet in db.Transcriptions.Local.ToList())
                {
                    if (db.Transcriptions.Entry(sheet).State == EntityState.Modified)
                        db.Transcriptions.Entry(sheet).State = EntityState.Detached;
                }
                (logger ?? NullLogger.Instance).LogError(
                    ex, "Payment committed, but opening the sheets of take {JobId} after it failed.", jobId);
            }
        }
    }
}

/// <summary>
/// One staged fulfilment: what was paid for, the membership row it extends, and the receipt to send once
/// the caller has committed. An object rather than a finished receipt because the renewal date can still
/// move — a save that lost a race applies <see cref="Extend"/> again on the reloaded row.
/// </summary>
internal sealed class Fulfillment
{
    private readonly PaymentTransaction _tx;
    private readonly GatewayVerification _verification;
    private readonly string? _planName;
    private readonly DateTime _now;

    private readonly int _choirSeats;

    internal Fulfillment(
        PaymentTransaction tx, GatewayVerification verification, BillingInterval interval, string? planName, DateTime now,
        int choirSeats = 0)
    {
        _tx = tx;
        _verification = verification;
        Interval = interval;
        _planName = planName;
        _now = now;
        _choirSeats = choirSeats;
    }

    internal BillingInterval Interval { get; }
    internal Subscription? Subscription { get; set; }

    /// <summary>The choir a choir-plan payment opened or extended; null for every other payment.</summary>
    internal Choir? Choir { get; set; }
    internal DateTime RenewsAtUtc { get; set; }
    internal EmailRecipient? Recipient { get; set; }

    /// <summary>The take a song purchase named to open (pay per song), owner and job id; null for every other payment.</summary>
    internal (Guid UserId, string JobId)? OpenedTake { get; set; }

    /// <summary>How many songs a song purchase bought (the pack's 5), for the receipt; 1 for every other payment.</summary>
    internal int Songs { get; init; } = 1;

    /// <summary>A song purchase opened the take its checkout named, so the receipt says that song is unlocked.</summary>
    internal bool SongUnlocked { get; init; }

    /// <summary>
    /// Who to thank and what to tell them. Null only if the paying user cannot be found — there is then no
    /// one to email, and a missing user for a settled payment is itself the caller's problem to notice.
    /// </summary>
    public FulfillmentReceipt? Receipt => Recipient is null
        ? null
        : Interval == BillingInterval.Single
            // Songs bought (one, or the pack's five): no period to state, and nothing about Pro.
            ? new FulfillmentReceipt(
                Recipient,
                new SubscriptionReceipt(
                    _planName ?? "One song", _tx.AmountMinor, _tx.Currency, null, _tx.Reference,
                    OneTranscription: true, Songs: Songs, SongUnlocked: SongUnlocked))
            : Interval == BillingInterval.CarolPack
            // The carol pack: no period, and nothing about Pro.
            ? new FulfillmentReceipt(
                Recipient,
                new SubscriptionReceipt(
                    _planName ?? "Christmas carol pack", _tx.AmountMinor, _tx.Currency, null, _tx.Reference,
                    CarolPack: true))
            : Interval == BillingInterval.NotesPack
            // Notes credits bought ("100 Notes credits", the plan's name): no period either, and nothing about Pro.
            ? new FulfillmentReceipt(
                Recipient,
                new SubscriptionReceipt(
                    _planName ?? "100 Notes credits", _tx.AmountMinor, _tx.Currency, null, _tx.Reference,
                    NotesCredits: true))
            : new FulfillmentReceipt(
                Recipient,
                new SubscriptionReceipt(
                    _planName ?? "NoteFusion Pro", _tx.AmountMinor, _tx.Currency,
                    // Null, not the sentinel: a lifetime purchase has no renewal date, and the receipt must
                    // not print 31 December 9999 at the customer who paid the most.
                    RenewsAtUtc >= Subscription.LifetimeEndUtc ? null : RenewsAtUtc,
                    _tx.Reference));

    /// <summary>Applies this payment's period to the existing membership row, from its current period end.</summary>
    internal void Extend()
    {
        if (Choir is { } choir)
        {
            // As a Pro renewal: from the later of now and the current period end, on the plan just bought.
            var from = choir.CurrentPeriodEndUtc > _now ? choir.CurrentPeriodEndUtc : _now;
            if (_verification.StorePeriodEndUtc is { } choirStoreEnd)
            {
                // As for Pro: a lapsed store order is recorded only; it must not move the choir onto its plan.
                if (choirStoreEnd <= _now)
                {
                    RenewsAtUtc = choir.CurrentPeriodEndUtc;
                    return;
                }

                // The store sold access to its own date; time already paid past it is kept.
                RenewsAtUtc = choirStoreEnd > choir.CurrentPeriodEndUtc ? choirStoreEnd : choir.CurrentPeriodEndUtc;
                from = _now;
                if (RenewsAtUtc <= from)
                    return;
            }
            else
            {
                RenewsAtUtc = BillingPeriod.Advance(from, Interval);
            }
            choir.Renew(from, RenewsAtUtc, _tx.PlanId, _choirSeats, _tx.Provider, _now);
            return;
        }

        var sub = Subscription!;
        if (sub.IsLifetime)
        {
            // Already sold outright. No later purchase can extend "forever", and advancing from the
            // sentinel would overflow DateTime, so leave the window alone and let the payment record
            // itself in the ledger. Once lifetime, always lifetime — a subsequent monthly charge
            // must never shorten access that was already paid for in full.
            RenewsAtUtc = sub.CurrentPeriodEndUtc;
            sub.AttachPayment(_tx.Provider, _verification.ProviderSubscriptionRef, _now);
            return;
        }

        if (_verification.StorePeriodEndUtc is { } storeEnd)
        {
            // An order whose store period has already ended is recorded in the ledger only: it must not move the
            // membership onto its plan or hand management to a store token that has already lapsed.
            if (storeEnd <= _now)
            {
                RenewsAtUtc = sub.CurrentPeriodEndUtc;
                return;
            }

            // A store that renews the membership itself sold access to its own date, so the period runs to it
            // rather than stacking another one; time already paid past it (on the website, say) is kept. An order
            // whose access has already run out (read late, after a hold) is recorded and moves no date.
            RenewsAtUtc = storeEnd > sub.CurrentPeriodEndUtc ? storeEnd : sub.CurrentPeriodEndUtc;
            if (RenewsAtUtc > _now)
                sub.Renew(_now, RenewsAtUtc, _now);
        }
        else
        {
            // Renew from the later of "now" and the current period end, so an early renewal stacks the
            // remaining time instead of discarding it.
            var start = sub.CurrentPeriodEndUtc > _now ? sub.CurrentPeriodEndUtc : _now;
            RenewsAtUtc = BillingPeriod.Advance(start, Interval);
            sub.Renew(start, RenewsAtUtc, _now);
        }

        // Switching monthly to yearly (or back): the new period is the new plan's, so the
        // membership is on that plan from here, and the remaining time stacks as above.
        if (sub.PlanId != _tx.PlanId)
            sub.SwitchPlan(_tx.PlanId, _now);

        // Whoever this row belonged to before, it is paid for now. Matters for the account that was
        // comped from the admin console and then bought: leaving the provider null would keep calling a
        // paying customer's subscription a gift.
        sub.AttachPayment(_tx.Provider, _verification.ProviderSubscriptionRef, _now);
    }
}

/// <summary>Who to thank and what to tell them, once a fulfilment has committed.</summary>
internal sealed record FulfillmentReceipt(EmailRecipient Recipient, SubscriptionReceipt Receipt);
