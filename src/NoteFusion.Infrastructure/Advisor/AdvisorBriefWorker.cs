using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Admin.Advisor;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Infrastructure.Advisor;

/// <summary>
/// Registers the console's Advisor: its settings (section <c>Advisor</c>, read by hand like the outreach's, as the deploy
/// writes unset variables as ""), the backtest's cache and the morning brief.
/// </summary>
public static class AdvisorDependencyInjection
{
    public static IServiceCollection AddAdvisor(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("Advisor");
        var defaults = new AdvisorSettings();
        services.AddSingleton(new AdvisorSettings
        {
            AsksPerDay = int.TryParse(section["AsksPerDay"], out var asks) && asks >= 0 ? asks : defaults.AsksPerDay,
            BriefMinMinutes = int.TryParse(section["BriefMinMinutes"], out var min) && min >= 0 ? min : defaults.BriefMinMinutes,
            MorningBriefHourLagos = int.TryParse(section["MorningBriefHourLagos"], out var hour) && hour is >= -1 and <= 23
                ? hour
                : defaults.MorningBriefHourLagos,
            WatchMinutes = int.TryParse(section["WatchMinutes"], out var watch) && watch >= 0 ? watch : defaults.WatchMinutes,
            AlertPushesPerDay = int.TryParse(section["AlertPushesPerDay"], out var pushes) && pushes >= 0 ? pushes : defaults.AlertPushesPerDay,
            AlertDraftsPerDay = int.TryParse(section["AlertDraftsPerDay"], out var drafts) && drafts >= 0 ? drafts : defaults.AlertDraftsPerDay,
            WeeklyDecisions = bool.TryParse(section["WeeklyDecisions"], out var weekly) ? weekly : defaults.WeeklyDecisions,
        });
        services.AddSingleton<AdvisorBacktestCache>();
        services.AddSingleton<AdvisorDriversCache>();
        services.AddSingleton<AdvisorPageCache>();
        services.AddHostedService<AdvisorBriefWorker>();
        services.AddHostedService<AdvisorWatchWorker>();
        return services;
    }
}

/// <summary>
/// Writes the day's brief once a day at <see cref="AdvisorSettings.MorningBriefHourLagos"/> (Lagos), so it is waiting when
/// the console is opened, unless one was already written that day. Nothing without Claude; -1 turns it off.
/// </summary>
internal sealed class AdvisorBriefWorker : BackgroundService
{
    private static readonly TimeSpan Look = TimeSpan.FromMinutes(10);

    private readonly IServiceScopeFactory _scopes;
    private readonly IDateTimeProvider _clock;
    private readonly AdvisorSettings _settings;
    private readonly ILogger<AdvisorBriefWorker> _logger;

    public AdvisorBriefWorker(IServiceScopeFactory scopes, IDateTimeProvider clock, AdvisorSettings settings, ILogger<AdvisorBriefWorker> logger)
    {
        _scopes = scopes;
        _clock = clock;
        _settings = settings;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_settings.MorningBriefHourLagos < 0)
            return;
        DateTime? doneFor = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Look, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var now = _clock.UtcNow;
            var day = GetAdvisorQueryHandler.ReportingDayStart(now);
            if (doneFor == day || (now + FreeTier.WestAfricaOffset).Hour < _settings.MorningBriefHourLagos)
                continue;
            try
            {
                using var scope = _scopes.CreateScope();
                if (!scope.ServiceProvider.GetRequiredService<IClaude>().Ready)
                    continue;
                var result = await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new WriteAdvisorBriefCommand(Automatic: true), stoppingToken);
                if (result.IsSuccess || result.Error.Code is "ADVISOR_BRIEF_SKIPPED" or "ADVISOR_ASKS_SPENT")
                    doneFor = day;
                else
                    _logger.LogWarning("The Advisor's morning brief was not written: {Code} {Message}", result.Error.Code, result.Error.Message);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The Advisor's morning brief failed.");
            }
        }
    }
}

/// <summary>
/// The Advisor on watch: every <see cref="AdvisorSettings.WatchMinutes"/> it looks for what needs an admin now
/// (<see cref="WatchAdvisorCommand"/>: a person ready to pay, a member going quiet, transcriptions failing) and tells
/// their consoles and phones; once a day, after the morning brief's hour, it also reads the traffic sources and, once a
/// week, has the week's decisions written. 0 turns it off.
/// </summary>
internal sealed class AdvisorWatchWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IDateTimeProvider _clock;
    private readonly AdvisorSettings _settings;
    private readonly ILogger<AdvisorWatchWorker> _logger;
    private readonly IWorkerHeartbeatTracker? _heartbeats;

    public AdvisorWatchWorker(
        IServiceScopeFactory scopes, IDateTimeProvider clock, AdvisorSettings settings, ILogger<AdvisorWatchWorker> logger,
        IWorkerHeartbeatTracker? heartbeats = null)
    {
        _scopes = scopes;
        _clock = clock;
        _settings = settings;
        _logger = logger;
        _heartbeats = heartbeats;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_settings.WatchMinutes <= 0)
            return;
        DateTime? dailyFor = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(_settings.WatchMinutes), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var now = _clock.UtcNow;
                var day = GetAdvisorQueryHandler.ReportingDayStart(now);
                var daily = dailyFor != day && (now + FreeTier.WestAfricaOffset).Hour >= Math.Max(0, _settings.MorningBriefHourLagos) + 1;
                using var scope = _scopes.CreateScope();
                var run = await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new WatchAdvisorCommand(daily), stoppingToken);
                sw.Stop();
                if (run.IsFailure)
                {
                    _logger.LogWarning("The Advisor's watch was refused: {Code} {Message}", run.Error.Code, run.Error.Message);
                    continue;
                }
                if (daily)
                    dailyFor = day;
                _heartbeats?.RecordHeartbeat("AdvisorWatch", sw.ElapsedMilliseconds, "Healthy",
                    run.Value.Raised == 0 ? "Nothing new" : $"{run.Value.Raised} raised, {run.Value.Drafted} drafted, {run.Value.Pushed} told");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                sw.Stop();
                _heartbeats?.RecordHeartbeat("AdvisorWatch", sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "The Advisor's watch failed.");
            }
        }
    }
}
