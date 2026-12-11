using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Admin.Status;
using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Infrastructure.Monitoring;

/// <summary>
/// Every <see cref="ServiceStatusSettings.Interval"/> (a minute): one look at every service the console's Status page
/// watches, which opens, reminds and ends incidents and emails the admins (<see cref="CheckServiceStatusCommand"/>).
/// The first look waits a minute after start, so a deploy's own restart is not read as an outage.
/// <c>Status__Enabled=false</c> turns it off.
/// </summary>
internal sealed class ServiceStatusWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ServiceStatusSettings _settings;
    private readonly ILogger<ServiceStatusWorker> _logger;
    private readonly IWorkerHeartbeatTracker? _heartbeats;

    public ServiceStatusWorker(
        IServiceScopeFactory scopeFactory, ServiceStatusSettings settings, ILogger<ServiceStatusWorker> logger,
        IWorkerHeartbeatTracker? heartbeats = null)
    {
        _scopeFactory = scopeFactory;
        _settings = settings;
        _logger = logger;
        _heartbeats = heartbeats;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_settings.Interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new CheckServiceStatusCommand(), stoppingToken);
                sw.Stop();
                if (result.IsSuccess)
                    _heartbeats?.RecordHeartbeat("ServiceStatus", sw.ElapsedMilliseconds, "Healthy",
                        result.Value.Bad == 0
                            ? $"All {result.Value.Checked} services fine"
                            : $"{result.Value.Bad} of {result.Value.Checked} down or unhealthy"
                              + (result.Value.Told.Count > 0 ? $"; told: {string.Join(", ", result.Value.Told.Select(t => $"{t.Kind} {t.ServiceName}"))}" : ""));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                sw.Stop();
                _heartbeats?.RecordHeartbeat("ServiceStatus", sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "Status run failed.");
            }
        }
    }
}
