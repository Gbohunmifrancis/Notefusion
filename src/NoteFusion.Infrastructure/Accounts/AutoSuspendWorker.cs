using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Admin.AutoSuspend;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Infrastructure.Common;

namespace NoteFusion.Infrastructure.Accounts;

/// <summary>
/// Runs <see cref="AutoSuspendCommand"/>: rung as a same-device pair is flagged or an account is made, so a second account
/// is suspended (and the admins told) within seconds; otherwise every minute, which is how a flood of transcriptions is
/// caught.
/// </summary>
internal sealed class AutoSuspendWorker(
    IServiceScopeFactory scopes, ILogger<AutoSuspendWorker> logger,
    IWorkerHeartbeatTracker? heartbeats = null, WorkSignals? signals = null) : BackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromSeconds(45);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstRunDelay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var scope = scopes.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new AutoSuspendCommand(), stoppingToken);
                sw.Stop();
                if (result.IsSuccess)
                {
                    var run = result.Value;
                    if (run.Suspended > 0)
                        logger.LogWarning("Suspended {Count} account(s) automatically.", run.Suspended);
                    heartbeats?.RecordHeartbeat("AutoSuspend", sw.ElapsedMilliseconds, "Healthy",
                        run.Suspended == 0 && run.Spared == 0 ? "Nothing to suspend"
                            : $"{run.Suspended} suspended, {run.Spared} left to an admin (paid, Pro or in a choir)");
                }
                else
                    heartbeats?.RecordHeartbeat("AutoSuspend", sw.ElapsedMilliseconds, "Degraded", result.Error.Message);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                sw.Stop();
                heartbeats?.RecordHeartbeat("AutoSuspend", sw.ElapsedMilliseconds, "Failed", ex.Message);
                logger.LogError(ex, "Automatic suspension look failed.");
            }

            try
            {
                await WorkSignals.Between(signals, Work.AutoSuspend, Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
