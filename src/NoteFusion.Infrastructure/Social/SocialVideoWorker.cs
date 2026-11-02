using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Blog.Publishing;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Social.Video;

namespace NoteFusion.Infrastructure.Social;

/// <summary>
/// Looks at the clock every minute and starts the Social video workflow once in each window
/// (<see cref="SocialVideoScheduler"/>, <c>Social__VideoEveryHours</c>). Off, it says why once at startup.
/// </summary>
internal sealed class SocialVideoWorker : BackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly SocialVideoScheduler _scheduler;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<SocialVideoWorker> _logger;

    public SocialVideoWorker(IServiceScopeFactory scopeFactory, SocialVideoScheduler scheduler, IDateTimeProvider clock,
        ILogger<SocialVideoWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _scheduler = scheduler;
        _clock = clock;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using (var scope = _scopeFactory.CreateScope())
        {
            if (!_scheduler.IsOn(scope.ServiceProvider.GetRequiredService<IGitHubActions>()))
            {
                _logger.LogInformation(
                    "Scheduled social videos are off (they need Social__VideoEveryHours above 0, Social__AutomationKey and GitHub__Token).");
                return;
            }
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var github = scope.ServiceProvider.GetRequiredService<IGitHubActions>();
                var tick = await _scheduler.TickAsync(github, _clock.UtcNow, stoppingToken);
                if (tick == SocialVideoTick.Started)
                    _logger.LogInformation("Started the Social video workflow for this window.");
                else if (tick == SocialVideoTick.Failed)
                    _logger.LogWarning("Could not start the Social video workflow; trying again in {Minutes} minutes.",
                        SocialVideoScheduler.RetryAfter.TotalMinutes);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The Social video clock failed; it looks again in a minute.");
            }
            await Task.Delay(Interval, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
        }
    }
}
