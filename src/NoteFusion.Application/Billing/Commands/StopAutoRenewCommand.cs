using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Billing.Commands;

/// <summary>
/// Stops the caller's Pro (or, with <paramref name="Choir"/>, the choir they direct) from renewing by itself through
/// Bachs (or, for a naira plan, on its saved card at Paystack): Bachs stops the subscription when its current cycle ends, nothing is refunded and nothing is cut short, and
/// the time already paid for runs to its end. Stopping Pro also marks the membership cancelled, as Cancel does, so the
/// expiry notice says it ends. Idempotent: with nothing renewing it answers <c>BILLING_NOTHING_RENEWS</c>.
/// </summary>
public sealed record StopAutoRenewCommand(bool Choir = false) : IRequest<Result>;

public sealed class StopAutoRenewCommandHandler : IRequestHandler<StopAutoRenewCommand, Result>
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IDateTimeProvider _clock;
    private readonly IBachsSubscriptions _bachs;

    public StopAutoRenewCommandHandler(
        IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, IBachsSubscriptions bachs)
    {
        _db = db;
        _currentUser = currentUser;
        _clock = clock;
        _bachs = bachs;
    }

    public async Task<Result> Handle(StopAutoRenewCommand request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return BillingErrors.NotAuthenticated;

        var now = _clock.UtcNow;
        var row = await BachsRenewals.RenewingAsync(_db, userId, request.Choir, ct);
        // A naira plan renewing on a saved card (PaystackRenewals) stops here and now: nothing at Paystack to ask.
        var card = await _db.PaystackRenewals.FirstOrDefaultAsync(r => r.UserId == userId && r.Choir == request.Choir && r.Renews, ct);
        if (row is null && card is null)
            return BillingErrors.NothingRenews;

        if (row is not null)
        {
            var stopped = await BachsRenewals.StopAsync(_bachs, row, now, ct);
            if (stopped.IsFailure)
                return BillingErrors.StopAutoRenewFailed;
        }
        card?.Stop("member", now);

        if (!request.Choir)
        {
            var sub = await _db.Subscriptions
                .OrderByDescending(s => s.CurrentPeriodEndUtc)
                .FirstOrDefaultAsync(s => s.UserId == userId, ct);
            if (sub is not null && !sub.IsLifetime && sub.IsActiveAt(now) && sub.Status != Core.Enums.SubscriptionStatus.Canceled)
                sub.Cancel(now);
        }

        await _db.SaveChangesAsync(ct);
        return Result.Success();
    }
}
