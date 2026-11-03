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
        });
        services.AddSingleton<AdvisorBacktestCache>();
        services.AddHostedService<AdvisorBriefWorker>();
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
