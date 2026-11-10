using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Admin.Security;
using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Infrastructure.Push.Workers;

/// <summary>
/// Tells the admins of admin sign-ins, remembered browsers, added passkeys and probed admin routes
/// (<see cref="SendAdminSecurityAlertsCommand"/>) every half minute. The window starts when the API does and is kept in
/// memory (one instance), as the activity alert's is. <c>AdminSecurityAlerts__Enabled=false</c> turns it off.
/// </summary>
internal sealed class AdminSecurityAlertWorker : BackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    /// <summary>The window stops this far short of now, so a row whose transaction commits a moment late is not passed.</summary>
    internal static readonly TimeSpan Lag = TimeSpan.FromSeconds(5);

    /// <summary>After a run of failures, older than this is no longer news.</summary>
    internal static readonly TimeSpan MaxBacklog = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<AdminSecurityAlertWorker> _logger;
    private readonly IWorkerHeartbeatTracker? _heartbeats;
    private DateTime _after;

    public AdminSecurityAlertWorker(
        IServiceScopeFactory scopeFactory, IDateTimeProvider clock, ILogger<AdminSecurityAlertWorker> logger,
        IWorkerHeartbeatTracker? heartbeats = null)
    {
        _scopeFactory = scopeFactory;
        _clock = clock;
        _logger = logger;
        _heartbeats = heartbeats;
        _after = clock.UtcNow - Lag;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var run = await RunOnceAsync(stoppingToken);
                sw.Stop();
                if (run is not null)
                    _heartbeats?.RecordHeartbeat("AdminSecurityAlerts", sw.ElapsedMilliseconds, "Healthy",
                        run.Total == 0 ? "Nothing to report" : $"{run.Total} alert(s) sent");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                sw.Stop();
                _heartbeats?.RecordHeartbeat("AdminSecurityAlerts", sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "Admin security alert run failed.");
            }
        }
    }

    /// <summary>One run over the window since the last; null when the window is empty or the run was refused.</summary>
    internal async Task<AdminSecurityRun?> RunOnceAsync(CancellationToken ct)
    {
        var until = _clock.UtcNow - Lag;
        if (_after < until - MaxBacklog)
            _after = until - MaxBacklog;
        if (until <= _after)
            return null;

        using var scope = _scopeFactory.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<ISender>()
            .Send(new SendAdminSecurityAlertsCommand(_after, until), ct);
        if (result.IsFailure)
        {
            _logger.LogWarning("Admin security alert run refused: {Error}", result.Error.Message);
            return null;
        }
        _after = until;
        return result.Value;
    }
}
