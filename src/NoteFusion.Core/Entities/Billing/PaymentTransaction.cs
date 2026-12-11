using NoteFusion.Core.Enums;
using NoteFusion.Core.Seedwork;
using NoteFusion.Core.ValueObjects;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities.Billing;

/// <summary>
/// One attempt to collect money from a user for a plan, and the audit record of that attempt.
/// The status field is a strict state machine (<see cref="PaymentStatus"/>): the row is created
/// <c>Pending</c> before the provider is ever called, moves to <c>Processing</c> once a
/// hosted-checkout URL is attached, to <c>Verified</c> when the provider confirms the money moved,
/// and to <c>Completed</c> when the ledger entry and subscription are written. Every transition is
/// guarded here so no caller can skip a step; repeated calls to the same target are no-ops, so a
/// replayed webhook is harmless.
/// </summary>
public class PaymentTransaction : BaseEntity
{
    private PaymentTransaction() { } // EF Core

    /// <summary>Owner of the payment.</summary>
    public Guid UserId { get; private set; }

    /// <summary>Plan being purchased.</summary>
    public Guid PlanId { get; private set; }

    public PaymentProvider Provider { get; private set; }

    /// <summary>
    /// Deduplicates retries of the same initiation. A second initiate with the same key must return
    /// the existing transaction rather than create a new one, so a double-tap never double-charges.
    /// </summary>
    public string IdempotencyKey { get; private set; } = string.Empty;

    /// <summary>Our own reference, generated up front and sent to the provider so a webhook maps back to this row.</summary>
    public string Reference { get; private set; } = string.Empty;

    /// <summary>The provider's own reference/id, learned at initiation or verification.</summary>
    public string? ProviderReference { get; private set; }

    /// <summary>Amount in the currency's minor units (cents for USD). Integral to avoid float drift.</summary>
    public long AmountMinor { get; private set; }

    /// <summary>ISO 4217 code, upper-case.</summary>
    public string Currency { get; private set; } = "USD";

    public PaymentStatus Status { get; private set; }

    /// <summary>Provider-hosted checkout URL the mobile app opens in an external browser (Spotify-style).</summary>
    public string? CheckoutUrl { get; private set; }

    public string? FailureReason { get; private set; }

    // Raw provider payloads, retained verbatim for dispute/audit. Mapped as jsonb in Postgres.
    public string? InitiateRaw { get; private set; }
    public string? VerifyRaw { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>The client that opened the checkout: the phone app or the website.</summary>
    public CheckoutClient Client { get; private set; }

    /// <summary>
    /// The strongest thing the provider's page has shown of the customer (nothing tried, a declined charge, a
    /// transfer under way), read whenever the session is verified; null until it has been read. A record for the
    /// console's "why checkouts end unpaid", never an input to fulfilment.
    /// </summary>
    public CheckoutAttempt? ProviderAttempt { get; private set; }

    /// <summary>
    /// The seasonal offer that priced this checkout (<see cref="AmountMinor"/> is then the offer price), or null for a
    /// checkout at the plan's own price. Read by the offer's progress; fulfilment reads only the amount.
    /// </summary>
    public Guid? OfferId { get; private set; }

    /// <summary>
    /// The website checkout had "Renew automatically" ticked: it opened a Bachs subscription (a recurring catalog product,
    /// card only) rather than a one-off charge, and the subscription is tied to the account when this payment is fulfilled.
    /// A renewal Bachs charges later is a payment of its own, recorded by its invoice.
    /// </summary>
    public bool AutoRenew { get; private set; }

    /// <summary>
    /// The job this one-song purchase opens (pay per song): its transcription job id, so fulfilment unlocks that sheet
    /// and not just a credit. Null for every other payment.
    /// </summary>
    public string? UnlockJobId { get; private set; }

    /// <summary>Names the job this purchase opens (see <see cref="UnlockJobId"/>).</summary>
    public void OpensJob(string jobId) => UnlockJobId = Guard.NotNullOrWhiteSpace(jobId);

    /// <summary>
    /// When an admin closed this checkout by hand as incomplete (the console's "Mark incomplete"), having confirmed with the
    /// provider that it will not be paid. Such a row is <see cref="PaymentStatus.Failed"/> like any closed checkout, so a
    /// later payment still reopens and credits it (<see cref="Reopen"/> clears this). Null for every other row.
    /// </summary>
    public DateTime? ClosedByAdminAtUtc { get; private set; }

    public bool IsTerminal => Status is PaymentStatus.Completed or PaymentStatus.Failed;

    /// <summary>Monetary representation as a strongly typed domain Value Object.</summary>
    public Money Money => Money.FromMinorUnit(AmountMinor, Currency);

    /// <summary>
    /// Asserts that a received amount and currency match this payment transaction exactly.
    /// Prevents underpayment fraud or currency tampering.
    /// </summary>
    public void AssertAmountMatches(long receivedAmountMinor, string receivedCurrency)
    {
        if (!string.Equals(Currency, receivedCurrency, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Payment currency mismatch on reference '{Reference}': expected '{Currency}', received '{receivedCurrency}'.");

        if (AmountMinor != receivedAmountMinor)
            throw new InvalidOperationException(
                $"Payment amount mismatch on reference '{Reference}': expected {AmountMinor} {Currency}, received {receivedAmountMinor} {receivedCurrency}.");
    }

    public static PaymentTransaction Create(
        Guid userId,
        Guid planId,
        PaymentProvider provider,
        string idempotencyKey,
        string reference,
        long amountMinor,
        string currency,
        DateTime utcNow,
        CheckoutClient client = CheckoutClient.Phone,
        Guid? offerId = null,
        bool autoRenew = false)
        => new()
        {
            Id = Guid.NewGuid(),
            UserId = Guard.AgainstEmpty(userId),
            PlanId = Guard.AgainstEmpty(planId),
            Provider = provider,
            IdempotencyKey = Guard.NotNullOrWhiteSpace(idempotencyKey),
            Reference = Guard.NotNullOrWhiteSpace(reference),
            AmountMinor = amountMinor > 0
                ? amountMinor
                : throw new ArgumentOutOfRangeException(nameof(amountMinor), amountMinor, "Amount must be positive."),
            Currency = Guard.NotNullOrWhiteSpace(currency).ToUpperInvariant(),
            Status = PaymentStatus.Pending,
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow,
            Client = client,
            OfferId = offerId,
            AutoRenew = autoRenew
        };

    /// <summary>
    /// Keeps what the provider's page has shown of the customer, the strongest signal so far (see
    /// <see cref="CheckoutAttempt"/>): a weaker reading never overwrites a stronger one. Returns true when it
    /// changed. Legal in every status and deliberately leaves <see cref="UpdatedAtUtc"/> alone, which dates the
    /// checkout's own transitions (the reuse window, the recently-failed window); this is an observation, not one.
    /// </summary>
    public bool RecordProviderAttempt(CheckoutAttempt seen)
    {
        if (!Enum.IsDefined(seen))
            throw new ArgumentOutOfRangeException(nameof(seen), seen, "Unknown checkout attempt.");
        if (ProviderAttempt is { } known && known >= seen)
            return false;
        ProviderAttempt = seen;
        return true;
    }

    /// <summary>
    /// One order an app store has already charged (a Google Play purchase or renewal), recorded so fulfilment can
    /// complete it like any payment. There is no checkout: it starts at Processing, and the store's order id is
    /// both <see cref="Reference"/> (unique, so one order is recorded once) and the provider reference. The purchase
    /// token, too long for this table, stays on the store's own purchase row. The caller moves it on to Verified and
    /// Completed in the same unit of work.
    /// </summary>
    public static PaymentTransaction ForStoreOrder(
        Guid userId, Guid planId, PaymentProvider provider, string orderId, long amountMinor, string currency, DateTime utcNow)
    {
        var tx = Create(userId, planId, provider, $"store:{orderId}", orderId, amountMinor, currency, utcNow);
        tx.ProviderReference = orderId;
        tx.Status = PaymentStatus.Processing;
        return tx;
    }

    /// <summary>
    /// A renewal charged on a saved card (Paystack's <c>charge_authorization</c>): no checkout page, so it starts as
    /// Processing, settled like any checkout by the provider's webhook or the reconciliation sweep.
    /// </summary>
    public static PaymentTransaction ForRenewalCharge(
        Guid userId, Guid planId, PaymentProvider provider, string reference, long amountMinor, string currency, DateTime utcNow)
    {
        var tx = Create(userId, planId, provider, $"renew:{reference}", reference, amountMinor, currency, utcNow,
            CheckoutClient.Web, autoRenew: true);
        tx.Status = PaymentStatus.Processing;
        return tx;
    }

    /// <summary>Pending → Processing once the provider accepts the initiation and returns a checkout URL.</summary>
    public void AttachCheckout(string? providerReference, string checkoutUrl, string? initiateRaw, DateTime utcNow)
    {
        RequireStatus(nameof(AttachCheckout), PaymentStatus.Pending);
        if (!string.IsNullOrWhiteSpace(providerReference))
            ProviderReference = providerReference;
        CheckoutUrl = Guard.NotNullOrWhiteSpace(checkoutUrl);
        InitiateRaw = initiateRaw;
        Status = PaymentStatus.Processing;
        Touch(utcNow);
    }

    /// <summary>
    /// Processing → Verified when the provider confirms the money moved (signature, reference,
    /// amount and currency already checked by the caller). Idempotent: a duplicate confirmation
    /// (already Verified or Completed) is a no-op, so replayed webhooks are safe.
    /// </summary>
    public void MarkVerified(string providerReference, string? verifyRaw, DateTime utcNow)
    {
        if (Status is PaymentStatus.Verified or PaymentStatus.Completed) return;
        RequireStatus(nameof(MarkVerified), PaymentStatus.Processing);
        ProviderReference = Guard.NotNullOrWhiteSpace(providerReference);
        VerifyRaw = verifyRaw;
        Status = PaymentStatus.Verified;
        Touch(utcNow);
    }

    /// <summary>Verified → Completed once the ledger entry and subscription are written. Idempotent.</summary>
    public void MarkCompleted(DateTime utcNow)
    {
        if (Status == PaymentStatus.Completed) return;
        RequireStatus(nameof(MarkCompleted), PaymentStatus.Verified);
        Status = PaymentStatus.Completed;
        Touch(utcNow);
    }

    /// <summary>
    /// Marks the attempt failed. Legal only from a pre-money state (Pending/Processing): once a
    /// payment is Verified the money is taken, so it must be reconciled, never silently failed.
    /// Idempotent when already Failed.
    /// </summary>
    public void MarkFailed(string reason, DateTime utcNow)
    {
        if (Status == PaymentStatus.Failed) return;
        RequireStatus(nameof(MarkFailed), PaymentStatus.Pending, PaymentStatus.Processing);
        FailureReason = Guard.NotNullOrWhiteSpace(reason);
        Status = PaymentStatus.Failed;
        Touch(utcNow);
    }

    /// <summary>
    /// Closes a checkout an admin has confirmed with the provider will not be paid: <see cref="MarkFailed"/> with the
    /// admin's reason, stamped as theirs. Legal from Pending or Processing only; money already taken is never closed.
    /// </summary>
    public void CloseByAdmin(string reason, DateTime utcNow)
    {
        RequireStatus(nameof(CloseByAdmin), PaymentStatus.Pending, PaymentStatus.Processing);
        var text = Guard.NotNullOrWhiteSpace(reason);
        MarkFailed(text.Length <= MaxFailureReasonLength ? text : text[..MaxFailureReasonLength], utcNow);
        ClosedByAdminAtUtc = utcNow;
    }

    /// <summary>
    /// Failed → Processing, for the one case that overrules a failure: the provider now confirms the money
    /// moved. A checkout can be closed on our side (a sweep, a definite answer that later proved wrong)
    /// and still be paid, and the provider's word on settlement is authoritative — refusing it would leave
    /// a paying customer with nothing and no route to fix it. The earlier reason is kept in
    /// <see cref="FailureReason"/> for the audit trail. Callers move straight on to
    /// <see cref="MarkVerified"/>; nothing else is legal from here. Idempotent when already Processing.
    /// </summary>
    public void Reopen(DateTime utcNow)
    {
        if (Status == PaymentStatus.Processing) return;
        RequireStatus(nameof(Reopen), PaymentStatus.Failed);
        var note = $"Reopened {utcNow:u}: the provider confirmed payment after this checkout was closed. Earlier failure: {FailureReason}";
        FailureReason = note.Length <= MaxFailureReasonLength ? note : note[..MaxFailureReasonLength];
        ClosedByAdminAtUtc = null;
        Status = PaymentStatus.Processing;
        Touch(utcNow);
    }

    /// <summary>The column width of <see cref="FailureReason"/>.</summary>
    private const int MaxFailureReasonLength = 1000;

    private void Touch(DateTime utcNow) => UpdatedAtUtc = utcNow;

    private void RequireStatus(string operation, params PaymentStatus[] allowed)
    {
        if (Array.IndexOf(allowed, Status) < 0)
            throw new InvalidOperationException(
                $"{operation} is not allowed from status {Status}; expected one of {string.Join(", ", allowed)}.");
    }
}
