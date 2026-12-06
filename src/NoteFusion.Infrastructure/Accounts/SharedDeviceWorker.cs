using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Admin.SharedDevices;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Infrastructure.Common;

namespace NoteFusion.Infrastructure.Accounts;

/// <summary>
/// Watches for accounts on a phone or browser another account used (<see cref="CheckSharedDevicesCommand"/>). A sign-up or
/// sign-in rings it as its device is saved, so the admins hear of a second account within seconds; otherwise it looks every
/// two minutes at the devices seen since its last look (transcriptions, app and website events). Its first look after a
/// start reads <see cref="SharedDeviceSettings.LookBackDays"/> back, flagging older pairs quietly.
/// </summary>
internal sealed class SharedDeviceWorker(
    IServiceScopeFactory scopes, IDateTimeProvider clock, SharedDeviceSettings settings, ILogger<SharedDeviceWorker> logger,
    IWorkerHeartbeatTracker? heartbeats = null, WorkSignals? signals = null) : BackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromSeconds(30);

    /// <summary>Each look reads a little before the last one began, so a row saved mid-look is not missed.</summary>
    private static readonly TimeSpan Overlap = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var since = clock.UtcNow.AddDays(-Math.Max(1, settings.LookBackDays));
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
            var started = clock.UtcNow;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var scope = scopes.CreateScope();
                var result = await scope.ServiceProvider.GetRequiredService<ISender>()
                    .Send(new CheckSharedDevicesCommand(since), stoppingToken);
                sw.Stop();
                if (result.IsSuccess)
                {
                    since = started - Overlap;
                    var run = result.Value;
                    heartbeats?.RecordHeartbeat("SharedDevices", sw.ElapsedMilliseconds, "Healthy",
                        run.Flagged == 0 ? $"{run.Devices} device(s) looked at, none shared anew"
                            : $"{run.Flagged} pair(s) flagged, {run.Alerted} new account(s) told");
                }
                else
                    heartbeats?.RecordHeartbeat("SharedDevices", sw.ElapsedMilliseconds, "Degraded", result.Error.Message);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                sw.Stop();
                heartbeats?.RecordHeartbeat("SharedDevices", sw.ElapsedMilliseconds, "Failed", ex.Message);
                logger.LogError(ex, "Same-device look failed.");
            }

            try
            {
                await WorkSignals.Between(signals, Work.SharedDevices, Interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
