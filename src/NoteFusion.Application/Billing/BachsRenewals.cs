using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Billing;

/// <summary>
/// Dollar Pro and choir plans that renew by themselves through Bachs ("Renew automatically" on the website). A checkout
/// with it ticked opens a Bachs subscription; its first payment is fulfilled like any checkout and ties the subscription
/// to the account (<see cref="LinkAsync"/>). After that Bachs charges the card every cycle and tells us by webhook:
/// <list type="bullet">
/// <item><description><c>invoice.paid</c> for a renewal is recorded as a payment of its own (the invoice id is its unique
/// reference, so it is recorded once) and adds one period to the membership, as every payment does. The invoice of the
/// subscription's first cycle is the checkout's own payment and is not counted again.</description></item>
/// <item><description><c>customer.subscription.*</c> and <c>invoice.payment_failed</c> re-read the subscription from Bachs
/// and keep what it says (status, the cycle's end, stopping at period end). Re-reading rather than trusting the payload
/// is what makes events arriving out of order harmless.</description></item>
/// </list>
/// A failed renewal changes no access: the period paid for ends when it ends, Bachs retries the card and emails the
/// member, and a retry that succeeds is an <c>invoice.paid</c> like any other.
/// </summary>
public static class BachsRenewals
{
    /// <summary>The Bachs events this class handles (stored for the worker, unlike the other non-settling events).</summary>
    public static readonly string[] Events =
    [
        "invoice.paid", "invoice.payment_failed",
        "customer.subscription.created", "customer.subscription.updated", "customer.subscription.deleted"
    ];

    /// <summary>
    /// An invoice whose period starts this close to the subscription's own start is its first cycle, paid at checkout.
    /// A renewal starts a whole period (at least a week) later.
    /// </summary>
    private static readonly TimeSpan FirstCycleWindow = TimeSpan.FromDays(1);

    public static bool Handles(PaymentProvider provider, string eventType)
        => provider == PaymentProvider.Bachs && Events.Contains(eventType, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// "Renew automatically" may be offered for this plan: a Pro or choir plan by the month or year at the standard dollar
    /// price (Bachs bills subscriptions on USD cards only, and the regional and naira sets are left one-off), mapped to a
    /// recurring Bachs product with auto-renew switched on.
    /// </summary>
    internal static bool Offered(Plan plan, IBachsSubscriptions bachs)
        => Offered(plan.Code, plan.Currency, plan.Interval, bachs);

    /// <inheritdoc cref="Offered(Plan, IBachsSubscriptions)"/>
    internal static bool Offered(string code, string currency, BillingInterval interval, IBachsSubscriptions bachs)
        => interval is BillingInterval.Monthly or BillingInterval.Yearly
           && string.Equals(currency, "USD", StringComparison.OrdinalIgnoreCase)
           && PlanEligibility.TierOf(code, currency) == PlanEligibility.Tier.StandardDollar
           && bachs.Renews(code);

    /// <summary>The account's subscription of this kind (Pro or choir) that Bachs will charge again, if any.</summary>
    internal static async Task<BachsSubscription?> RenewingAsync(
        IApplicationDbContext db, Guid userId, bool choir, CancellationToken ct)
    {
        var rows = await db.BachsSubscriptions.Where(s => s.UserId == userId).ToListAsync(ct);
        if (rows.Count == 0)
            return null;
        var planIds = rows.Select(r => r.PlanId).Distinct().ToList();
        var choirPlans = await db.Plans.Where(p => planIds.Contains(p.Id) && p.ChoirSeats != null).Select(p => p.Id).ToListAsync(ct);
        return rows
            .Where(r => r.Renews && choirPlans.Contains(r.PlanId) == choir)
            .OrderByDescending(r => r.UpdatedAtUtc)
            .FirstOrDefault();
    }

    /// <summary>
    /// Asks Bachs to stop the subscription when its current cycle ends and records what Bachs then says. Success only
    /// once Bachs no longer renews it: a definite refusal (one already cancelled) is read back to see, and anything
    /// unanswered is a failure the member can try again, with nothing recorded as stopped while Bachs may still charge.
    /// Staged only: the caller saves.
    /// </summary>
    internal static async Task<Result> StopAsync(
        IBachsSubscriptions bachs, BachsSubscription row, DateTime now, CancellationToken ct)
    {
        var stopped = await bachs.CancelAtPeriodEndAsync(row.SubscriptionId, ct);
        var read = stopped.IsSuccess ? stopped : await bachs.GetAsync(row.SubscriptionId, ct);
        if (read.IsFailure)
            return read.Error;

        var sub = read.Value;
        row.Record(sub.Status, sub.CancelAtPeriodEnd, sub.CurrentPeriodEndUtc, sub.NextBilledAtUtc, sub.CanceledAtUtc, sub.CustomerId, now);
        return row.Renews
            ? Error.Network("BILLING_BACHS_STILL_RENEWS", $"Bachs still renews {row.SubscriptionId}.")
            : Result.Success();
    }

    /// <summary>
    /// A closed account is charged nothing more: every subscription of its that still renews is stopped at the end of its
    /// cycle, each saved as Bachs answers. Best effort, as closing must not wait on Bachs: one Bachs could not stop is
    /// stopped again when its next event or renewal arrives (<see cref="ApplyAsync"/>). False when any was left renewing.
    /// </summary>
    public static async Task<bool> StopForClosedAccountAsync(
        IApplicationDbContext db, IBachsSubscriptions? bachs, Guid userId, DateTime now, CancellationToken ct)
    {
        var rows = (await db.BachsSubscriptions.Where(s => s.UserId == userId).ToListAsync(ct)).Where(s => s.Renews).ToList();
        if (rows.Count == 0)
            return true;
        if (bachs is null)
            return false;

        var all = true;
        foreach (var row in rows)
        {
            all &= (await StopAsync(bachs, row, now, ct)).IsSuccess;
            await db.SaveChangesAsync(ct);
        }
        return all;
    }

    /// <summary>
    /// Ties the subscription a renewing checkout opened to its account, staged in the fulfilment's unit of work. Bachs
    /// names it on the checkout's charge (<c>charge.subscription_id</c>); a checkout that names none is linked later from
    /// the subscription's own events, through our reference in its metadata.
    /// </summary>
    internal static async Task LinkAsync(
        IApplicationDbContext db, PaymentTransaction tx, string? subscriptionId, DateTime now, CancellationToken ct)
    {
        if (!tx.AutoRenew || tx.Provider != PaymentProvider.Bachs || string.IsNullOrWhiteSpace(subscriptionId))
            return;
        var known = db.BachsSubscriptions.Local.Any(s => s.SubscriptionId == subscriptionId)
                    || await db.BachsSubscriptions.AnyAsync(s => s.SubscriptionId == subscriptionId, ct);
        if (!known)
            db.BachsSubscriptions.Add(BachsSubscription.Link(tx.UserId, tx.PlanId, subscriptionId, tx.Reference, now));
    }

    /// <summary>
    /// Applies one stored Bachs subscription or invoice event. Success marks it handled; a failure is retried by the
    /// worker (and parked for the admins after its last try), so nothing that may be money is ever dropped.
    /// </summary>
    internal static async Task<Result> ApplyAsync(
        IApplicationDbContext db, IBachsSubscriptions bachs, IDateTimeProvider clock, IEmailSender email, ILogger logger,
        WebhookEvent e, CancellationToken ct)
    {
        var payload = ReadPayload(e.Payload);
        if (payload is null)
            return Error.Validation("BILLING_WEBHOOK_UNREADABLE", "The Bachs event's data could not be read.");

        var subscriptionId = payload.SubscriptionId;
        if (string.IsNullOrWhiteSpace(subscriptionId))
        {
            // An invoice that belongs to no subscription is not ours to count (Bachs bills one-offs by checkout).
            e.MarkProcessed(clock.UtcNow);
            await db.SaveChangesAsync(ct);
            return Result.Success();
        }

        var read = await bachs.GetAsync(subscriptionId, ct);
        if (read.IsFailure)
            return read.Error;
        var sub = read.Value;

        var now = clock.UtcNow;
        var row = await db.BachsSubscriptions.FirstOrDefaultAsync(s => s.SubscriptionId == subscriptionId, ct)
                  ?? await LinkFromMetadataAsync(db, sub, now, ct);
        if (row is null)
        {
            // Not one of ours yet. Its checkout may still be on its way to fulfilment, which links it; an invoice that
            // could be a renewal is retried until then, anything else is only a notice.
            if (string.Equals(e.EventType, "invoice.paid", StringComparison.OrdinalIgnoreCase))
                return Error.Network("BILLING_BACHS_SUBSCRIPTION_UNKNOWN", $"Bachs subscription {subscriptionId} is not linked to an account yet.");
            e.MarkProcessed(now);
            await db.SaveChangesAsync(ct);
            return Result.Success();
        }

        row.Record(sub.Status, sub.CancelAtPeriodEnd, sub.CurrentPeriodEndUtc, sub.NextBilledAtUtc, sub.CanceledAtUtc, sub.CustomerId, now);

        // A closed account is charged nothing more: one its closing could not stop is stopped here (best effort; the
        // next event tries again).
        if (row.Renews && await db.Users.AnyAsync(u => u.Id == row.UserId && u.ClosedAtUtc != null, ct)
            && (await StopAsync(bachs, row, now, ct)).IsFailure)
        {
            logger.LogWarning("Bachs subscription {SubscriptionId} of a closed account could not be stopped yet.", row.SubscriptionId);
        }

        Fulfillment? fulfillment = null;
        if (string.Equals(e.EventType, "invoice.paid", StringComparison.OrdinalIgnoreCase))
        {
            var renewal = await RecordRenewalAsync(db, logger, row, sub, payload, now, ct);
            if (renewal.IsFailure)
                return renewal.Error;
            fulfillment = renewal.Value;
        }

        e.MarkProcessed(now);
        await PaymentFulfillment.SaveAsync(db, fulfillment, ct);

        if (fulfillment?.Receipt is { } receipt)
            await email.SendSubscriptionReceiptAsync(receipt.Recipient, receipt.Receipt, ct);
        return Result.Success();
    }

    /// <summary>
    /// One paid invoice. The first cycle's was paid at checkout and fulfilled there, so it records nothing. A renewal is
    /// recorded once, under its invoice id, at the subscription's own price: the invoice must be paid in the
    /// subscription's currency and cover that price (a processing fee passed to the payer makes it more, never less).
    /// </summary>
    private static async Task<Result<Fulfillment?>> RecordRenewalAsync(
        IApplicationDbContext db, ILogger logger, BachsSubscription row, BachsSubscriptionRead sub, InvoicePayload invoice,
        DateTime now, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(invoice.InvoiceId))
            return Error.Validation("BILLING_WEBHOOK_UNREADABLE", "The Bachs invoice carried no id.");

        var started = sub.CreatedAtUtc ?? row.CreatedAtUtc;
        if (invoice.PeriodStartUtc is not { } periodStart)
            return Error.Validation("BILLING_WEBHOOK_UNREADABLE", $"Bachs invoice {invoice.InvoiceId} carried no period.");
        if (periodStart < started + FirstCycleWindow)
            return (Fulfillment?)null;

        if (!string.Equals(invoice.Status, "paid", StringComparison.OrdinalIgnoreCase))
            return Error.Network("BILLING_BACHS_INVOICE_UNPAID", $"Bachs invoice {invoice.InvoiceId} is {invoice.Status ?? "of no status"}.");

        var recorded = db.PaymentTransactions.Local.Any(t => t.Reference == invoice.InvoiceId)
                       || await db.PaymentTransactions.AnyAsync(t => t.Reference == invoice.InvoiceId, ct);
        if (recorded)
            return (Fulfillment?)null;

        var plan = await db.Plans.FirstOrDefaultAsync(p => p.Id == row.PlanId, ct);
        if (plan is null)
            return Error.Failure("BILLING_PLAN_NOT_FOUND", "The renewing subscription's plan is gone.");

        var price = sub.AmountMinor ?? plan.AmountMinor;
        var currency = sub.Currency ?? plan.Currency;
        var paid = invoice.Currency is null ? null : MinorUnits(invoice.AmountPaid, invoice.Currency);
        if (!string.Equals(invoice.Currency, currency, StringComparison.OrdinalIgnoreCase) || paid is null || paid < price)
        {
            logger.LogError(
                "Bachs invoice {InvoiceId} paid {Paid} {PaidCurrency} against a subscription priced {Price} {Currency}; not recorded.",
                invoice.InvoiceId, invoice.AmountPaid, invoice.Currency, price, currency);
            return Error.Failure("BILLING_VERIFICATION_MISMATCH", $"Bachs invoice {invoice.InvoiceId} does not cover its subscription's price.");
        }

        var tx = PaymentTransaction.ForStoreOrder(row.UserId, plan.Id, PaymentProvider.Bachs, invoice.InvoiceId, price, currency, now);
        db.PaymentTransactions.Add(tx);
        var verification = new GatewayVerification(
            Succeeded: true, price, currency, invoice.InvoiceId, row.SubscriptionId, Raw: null, Terminal: true);
        return await PaymentFulfillment.ApplyAsync(db, tx, verification, now, ct);
    }

    /// <summary>
    /// A subscription Bachs names that no checkout linked (its charge named none): found through our reference, when
    /// Bachs kept the checkout's metadata on it, and only for a renewing checkout of ours that was paid.
    /// </summary>
    private static async Task<BachsSubscription?> LinkFromMetadataAsync(
        IApplicationDbContext db, BachsSubscriptionRead sub, DateTime now, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sub.CheckoutReference))
            return null;
        var tx = await db.PaymentTransactions.FirstOrDefaultAsync(
            t => t.Reference == sub.CheckoutReference && t.AutoRenew && t.Provider == PaymentProvider.Bachs
                 && t.Status == PaymentStatus.Completed, ct);
        if (tx is null)
            return null;
        var row = BachsSubscription.Link(tx.UserId, tx.PlanId, sub.Id, tx.Reference, now);
        db.BachsSubscriptions.Add(row);
        return row;
    }

    /// <summary>What an event's <c>data</c> says: the subscription it is about and, for an invoice, the invoice.</summary>
    private sealed record InvoicePayload(
        string? SubscriptionId, string? InvoiceId, string? Status, string? Currency, string? AmountPaid, DateTime? PeriodStartUtc);

    /// <summary>
    /// The subscription's id (an invoice's <c>data.subscription.subscription_id</c>, a subscription event's
    /// <c>data.subscription_id</c>) and an invoice's own fields. Null when the payload is not an object with data.
    /// </summary>
    private static InvoicePayload? ReadPayload(string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                return null;

            var subscriptionId = Str(data, "subscription_id")
                                 ?? (data.TryGetProperty("subscription", out var s) && s.ValueKind == JsonValueKind.Object
                                     ? Str(s, "subscription_id") ?? Str(s, "id")
                                     : data.TryGetProperty("subscription", out var bare) && bare.ValueKind == JsonValueKind.String
                                         ? bare.GetString()
                                         : null);
            DateTime? periodStart = Str(data, "period_start") is { } text
                                    && DateTime.TryParse(text, CultureInfo.InvariantCulture,
                                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at)
                ? DateTime.SpecifyKind(at, DateTimeKind.Utc)
                : null;
            return new InvoicePayload(
                subscriptionId, Str(data, "invoice_id"), Str(data, "status"), Str(data, "currency")?.ToUpperInvariant(),
                Str(data, "amount_paid"), periodStart);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement element, string property)
        => element.TryGetProperty(property, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            }
            : null;

    /// <summary>A decimal string in major units ("9.99") as minor units, for a two-decimal currency; null if unreadable.</summary>
    private static long? MinorUnits(string? amount, string currency)
    {
        if (string.IsNullOrWhiteSpace(amount)
            || !decimal.TryParse(amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var major)
            || major < 0)
            return null;
        // Bachs bills subscriptions in USD only; every currency it names here has two decimals.
        var minor = major * 100m;
        return minor == decimal.Truncate(minor) ? (long)minor : null;
    }
}
