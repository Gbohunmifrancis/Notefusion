using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Infrastructure.Common;
using NoteFusion.Infrastructure.Http;

namespace NoteFusion.Infrastructure.WhatsApp;

/// <summary>
/// Answers WhatsApp: each pass handles the messages the webhook stored (<see cref="ProcessWhatsAppInboxCommand"/>) and
/// then sends the sheets of the transcriptions that settled (<see cref="FollowWhatsAppJobsCommand"/>). Rung the moment
/// a message is saved, else every <see cref="Interval"/>, which is also how soon a finished sheet goes back; every
/// <see cref="RemindersEvery"/> it also sends the practice reminders due (<see cref="SendWhatsAppRemindersCommand"/>). Does nothing
/// while WhatsApp is not set up.
/// </summary>
internal sealed class WhatsAppWorker : BackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    /// <summary>How often the practice reminders due are looked for (<see cref="SendWhatsAppRemindersCommand"/>).</summary>
    internal static readonly TimeSpan RemindersEvery = TimeSpan.FromMinutes(10);

    private DateTime _remindersLookedAt = DateTime.MinValue;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly WhatsAppSettings _settings;
    private readonly ILogger<WhatsAppWorker> _logger;
    private readonly IWorkerHeartbeatTracker? _heartbeats;
    private readonly WorkSignals? _signals;

    public WhatsAppWorker(
        IServiceScopeFactory scopeFactory, WhatsAppSettings settings, ILogger<WhatsAppWorker> logger,
        IWorkerHeartbeatTracker? heartbeats = null, WorkSignals? signals = null)
    {
        _scopeFactory = scopeFactory;
        _settings = settings;
        _logger = logger;
        _heartbeats = heartbeats;
        _signals = signals;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Ready)
        {
            _logger.LogInformation("WhatsApp is off: WhatsApp__Enabled and its four secrets are not all set.");
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await WorkSignals.Between(_signals, Work.WhatsApp, Interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                // A scope a pass: the submit commands read the contact they act for off the scope's acting identity.
                using var scope = _scopeFactory.CreateScope();
                var sender = scope.ServiceProvider.GetRequiredService<ISender>();
                var inbox = await sender.Send(new ProcessWhatsAppInboxCommand(), stoppingToken);
                var follow = await sender.Send(new FollowWhatsAppJobsCommand(), stoppingToken);
                // A link connected, changed or let go: the inbox's notice and the old number's line, once each.
                await sender.Send(new SendWhatsAppLinkNoticesCommand(), stoppingToken);
                var reminders = 0;
                if (DateTime.UtcNow - _remindersLookedAt >= RemindersEvery)
                {
                    _remindersLookedAt = DateTime.UtcNow;
                    reminders = await sender.Send(new SendWhatsAppRemindersCommand(), stoppingToken);
                }
                _heartbeats?.RecordHeartbeat("WhatsApp", sw.ElapsedMilliseconds,
                    inbox.Failed + follow.Failed > 0 ? "Degraded" : "Healthy",
                    $"Handled {inbox.Handled} ({inbox.Jobs} to transcribe), sheets sent {follow.Replied}, waiting {follow.Waiting}, reminders {reminders}, failed {inbox.Failed + follow.Failed}");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _heartbeats?.RecordHeartbeat("WhatsApp", sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "WhatsApp run failed.");
            }
        }
    }
}

public static class WhatsAppDependencyInjection
{
    public static IServiceCollection AddWhatsApp(this IServiceCollection services, IConfiguration configuration)
    {
        var settings = ResolveSettings(configuration);
        services.AddSingleton(settings);
        services.AddSingleton<ISolfaSheetPdf, SolfaSheetPdf>();

        // The chat's replies: Claude (IClaude, Anthropic__ApiKey), else Gemini on a client of its own (Gemini__ApiKey,
        // the blog's models; short timeouts and a breaker apart from the blog's), else the rules in code.
        services.TryAddSingleton(Blog.BlogDependencyInjection.ResolveGemini(configuration));
        services.AddHttpClient<IWhatsAppGemini, WhatsAppGeminiClient>().AddOutboundResilience(OutboundResilience.WhatsAppChat);
        services.AddScoped<WhatsAppChatWriter>();
        if (settings.Ready)
        {
            services.AddHttpClient<IWhatsAppClient, GraphWhatsAppClient>()
                .AddOutboundResilience(OutboundResilience.WhatsApp);
        }
        else
        {
            services.AddSingleton<IWhatsAppClient, DisabledWhatsAppClient>();
        }
        services.AddHostedService<WhatsAppWorker>();
        return services;
    }

    /// <summary>Read by hand like the other providers' settings: an unset variable arrives as "", which keeps the default.</summary>
    public static WhatsAppSettings ResolveSettings(IConfiguration configuration)
    {
        var section = configuration.GetSection("WhatsApp");
        var defaults = new WhatsAppSettings();
        var blog = Blog.BlogDependencyInjection.ResolveSettings(configuration);
        static string? Value(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        // A whole number set (over 0 where 0 would make no sense), else null for the default.
        static int? Count(string? v, bool positive)
            => int.TryParse(Value(v), out var n) && (positive ? n > 0 : n >= 0) ? n : null;
        return new WhatsAppSettings
        {
            Enabled = bool.TryParse(Value(section["Enabled"]), out var on) && on,
            PhoneNumberId = Value(section["PhoneNumberId"]) ?? string.Empty,
            AccessToken = Value(section["AccessToken"]) ?? string.Empty,
            AppSecret = Value(section["AppSecret"]) ?? string.Empty,
            VerifyToken = Value(section["VerifyToken"]) ?? string.Empty,
            ApiVersion = Value(section["ApiVersion"]) ?? defaults.ApiVersion,
            GraphBaseUrl = Value(section["GraphBaseUrl"]) ?? defaults.GraphBaseUrl,
            SiteUrl = Value(section["SiteUrl"]) ?? defaults.SiteUrl,
            ChatUrl = Value(section["ChatUrl"]) is { } chat && chat.StartsWith("https://wa.me/", StringComparison.Ordinal)
                ? chat
                : defaults.ChatUrl,
            ReadyTemplate = Value(section["ReadyTemplate"]) ?? string.Empty,
            ReminderTemplate = Value(section["ReminderTemplate"]) ?? string.Empty,
            CodeTemplate = Value(section["CodeTemplate"]) ?? string.Empty,
            TemplateLanguage = Value(section["TemplateLanguage"]) ?? defaults.TemplateLanguage,
            MessagesPerContactPerHour = int.TryParse(Value(section["MessagesPerContactPerHour"]), out var cap) && cap > 0
                ? cap
                : defaults.MessagesPerContactPerHour,
            ChatRepliesPerDay = int.TryParse(Value(section["ChatRepliesPerDay"]), out var chatCap) && chatCap >= 0
                ? chatCap
                : defaults.ChatRepliesPerDay,
            ChatRepliesPerDayUnlinked = int.TryParse(Value(section["ChatRepliesPerDayUnlinked"]), out var chatUnlinked) && chatUnlinked >= 0
                ? chatUnlinked
                : defaults.ChatRepliesPerDayUnlinked,
            PartTracksPerContactPerDay = Count(section["PartTracksPerContactPerDay"], positive: true) ?? defaults.PartTracksPerContactPerDay,
            PartTracksPerAccountPerDay = Count(section["PartTracksPerAccountPerDay"], positive: true) ?? defaults.PartTracksPerAccountPerDay,
            PlaybacksPerDay = Count(section["PlaybacksPerDay"], positive: true) ?? defaults.PlaybacksPerDay,
            MaxNumbersPerAccount = Count(section["MaxNumbersPerAccount"], positive: true) ?? defaults.MaxNumbersPerAccount,
            RelinkCooldownDays = Count(section["RelinkCooldownDays"], positive: false) ?? defaults.RelinkCooldownDays,
            PreviewsPerDay = Count(section["PreviewsPerDay"], positive: false) ?? defaults.PreviewsPerDay,
            SendsPerMinute = Count(section["SendsPerMinute"], positive: false) ?? defaults.SendsPerMinute,
            ChatGeminiModels = new[] { blog.GeminiModel }.Concat(blog.GeminiFallbackModels)
                .Where(m => !string.IsNullOrWhiteSpace(m)).Distinct(StringComparer.Ordinal).ToList(),
        };
    }
}
