using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Admin.Studio;
using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Infrastructure.Studio;

/// <summary>
/// Every 30 seconds, follows the publishing studio's songs still being read (<see cref="FollowStudioReadsCommand"/>), so a
/// read ends and its reading is kept whether or not anyone has the page open: the engine holds a finished job's result for
/// 15 minutes only, and the page was the only one asking. Nothing to follow costs one indexed query.
/// </summary>
internal sealed class StudioReadsWorker(
    IServiceScopeFactory scopeFactory,
    ILogger<StudioReadsWorker> logger,
    IWorkerHeartbeatTracker? heartbeatTracker = null) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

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
                using var scope = scopeFactory.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new FollowStudioReadsCommand(), stoppingToken);
                sw.Stop();
                if (result.IsSuccess && result.Value > 0)
                    logger.LogInformation("Studio: {Count} song read(s) ended.", result.Value);
                heartbeatTracker?.RecordHeartbeat("StudioReads", sw.ElapsedMilliseconds, "Healthy",
                    result.IsSuccess ? $"{result.Value} read(s) ended" : result.Error.Message);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                heartbeatTracker?.RecordHeartbeat("StudioReads", sw.ElapsedMilliseconds, "Failed", ex.Message);
                logger.LogError(ex, "Following the studio's reads failed.");
            }
        }
    }
}
