using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Billing;
using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Infrastructure.Billing.Workers;

/// <summary>
/// Hourly, while <c>Paystack__AutoRenew</c> is on: naira memberships that renew by themselves are told, charged and,
/// when a card keeps refusing, stopped (<see cref="RenewPaystackMembershipsCommand"/>). Off, it does nothing.
/// </summary>
internal sealed class PaystackRenewalWorker : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly PaystackRenewalSettings _settings;
    private readonly ILogger<PaystackRenewalWorker> _logger;
    private readonly IWorkerHeartbeatTracker? _heartbeats;

    public PaystackRenewalWorker(
        IServiceScopeFactory scopeFactory, PaystackRenewalSettings settings, ILogger<PaystackRenewalWorker> logger,
        IWorkerHeartbeatTracker? heartbeats = null)
    {
        _scopeFactory = scopeFactory;
        _settings = settings;
        _logger = logger;
        _heartbeats = heartbeats;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.AutoRenew)
            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // After a start the first run waits five minutes, so a deploy's restarts do not charge mid-deploy.
                await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<ISender>()
                    .Send(new RenewPaystackMembershipsCommand(), stoppingToken);
                sw.Stop();
                if (result.IsSuccess)
                    _heartbeats?.RecordHeartbeat("PaystackRenewals", sw.ElapsedMilliseconds, "Healthy",
                        $"Charged {result.Value.Charged}, refused {result.Value.Refused}, told {result.Value.Noticed}, stopped {result.Value.Stopped}");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                sw.Stop();
                _heartbeats?.RecordHeartbeat("PaystackRenewals", sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "Paystack renewal run failed.");
            }

            try
            {
                await Task.Delay(Interval - TimeSpan.FromMinutes(5), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
