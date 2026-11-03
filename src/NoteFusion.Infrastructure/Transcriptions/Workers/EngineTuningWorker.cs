using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Tuning;

namespace NoteFusion.Infrastructure.Transcriptions.Workers;

/// <summary>
/// Loads the engine's tuned settings at start (so every submit carries them) and tunes them once a day from what users
/// corrected and said (<see cref="TuneEngineCommand"/>). <c>EngineTuning__Enabled=false</c> sends none: the worker's own
/// constants stand. Every hour it also deletes the recordings kept for the test set whose time is up
/// (<see cref="PurgeEngineSamplesCommand"/>), tuning on or off.
/// </summary>
internal sealed class EngineTuningWorker : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromDays(1);
    private static readonly TimeSpan Look = TimeSpan.FromHours(1);
    private static readonly TimeSpan FirstLook = TimeSpan.FromMinutes(3);

    private readonly IServiceScopeFactory _scopes;
    private readonly IDateTimeProvider _clock;
    private readonly EngineTuningState _state;
    private readonly bool _enabled;
    private readonly ILogger<EngineTuningWorker> _logger;
    private readonly IWorkerHeartbeatTracker? _heartbeats;

    public EngineTuningWorker(IServiceScopeFactory scopes, IDateTimeProvider clock, EngineTuningState state, IConfiguration config,
        ILogger<EngineTuningWorker> logger, IWorkerHeartbeatTracker? heartbeats = null)
    {
        _scopes = scopes;
        _clock = clock;
        _state = state;
        _enabled = !bool.TryParse(config["EngineTuning:Enabled"], out var on) || on;
        _logger = logger;
        _heartbeats = heartbeats;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_enabled)
        {
            _state.Clear();
            _logger.LogInformation("Engine tuning is off (EngineTuning__Enabled=false): the worker's own settings stand.");
        }
        DateTime? lastTuned = null;
        var delay = FirstLook;
        while (!stoppingToken.IsCancellationRequested)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var scope = _scopes.CreateScope();
                var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
                // Recordings kept for the test set whose time is up go, whether or not tuning is on.
                await mediator.Send(new PurgeEngineSamplesCommand(), stoppingToken);
                if (_enabled)
                    lastTuned ??= await mediator.Send(new LoadEngineTuningCommand(), stoppingToken) ?? DateTime.MinValue;
                if (_enabled && _clock.UtcNow - lastTuned >= Every)
                {
                    var settings = await mediator.Send(new TuneEngineCommand(), stoppingToken);
                    lastTuned = _clock.UtcNow;
                    _heartbeats?.RecordHeartbeat("EngineTuning", sw.ElapsedMilliseconds, "Healthy",
                        string.Join(", ", settings.Select(s => $"{s.Name} {s.Value:0.###} ({s.Samples})")));
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _heartbeats?.RecordHeartbeat("EngineTuning", sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "Engine tuning failed.");
            }

            try
            {
                await Task.Delay(delay, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            delay = Look;
        }
    }
}
