using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Billing.Commands;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Persistence;

namespace NoteFusion.Infrastructure.Billing.Workers;

/// <summary>
/// Sweeps subscriptions whose paid period ends inside
/// <see cref="NotifySubscriptionExpiringCommand.NoticeWindow"/> and hands each to
/// <see cref="NotifySubscriptionExpiringCommand"/>, which does the notifying and owns the
/// once-per-period rule. Nothing else in the system looks ahead of a period end, so without this a
/// renewal charge arrives with no warning and a cancellation lapses in silence.
/// </summary>
internal sealed class SubscriptionExpiryWorker : BackgroundService
{
    private const int BatchSize = 50;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly BillingSettings _settings;
    private readonly ILogger<SubscriptionExpiryWorker> _logger;

    public SubscriptionExpiryWorker(
        IServiceScopeFactory scopeFactory, BillingSettings settings, ILogger<SubscriptionExpiryWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _settings = settings;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMinutes(Math.Max(1, _settings.ExpiryNoticeMinutes));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SweepAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Subscription expiry sweep failed.");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var clock = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();

        var now = clock.UtcNow;
        var horizon = now + NotifySubscriptionExpiringCommand.NoticeWindow;

        var due = await db.Subscriptions
            .Where(s => (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.Canceled)
                        // Google Play renews these itself and tells its own customers; "buy again" would be wrong.
                        && s.Provider != PaymentProvider.GooglePlay
                        && s.CurrentPeriodEndUtc > now
                        && s.CurrentPeriodEndUtc <= horizon
                        // Spelled out rather than a bare `!=`: a never-notified row holds NULL, and in
                        // SQL's three-valued logic `NULL <> value` is NULL, not true — which would skip
                        // exactly the rows this sweep exists to find.
                        && (s.ExpiryNoticeSentForPeriodEndUtc == null
                            || s.ExpiryNoticeSentForPeriodEndUtc != s.CurrentPeriodEndUtc))
            .OrderBy(s => s.CurrentPeriodEndUtc)
            .Take(BatchSize)
            .Select(s => s.Id)
            .ToListAsync(ct);

        var sent = 0;
        foreach (var id in due)
        {
            var result = await sender.Send(new NotifySubscriptionExpiringCommand(id), ct);
            if (result.IsFailure && ProviderErrors.IsUnavailable(result.Error))
            {
                // Email or push is down: the rest would be refused too. They are still due next sweep.
                _logger.LogWarning("Expiry notices paused for this sweep: the email or push provider is unavailable.");
                break;
            }
            if (result.IsFailure)
                _logger.LogWarning("Expiry notice for {Id} failed: {Error}", id, result.Error.Message);
            else
                sent++;
        }

        if (sent > 0)
            _logger.LogInformation("Sent {Count} subscription expiry notice(s).", sent);

        await SweepRenewalsAsync(db, sender, now, ct);
    }

    /// <summary>
    /// Dollar plans that renew automatically (Bachs subscriptions) whose next charge is within the longest notice window
    /// and not yet announced; <see cref="NotifyAutoRenewalCommand"/> applies the plan's own window and sends once.
    /// </summary>
    private async Task SweepRenewalsAsync(ApplicationDbContext db, ISender sender, DateTime now, CancellationToken ct)
    {
        var horizon = now + NotifyAutoRenewalCommand.LongestNotice;
        var due = await db.BachsSubscriptions
            .Where(s => (s.Status == BachsSubscription.StatusActive || s.Status == BachsSubscription.StatusTrialing)
                        && !s.CancelAtPeriodEnd
                        && s.NextBilledAtUtc > now
                        && s.NextBilledAtUtc <= horizon
                        && (s.RenewalNoticeSentForUtc == null || s.RenewalNoticeSentForUtc != s.NextBilledAtUtc))
            .OrderBy(s => s.NextBilledAtUtc)
            .Take(BatchSize)
            .Select(s => s.Id)
            .ToListAsync(ct);

        foreach (var id in due)
        {
            var result = await sender.Send(new NotifyAutoRenewalCommand(id), ct);
            if (result.IsFailure && ProviderErrors.IsUnavailable(result.Error))
            {
                _logger.LogWarning("Renewal notices paused for this sweep: the email provider is unavailable.");
                break;
            }
            if (result.IsFailure)
                _logger.LogWarning("Renewal notice for {Id} failed: {Error}", id, result.Error.Message);
        }
    }
}
