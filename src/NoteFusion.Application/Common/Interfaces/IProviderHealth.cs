using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Common.Interfaces;

/// <summary>
/// Whether an outside provider's circuit breaker is open: it failed often enough lately that calls to it are
/// being refused unsent. Background batches ask before each item and stop for the run when it is, because
/// every call would be refused and a batch that claims an item before sending would spend it on nothing;
/// the next run starts again. A request a person is waiting on need not ask: a refused call comes back as
/// that provider's ordinary "unavailable" result.
/// </summary>
public interface IProviderHealth
{
    /// <param name="provider">One of <see cref="OutboundProviders"/>.</param>
    bool IsUnavailable(string provider);
}

/// <summary>
/// When each outside provider's breaker last opened, for the console's Status page: one trip is a blip, several in a
/// short while are a provider in trouble. Kept in memory since the API started.
/// </summary>
public interface IProviderTrips
{
    /// <summary>The times <paramref name="provider"/>'s breaker opened at or after <paramref name="since"/>, oldest first.</summary>
    IReadOnlyList<DateTimeOffset> TripsSince(string provider, DateTimeOffset since);
}

public static class ProviderHealth
{
    /// <summary>For callers built without one (tests, a provider never wired up): nothing is ever down.</summary>
    public static readonly IProviderHealth AlwaysAvailable = new NeverDown();

    private sealed class NeverDown : IProviderHealth
    {
        public bool IsUnavailable(string provider) => false;
    }
}

/// <summary>The names <see cref="IProviderHealth"/> knows the outside providers by.</summary>
public static class OutboundProviders
{
    public const string Email = "resend";
    public const string EmailInbox = "resend-inbox";
    /// <summary>Cloudflare Email Service: the transactional mail, with a breaker of its own so Resend keeps sending when it is down.</summary>
    public const string EmailCloudflare = "cloudflare-email";
    public const string Push = "expo";
    /// <summary>Expo's receipts: reads of what Google or Apple did with a push, apart so a slow read never stops a send.</summary>
    public const string PushReceipts = "expo-receipts";
    public const string WebPush = "webpush";
    public const string Transcription = "transcriber";
    public const string GeoIp = "geoip";
    /// <summary>Where an admin session's address is (city, region, network): the console's Security page, apart from pricing's country.</summary>
    public const string GeoPlace = "geoip-place";
    public const string Gemini = "gemini";
    public const string GitHub = "github";
    public const string Website = "website";
    /// <summary>The console's Status page looking at our own sites and services from outside, a breaker per host.</summary>
    public const string StatusProbe = "status-probe";
    /// <summary>Sentry's REST API, read only: the console's Sessions page.</summary>
    public const string SentryApi = "sentry-api";
    /// <summary>Google's keys for AdMob's rewarded-ad callbacks (gstatic.com).</summary>
    public const string AdMobKeys = "admob-keys";
    /// <summary>Wikipedia and Wikimedia Commons (Notes' reference tools).</summary>
    public const string Wikimedia = "wikimedia";
    /// <summary>Exa's web search: Notes' <c>web_search</c>, the blog writer's research and the topic planner's look at what people ask.</summary>
    public const string Exa = "exa";
    /// <summary>ElevenLabs' music: Write a song's composing, one costly send that is never repeated.</summary>
    public const string ElevenLabs = "elevenlabs";
    /// <summary>The file store (R2) the backings kept with sheets live in.</summary>
    public const string FileStore = "file-store";

    /// <summary>Instagram's API (the console's scheduled posts).</summary>
    public const string Instagram = "instagram";

    /// <summary>TikTok's API (the console's scheduled posts).</summary>
    public const string TikTok = "tiktok";

    /// <summary>The scheduled posts' photos and videos in the file store: large, so slow, and kept apart from the backings.</summary>
    public const string SocialFiles = "social-files";

    /// <summary>Claude's API (the Social page's drafts).</summary>
    public const string Anthropic = "anthropic";

    /// <summary>Claude writing the blog's posts and planning its topics: long answers, so a breaker and timeouts of their own.</summary>
    public const string AnthropicBlog = "anthropic-blog";

    /// <summary>Meta's Conversions API: the sign-ups and purchases of people who came from a Meta ad.</summary>
    public const string MetaConversions = "meta-conversions";

    /// <summary>Google Search Console's search analytics (the blog's topic planner).</summary>
    public const string SearchConsole = "search-console";

    /// <summary>The transcription worker as the publishing studio calls it: a breaker of its own, so a studio
    /// failure never opens the one users' transcriptions go through.</summary>
    public const string Studio = "studio-engine";

    /// <summary>Meta's WhatsApp Cloud API: the replies, the files people send and the PDFs we send back.</summary>
    public const string WhatsApp = "whatsapp";

    /// <summary>Gemini writing the WhatsApp chat's replies: short timeouts and a breaker apart from the blog's.</summary>
    public const string WhatsAppChat = "whatsapp-chat";

    /// <summary>"paystack", "bachs", "flutterwave": also the name of that provider's HttpClient.</summary>
    public static string Payment(PaymentProvider provider) => provider.ToString().ToLowerInvariant();
}
