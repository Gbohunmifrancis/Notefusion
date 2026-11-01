using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Social;
using NoteFusion.Application.Social.Publishing;
using NoteFusion.Infrastructure.Common;

namespace NoteFusion.Infrastructure.Social;

/// <summary>
/// Posts the Social page's scheduled posts when they are due (<see cref="PublishDueSocialPostsCommand"/>): every 30 s,
/// and at once when a post is saved (rung by <c>WorkSignalInterceptor</c>), so "post now" goes now. The sweep is also
/// what looks again at media a platform is still taking in, and what keeps the accounts' tokens fresh.
/// </summary>
internal sealed class SocialPublishWorker : BackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly SocialSettings _settings;
    private readonly ILogger<SocialPublishWorker> _logger;
    private readonly IWorkerHeartbeatTracker? _heartbeats;
    private readonly WorkSignals? _signals;

    public SocialPublishWorker(IServiceScopeFactory scopeFactory, SocialSettings settings, ILogger<SocialPublishWorker> logger,
        IWorkerHeartbeatTracker? heartbeats = null, WorkSignals? signals = null)
    {
        _scopeFactory = scopeFactory;
        _settings = settings;
        _logger = logger;
        _heartbeats = heartbeats;
        _signals = signals;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Enabled)
        {
            _logger.LogInformation("Scheduled social posts are off: Social__Enabled is false.");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await WorkSignals.Between(_signals, Work.SocialPosts, Interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var run = await scope.ServiceProvider.GetRequiredService<ISender>()
                    .Send(new PublishDueSocialPostsCommand(), stoppingToken);
                sw.Stop();
                _heartbeats?.RecordHeartbeat("SocialPosts", sw.ElapsedMilliseconds, run.Failed > 0 ? "Degraded" : "Healthy",
                    run.Steps == 0 ? "Nothing due" : $"{run.Steps} step(s): {run.Done} out, {run.Failed} failed");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                sw.Stop();
                _heartbeats?.RecordHeartbeat("SocialPosts", sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "Social publishing run failed.");
            }
        }
    }
}
