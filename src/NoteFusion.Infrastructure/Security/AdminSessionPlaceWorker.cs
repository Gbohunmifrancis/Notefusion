using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Admin.Security;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Infrastructure.Common;

namespace NoteFusion.Infrastructure.Security;

/// <summary>
/// Looks up where a new admin session signed in from (<see cref="FillAdminSessionPlacesCommand"/>), rung as the session is
/// saved and otherwise every <see cref="Sweep"/>, so the sign-in itself never waits on the lookup.
/// </summary>
internal sealed class AdminSessionPlaceWorker : BackgroundService
{
    internal static readonly TimeSpan Sweep = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AdminSessionPlaceWorker> _logger;
    private readonly WorkSignals? _signals;
    private readonly IWorkerHeartbeatTracker? _heartbeats;

    public AdminSessionPlaceWorker(
        IServiceScopeFactory scopeFactory, ILogger<AdminSessionPlaceWorker> logger, WorkSignals? signals = null,
        IWorkerHeartbeatTracker? heartbeats = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _signals = signals;
        _heartbeats = heartbeats;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await WorkSignals.Between(_signals, Work.AdminSessionPlaces, Sweep, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new FillAdminSessionPlacesCommand(), stoppingToken);
                sw.Stop();
                if (result.IsSuccess)
                    _heartbeats?.RecordHeartbeat("AdminSessionPlaces", sw.ElapsedMilliseconds, "Healthy",
                        result.Value == 0 ? "Nothing to look up" : $"Placed {result.Value} admin session(s)");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                sw.Stop();
                _heartbeats?.RecordHeartbeat("AdminSessionPlaces", sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "Admin session place lookup failed.");
            }
        }
    }
}
