using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Social;
using NoteFusion.Application.Social.Video;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Infrastructure.Media;
using NoteFusion.Infrastructure.Outreach;

namespace NoteFusion.Infrastructure.Social;

/// <summary>Registers the console's scheduled posts: settings, token encryption, sign-in state, file store, the two
/// platforms' clients and the publishing worker.</summary>
public static class SocialDependencyInjection
{
    public static IServiceCollection AddSocial(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(ResolveSettings(configuration));
        services.AddSingleton<Application.Social.ISocialTokenCipher, AesSocialTokenCipher>();
        services.AddSingleton<Application.Social.ISocialOAuthState, HmacSocialOAuthState>();

        services.AddHttpClient<IInstagramApi, InstagramApiClient>().AddOutboundResilience(OutboundResilience.Instagram);
        services.AddHttpClient<ITikTokApi, TikTokApiClient>().AddOutboundResilience(OutboundResilience.TikTok);

        // Belt and braces: Instagram's token exchanges take the secret and token in the address (its design), so the
        // two clients' request lines are never logged, whatever the host's log level.
        services.Configure<LoggerFilterOptions>(o =>
        {
            o.AddFilter("System.Net.Http.HttpClient.IInstagramApi", LogLevel.Warning);
            o.AddFilter("System.Net.Http.HttpClient.ITikTokApi", LogLevel.Warning);
        });

        if (R2Settings.Resolve(configuration).IsConfigured)
        {
            services.AddHttpClient(R2SocialMediaStore.HttpClientName).AddOutboundResilience(OutboundResilience.SocialFiles);
            services.AddSingleton<ISocialMediaStore, R2SocialMediaStore>();
        }
        else
        {
            services.AddSingleton<ISocialMediaStore, UnavailableSocialMediaStore>();
        }

        // Draft with Claude, and the carousel slides it writes drawn as images.
        services.AddSingleton(ResolveClaude(configuration));
        services.AddHttpClient<Application.Social.Drafting.ISocialWriter, ClaudeSocialWriter>()
            .AddOutboundResilience(OutboundResilience.Anthropic);
        // The same key and model for the app's own uses of Claude (support drafts, the practice coach, solfa pages).
        services.AddHttpClient<Application.Common.Ai.IClaude, Ai.ClaudeClient>()
            .AddOutboundResilience(OutboundResilience.Anthropic);
        // A solfa page: our own reader on the worker first, Claude when it is unsure (Ai.SolfaPageReader).
        services.Configure<Application.Transcriptions.SolfaPages.SolfaPageReaderOptions>(
            configuration.GetSection(Application.Transcriptions.SolfaPages.SolfaPageReaderOptions.Section));
        services.AddScoped<Ai.ClaudeSolfaPageReader>();
        services.AddScoped<Application.Transcriptions.SolfaPages.ISolfaPageReader, Ai.SolfaPageReader>();
        services.AddSingleton<Application.Social.Drafting.ISlideRenderer, SkiaSlideRenderer>();

        services.AddHostedService<SocialPublishWorker>();
        services.AddSingleton<SocialVideoScheduler>();
        services.AddHostedService<SocialVideoWorker>();
        return services;
    }

    /// <summary>Claude for the Social page: <c>Anthropic__ApiKey</c> (a secret), <c>Anthropic__Model</c>, <c>Anthropic__Effort</c>.</summary>
    public static Application.Social.Drafting.ClaudeSettings ResolveClaude(IConfiguration configuration)
    {
        var s = configuration.GetSection("Anthropic");
        var defaults = new Application.Social.Drafting.ClaudeSettings();
        static string Text(string? v) => string.IsNullOrWhiteSpace(v) ? string.Empty : v.Trim();
        return new Application.Social.Drafting.ClaudeSettings
        {
            ApiKey = Text(s["ApiKey"]),
            Model = Text(s["Model"]) is { Length: > 0 } model ? model : defaults.Model,
            Effort = Text(s["Effort"]) is { Length: > 0 } effort ? effort : defaults.Effort,
        };
    }

    /// <summary>Read by hand, as the other settings are: the deploy writes every variable, so an unset one is "".</summary>
    public static SocialSettings ResolveSettings(IConfiguration configuration)
    {
        var s = configuration.GetSection("Social");
        var defaults = new SocialSettings();
        static string Text(string? v) => string.IsNullOrWhiteSpace(v) ? string.Empty : v.Trim();
        var api = Text(s["ApiBaseUrl"]);
        return new SocialSettings
        {
            Enabled = !bool.TryParse(s["Enabled"], out var enabled) || enabled,
            InstagramAppId = Text(s["InstagramAppId"]),
            InstagramAppSecret = Text(s["InstagramAppSecret"]),
            TikTokClientKey = Text(s["TikTokClientKey"]),
            TikTokClientSecret = Text(s["TikTokClientSecret"]),
            TikTokDirectPost = bool.TryParse(s["TikTokDirectPost"], out var direct) && direct,
            AutomationKey = Text(s["AutomationKey"]),
            VideoEveryHours = int.TryParse(s["VideoEveryHours"], out var every) ? Math.Clamp(every, 0, 24) : defaults.VideoEveryHours,
            IdlePostHours = int.TryParse(s["IdlePostHours"], out var idle) && idle >= 1 ? Math.Min(idle, 24 * 30) : defaults.IdlePostHours,
            ApiBaseUrl = api.Length > 0 ? api : OutreachDependencyInjection.ResolveSettings(configuration).ApiBaseUrl,
            ConsoleUrl = Text(s["ConsoleUrl"]) is { Length: > 0 } console ? console : defaults.ConsoleUrl,
        };
    }
}
