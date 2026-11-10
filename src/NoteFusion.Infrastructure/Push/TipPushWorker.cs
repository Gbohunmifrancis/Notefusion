using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Me.Tips;

namespace NoteFusion.Infrastructure.Push;

/// <summary>Registers the tip notifications: their settings (section <c>TipPushes</c>) and the worker.</summary>
public static class TipPushDependencyInjection
{
    public static IServiceCollection AddTipPushes(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("TipPushes");
        var defaults = new TipPushSettings();
        // Compose writes an unset variable as "": that keeps the default, as everywhere else.
        services.AddSingleton(new TipPushSettings
        {
            Enabled = bool.TryParse(section["Enabled"], out var on) ? on : defaults.Enabled,
            IntervalMinutes = int.TryParse(section["IntervalMinutes"], out var every) && every > 0 ? every : defaults.IntervalMinutes,
            BatchSize = int.TryParse(section["BatchSize"], out var batch) && batch > 0 ? batch : defaults.BatchSize,
        });
        services.AddHostedService<TipPushWorker>();
        return services;
    }
}

/// <summary>
/// Runs <see cref="SendTipPushesCommand"/> every <see cref="TipPushSettings.IntervalMinutes"/> (15): the tips whose
/// moment has come, on each person's own clock, within their limits. <c>TipPushes__Enabled=false</c> turns it off.
/// </summary>
internal sealed class TipPushWorker : BackgroundService
{
    /// <summary>Not at start-up: a deploy should settle before it starts writing to people.</summary>
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(3);

    private readonly IServiceScopeFactory _scopes;
    private readonly TipPushSettings _settings;
    private readonly ILogger<TipPushWorker> _logger;
    private readonly IWorkerHeartbeatTracker? _heartbeats;

    public TipPushWorker(
        IServiceScopeFactory scopes, TipPushSettings settings, ILogger<TipPushWorker> logger, IWorkerHeartbeatTracker? heartbeats = null)
    {
        _scopes = scopes;
        _settings = settings;
        _logger = logger;
        _heartbeats = heartbeats;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Enabled)
        {
            _logger.LogInformation("Tip notifications are off: TipPushes__Enabled is false.");
            return;
        }

        var delay = FirstRunDelay;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            delay = TimeSpan.FromMinutes(Math.Max(1, _settings.IntervalMinutes));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var scope = _scopes.CreateScope();
                var run = await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new SendTipPushesCommand(), stoppingToken);
                if (run.IsFailure)
                {
                    _heartbeats?.RecordHeartbeat("TipPushes", sw.ElapsedMilliseconds, "Failed", run.Error.Message);
                    continue;
                }
                _heartbeats?.RecordHeartbeat("TipPushes", sw.ElapsedMilliseconds, "Healthy",
                    run.Value.Looked == 0 ? "No one due" : $"Read {run.Value.Looked}, sent {run.Value.Sent}");
                if (run.Value.Sent > 0)
                    _logger.LogInformation("Tip notifications: sent {Count}.", run.Value.Sent);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _heartbeats?.RecordHeartbeat("TipPushes", sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "Tip notification run failed.");
            }
        }
    }
}
