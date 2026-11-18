using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Me;

namespace NoteFusion.Infrastructure.Accounts;

/// <summary>
/// Erases the accounts their owners closed 30 or more days ago that no legal hold keeps
/// (<see cref="PurgeClosedAccountsCommand"/>), every six hours, a batch at a time until none are due.
/// </summary>
internal sealed class ClosedAccountWorker(
    IServiceScopeFactory scopes, ILogger<ClosedAccountWorker> logger, IWorkerHeartbeatTracker? heartbeats = null) : BackgroundService
{
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Every = TimeSpan.FromHours(6);
    private const int MaxBatchesPerRun = 20;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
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
            delay = Every;

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var erased = 0;
                for (var batch = 0; batch < MaxBatchesPerRun; batch++)
                {
                    using var scope = scopes.CreateScope();
                    var run = await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new PurgeClosedAccountsCommand(), stoppingToken);
                    if (run.IsFailure)
                    {
                        heartbeats?.RecordHeartbeat("ClosedAccounts", sw.ElapsedMilliseconds, "Failed", run.Error.Message);
                        break;
                    }
                    erased += run.Value;
                    if (run.Value == 0)
                        break;
                }
                heartbeats?.RecordHeartbeat("ClosedAccounts", sw.ElapsedMilliseconds, "Healthy",
                    erased == 0 ? "None due" : $"Erased {erased}");
                if (erased > 0)
                    logger.LogInformation("Closed accounts: erased {Count} past their 30 days.", erased);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                heartbeats?.RecordHeartbeat("ClosedAccounts", sw.ElapsedMilliseconds, "Failed", ex.Message);
                logger.LogError(ex, "Closed-account erase run failed.");
            }
        }
    }
}
