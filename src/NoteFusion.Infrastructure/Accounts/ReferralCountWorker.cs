using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Referrals;

namespace NoteFusion.Infrastructure.Accounts;

/// <summary>
/// Every hour, counts the invited accounts that have waited out their first week and pass every check
/// (<see cref="CountReferralsCommand"/>), paying their inviters the weeks and choir months now owed.
/// </summary>
internal sealed class ReferralCountWorker(
    IServiceScopeFactory scopes, ILogger<ReferralCountWorker> logger, IWorkerHeartbeatTracker? heartbeats = null) : BackgroundService
{
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Every = TimeSpan.FromHours(1);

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
                using var scope = scopes.CreateScope();
                var run = await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new CountReferralsCommand(), stoppingToken);
                if (run.IsFailure)
                {
                    heartbeats?.RecordHeartbeat("ReferralCount", sw.ElapsedMilliseconds, "Failed", run.Error.Message);
                    continue;
                }
                heartbeats?.RecordHeartbeat("ReferralCount", sw.ElapsedMilliseconds, "Healthy",
                    run.Value == 0 ? "None counted" : $"Counted {run.Value}");
                if (run.Value > 0)
                    logger.LogInformation("Referrals: counted {Count} invited accounts.", run.Value);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                heartbeats?.RecordHeartbeat("ReferralCount", sw.ElapsedMilliseconds, "Failed", ex.Message);
                logger.LogError(ex, "Referral count run failed.");
            }
        }
    }
}
