using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Admin.PaymentAlerts;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Billing;

/// <summary>
/// <c>Paystack__AutoRenew</c> (<c>PAYSTACK_AUTO_RENEW</c>, off): naira Pro and choir plans bought on the website renew by
/// themselves on the card they were paid with. Off, none is offered and none is charged (the kill switch), and members
/// whose renewal was on see their plan as not renewing until it is switched back on.
/// </summary>
public sealed class PaystackRenewalSettings
{
    public bool AutoRenew { get; init; }
}

/// <summary>What Paystack said to a charge on a saved card: <c>success</c>, <c>failed</c>, or one still on its way.</summary>
public sealed record PaystackChargeResult(string Status, string? Message)
{
    public bool Succeeded => string.Equals(Status, "success", StringComparison.OrdinalIgnoreCase);

    public bool Refused => string.Equals(Status, "failed", StringComparison.OrdinalIgnoreCase)
                           || string.Equals(Status, "reversed", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Paystack's <c>/transaction/charge_authorization</c>: one POST a renewal, never retried.</summary>
public interface IPaystackCharges
{
    Task<Result<PaystackChargeResult>> ChargeAsync(
        string authorizationCode, string email, long amountMinor, string currency, string reference, CancellationToken ct);
}

/// <summary>The card a Paystack checkout was paid with, when Paystack may charge it again.</summary>
public sealed record PaystackCard(string AuthorizationCode, string Email, string? Label);

/// <summary>
/// Naira memberships that renew by themselves (<see cref="PaystackRenewal"/>). A website checkout for a naira Pro or choir
/// plan is a renewing one while <see cref="PaystackRenewalSettings.AutoRenew"/> is on; when Paystack settles it with a
/// reusable card, <see cref="LinkAsync"/> keeps that card in the fulfilment's own unit of work. Then the hourly run
/// (<see cref="RenewPaystackMembershipsCommand"/>) emails the member before the end (as the dollar renewals do) and, from
/// <see cref="ChargeAhead"/> before it, charges the card for the plan's price as a payment of its own, which the webhook or
/// the reconciliation sweep fulfils like any checkout, stacking one more period. A refused card is tried again daily, and
/// the renewal stops after <see cref="PaystackRenewal.MaxFailedCharges"/> refusals with an email; no access is taken away.
/// </summary>
public static class PaystackRenewals
{
    /// <summary>How long before the membership ends the card is charged.</summary>
    public static readonly TimeSpan ChargeAhead = TimeSpan.FromHours(12);

    /// <summary>A refused card is tried again after this.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromHours(24);

    /// <summary>A membership that ended this long ago without a renewal is not charged back to life.</summary>
    public static readonly TimeSpan LapsedAfter = TimeSpan.FromDays(3);

    /// <summary>Whether the website may offer the plan as renewing: a naira Pro or choir plan by the month or year.</summary>
    public static bool Offered(string currency, BillingInterval interval, PaystackRenewalSettings? settings)
        => settings?.AutoRenew == true
           && interval is BillingInterval.Monthly or BillingInterval.Yearly
           && string.Equals(currency, "NGN", StringComparison.OrdinalIgnoreCase);

    /// <summary>The account's renewal of this kind that will charge again, while the switch is on.</summary>
    public static async Task<PaystackRenewal?> RenewingAsync(
        IApplicationDbContext db, PaystackRenewalSettings? settings, Guid userId, bool choir, CancellationToken ct)
        => settings?.AutoRenew == true
            ? await db.PaystackRenewals.FirstOrDefaultAsync(r => r.UserId == userId && r.Choir == choir && r.Renews, ct)
            : null;

    /// <summary>
    /// Staged in a Paystack payment's fulfilment: a renewal charge marks its renewal charged; a renewing checkout paid with a
    /// reusable card keeps that card (a new checkout replaces the old card). A transfer or USSD payment cannot be charged
    /// again, so it is a payment once.
    /// </summary>
    public static async Task LinkAsync(
        IApplicationDbContext db, PaymentTransaction tx, string? raw, bool choir, DateTime now, CancellationToken ct)
    {
        if (tx.Provider != PaymentProvider.Paystack || !tx.AutoRenew)
            return;

        var charging = await db.PaystackRenewals.FirstOrDefaultAsync(r => r.PendingReference == tx.Reference, ct);
        if (charging is not null)
        {
            charging.Charged(now);
            return;
        }

        if (ReadCard(raw) is not { } card)
            return;
        var row = db.PaystackRenewals.Local.FirstOrDefault(r => r.UserId == tx.UserId && r.Choir == choir)
                  ?? await db.PaystackRenewals.FirstOrDefaultAsync(r => r.UserId == tx.UserId && r.Choir == choir, ct);
        if (row is null)
            db.PaystackRenewals.Add(PaystackRenewal.Start(tx.UserId, tx.PlanId, choir, card.AuthorizationCode, card.Email, card.Label, now));
        else
            row.Replace(tx.PlanId, card.AuthorizationCode, card.Email, card.Label, now);
    }

    /// <summary>
    /// The card in a Paystack verification (<c>data.authorization</c>, <c>data.customer.email</c>), only when it was a card
    /// payment and Paystack calls the authorization reusable; null otherwise.
    /// </summary>
    public static PaystackCard? ReadCard(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
                return null;
            if (!data.TryGetProperty("authorization", out var auth) || auth.ValueKind != JsonValueKind.Object)
                return null;
            var reusable = auth.TryGetProperty("reusable", out var r) && r.ValueKind == JsonValueKind.True;
            var channel = Text(auth, "channel") ?? Text(data, "channel");
            var code = Text(auth, "authorization_code");
            var email = data.TryGetProperty("customer", out var customer) && customer.ValueKind == JsonValueKind.Object
                ? Text(customer, "email")
                : null;
            if (!reusable || !string.Equals(channel, "card", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(email))
                return null;

            var brand = Text(auth, "card_type")?.Trim();
            var last4 = Text(auth, "last4");
            var label = last4 is { Length: 4 }
                ? $"{(string.IsNullOrWhiteSpace(brand) ? "Card" : char.ToUpperInvariant(brand[0]) + brand[1..])} ending {last4}"
                : null;
            return new PaystackCard(code, email, label);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>When the membership a renewal keeps alive ends: the account's Pro, or the choir it directs.</summary>
    public static async Task<DateTime?> MembershipEndAsync(IApplicationDbContext db, Guid userId, bool choir, CancellationToken ct)
    {
        if (choir)
            return await db.Choirs.Where(c => c.OwnerId == userId).MaxAsync(c => (DateTime?)c.CurrentPeriodEndUtc, ct);
        var ends = await db.Subscriptions.Where(s => s.UserId == userId).Select(s => s.CurrentPeriodEndUtc).ToListAsync(ct);
        return ends.Count == 0 ? null : ends.Max();
    }

    /// <summary>
    /// Every renewing row of a closed account stops: nothing more is charged. Staged; the caller saves.
    /// </summary>
    public static async Task StopForClosedAccountAsync(IApplicationDbContext db, Guid userId, DateTime now, CancellationToken ct)
    {
        foreach (var row in await db.PaystackRenewals.Where(r => r.UserId == userId && r.Renews).ToListAsync(ct))
            row.Stop("closed", now);
    }

    private static string? Text(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>What one run did.</summary>
public sealed record PaystackRenewalRun(int Charged, int Refused, int Noticed, int Stopped);

/// <summary>The hourly run (<c>PaystackRenewalWorker</c>): notices, charges and the end of renewals that cannot go on.</summary>
public sealed record RenewPaystackMembershipsCommand : IRequest<Result<PaystackRenewalRun>>
{
    /// <summary>Rows a run reads.</summary>
    public const int BatchSize = 100;
}

public sealed class RenewPaystackMembershipsCommandHandler
    : IRequestHandler<RenewPaystackMembershipsCommand, Result<PaystackRenewalRun>>
{
    private readonly IApplicationDbContext _db;
    private readonly IPaystackCharges _charges;
    private readonly IEmailSender _email;
    private readonly IDateTimeProvider _clock;
    private readonly PaystackRenewalSettings _settings;
    private readonly ILogger<RenewPaystackMembershipsCommandHandler> _logger;

    public RenewPaystackMembershipsCommandHandler(
        IApplicationDbContext db, IPaystackCharges charges, IEmailSender email, IDateTimeProvider clock,
        PaystackRenewalSettings settings, ILogger<RenewPaystackMembershipsCommandHandler> logger)
    {
        _db = db;
        _charges = charges;
        _email = email;
        _clock = clock;
        _settings = settings;
        _logger = logger;
    }

    public async Task<Result<PaystackRenewalRun>> Handle(RenewPaystackMembershipsCommand request, CancellationToken ct)
    {
        if (!_settings.AutoRenew)
            return new PaystackRenewalRun(0, 0, 0, 0);

        int charged = 0, refused = 0, noticed = 0, stopped = 0;
        var rows = await _db.PaystackRenewals.Where(r => r.Renews)
            .OrderBy(r => r.UpdatedAtUtc).Take(RenewPaystackMembershipsCommand.BatchSize).ToListAsync(ct);

        foreach (var row in rows)
        {
            var now = _clock.UtcNow;
            var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == row.UserId, ct);
            var plan = await _db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Id == row.PlanId, ct);
            if (user is null || user.ClosedAtUtc is not null || plan is null)
            {
                row.Stop(user is null || user.ClosedAtUtc is not null ? "closed" : "cancelled", now);
                stopped++;
                await _db.SaveChangesAsync(ct);
                continue;
            }

            // A charge on its way: settled by the webhook or the sweep, which LinkAsync hears; a failed one is counted here.
            if (row.PendingReference is { } pending)
            {
                var tx = await _db.PaymentTransactions.AsNoTracking().FirstOrDefaultAsync(t => t.Reference == pending, ct);
                if (tx is null || tx.Status == PaymentStatus.Completed)
                    row.Charged(now);
                else if (tx.Status == PaymentStatus.Failed)
                {
                    refused++;
                    if (row.ChargeFailed(now))
                    {
                        stopped++;
                        await _db.SaveChangesAsync(ct);
                        await _email.SendPaymentFailedAsync(new EmailRecipient(user.Email, user.FullName), plan.Name, ct);
                        continue;
                    }
                }
                else
                    continue;
                await _db.SaveChangesAsync(ct);
            }

            var end = await PaystackRenewals.MembershipEndAsync(_db, row.UserId, row.Choir, ct);
            if (end is not { } ends || ends < now - PaystackRenewals.LapsedAfter || ends >= Subscription.LifetimeEndUtc)
            {
                row.Stop(end >= Subscription.LifetimeEndUtc ? "lifetime" : "lapsed", now);
                stopped++;
                await _db.SaveChangesAsync(ct);
                continue;
            }

            var chargeAt = ends - PaystackRenewals.ChargeAhead;

            // The notice before the charge, as the dollar renewals send it: claimed first, so one end is announced once.
            if (now < chargeAt && chargeAt - now <= Commands.NotifyAutoRenewalCommand.NoticeFor(plan.Interval)
                && row.NoticeSentForUtc != ends)
            {
                row.NoticeSent(ends);
                await _db.SaveChangesAsync(ct);
                await _email.SendSubscriptionExpiringAsync(new EmailRecipient(user.Email, user.FullName),
                    new SubscriptionExpiry(plan.Name, chargeAt, Math.Max(1, (int)Math.Ceiling((chargeAt - now).TotalDays)),
                        WillRenew: true, Amount: PaymentPushCopy.Money(plan.AmountMinor, plan.Currency)), ct);
                noticed++;
                continue;
            }

            if (now < chargeAt || row.PendingReference is not null)
                continue;
            if (row.FailedCharges > 0 && row.LastAttemptAtUtc is { } last && now - last < PaystackRenewals.RetryAfter)
                continue;

            // Claimed before Paystack is asked: the payment row and the pending reference are saved first, so a crash after
            // the charge leaves a payment the sweep can settle, never a second charge.
            var reference = "nfr_" + Guid.NewGuid().ToString("N");
            var payment = PaymentTransaction.ForRenewalCharge(
                row.UserId, row.PlanId, PaymentProvider.Paystack, reference, plan.AmountMinor, plan.Currency, now);
            _db.PaymentTransactions.Add(payment);
            row.Charging(reference, now);
            await _db.SaveChangesAsync(ct);

            var result = await _charges.ChargeAsync(row.AuthorizationCode, row.Email, plan.AmountMinor, plan.Currency, reference, ct);
            if (result.IsSuccess && result.Value.Refused)
            {
                payment.MarkFailed($"Card refused: {result.Value.Message ?? "no reason given"}", _clock.UtcNow);
                refused++;
                var ended = row.ChargeFailed(_clock.UtcNow);
                await _db.SaveChangesAsync(ct);
                if (ended)
                {
                    stopped++;
                    await _email.SendPaymentFailedAsync(new EmailRecipient(user.Email, user.FullName), plan.Name, ct);
                }
                continue;
            }

            // Success, still on its way, or unanswered: the webhook or the sweep settles the payment by its reference.
            if (result.IsFailure)
                _logger.LogWarning("Paystack renewal charge {Reference} unanswered: {Error}", reference, result.Error.Code);
            charged++;
        }

        return new PaystackRenewalRun(charged, refused, noticed, stopped);
    }
}
