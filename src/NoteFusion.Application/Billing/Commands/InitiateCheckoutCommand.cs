using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Billing.Dtos;
using NoteFusion.Application.Carols;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Application.Offers;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Billing.Commands;

/// <summary>
/// Starts a hosted-checkout session for a plan (F-monetization). The provider is chosen by the plan's
/// currency, not by the client. A <see cref="PaymentTransaction"/> is persisted <c>Pending</c> BEFORE
/// the provider is called, so a crash mid-initiation still leaves an auditable row; an in-flight
/// checkout for the same user+plan is reused rather than duplicated, so a double-tap never
/// double-charges. A retry after a failed initiation resumes the same Pending row — same reference, same
/// idempotency key — so the provider replays the original session instead of opening a second charge.
/// </summary>
/// <param name="Client">
/// Where the customer is paying from. <c>"web"</c> sends the browser back to the website after checkout
/// instead of handing off to the app's deep link; anything else (or nothing) is the app.
/// </param>
/// <param name="OfferKey">
/// A seasonal offer's key (<c>halloween-2026</c>): charge the offer's price instead of the plan's own. Only while that
/// offer is live for this account (its own time zone) and covers the plan; else <c>BILLING_OFFER_ENDED</c> and the
/// client shows the usual price. A checkout opened at the offer price keeps it for the reuse window, even past the end.
/// Without a key the plan's own price, and only checkouts opened at it are reused: the two never share a session.
/// </param>
/// <param name="AutoRenew">
/// "Renew automatically" ticked on the website: a Bachs subscription on the card, charged again every cycle, instead of a
/// one-off. Only for the plans <see cref="BachsRenewals.Offered"/> names (dollar Pro and choir, standard prices), from the
/// website, at the plan's own price (never an offer's), and never beside a plan of the same kind that already renews.
/// </param>
/// <param name="PayWith">
/// <c>"opay"</c>: "Pay with OPay", a one-off Bachs checkout in naira restricted to its <c>NGN_OPAY</c> method (<see cref="BachsOpay"/>).
/// Only on the website, for a plan <see cref="BachsOpay.Offered"/> names, never beside auto-renew or an offer; anything else
/// (and any other word) is <c>BILLING_OPAY_NOT_AVAILABLE</c> with no row written. Null is the usual checkout.
/// </param>
/// <param name="UnlockJobId">
/// Pay per song: a song purchase (the one song or the pack) bought from a locked take's Unlock opens that take with one of
/// its credits as the payment lands (<see cref="PaymentFulfillment"/>). Must be the caller's own free part or locked take,
/// settled with its sheet, not open yet and not the store's preview standing in for the song (<c>TRANS_JOB_NOT_FOUND</c>,
/// <c>TRANS_JOB_NOT_DONE</c>, <c>SONG_NOT_LOCKED</c>, <c>TRANS_PREVIEW_NOT_UNLOCKABLE</c>);
/// ignored on any other plan, which opens no take.
/// </param>
public sealed record InitiateCheckoutCommand(
    Guid PlanId, string? Client = null, string? OfferKey = null, bool AutoRenew = false, string? UnlockJobId = null,
    string? PayWith = null)
    : IRequest<Result<CheckoutSessionDto>>;

public sealed class InitiateCheckoutCommandValidator : AbstractValidator<InitiateCheckoutCommand>
{
    public InitiateCheckoutCommandValidator()
        => RuleFor(x => x.PlanId).NotEmpty().WithMessage("Please choose a plan.");
}

public sealed class InitiateCheckoutCommandHandler : IRequestHandler<InitiateCheckoutCommand, Result<CheckoutSessionDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IPaymentGatewayFactory _gateways;
    private readonly IDateTimeProvider _clock;
    private readonly BillingSettings _settings;
    private readonly IEmailSender _email;
    private readonly IClientTimeZone? _timeZone;
    private readonly IBachsSubscriptions? _bachs;
    private readonly PricingSettings? _pricing;
    private readonly PaystackRenewalSettings? _paystackRenewals;
    private readonly BachsOpaySettings? _bachsOpay;

    public InitiateCheckoutCommandHandler(
        IApplicationDbContext db,
        ICurrentUser currentUser,
        IPaymentGatewayFactory gateways,
        IDateTimeProvider clock,
        BillingSettings settings,
        IEmailSender email,
        IClientTimeZone? timeZone = null,
        IBachsSubscriptions? bachs = null,
        PricingSettings? pricing = null,
        PaystackRenewalSettings? paystackRenewals = null,
        BachsOpaySettings? bachsOpay = null)
    {
        _bachsOpay = bachsOpay;
        _pricing = pricing;
        _paystackRenewals = paystackRenewals;
        _db = db;
        _currentUser = currentUser;
        _gateways = gateways;
        _clock = clock;
        _settings = settings;
        _email = email;
        _timeZone = timeZone;
        _bachs = bachs;
    }

    public async Task<Result<CheckoutSessionDto>> Handle(InitiateCheckoutCommand request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return BillingErrors.NotAuthenticated;

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null)
            return BillingErrors.NotAuthenticated;

        var plan = await _db.Plans.FirstOrDefaultAsync(p => p.Id == request.PlanId && p.IsActive, ct);
        if (plan is null)
            return BillingErrors.PlanNotFound;

        // The list endpoint already hides ineligible plans, and that is not enough: this command takes a raw
        // PlanId, so any signed-in caller can post the id of a plan they were never shown. This is the check
        // that actually holds — before the transaction row, so a refused attempt leaves no audit trail to
        // reconcile later.
        if (!PlanEligibility.IsOffered(plan.Code, plan.Currency, user.Country, _pricing))
            return BillingErrors.PlanNotAvailableInRegion;

        // One transcription is worth nothing to a member, whose plan already includes every one. Hidden from
        // their paywall, and refused here for the same reason the region is: the list is advice.
        var isSingle = plan.Interval == BillingInterval.Single;
        if (isSingle && await ProStatus.IsProAsync(_db, _clock, userId, ct))
            return BillingErrors.SingleNotNeededOnPro;

        // A Notes pack is the other way round: it tops up a member's month, so only a member may buy one. It buys no time,
        // so none of the membership rules below (lifetime, Google Play) apply to it, and it can be bought again and again.
        // It is sold on the website alone: Google Play's payments policy keeps the app from selling one.
        var isPack = plan.Interval == BillingInterval.NotesPack;
        if (isPack && !IsWebClient(request.Client))
            return BillingErrors.NotesPackWebOnly;
        if (isPack && !await ProStatus.IsProAsync(_db, _clock, userId, ct))
            return BillingErrors.NotesPackProOnly;

        // The take a song purchase opens as it lands: the caller's own, locked, with a sheet to open. Checked before any row
        // is written, so a refused attempt leaves nothing to reconcile.
        string? unlockJobId = null;
        if (isSingle && !string.IsNullOrWhiteSpace(request.UnlockJobId))
        {
            var wanted = request.UnlockJobId.Trim();
            var job = await _db.TranscriptionJobs.AsNoTracking()
                .FirstOrDefaultAsync(j => j.JobId == wanted && j.UserId == userId, ct);
            if (job is null)
                return TranscriptionErrors.JobNotFound;
            if (!Transcriptions.SongUnlock.IsLocked(job))
                return BillingErrors.SongNotLocked;
            if (!Transcriptions.SongUnlock.HasSheet(job))
                return TranscriptionErrors.NothingToUnlockYet;
            if (Transcriptions.SongUnlock.IsStandIn(job))
                return TranscriptionErrors.PreviewNotUnlockable;
            unlockJobId = job.JobId;
        }

        // The carol pack is the other way round from a Notes pack: for an account without every carol. Bought once (a
        // second would buy nothing), on the website alone, and like a pack it buys no time.
        var isCarols = plan.Interval == BillingInterval.CarolPack;
        if (isCarols && !IsWebClient(request.Client))
            return BillingErrors.CarolPackWebOnly;
        if (isCarols && CarolAccess.HasEveryCarol(await CarolAccess.ForAsync(_db, _clock, userId, ct)))
            return BillingErrors.CarolPackNotNeeded;
        isPack |= isCarols;

        // Nothing bills off-session, so a member buying again is how Pro continues: the payment adds a
        // period after the one already paid for (PaymentFulfillment stacks it), on whichever plan they
        // chose. Only lifetime access has nothing left to buy. Ordered as GetMySubscriptionQuery orders
        // it, so this is the membership the app is showing.
        var current = await _db.Subscriptions
            .OrderByDescending(s => s.CurrentPeriodEndUtc)
            .FirstOrDefaultAsync(s => s.UserId == userId, ct);
        if (!isPack && !plan.IsChoir && current is not null && current.IsLifetime && current.IsActiveAt(_clock.UtcNow))
            return BillingErrors.AlreadyLifetime;

        // Google Play renews this membership itself: a website payment on top would charge twice for one period.
        if (!isSingle && !isPack && !plan.IsChoir && current is not null && current.Provider == PaymentProvider.GooglePlay
            && current.IsActiveAt(_clock.UtcNow))
        {
            return BillingErrors.ManagedByGooglePlay;
        }
        if (plan.IsChoir
            && await _db.Choirs.AnyAsync(
                c => c.OwnerId == userId && c.Provider == PaymentProvider.GooglePlay && c.CurrentPeriodEndUtc > _clock.UtcNow, ct))
        {
            return BillingErrors.ManagedByGooglePlay;
        }

        // A choir plan is the director's: it extends a choir they lead, or starts one. An account sings in one
        // choir, so a singer in someone else's running choir leaves it before starting their own.
        if (plan.IsChoir
            && await _db.ChoirMembers.AnyAsync(
                m => m.UserId == userId
                     && _db.Choirs.Any(c => c.Id == m.ChoirId && c.CurrentPeriodEndUtc > _clock.UtcNow), ct))
        {
            return ChoirErrors.MemberOfAnotherChoir;
        }

        // "Pay with OPay": a naira one-off through Bachs, on the website, at the plan's own price. Anything else asked for beside it
        // is refused here, before any row is written.
        var opay = request.PayWith is not null;
        if (opay && (!string.Equals(request.PayWith!.Trim(), BachsOpay.PayWith, StringComparison.OrdinalIgnoreCase)
                     || !IsWebClient(request.Client) || request.AutoRenew || !string.IsNullOrWhiteSpace(request.OfferKey)
                     || !BachsOpay.Offered(plan.Currency, plan.AmountMinor, _bachsOpay)))
            return BillingErrors.OpayNotAvailable;

        // A seasonal offer asked for by key. An unknown key is an ended offer to the client: the usual price.
        Offer? offer = null;
        var offerKey = request.OfferKey?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(offerKey))
        {
            offer = await _db.Offers.AsNoTracking().FirstOrDefaultAsync(o => o.Key == offerKey, ct);
            if (offer is null)
                return OfferErrors.CheckoutOfferEnded(null);
        }
        var offerId = offer?.Id;

        // "Renew automatically": a Bachs subscription, so only where one can be opened (the website, a plan mapped to a
        // recurring product, the plan's own price: a subscription bills its catalog price, never an offer's), and never
        // a second one beside a plan of the same kind that already renews, which would charge twice for one period.
        // A naira plan renews on the card it was paid with (PaystackRenewals), while Paystack__AutoRenew is on.
        var autoRenew = request.AutoRenew;
        var bachsRenews = _bachs is not null && BachsRenewals.Offered(plan, _bachs);
        var paystackRenews = PaystackRenewals.Offered(plan.Currency, plan.Interval, _paystackRenewals);
        if (autoRenew)
        {
            if (!IsWebClient(request.Client) || offer is not null || !(bachsRenews || paystackRenews))
                return BillingErrors.AutoRenewNotAvailable;
            if (await BachsRenewals.RenewingAsync(_db, userId, plan.IsChoir, ct) is not null
                || await PaystackRenewals.RenewingAsync(_db, _paystackRenewals, userId, plan.IsChoir, ct) is not null)
                return BillingErrors.AlreadyRenews;
        }

        // Retry-safe: an existing in-flight checkout for this user+plan is reused, so tapping "Upgrade"
        // twice returns the same session instead of opening a second charge. Only one that opens the same take (or none):
        // a song bought from one locked take is never handed out as the checkout for another. Only one opened at the same price:
        // a checkout at the offer's price and one at the plan's own are never handed out for each other, and one at
        // the offer's price is handed back even when the offer has ended since (it keeps its price for the window).
        var fromWeb = IsWebClient(request.Client);
        // OPay is Bachs; the usual checkout is whichever provider the currency routes to. A pending link of one is never handed
        // out for the other.
        var gatewayResult = opay
            ? Result.Success(_gateways.Resolve(PaymentProvider.Bachs))
            : _gateways.SelectForCurrency(plan.Currency);
        if (gatewayResult.IsFailure)
            return BillingErrors.GatewayInitiationFailed;
        var gateway = gatewayResult.Value;
        var gatewayProvider = gateway.Provider;
        var inFlight = await _db.PaymentTransactions
            .Where(t => t.UserId == userId
                        && t.PlanId == plan.Id
                        && t.OfferId == offerId
                        && t.AutoRenew == autoRenew
                        && t.Provider == gatewayProvider
                        && t.UnlockJobId == unlockJobId
                        && t.Status == PaymentStatus.Processing
                        && t.CheckoutUrl != null)
            .OrderByDescending(t => t.CreatedAtUtc)
            .FirstOrDefaultAsync(ct);
        if (inFlight is not null)
        {
            // Only while the session can still be paid. A Processing row's UpdatedAtUtc is the moment its
            // checkout was attached, and a hosted session dies (Bachs: after an hour) whether or not anyone
            // tells us — handing an old one back would send the customer to a page that cannot take money.
            // And only to the client that opened it: the session returns the browser to that client's page
            // (the app's deep link or the website), so the other one would be left on the wrong page after paying.
            var reuseCutoff = _clock.UtcNow - TimeSpan.FromMinutes(Math.Max(1, _settings.CheckoutReuseMinutes));
            var sameClient = inFlight.IdempotencyKey.EndsWith(WebKeySuffix, StringComparison.Ordinal) == fromWeb;
            if (sameClient && inFlight.UpdatedAtUtc >= reuseCutoff)
                return new CheckoutSessionDto(inFlight.Reference, inFlight.CheckoutUrl!, inFlight.Provider);

            // Too old to hand out, or the other client's, but it may have been paid without our hearing of it —
            // often the very reason the customer is back. Ask first, because the answer decides whether a new
            // charge is wanted at all. A failed ask does not block the purchase: the row stays for the sweep.
            _ = await ReconcilePaymentCommandHandler.ReconcileAsync(_db, _gateways, _clock, _email, inFlight, ct);
            if (inFlight.Status == PaymentStatus.Completed)
            {
                var updated = await _db.Subscriptions
                    .OrderByDescending(s => s.CurrentPeriodEndUtc)
                    .FirstOrDefaultAsync(s => s.UserId == userId, ct);
                if (isSingle)
                    return EarlierSingleLanded;
                if (isCarols)
                    return EarlierCarolPackLanded;
                if (isPack)
                    return EarlierPackLanded;
                if (plan.IsChoir)
                    return EarlierPaymentLanded;
                return updated is not null && updated.IsLifetime && updated.IsActiveAt(_clock.UtcNow)
                    ? BillingErrors.AlreadyLifetime
                    : EarlierPaymentLanded;
            }
        }

        // The offer's price, while it is live where this account is and covers this plan (Pro Monthly or Yearly in
        // dollars; the region was checked above). Past that, the client is told and shows the usual price again.
        var amountMinor = plan.AmountMinor;
        if (offer is not null)
        {
            var zone = OfferWindow.Resolve(user.TimeZone, _timeZone?.Current);
            if (!OfferWindow.IsLiveFor(offer, zone, _clock.UtcNow) || !OfferPlans.Includes(offer, plan)
                || !await OfferSeason.IsOnAsync(_db, offer, _clock.UtcNow, ct))
                return OfferErrors.CheckoutOfferEnded(OfferErrors.LabelFor(offer.Template));
            amountMinor = OfferPricing.Price(plan.AmountMinor, offer.PercentOff);
        }

        if (autoRenew && !(gateway.Provider == PaymentProvider.Bachs && bachsRenews
                             || gateway.Provider == PaymentProvider.Paystack && paystackRenews))
            return BillingErrors.AutoRenewNotAvailable;

        var now = _clock.UtcNow;

        // A row still Pending means a previous attempt persisted its audit trail but never got a checkout
        // URL back — the provider timed out, the process died, or the network dropped the response. Reusing
        // that row (and therefore its reference and idempotency key) is what makes the retry safe: the
        // provider recognises the replayed key and returns the ORIGINAL session, so a user who was already
        // debited on the invisible first attempt is not charged again. Minting a fresh key here instead
        // would make every retry a brand-new charge, which is exactly the duplicate we must never create.
        // Narrowed on provider/amount/currency so a re-priced plan or a re-routed provider starts clean
        // rather than replaying a key the provider fingerprinted against a different body. The return URL is
        // part of that body too, so a row is only replayed by the client (app or website) that started it:
        // the other one's URL under the same key is a key conflict, which leaves the outcome unknown and
        // would refuse that client's every attempt until the stale sweep closed the row.
        var pending = _db.PaymentTransactions
            .Where(t => t.UserId == userId
                        && t.PlanId == plan.Id
                        && t.Status == PaymentStatus.Pending
                        && t.Provider == gateway.Provider
                        && t.AmountMinor == amountMinor
                        && t.OfferId == offerId
                        && t.AutoRenew == autoRenew
                        && t.UnlockJobId == unlockJobId
                        && t.Currency == plan.Currency);
        pending = fromWeb
            ? pending.Where(t => t.IdempotencyKey.EndsWith(WebKeySuffix))
            : pending.Where(t => !t.IdempotencyKey.EndsWith(WebKeySuffix));
        var transaction = await pending
            .OrderByDescending(t => t.CreatedAtUtc)
            .FirstOrDefaultAsync(ct);

        if (transaction is null)
            transaction = await OpenRowAsync(userId, plan, gateway.Provider, amountMinor, fromWeb, offerId, autoRenew, unlockJobId, now, ct);

        for (var attempt = 1; ; attempt++)
        {
            var initiation = await gateway.InitiateAsync(
                new GatewayInitiationRequest(
                    transaction.Reference, transaction.AmountMinor, plan.Currency, user.Email,
                    CallbackUrlFor(request.Client, _settings.CheckoutCallbackUrl),
                    // A one-off unless "Renew automatically" was ticked: a single charge for one period, priced from
                    // our own plan row, so changing a price is a plan-row change and nothing else. A renewing one is
                    // a Bachs subscription on its recurring catalog product (card only), whose catalog price the
                    // verification holds to the amount recorded here.
                    Recurring: transaction.AutoRenew,
                    transaction.IdempotencyKey, plan.Code,
                    user.FullName,
                    PaymentMethodTypes: opay ? [BachsOpay.Corridor] : null),
                ct);

            if (initiation.IsSuccess)
            {
                transaction.AttachCheckout(
                    initiation.Value.ProviderReference, initiation.Value.CheckoutUrl, initiation.Value.Raw, _clock.UtcNow);
                await _db.SaveChangesAsync(ct);

                return new CheckoutSessionDto(transaction.Reference, transaction.CheckoutUrl!, transaction.Provider);
            }

            // Transient vs permanent, because the two need opposite treatment. A network error carries no
            // information about whether the provider opened a session, so burning the row to Failed would
            // strand a possibly-live checkout AND retire the only idempotency key that could reclaim it —
            // leave it Pending so the next attempt replays the same key. Only a definite refusal (bad
            // request, unsupported plan, auth failure) is a real terminal outcome worth telling the user
            // about; the reconciliation worker is what resolves anything left ambiguous.
            if (initiation.Error.Type == ErrorType.Network)
                return BillingErrors.GatewayInitiationFailed;

            transaction.MarkFailed(initiation.Error.Message, _clock.UtcNow);
            await _db.SaveChangesAsync(ct);

            // The replayed key was bound to an earlier body (a renamed profile, a changed return page), so
            // nothing with this body can ever reach the session it opened — if it opened one at all. That
            // is definite, and the row is closed above; what the customer needs is a checkout, so a fresh
            // row with a key of its own is opened in the same call, once. (The stale sweep would have done
            // the same two hours later, after refusing every attempt in between.)
            if (initiation.Error.Type == ErrorType.Conflict && attempt == 1)
            {
                transaction = await OpenRowAsync(userId, plan, gateway.Provider, amountMinor, fromWeb, offerId, autoRenew, unlockJobId, _clock.UtcNow, ct);
                continue;
            }

            // The upgrade never started, so tell the user rather than leaving them watching a checkout
            // that will never open. Best-effort and post-commit: a mail failure must not turn a handled
            // decline into a 500 the client shows as "try again", risking a real second charge later.
            await _email.SendPaymentFailedAsync(new EmailRecipient(user.Email, user.FullName), plan.Name, ct);

            return BillingErrors.GatewayInitiationFailed;
        }
    }

    /// <summary>
    /// A new Pending row with a reference and idempotency key of its own, saved before the provider is ever
    /// contacted (a durable audit row first). The key is derived from the reference, not from a fresh Guid: it
    /// must be stable across retries of THIS initiation, and the reference already identifies it uniquely. The
    /// suffix records which client started it, for the narrowing in <see cref="Handle"/>.
    /// </summary>
    private async Task<PaymentTransaction> OpenRowAsync(
        Guid userId, Plan plan, PaymentProvider provider, long amountMinor, bool fromWeb, Guid? offerId, bool autoRenew,
        string? unlockJobId, DateTime now, CancellationToken ct)
    {
        var reference = $"NF_{Guid.NewGuid():N}";
        var transaction = PaymentTransaction.Create(
            userId, plan.Id, provider,
            fromWeb ? $"checkout:{reference}{WebKeySuffix}" : $"checkout:{reference}", reference,
            amountMinor, plan.Currency, now,
            fromWeb ? CheckoutClient.Web : CheckoutClient.Phone,
            offerId,
            autoRenew);
        if (unlockJobId is not null)
            transaction.OpensJob(unlockJobId);

        _db.PaymentTransactions.Add(transaction);
        await _db.SaveChangesAsync(ct);
        return transaction;
    }

    /// <summary>
    /// The customer's earlier checkout turned out to be paid when they came back to buy again. Opening a
    /// second charge on top of it would sell them a period they almost certainly did not mean to buy.
    /// </summary>
    private static readonly Error EarlierPaymentLanded =
        Error.Conflict("BILLING_PAYMENT_ALREADY_RECEIVED",
            "Good news: your earlier payment has gone through and Pro is now active. There is nothing more to pay.");

    /// <summary>
    /// The same, for a one-song purchase: the transcription it bought is already on the account. Same code,
    /// so the clients treat it as they do the Pro one — read the account again and say the payment landed.
    /// </summary>
    private static readonly Error EarlierSingleLanded =
        Error.Conflict("BILLING_PAYMENT_ALREADY_RECEIVED",
            "Good news: your earlier payment has gone through, so your song is paid for. There is nothing more to pay.");

    /// <summary>The same, for a Notes pack: its credits are already on the account.</summary>
    private static readonly Error EarlierPackLanded =
        Error.Conflict("BILLING_PAYMENT_ALREADY_RECEIVED",
            "Good news: your earlier payment has gone through, so your Notes credits are on your account. There is nothing more to pay.");

    private static readonly Error EarlierCarolPackLanded =
        Error.Conflict("BILLING_PAYMENT_ALREADY_RECEIVED",
            "Good news: your earlier payment has gone through, so every carol's part tracks are yours. There is nothing more to pay.");

    /// <summary>Ends the idempotency key of a checkout the website started; app keys carry no suffix.</summary>
    private const string WebKeySuffix = ":web";

    private static bool IsWebClient(string? client)
        => string.Equals(client?.Trim(), "web", StringComparison.OrdinalIgnoreCase);

    /// <summary>The path of the API's own return page, which the website's variant extends with <c>/web</c>.</summary>
    private const string ReturnPath = "/api/billing/return";

    /// <summary>
    /// Where the provider sends the browser back to. A checkout from the website returns to the API's
    /// <c>/api/billing/return/web</c> page, which goes back to the site; any other client gets the
    /// configured URL, which hands off to the app. Only a configured URL that is the API's own return page
    /// can be extended — anything else was set deliberately and is used as it stands.
    /// </summary>
    internal static string CallbackUrlFor(string? client, string configured)
    {
        if (!IsWebClient(client)
            || !Uri.TryCreate(configured, UriKind.Absolute, out var uri)
            || !uri.AbsolutePath.TrimEnd('/').EndsWith(ReturnPath, StringComparison.OrdinalIgnoreCase))
        {
            return configured;
        }

        return new UriBuilder(uri) { Path = uri.AbsolutePath.TrimEnd('/') + "/web" }.Uri.AbsoluteUri;
    }
}
