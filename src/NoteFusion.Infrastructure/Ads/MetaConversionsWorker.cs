using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Ads;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Infrastructure.Http;

namespace NoteFusion.Infrastructure.Ads;

/// <summary>
/// Every few minutes, <see cref="SendMetaConversionsCommand"/>: what accounts that came from a Meta ad did, told to Meta's
/// Conversions API. Does nothing, and says so once at startup, until <c>MetaConversions__DatasetId</c> and
/// <c>MetaConversions__AccessToken</c> are set.
/// </summary>
internal sealed class MetaConversionsWorker : BackgroundService
{
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly MetaConversionsSettings _settings;
    private readonly ILogger<MetaConversionsWorker> _logger;
    private readonly IWorkerHeartbeatTracker? _heartbeats;

    public MetaConversionsWorker(IServiceScopeFactory scopeFactory, MetaConversionsSettings settings, ILogger<MetaConversionsWorker> logger,
        IWorkerHeartbeatTracker? heartbeats = null)
    {
        _scopeFactory = scopeFactory;
        _settings = settings;
        _logger = logger;
        _heartbeats = heartbeats;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Enabled)
        {
            _logger.LogInformation("Meta's Conversions API is off: MetaConversions__DatasetId and __AccessToken are not both set.");
            return;
        }
        _logger.LogInformation("Meta's Conversions API is on{Test}.", string.IsNullOrWhiteSpace(_settings.TestEventCode) ? "" : " (test events)");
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
                using var scope = _scopeFactory.CreateScope();
                var run = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new SendMetaConversionsCommand(), stoppingToken);
                _heartbeats?.RecordHeartbeat("MetaConversions", sw.ElapsedMilliseconds, "Healthy",
                    $"Staged {run.Staged}, sent {run.Sent}, failed {run.Failed}, clicks deleted {run.Purged}");
                if (run.Sent + run.Failed > 0)
                    _logger.LogInformation("Meta conversions: sent {Sent}, failed {Failed}.", run.Sent, run.Failed);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _heartbeats?.RecordHeartbeat("MetaConversions", sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "Meta conversions run failed.");
            }
        }
    }
}

public static class MetaConversionsDependencyInjection
{
    public static IServiceCollection AddMetaConversions(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(ResolveSettings(configuration));
        services.AddHttpClient<IMetaConversionsApi, MetaConversionsClient>()
            .AddOutboundResilience(OutboundResilience.MetaConversions);
        services.AddHostedService<MetaConversionsWorker>();
        return services;
    }

    /// <summary>Read by hand like the outreach settings: an unset variable arrives as "", which keeps the default.</summary>
    public static MetaConversionsSettings ResolveSettings(IConfiguration configuration)
    {
        var section = configuration.GetSection("MetaConversions");
        var defaults = new MetaConversionsSettings();
        static string? Value(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        return new MetaConversionsSettings
        {
            DatasetId = Value(section["DatasetId"]) ?? string.Empty,
            AccessToken = Value(section["AccessToken"]) ?? string.Empty,
            TestEventCode = Value(section["TestEventCode"]),
            GraphVersion = Value(section["GraphVersion"]) ?? defaults.GraphVersion,
            SiteUrl = Value(section["SiteUrl"]) ?? defaults.SiteUrl,
        };
    }
}
