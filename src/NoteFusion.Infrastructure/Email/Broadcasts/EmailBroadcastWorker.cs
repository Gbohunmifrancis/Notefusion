using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Inbox.Broadcasts;
using NoteFusion.Application.Inbox.Templates;
using NoteFusion.Infrastructure.Outreach;

namespace NoteFusion.Infrastructure.Email.Broadcasts;

/// <summary>
/// Runs <see cref="BroadcastService"/> every <see cref="BroadcastSettings.IntervalMinutes"/> (five by default): what
/// "Send to everyone" queued goes out in each person's own sending hours as the email quota allows. Does nothing, and
/// says so once at startup, while <c>Broadcasts__Enabled</c> is false. A failed run is logged and the next one tries again.
/// </summary>
internal sealed class EmailBroadcastWorker : BackgroundService
{
    /// <summary>Not at start-up: a deploy should settle before it starts writing to people.</summary>
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(2);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly BroadcastSettings _settings;
    private readonly ILogger<EmailBroadcastWorker> _logger;
    private readonly IWorkerHeartbeatTracker? _heartbeatTracker;

    public EmailBroadcastWorker(
        IServiceScopeFactory scopeFactory,
        BroadcastSettings settings,
        ILogger<EmailBroadcastWorker> logger,
        IWorkerHeartbeatTracker? heartbeatTracker = null)
    {
        _scopeFactory = scopeFactory;
        _settings = settings;
        _logger = logger;
        _heartbeatTracker = heartbeatTracker;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Enabled)
        {
            _logger.LogInformation("Emails to everyone are off: Broadcasts__Enabled is false. Queued ones wait.");
            return;
        }

        try
        {
            await Task.Delay(FirstRunDelay, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, _settings.IntervalMinutes)));
        do
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var sent = await scope.ServiceProvider.GetRequiredService<BroadcastService>().RunAsync(stoppingToken);
                _heartbeatTracker?.RecordHeartbeat("EmailBroadcasts", sw.ElapsedMilliseconds, "Healthy", $"Sent {sent} emails to everyone");
                if (sent > 0)
                    _logger.LogInformation("Emails to everyone: sent {Count}.", sent);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _heartbeatTracker?.RecordHeartbeat("EmailBroadcasts", sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "Email to everyone run failed.");
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}

/// <summary>Registers the email library's renderer (the console's preview) and the "Send to everyone" worker.</summary>
public static class BroadcastsDependencyInjection
{
    public static IServiceCollection AddEmailBroadcasts(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(ResolveSettings(configuration));
        services.AddSingleton<IAnnouncementEmailRenderer, AnnouncementEmailRenderer>();
        services.AddHostedService<EmailBroadcastWorker>();
        return services;
    }

    /// <summary>
    /// Read by hand rather than bound, as the offers' settings are: the deploy writes every variable whether or not its
    /// value exists, so an unset one arrives as "". <c>Broadcasts__Enabled</c> is on unless it says false; the site, the
    /// pictures' origin and the postal address are the email's own, the unsubscribe link's origin the outreach notes'.
    /// </summary>
    public static BroadcastSettings ResolveSettings(IConfiguration configuration)
    {
        var section = configuration.GetSection("Broadcasts");
        var defaults = new BroadcastSettings();
        var email = EmailSettings.Resolve(configuration);
        return new BroadcastSettings
        {
            Enabled = !bool.TryParse(section["Enabled"], out var enabled) || enabled,
            BatchSize = int.TryParse(section["BatchSize"], out var batch) && batch > 0 ? batch : defaults.BatchSize,
            IntervalMinutes = int.TryParse(section["IntervalMinutes"], out var minutes) && minutes > 0 ? minutes : defaults.IntervalMinutes,
            PostalAddress = email.PostalAddress,
            SiteUrl = email.AppUrl,
            AssetBaseUrl = string.IsNullOrWhiteSpace(email.AssetBaseUrl) || email.AssetBaseUrl.Contains("herokuapp.com", StringComparison.OrdinalIgnoreCase)
                ? defaults.AssetBaseUrl
                : email.AssetBaseUrl.TrimEnd('/'),
            ApiBaseUrl = OutreachDependencyInjection.ResolveSettings(configuration).ApiBaseUrl,
        };
    }
}
