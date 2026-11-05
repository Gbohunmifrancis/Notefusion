using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Support;

namespace NoteFusion.Infrastructure.Support;

/// <summary>
/// The support assistant: every minute it answers what it can while no one is in
/// (<see cref="AnswerSupportWhileAwayCommand"/>) and answers new feedback in the person's chat
/// (<see cref="NoteFusion.Application.Feedback.AnswerFeedbackCommand"/>), and every <see cref="FollowUpEvery"/> it checks in on quiet complaints and
/// closes what stays quiet (<see cref="FollowUpSupportCommand"/>). Both need Claude; without it a run does nothing.
/// </summary>
internal sealed class SupportAssistantWorker : BackgroundService
{
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan FollowUpEvery = TimeSpan.FromMinutes(30);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SupportAssistantWorker> _logger;
    private readonly IWorkerHeartbeatTracker? _heartbeatTracker;

    public SupportAssistantWorker(
        IServiceScopeFactory scopeFactory, ILogger<SupportAssistantWorker> logger, IWorkerHeartbeatTracker? heartbeatTracker = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _heartbeatTracker = heartbeatTracker;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var delay = FirstRunDelay;
        var nextFollowUp = DateTime.MinValue;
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
                using var scope = _scopeFactory.CreateScope();
                var mediator = scope.ServiceProvider.GetRequiredService<ISender>();
                var answered = await mediator.Send(new AnswerSupportWhileAwayCommand(), stoppingToken);
                // Feedback is answered at once in the person's chat, the admins emailed when it needs one of them.
                var feedback = await mediator.Send(new NoteFusion.Application.Feedback.AnswerFeedbackCommand(), stoppingToken);
                var detail = $"Answered {answered}, feedback {feedback}";
                if (DateTime.UtcNow >= nextFollowUp)
                {
                    nextFollowUp = DateTime.UtcNow + FollowUpEvery;
                    var f = await mediator.Send(new FollowUpSupportCommand(), stoppingToken);
                    detail += $", checked in on {f.FollowedUp}, closed {f.Closed}";
                    if (f.FollowedUp + f.Closed > 0)
                        _logger.LogInformation("Support assistant: checked in on {FollowedUp} conversations, closed {Closed}.", f.FollowedUp, f.Closed);
                }
                if (answered > 0)
                    _logger.LogInformation("Support assistant: answered {Count} conversations while no one was in.", answered);
                _heartbeatTracker?.RecordHeartbeat("SupportAssistant", sw.ElapsedMilliseconds, "Healthy", detail);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _heartbeatTracker?.RecordHeartbeat("SupportAssistant", sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "Support assistant run failed.");
            }
        }
    }
}

public static class SupportAssistantDependencyInjection
{
    public static IServiceCollection AddSupportAssistant(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(ResolveSettings(configuration));
        services.AddHostedService<SupportAssistantWorker>();
        return services;
    }

    /// <summary>Read by hand like the outreach settings: an unset variable arrives as "", which keeps the default.</summary>
    public static SupportAssistantSettings ResolveSettings(IConfiguration configuration)
    {
        var section = configuration.GetSection("Support");
        var defaults = new SupportAssistantSettings();
        return new SupportAssistantSettings
        {
            AutoReplyAfterMinutes = int.TryParse(section["AutoReplyAfterMinutes"], out var m) && m >= 0 ? m : defaults.AutoReplyAfterMinutes,
            FollowUpAfterDays = int.TryParse(section["FollowUpAfterDays"], out var f) && f >= 0 ? f : defaults.FollowUpAfterDays,
            CloseAfterDays = int.TryParse(section["CloseAfterDays"], out var c) && c >= 0 ? c : defaults.CloseAfterDays,
            FeedbackReplies = bool.TryParse(section["FeedbackReplies"], out var r) ? r : defaults.FeedbackReplies,
            FeedbackConsoleUrl = section["FeedbackConsoleUrl"] is { Length: > 0 } url ? url : defaults.FeedbackConsoleUrl,
        };
    }
}
