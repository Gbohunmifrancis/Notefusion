using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.PaymentAlerts;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Billing.Commands;

/// <summary>
/// Emails a member whose dollar Pro or choir plan renews automatically (a Bachs subscription) before Bachs charges the
/// card again: the plan, the date, the amount, and how to stop it. Website dollar plans renew without a box to tick, so
/// this notice is what keeps a renewal from being a surprise on the card statement (and a chargeback).
/// </summary>
/// <remarks>
/// Keyed on Bachs' next charge date (<see cref="BachsSubscription.NextBilledAtUtc"/>), not the membership's end: time
/// bought before the subscription stacks ahead of it, so the card can be charged weeks before Pro would end. The handler
/// re-checks the window itself and claims the notice in the database before sending, so a sweep run twice sends once,
/// and a new charge date (the next cycle) is a new notice.
/// </remarks>
public sealed record NotifyAutoRenewalCommand(Guid BachsSubscriptionRowId) : IRequest<Result>
{
    /// <summary>How far ahead of the charge the email goes: three days for a month, a week for a year.</summary>
    public static TimeSpan NoticeFor(BillingInterval interval) =>
        TimeSpan.FromDays(interval == BillingInterval.Yearly ? 7 : 3);

    /// <summary>The widest notice window, for the sweep's query.</summary>
    public static readonly TimeSpan LongestNotice = TimeSpan.FromDays(7);
}

public sealed class NotifyAutoRenewalCommandHandler : IRequestHandler<NotifyAutoRenewalCommand, Result>
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IEmailSender _email;
    private readonly IProviderHealth _health;

    public NotifyAutoRenewalCommandHandler(
        IApplicationDbContext db, IDateTimeProvider clock, IEmailSender email, IProviderHealth? health = null)
    {
        _db = db;
        _clock = clock;
        _email = email;
        _health = health ?? ProviderHealth.AlwaysAvailable;
    }

    public async Task<Result> Handle(NotifyAutoRenewalCommand request, CancellationToken ct)
    {
        var row = await _db.BachsSubscriptions.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == request.BachsSubscriptionRowId, ct);
        if (row is null)
            return BillingErrors.SubscriptionNotFound;

        // Only a subscription that will charge: not stopped, not cancelled, and not already retrying a failed charge
        // (Bachs writes to the member about that one itself).
        if (row.Status is not (BachsSubscription.StatusActive or BachsSubscription.StatusTrialing)
            || row.CancelAtPeriodEnd
            || row.NextBilledAtUtc is not { } chargeAt)
            return Result.Success();

        var plan = await _db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Id == row.PlanId, ct);
        if (plan is null)
            return Result.Success();

        var now = _clock.UtcNow;
        if (chargeAt <= now || chargeAt > now + NotifyAutoRenewalCommand.NoticeFor(plan.Interval))
            return Result.Success();

        if (row.RenewalNoticeSentForUtc == chargeAt)
            return Result.Success();

        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == row.UserId, ct);
        if (user is null || user.ClosedAtUtc is not null)
            return Result.Success();

        // Not claimed while email is refusing calls: the notice would be marked sent and never arrive.
        if (_health.IsUnavailable(OutboundProviders.Email))
            return ProviderErrors.Unavailable;

        // Claimed before sending, and only by whoever's update lands, so two sweeps never send it twice.
        var claimed = await _db.BachsSubscriptions
            .Where(s => s.Id == row.Id
                        && s.NextBilledAtUtc == chargeAt
                        && (s.RenewalNoticeSentForUtc == null || s.RenewalNoticeSentForUtc != chargeAt))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.RenewalNoticeSentForUtc, chargeAt), ct);
        if (claimed != 1)
            return Result.Success();

        var daysLeft = Math.Max(1, (int)Math.Ceiling((chargeAt - now).TotalDays));
        await _email.SendSubscriptionExpiringAsync(
            new EmailRecipient(user.Email, user.FullName),
            new SubscriptionExpiry(
                plan.Name, chargeAt, daysLeft, WillRenew: true,
                Amount: PaymentPushCopy.Money(plan.AmountMinor, plan.Currency)),
            ct);

        return Result.Success();
    }
}
