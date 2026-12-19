using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Billing.Gateways;

/// <summary>
/// Bachs adapter. Opens a hosted checkout and reports, authoritatively, what Bachs says about it —
/// nothing more: no ledger write, no entitlement, no retry loop (resilience is attached to this
/// adapter's <see cref="HttpClient"/> in DI).
/// </summary>
/// <remarks>
/// Three properties of the Bachs API shape this adapter and are worth stating, because each one has a
/// tempting wrong implementation:
/// <list type="number">
/// <item><description>
/// <b>Recurrence is a property of the product, not of the request.</b> There is no recurring flag and no
/// create-subscription endpoint: a checkout becomes a subscription because a catalog product in the cart
/// has a <c>billing_cycle</c>, and a subscription checkout needs exactly one such product (a raw amount is
/// rejected in a cart). So a recurring plan code has to resolve to a <c>prod_…</c> id via
/// <see cref="BachsOptions.ProductMap"/>, and the price we charge lives in Bachs' catalog, not in our
/// request body. That coupling is checked where it can be checked safely — at verification, against the
/// amount we recorded — so a catalog price that drifts from our plan price blocks fulfilment instead of
/// silently granting a subscription for the wrong money. A ONE-OFF is the other branch of the same fact:
/// it sends <c>pricing</c> instead of a cart, needs no catalog product, and Bachs settles it as
/// <c>mode: "payment"</c>. The two pricing sources are mutually exclusive, and which one we send is the
/// only thing that decides the mode.
/// </description></item>
/// <item><description>
/// <b>Bachs cannot be asked about a payment by our own reference.</b> No endpoint accepts one: the
/// checkout GET takes only Bachs' <c>chk_</c> id, and the payments list filters on nothing but
/// limit/offset/status. Worse, Bachs documents that unknown query parameters are silently dropped, so a
/// hopeful <c>?reference=…</c> returns an unfiltered first page with HTTP 200 — an adapter that trusted
/// it would attribute a stranger's payment to our order. Verification therefore goes strictly through
/// the <c>checkout_id</c> learned at initiation, and the echoed reference is re-asserted on the way back.
/// That is also why initiation fails when Bachs returns a checkout URL without an id: sending a user to
/// a checkout we could never verify would be taking money we can never honour.
/// </description></item>
/// <item><description>
/// <b>Money is a decimal string in major units</b> (<c>"29.00"</c>), always beside its currency. It
/// crosses into our integral minor units only through <see cref="CurrencyUnits"/>, and an amount we
/// cannot read exactly is treated as "provider unreachable", never as zero and never as a mismatch.
/// </description></item>
/// </list>
/// A failure here is classified rather than just reported, because the caller acts on the distinction:
/// anything that leaves the outcome unknown (timeout, 5xx, 429, idempotency conflict) comes back as
/// <see cref="ErrorType.Network"/> so the transaction stays reclaimable by the same idempotency key,
/// while a definite refusal (validation, auth, unknown product) is terminal. Verification never invents
/// a decline: only Bachs' own terminal non-success states produce <c>Succeeded: false</c>.
/// </remarks>
internal sealed class BachsPaymentGateway : IPaymentGateway
{
    private const string CheckoutSessionsPath = "/v1/checkout-sessions";
    private const string IdempotencyHeader = "Idempotency-Key";

    /// <summary>
    /// Omits null properties so one payload shape can carry optional fields. Bachs fingerprints
    /// idempotent requests on the exact body, so the serialized bytes must be stable across retries —
    /// hence a single options instance and a payload whose property order is fixed by its declaration.
    /// </summary>
    private static readonly JsonSerializerOptions PayloadJson = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    private readonly BachsOptions _options;
    private readonly ILogger<BachsPaymentGateway> _logger;

    public BachsPaymentGateway(HttpClient http, BachsOptions options, ILogger<BachsPaymentGateway> logger)
    {
        _http = http;
        _options = options;
        _logger = logger;
    }

    public PaymentProvider Provider => PaymentProvider.Bachs;
    public IReadOnlyCollection<string> SupportedCurrencies => _options.Currencies;

    public async Task<Result<GatewayInitiation>> InitiateAsync(GatewayInitiationRequest request, CancellationToken ct)
    {
        // Only a recurring session needs a catalog product — the cart is what makes it recurring. A
        // one-off carries its own amount, so demanding a mapping for one would refuse a charge Bachs
        // would have taken happily.
        string? productId = null;
        if (request.Recurring)
        {
            productId = _options.ProductIdFor(request.PlanCode);
            if (productId is null)
            {
                // Terminal on purpose: Bachs is never contacted, so no money can have moved, and retrying
                // cannot help until someone maps this plan. Failing loudly beats opening a one-off charge
                // that would never become a subscription.
                return Error.Validation(
                    "Bachs.Initiate", $"No Bachs product is mapped for plan '{request.PlanCode}'.");
            }
        }

        // The pricing source IS the session mode, and Bachs never says so out loud: a cart of catalog
        // products yields `mode: "subscription"`, a raw `pricing` amount yields `mode: "payment"`. The two
        // are mutually exclusive — a body carrying both is refused with "Provide exactly one pricing
        // source" — so exactly one of these is non-null, and `WhenWritingNull` drops the other.
        object? productCart = productId is null
            ? null
            : new[] { new { product_id = productId, quantity = 1 } };

        object? pricing = productId is not null
            ? null
            : new
            {
                amount = CurrencyUnits.ToMajorString(request.AmountMinor, request.Currency),
                currency = request.Currency,
            };

        var payload = new
        {
            // `name` is required by the reference schema. Real users can still have a blank profile
            // name, and a 400 there would block the upgrade entirely, so fall back to the email's local
            // part rather than send nothing.
            customer = new
            {
                email = request.CustomerEmail,
                name = FallbackName(request.CustomerName, request.CustomerEmail),
            },

            // Exactly one pricing source, chosen above. A cart makes the session recurring; a `pricing`
            // amount makes it a single charge.
            product_cart = productCart,
            pricing = pricing,
            reference = request.Reference,
            success_url = request.CallbackUrl,

            // Pins a catalog product to the currency we priced and recorded, so a multi-currency product
            // cannot settle in one we did not expect. A one-off states its currency inside `pricing`, and
            // sending both there is redundant at best, so it is omitted.
            billing_currency = request.Recurring ? request.Currency : null,

            // Subscriptions bill USD cards only, and a recurring session needs a method Bachs can save for the
            // renewals (else CHECKOUT_CANNOT_SAVE_PAYMENT_METHOD), so it offers the dollar card corridor alone.
            // `payment_method_types` is the documented field and its values are corridors; a corridor left out is
            // not offered. A one-off offers every method the account is enabled for, so it is omitted, unless the caller
            // restricted it to one (Pay with OPay: NGN_OPAY).
            payment_method_types = request.Recurring ? new[] { "USD_CARD" } : request.PaymentMethodTypes,
            expires_in_minutes = _options.CheckoutExpiryMinutes,
            metadata = new { plan_code = request.PlanCode, reference = request.Reference },
        };

        // Serialized once and sent as bytes: Bachs' idempotency fingerprint covers method, path AND
        // body, so a retry that re-serializes into different whitespace or key order would be rejected
        // as a conflict instead of replaying the original session.
        var body = JsonSerializer.Serialize(payload, PayloadJson);

        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, CheckoutSessionsPath)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };

            // Per-request, not a client default: the key identifies THIS initiation attempt. Our caller
            // keeps it stable across retries of the same pending transaction, which is what makes Bachs
            // return the original checkout instead of opening a second one.
            message.Headers.TryAddWithoutValidation(IdempotencyHeader, request.IdempotencyKey);

            using var response = await _http.SendAsync(message, ct);
            var raw = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Bachs checkout-session create failed: {Status} {Detail}",
                    (int)response.StatusCode, Describe(raw));

                // Our key was reused with a different body (the customer renamed their profile, the return
                // page changed): definite, not unknown. Nothing sent with this body can ever replay through
                // this key, so the caller closes its row and opens a fresh one rather than refusing every
                // attempt until the stale sweep. An IDEMPOTENCY_IN_PROGRESS 409 is the same key still being
                // handled and stays transient, as documented.
                if (response.StatusCode == HttpStatusCode.Conflict && IsKeyConflict(raw))
                    return Error.Conflict(KeyConflictCode, $"Bachs returned 409: {Describe(raw)}");

                return LeavesOutcomeUnknown(response.StatusCode)
                    ? Error.Network("Bachs.Initiate", $"Bachs returned {(int)response.StatusCode}: {Describe(raw)}")
                    : Error.Validation("Bachs.Initiate", $"Bachs returned {(int)response.StatusCode}: {Describe(raw)}");
            }

            // Three different 201 shapes are documented for this one endpoint, so only the three fields
            // all of them agree on are read, and none of them is assumed present.
            var checkoutUrl = ReadString(raw, "checkout_url");
            var checkoutId = ReadString(raw, "checkout_id");

            if (string.IsNullOrWhiteSpace(checkoutUrl) || string.IsNullOrWhiteSpace(checkoutId))
            {
                // Transient, not terminal: a session may well be open on Bachs' side, and the row must
                // stay reclaimable by the same idempotency key — which is the only thing that can hand
                // us the id we just failed to read.
                return Error.Network(
                    "Bachs.Initiate", "Bachs did not return both a checkout URL and a checkout id.");
            }

            // The reference is what every later webhook correlates on. If Bachs echoed a different one,
            // we are looking at someone else's session and must not hand its URL to this user.
            var echoed = ReadString(raw, "reference");
            if (!string.IsNullOrEmpty(echoed) && !string.Equals(echoed, request.Reference, StringComparison.Ordinal))
            {
                _logger.LogError(
                    "Bachs echoed reference {Echoed} for checkout {CheckoutId}, expected {Expected}.",
                    echoed, checkoutId, request.Reference);
                return Error.Failure("Bachs.Initiate", "Bachs echoed a different reference for this checkout.");
            }

            return new GatewayInitiation(checkoutUrl, checkoutId, raw);
        }
        catch (HttpRequestException ex)
        {
            return Error.Network("Bachs.Initiate", $"Could not reach Bachs: {ex.Message}");
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            // A client-side timeout is the canonical "we do not know what happened" case: the session
            // may exist and the user may already be looking at it.
            return Error.Network("Bachs.Initiate", $"Bachs did not respond in time: {ex.Message}");
        }
        catch (Exception ex) when (OutboundFailure.IsUnanswered(ex, ct))
        {
            return OutboundFailure.ToError(ex, "Bachs.Initiate", "Bachs");
        }
    }

    public Task<Result<GatewayVerification>> VerifyAsync(GatewayVerificationRequest request, CancellationToken ct)
        => VerifyAsync(request, onSession: null, ct);

    /// <summary>
    /// The verification, and from the same session read what the page has seen of the customer: an open session
    /// with a failed charge is a declined attempt, one whose charge is processing a transfer under way.
    /// </summary>
    public async Task<GatewayCheck> CheckAsync(GatewayVerificationRequest request, CancellationToken ct)
    {
        string? session = null;
        var verification = await VerifyAsync(request, raw => session = raw, ct);
        return new GatewayCheck(verification, session is null ? null : ReadAttempt(session));
    }

    /// <summary>
    /// What a checkout session shows of the customer. Bachs keeps one charge per session, so its status (or the
    /// session's payment_status) is the latest thing tried. On a session not yet settled: processing or pending is
    /// money on its way, which on this account's one-off sessions is a bank transfer (a card settles or fails at
    /// once), and so is a charge already reading paid while the session catches up; failed or declined is a declined
    /// attempt; no charge at all is no attempt. A settled session is paid, and reads as no attempt.
    /// </summary>
    internal static CheckoutAttempt ReadAttempt(string raw)
    {
        var session = ReadString(raw, "status");
        var charge = ReadString(raw, "charge", "status");
        var payment = ReadString(raw, "payment_status");
        static bool Is(string? value, params string[] any)
            => value is not null && any.Any(a => string.Equals(value, a, StringComparison.OrdinalIgnoreCase));

        if (IsTerminalSuccess(session))
            return CheckoutAttempt.None;
        string[] moving = ["processing", "pending", "succeeded", "paid", "overpaid", "accepted"];
        if (Is(charge, moving) || Is(payment, moving))
            return CheckoutAttempt.TransferStarted;
        if (Is(charge, "failed", "declined") || Is(payment, "failed", "declined"))
            return CheckoutAttempt.Declined;
        return CheckoutAttempt.None;
    }

    private async Task<Result<GatewayVerification>> VerifyAsync(
        GatewayVerificationRequest request, Action<string>? onSession, CancellationToken ct)
    {
        // Not knowing Bachs' id is not evidence that the payment failed — and Bachs has no other way to
        // look it up — so this is transient. Declaring failure here would strand a paid customer.
        if (string.IsNullOrWhiteSpace(request.ProviderReference))
            return Error.Network("Bachs.Verify", "No Bachs checkout id is recorded for this payment yet.");

        var checkoutId = request.ProviderReference;

        try
        {
            using var response = await _http.GetAsync(
                $"{CheckoutSessionsPath}/{Uri.EscapeDataString(checkoutId)}", ct);
            var raw = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                // Every non-2xx is transient here, including 404 and 401. Verification exists to find out
                // whether money moved; an answer we could not obtain must never be reported as "it
                // didn't", because the caller treats a non-success as final and stops asking.
                _logger.LogWarning(
                    "Bachs checkout {CheckoutId} verify failed: {Status} {Detail}",
                    checkoutId, (int)response.StatusCode, Describe(raw));
                return Error.Network("Bachs.Verify", $"Bachs returned {(int)response.StatusCode} for {checkoutId}.");
            }

            // Belt to the braces of looking up by Bachs' own id: if the session we were handed carries a
            // different reference, something is mismatched at the identity level and no amount of
            // retrying will fix it. Absent (null) is documented and fine — the id already binds it.
            var echoed = ReadString(raw, "reference");
            if (!string.IsNullOrEmpty(echoed) && !string.Equals(echoed, request.Reference, StringComparison.Ordinal))
            {
                _logger.LogError(
                    "Bachs checkout {CheckoutId} carries reference {Echoed}, expected {Expected}.",
                    checkoutId, echoed, request.Reference);
                return Error.Failure("Bachs.Verify", "Bachs returned a checkout for a different reference.");
            }

            // This checkout's own session: what it shows of the customer is read from it (CheckAsync).
            onSession?.Invoke(raw);

            var status = ReadString(raw, "status");
            var paymentStatus = ReadString(raw, "payment_status");
            var chargeStatus = ReadString(raw, "charge", "status");

            // Two money figures, and they mean different things. The session's `amount`/`currency` is the
            // base price — what we priced, sent in `pricing`, and recorded on the transaction. The charge's
            // is what the payer was actually charged, which for a dollar one-off on this account is naira
            // by FX conversion ($79.00 is charged as NGN 113,421.48). So the session is what we verify
            // against; the charge stands in only when the session states no amount, and only in the same
            // currency — a naira figure read as dollars would be a 1,400× entitlement bug.
            var sessionCurrency = ReadString(raw, "currency");
            var sessionAmountStr = ReadString(raw, "amount");
            var chargeCurrency = ReadString(raw, "charge", "currency");
            var chargeAmountStr = ReadString(raw, "charge", "amount");

            // A session amount is only ever read in the session's own currency, even when that is missing.
            var currency = sessionAmountStr is not null ? sessionCurrency : sessionCurrency ?? chargeCurrency;
            var chargeInSessionCurrency = string.IsNullOrWhiteSpace(chargeCurrency)
                || string.Equals(chargeCurrency, currency, StringComparison.OrdinalIgnoreCase);
            var amountStr = sessionAmountStr ?? (chargeInSessionCurrency ? chargeAmountStr : null);
            var amountMinor = CurrencyUnits.TryToMinor(amountStr, currency ?? string.Empty);

            // A closed, documented enum, unlike the open-ended status set on the webhook payload — which
            // is exactly why fulfilment re-verifies here instead of trusting the event's own verdict.
            if (IsTerminalNonSuccess(status))
            {
                // Final: an expired, cancelled, failed, or underpaid session cannot be paid, now or later. Saying so lets the
                // caller close the transaction, which is what frees the user to start a fresh checkout.
                return new GatewayVerification(
                    Succeeded: false, amountMinor ?? 0, currency ?? string.Empty, checkoutId, null, raw,
                    Terminal: true);
            }

            if (!IsTerminalSuccess(status))
            {
                // `open` (still awaiting the customer) or a status this adapter does not know. Neither is
                // evidence of anything, so the caller keeps asking rather than concluding. An open session is
                // payable whatever its charge says: a declined card or a transfer still arriving shows as a
                // failed or processing charge with money outstanding, and the customer can still finish —
                // closing it here would turn a payment in progress into a dead checkout.
                return Error.Network(
                    "Bachs.Verify", $"Bachs checkout {checkoutId} is not in a terminal state (status: {status ?? "unknown"}).");
            }

            // `completed`/`succeeded`/`accepted` is documented as payment settled, so a failed/canceled payment_status
            // alongside it is a contradiction. Refuse to fulfil, and refuse to declare failure either.
            if (IsFailedPaymentStatus(paymentStatus))
            {
                _logger.LogError(
                    "Bachs checkout {CheckoutId} is {Status} but payment_status is {PaymentStatus}.",
                    checkoutId, status, paymentStatus);
                return Error.Network(
                    "Bachs.Verify", $"Bachs checkout {checkoutId} reports {status} with payment_status {paymentStatus}.");
            }

            // A settled session with money still outstanding was underpaid (amount_remaining > 0 per Bachs'
            // reconciliation docs) — final, unless the merchant accepted the shortfall, in which case Bachs
            // settles the charge as `accepted` and it is to be fulfilled. The balance is in the CHARGE
            // currency, so it is read in that currency's units.
            var remainingStr = ReadString(raw, "amount_remaining") ?? ReadString(raw, "charge", "amount_remaining");
            var remainingMinor = CurrencyUnits.TryToMinor(remainingStr, chargeCurrency ?? currency ?? string.Empty);
            if (remainingMinor is > 0)
            {
                if (!IsAccepted(status) && !IsAccepted(chargeStatus) && !IsAccepted(paymentStatus))
                {
                    _logger.LogWarning(
                        "Bachs checkout {CheckoutId} has outstanding balance of {RemainingMinor} {Currency}.",
                        checkoutId, remainingMinor, chargeCurrency ?? currency);
                    return new GatewayVerification(
                        Succeeded: false, amountMinor ?? 0, currency ?? string.Empty, checkoutId, null, raw,
                        Terminal: true);
                }

                _logger.LogInformation(
                    "Bachs checkout {CheckoutId} was accepted with {RemainingMinor} {Currency} outstanding.",
                    checkoutId, remainingMinor, chargeCurrency ?? currency);
            }

            if (amountMinor is null || string.IsNullOrWhiteSpace(currency))
            {
                // We will not fulfil against an amount we cannot read exactly. Transient, so it is
                // retried and then escalated, rather than being rounded into a wrong entitlement.
                return Error.Network(
                    "Bachs.Verify", $"Bachs checkout {checkoutId} did not report a readable amount and currency.");
            }

            if (chargeInSessionCurrency)
            {
                // Same currency, so the two figures are directly comparable. A charge above the session's price
                // is Bachs' processing fee passed on to the payer (the account's "customer pays fees" setting:
                // $1.99 charged as $2.49): they paid at least what we priced, so it verifies at the session's
                // price, which is what we recorded. A charge below it is a contradiction we cannot read — we do
                // not know which one the customer was charged — so neither is used. Escalating beats fulfilling
                // against the wrong money, and beats declining a payment that may be good.
                var chargeMinor = CurrencyUnits.TryToMinor(chargeAmountStr, currency);
                if (!string.IsNullOrWhiteSpace(chargeAmountStr) && chargeMinor is null)
                {
                    return Error.Network(
                        "Bachs.Verify", $"Bachs checkout {checkoutId} reports a charge amount that cannot be read.");
                }
                if (sessionAmountStr is not null && chargeMinor is not null && chargeMinor > amountMinor)
                {
                    _logger.LogInformation(
                        "Bachs checkout {CheckoutId}: charged {ChargeAmount} for a session priced {SessionAmount} {Currency} (fee passed to the payer).",
                        checkoutId, chargeMinor.Value, amountMinor.Value, currency);
                }
                else if (sessionAmountStr is not null && chargeMinor is not null && chargeMinor != amountMinor)
                {
                    _logger.LogError(
                        "Bachs checkout {CheckoutId} reports session amount {SessionAmount} but charge amount {ChargeAmount}.",
                        checkoutId, amountMinor.Value, chargeMinor.Value);
                    return Error.Network(
                        "Bachs.Verify",
                        $"Bachs checkout {checkoutId} disagrees with its own charge about the amount.");
                }
            }
            else
            {
                // A different currency on the charge is FX conversion, not a contradiction: the customer paid
                // the session's price in the money they hold, and the charge figure is not comparable with
                // ours. What has to be positively true instead is that the money moved.
                _logger.LogInformation(
                    "Bachs checkout {CheckoutId}: {Amount} {Currency} charged as {ChargeAmount} {ChargeCurrency} (billing currency {BillingCurrency}).",
                    checkoutId, amountStr, currency, chargeAmountStr, chargeCurrency, ReadString(raw, "billing_currency"));

                if (!IsPaidPaymentStatus(paymentStatus) && !IsSettledCharge(chargeStatus))
                {
                    return Error.Network(
                        "Bachs.Verify",
                        $"Bachs checkout {checkoutId} is {status} but reports no settled payment (payment_status: {paymentStatus ?? "none"}, charge: {chargeStatus ?? "none"}).");
                }
            }

            // The checkout id stays the provider reference even though the charge has an id of its own:
            // it is the ONLY key that can verify this payment again, so overwriting it with a charge or
            // payment id would make every later lookup a 404.
            var subscriptionRef = ReadString(raw, "charge", "subscription_id");

            return new GatewayVerification(
                Succeeded: true, amountMinor.Value, currency, checkoutId, subscriptionRef, raw, Terminal: true);
        }
        catch (HttpRequestException ex)
        {
            return Error.Network("Bachs.Verify", $"Could not reach Bachs: {ex.Message}");
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            return Error.Network("Bachs.Verify", $"Bachs did not respond in time: {ex.Message}");
        }
        catch (Exception ex) when (OutboundFailure.IsUnanswered(ex, ct))
        {
            return OutboundFailure.ToError(ex, "Bachs.Verify", "Bachs");
        }
    }

    /// <summary>The error code of an idempotency key bound to a different body; see <see cref="IsKeyConflict"/>.</summary>
    internal const string KeyConflictCode = "Bachs.Initiate.KeyConflict";

    /// <summary>
    /// Bachs' <c>IDEMPOTENCY_CONFLICT</c>: the key was already bound to another method, path or body. Only that
    /// code, read from the envelope; any other 409 (<c>IDEMPOTENCY_IN_PROGRESS</c>, or one with no readable code)
    /// is treated as outcome unknown.
    /// </summary>
    private static bool IsKeyConflict(string raw)
        => string.Equals(ReadString(raw, "error_code"), "IDEMPOTENCY_CONFLICT", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the status code leaves it unknown whether Bachs acted. 429 and 5xx are the plain
    /// transient cases; 409 is included because, short of a stated key conflict, it means our idempotency
    /// key is still being handled or was reused — the original session may be alive and paid, and burning
    /// the transaction would retire the only key that can still reach it.
    /// </summary>
    private static bool LeavesOutcomeUnknown(HttpStatusCode status)
        => (int)status >= 500
            || status == HttpStatusCode.RequestTimeout
            || status == HttpStatusCode.TooManyRequests
            || status == HttpStatusCode.Conflict;

    /// <summary>Bachs' terminal non-success checkout/charge states. Note the British <c>cancelled</c>.</summary>
    private static bool IsTerminalNonSuccess(string? status)
        => string.Equals(status, "expired", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "cancelled", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "canceled", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "failed", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "underpaid", StringComparison.OrdinalIgnoreCase);

    /// <summary>Bachs' terminal success checkout/charge states.</summary>
    private static bool IsTerminalSuccess(string? status)
        => string.Equals(status, "completed", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "succeeded", StringComparison.OrdinalIgnoreCase)
            || string.Equals(status, "accepted", StringComparison.OrdinalIgnoreCase);

    private static bool IsFailedPaymentStatus(string? paymentStatus)
        => string.Equals(paymentStatus, "failed", StringComparison.OrdinalIgnoreCase)
            || string.Equals(paymentStatus, "canceled", StringComparison.OrdinalIgnoreCase)
            || string.Equals(paymentStatus, "cancelled", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A session-level <c>payment_status</c> that says money was collected. The reference uses
    /// <c>succeeded</c>; the <c>checkout.completed</c> example uses <c>paid</c>. Either is the same fact, and
    /// so are <c>overpaid</c> and <c>accepted</c> — the same fulfilable states the charge can settle in.
    /// </summary>
    private static bool IsPaidPaymentStatus(string? paymentStatus)
        => string.Equals(paymentStatus, "succeeded", StringComparison.OrdinalIgnoreCase)
            || string.Equals(paymentStatus, "paid", StringComparison.OrdinalIgnoreCase)
            || string.Equals(paymentStatus, "overpaid", StringComparison.OrdinalIgnoreCase)
            || IsAccepted(paymentStatus);

    /// <summary>
    /// Charge states that are fulfilable: collected in full, collected with more than was due, or a
    /// short/long payment the merchant accepted as final.
    /// </summary>
    private static bool IsSettledCharge(string? chargeStatus)
        => string.Equals(chargeStatus, "succeeded", StringComparison.OrdinalIgnoreCase)
            || string.Equals(chargeStatus, "overpaid", StringComparison.OrdinalIgnoreCase)
            || IsAccepted(chargeStatus);

    private static bool IsAccepted(string? status)
        => string.Equals(status, "accepted", StringComparison.OrdinalIgnoreCase);

    private static string FallbackName(string? name, string email)
    {
        if (!string.IsNullOrWhiteSpace(name))
            return name.Trim();

        var at = email.IndexOf('@', StringComparison.Ordinal);
        return at > 0 ? email[..at] : email;
    }

    /// <summary>
    /// Renders a Bachs error envelope for logs and messages: the <c>error_code</c> and a short <c>detail</c>
    /// when the envelope carries them, else only how long the body was. The body itself is never written
    /// out — a validation reply can echo what we sent, the customer's email included, and these lines go
    /// to the logs and on to Sentry.
    /// </summary>
    private static string Describe(string raw)
    {
        var code = ReadString(raw, "error_code");
        var detail = ReadString(raw, "detail");

        if (code is null && detail is null)
            return string.IsNullOrWhiteSpace(raw) ? "(no body)" : $"(unreadable body of {raw.Length} characters)";

        return string.Join(' ', new[] { code, detail is null ? null : Truncate(detail) }.Where(p => !string.IsNullOrWhiteSpace(p)));
    }

    private static string Truncate(string value)
        => value.Length <= 200 ? value : string.Concat(value.AsSpan(0, 200), "…");

    private static string? ReadString(string raw, params string[] path)
    {
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var current = doc.RootElement;
            foreach (var segment in path)
            {
                if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out var next))
                    return null;
                current = next;
            }

            return current.ValueKind switch
            {
                JsonValueKind.String => current.GetString(),
                // Amounts are documented as strings but appear bare in places; read a number rather than
                // treating a readable amount as unreadable.
                JsonValueKind.Number => current.GetRawText(),
                _ => null,
            };
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
