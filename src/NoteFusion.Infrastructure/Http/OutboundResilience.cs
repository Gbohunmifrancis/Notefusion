using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;
using Polly;

namespace NoteFusion.Infrastructure.Http;

/// <summary>
/// How one outside provider's HttpClient is protected: how long one attempt and the whole call may take,
/// what may be retried, and when to stop calling it for a while.
/// </summary>
internal sealed record OutboundResilienceOptions
{
    /// <summary>One of <see cref="OutboundProviders"/>; names the pipeline and the breaker's health entry.</summary>
    public required string Provider { get; init; }

    /// <summary>One attempt, for any request that has no <see cref="ReadAttemptTimeout"/>.</summary>
    public required TimeSpan AttemptTimeout { get; init; }

    /// <summary>One attempt of a GET/HEAD, when reads should give up sooner than writes (status polls beside uploads).</summary>
    public TimeSpan? ReadAttemptTimeout { get; init; }

    /// <summary>The whole call, retries and their waits included. This, not HttpClient.Timeout, is the limit.</summary>
    public required TimeSpan TotalTimeout { get; init; }

    /// <summary>Retries after the first attempt. Only requests that are safe to repeat are ever retried.</summary>
    public int MaxRetryAttempts { get; init; }

    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Retry a POST that carries an <c>Idempotency-Key</c> header, for a provider that documents that a repeat
    /// with the same key is answered without acting twice (Resend). Off by default: without it only GET,
    /// HEAD and OPTIONS are retried.
    /// </summary>
    public bool RetryKeyedWrites { get; init; }

    /// <summary>
    /// Whether a 429 or 503 counts against the breaker. The transcription worker answers 503 when its queue
    /// is full, which is it working, not failing: opening its breaker for that would also refuse the status
    /// polls of the jobs it is busy with.
    /// </summary>
    public bool BusyCountsAsFailure { get; init; } = true;

    /// <summary>
    /// One breaker (and pipeline) per host rather than one for the provider, for a client that calls several
    /// independent services (web push: FCM, Mozilla, Apple, WNS), so one being down does not stop the others.
    /// </summary>
    public bool PerAuthority { get; init; }

    public double FailureRatio { get; init; } = 0.5;
    public int MinimumThroughput { get; init; } = 5;
    public TimeSpan SamplingDuration { get; init; } = TimeSpan.FromSeconds(60);
    public TimeSpan BreakDuration { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// The one resilience shape every outside HTTP call shares: a total timeout, then retries (of requests safe
/// to repeat only), then a circuit breaker, then a per-attempt timeout. HttpClient.Timeout is turned off so
/// the total timeout governs. A call that is refused or times out throws Polly's
/// <see cref="Polly.ExecutionRejectedException"/> (<c>BrokenCircuitException</c>,
/// <c>TimeoutRejectedException</c>), which each client turns into its own "unavailable" result.
/// </summary>
internal static class OutboundResilience
{
    private const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>
    /// Payments. A charge-starting POST is never retried here: the checkout leaves its transaction pending on
    /// a network error and the next attempt replays the same reference and key, so a retry only adds wait
    /// for a person standing at the checkout. Verification GETs are retried.
    /// </summary>
    public static OutboundResilienceOptions Payment(PaymentProvider provider) => new()
    {
        Provider = OutboundProviders.Payment(provider),
        AttemptTimeout = TimeSpan.FromSeconds(10),
        TotalTimeout = TimeSpan.FromSeconds(25),
        MaxRetryAttempts = 2,
    };

    /// <summary>Resend sends: retried only with an Idempotency-Key, which Resend honours for 24 hours.</summary>
    public static readonly OutboundResilienceOptions Email = new()
    {
        Provider = OutboundProviders.Email,
        AttemptTimeout = TimeSpan.FromSeconds(8),
        TotalTimeout = TimeSpan.FromSeconds(20),
        MaxRetryAttempts = 2,
        RetryKeyedWrites = true,
    };

    /// <summary>
    /// Cloudflare Email Service sends: one POST, never repeated (it documents no idempotency key, so a retry could mail
    /// twice). A send it refuses or never received goes through Resend instead (<c>RoutingEmailTransport</c>).
    /// </summary>
    public static readonly OutboundResilienceOptions EmailCloudflare = new()
    {
        Provider = OutboundProviders.EmailCloudflare,
        AttemptTimeout = TimeSpan.FromSeconds(8),
        TotalTimeout = TimeSpan.FromSeconds(10),
    };

    /// <summary>The admin inbox: reads only.</summary>
    public static readonly OutboundResilienceOptions EmailInbox = new()
    {
        Provider = OutboundProviders.EmailInbox,
        AttemptTimeout = TimeSpan.FromSeconds(8),
        TotalTimeout = TimeSpan.FromSeconds(20),
        MaxRetryAttempts = 2,
    };

    /// <summary>Expo push: one POST, not repeatable (a retry could notify twice).</summary>
    public static readonly OutboundResilienceOptions Push = new()
    {
        Provider = OutboundProviders.Push,
        AttemptTimeout = TimeSpan.FromSeconds(5),
        TotalTimeout = TimeSpan.FromSeconds(10),
    };

    /// <summary>Expo's receipts: a read sent as a POST, asked again on the next run rather than retried.</summary>
    public static readonly OutboundResilienceOptions PushReceipts = new()
    {
        Provider = OutboundProviders.PushReceipts,
        AttemptTimeout = TimeSpan.FromSeconds(5),
        TotalTimeout = TimeSpan.FromSeconds(10),
    };

    /// <summary>
    /// Web push (RFC 8030): one POST per browser, not repeatable (a retry could notify twice), with a breaker
    /// per push service.
    /// </summary>
    public static readonly OutboundResilienceOptions WebPush = new()
    {
        Provider = OutboundProviders.WebPush,
        AttemptTimeout = TimeSpan.FromSeconds(5),
        TotalTimeout = TimeSpan.FromSeconds(10),
        PerAuthority = true,
    };

    /// <summary>
    /// The transcription worker. Submits, grades and harmonies are POSTs that do work and are never repeated;
    /// they keep the old 100-second limit (a 25 MB upload on the internal network, or a synchronous grade).
    /// Status polls and the health check are GETs: 15 seconds an attempt, retried.
    /// </summary>
    public static readonly OutboundResilienceOptions Transcription = new()
    {
        Provider = OutboundProviders.Transcription,
        AttemptTimeout = TimeSpan.FromSeconds(100),
        ReadAttemptTimeout = TimeSpan.FromSeconds(15),
        TotalTimeout = TimeSpan.FromSeconds(120),
        MaxRetryAttempts = 2,
        BusyCountsAsFailure = false,
    };

    /// <summary>
    /// The worker as the publishing studio calls it (admin only): the same limits as <see cref="Transcription"/>, but a
    /// breaker of its own, so a song the studio cannot read never stops a user's transcription.
    /// </summary>
    public static readonly OutboundResilienceOptions Studio = new()
    {
        Provider = OutboundProviders.Studio,
        AttemptTimeout = TimeSpan.FromSeconds(100),
        ReadAttemptTimeout = TimeSpan.FromSeconds(15),
        TotalTimeout = TimeSpan.FromSeconds(120),
        MaxRetryAttempts = 2,
        BusyCountsAsFailure = false,
    };

    /// <summary>Geo IP on sign-up: three seconds at most, and no calls at all while it is down.</summary>
    public static readonly OutboundResilienceOptions GeoIp = new()
    {
        Provider = OutboundProviders.GeoIp,
        AttemptTimeout = TimeSpan.FromSeconds(3),
        TotalTimeout = TimeSpan.FromSeconds(3),
    };

    /// <summary>
    /// Where an admin session's address is, for the Security page: looked up after the sign-in by a background loop, so a
    /// slow answer holds nobody up. One GET, retried once; its own breaker, so it never closes pricing's country lookup.
    /// </summary>
    public static readonly OutboundResilienceOptions GeoPlace = new()
    {
        Provider = OutboundProviders.GeoPlace,
        AttemptTimeout = TimeSpan.FromSeconds(5),
        TotalTimeout = TimeSpan.FromSeconds(12),
        MaxRetryAttempts = 1,
    };

    /// <summary>
    /// The Gemini API (blog drafts). A draft is one slow POST — a thinking model can take a couple of minutes —
    /// never repeated here: the drafter paces its own retries (up to five tries, 15/30/60/60 s apart, then the
    /// fallback models), so the total timeout is one attempt's. Gemini's "high demand" 503s and its 429s are it
    /// being busy, not broken: they do not count against the breaker (as with the transcriber), so a bad spell
    /// of 503s cannot lock the next minutes' drafts out. Timeouts, dropped connections and other 5xx do count;
    /// when the breaker opens, the batch stops and says so in its row.
    /// </summary>
    public static readonly OutboundResilienceOptions Gemini = new()
    {
        Provider = OutboundProviders.Gemini,
        AttemptTimeout = TimeSpan.FromSeconds(240),
        TotalTimeout = TimeSpan.FromSeconds(250),
        MinimumThroughput = 3,
        BreakDuration = TimeSpan.FromMinutes(2),
        BusyCountsAsFailure = false,
    };

    /// <summary>
    /// Claude writing a blog post (about 2,000 words as JSON, thought through first) or a list of topics: one slow POST
    /// that can take several minutes. The client tries a busy answer once more itself; busy answers do not count against
    /// the breaker, and when it opens the batch stops and says so.
    /// </summary>
    public static readonly OutboundResilienceOptions AnthropicBlog = new()
    {
        Provider = OutboundProviders.AnthropicBlog,
        AttemptTimeout = TimeSpan.FromSeconds(420),
        TotalTimeout = TimeSpan.FromSeconds(900),
        MinimumThroughput = 3,
        BreakDuration = TimeSpan.FromMinutes(2),
        BusyCountsAsFailure = false,
    };

    /// <summary>
    /// Google Search Console's search analytics and Google's token endpoint for it: a few calls when the blog plans topics
    /// (POSTs, so not tried again; the planner plans without them that time), never in a request path.
    /// </summary>
    public static readonly OutboundResilienceOptions SearchConsole = new()
    {
        Provider = OutboundProviders.SearchConsole,
        AttemptTimeout = TimeSpan.FromSeconds(20),
        TotalTimeout = TimeSpan.FromSeconds(45),
        MaxRetryAttempts = 1,
    };

    /// <summary>GitHub's REST API: the deploy workflow's dispatch (a POST, not repeated) and its latest run (a GET).</summary>
    public static readonly OutboundResilienceOptions GitHub = new()
    {
        Provider = OutboundProviders.GitHub,
        AttemptTimeout = TimeSpan.FromSeconds(10),
        TotalTimeout = TimeSpan.FromSeconds(25),
        MaxRetryAttempts = 2,
    };

    /// <summary>
    /// The Status page's looks at our own addresses (the API's public health, the sites, the SheetSage Worker): one GET
    /// each, never retried, as a retry would hide the slowness or the failure the look is for. A breaker per host.
    /// </summary>
    public static readonly OutboundResilienceOptions StatusProbe = new()
    {
        Provider = OutboundProviders.StatusProbe,
        AttemptTimeout = TimeSpan.FromSeconds(15),
        TotalTimeout = TimeSpan.FromSeconds(20),
        PerAuthority = true,
    };

    /// <summary>The public website's own files (the blog catalogue): reads only.</summary>
    public static readonly OutboundResilienceOptions Website = new()
    {
        Provider = OutboundProviders.Website,
        AttemptTimeout = TimeSpan.FromSeconds(10),
        TotalTimeout = TimeSpan.FromSeconds(25),
        MaxRetryAttempts = 2,
    };

    /// <summary>
    /// Sentry's REST API for the console's Sessions page: reads only, so they are retried. A recording's video pieces
    /// are small (a few hundred KB) and read one at a time as the player reaches them.
    /// </summary>
    /// <summary>
    /// Google's public keys for AdMob's rewarded-ad callbacks: a small JSON file, read once a day (or for a key it does not
    /// know yet) while AdMob waits on our answer, so short.
    /// </summary>
    public static readonly OutboundResilienceOptions AdMobKeys = new()
    {
        Provider = OutboundProviders.AdMobKeys,
        AttemptTimeout = TimeSpan.FromSeconds(5),
        TotalTimeout = TimeSpan.FromSeconds(12),
        MaxRetryAttempts = 1,
    };

    /// <summary>Wikipedia and Commons for Notes: GETs only, so the retry is safe.</summary>
    public static readonly OutboundResilienceOptions Wikimedia = new()
    {
        Provider = OutboundProviders.Wikimedia,
        AttemptTimeout = TimeSpan.FromSeconds(8),
        TotalTimeout = TimeSpan.FromSeconds(20),
        MaxRetryAttempts = 1,
    };

    /// <summary>
    /// Exa's web search (<c>POST /search</c>) for Notes' <c>web_search</c>, the blog writer's research and the topic planner: a
    /// search changes nothing, but it is a POST Exa gives no idempotency key for, so it is not repeated here (a tool answers
    /// "couldn't be reached" and Claude goes on; the blog drafts and plans without it). Its 429s are it being busy, not broken.
    /// </summary>
    public static readonly OutboundResilienceOptions Exa = new()
    {
        Provider = OutboundProviders.Exa,
        AttemptTimeout = TimeSpan.FromSeconds(15),
        TotalTimeout = TimeSpan.FromSeconds(20),
        MinimumThroughput = 3,
        BreakDuration = TimeSpan.FromMinutes(1),
        BusyCountsAsFailure = false,
    };

    /// <summary>
    /// ElevenLabs' music (<c>POST /v1/music/detailed</c>): a song takes a minute or more and every send is paid for, so one
    /// attempt, never repeated, with 180 s to answer. A 429 is it being busy, not broken.
    /// </summary>
    public static readonly OutboundResilienceOptions ElevenLabs = new()
    {
        Provider = OutboundProviders.ElevenLabs,
        AttemptTimeout = TimeSpan.FromSeconds(180),
        TotalTimeout = TimeSpan.FromSeconds(180),
        MaxRetryAttempts = 0,
        MinimumThroughput = 3,
        BreakDuration = TimeSpan.FromMinutes(1),
        BusyCountsAsFailure = false,
    };

    public static readonly OutboundResilienceOptions SentryApi = new()
    {
        Provider = OutboundProviders.SentryApi,
        AttemptTimeout = TimeSpan.FromSeconds(15),
        TotalTimeout = TimeSpan.FromSeconds(35),
        MaxRetryAttempts = 2,
    };

    /// <summary>
    /// The file store (Cloudflare R2, over the S3 API) for the backings kept with sheets: a PUT of a few megabytes when
    /// a sheet is filed, a GET when it is played, DELETEs with the sheet. Reads (and the listing of a closed account's
    /// files) are retried; a PUT or DELETE is not, here — a filing without its backing, or a delete left for the
    /// account's sweep, is the worst a failure costs.
    /// </summary>
    public static readonly OutboundResilienceOptions FileStore = new()
    {
        Provider = OutboundProviders.FileStore,
        AttemptTimeout = TimeSpan.FromSeconds(20),
        ReadAttemptTimeout = TimeSpan.FromSeconds(10),
        TotalTimeout = TimeSpan.FromSeconds(30),
        MaxRetryAttempts = 2,
    };

    /// <summary>
    /// Instagram's API for scheduled posts: container creations and publishes are POSTs, never repeated here (the
    /// worker looks at the container again rather than publish twice); status and permalink reads are retried.
    /// </summary>
    public static readonly OutboundResilienceOptions Instagram = new()
    {
        Provider = OutboundProviders.Instagram,
        AttemptTimeout = TimeSpan.FromSeconds(30),
        ReadAttemptTimeout = TimeSpan.FromSeconds(15),
        TotalTimeout = TimeSpan.FromSeconds(45),
        MaxRetryAttempts = 2,
    };

    /// <summary>
    /// TikTok's API for scheduled posts: one upload's chunks (up to 64 MB each) are PUTs that take a while on a slow
    /// link, so an attempt has five minutes; nothing written is repeated here.
    /// </summary>
    public static readonly OutboundResilienceOptions TikTok = new()
    {
        Provider = OutboundProviders.TikTok,
        AttemptTimeout = TimeSpan.FromMinutes(5),
        ReadAttemptTimeout = TimeSpan.FromSeconds(15),
        TotalTimeout = TimeSpan.FromMinutes(5),
        MaxRetryAttempts = 2,
    };

    /// <summary>
    /// Claude's API for the Social page's drafts: one POST that thinks and writes, never repeated here (the writer tries a
    /// busy answer once more itself). Overloaded and rate-limited answers are it being busy, not broken.
    /// </summary>
    public static readonly OutboundResilienceOptions Anthropic = new()
    {
        Provider = OutboundProviders.Anthropic,
        AttemptTimeout = TimeSpan.FromSeconds(150),
        TotalTimeout = TimeSpan.FromSeconds(160),
        MinimumThroughput = 3,
        BreakDuration = TimeSpan.FromMinutes(1),
        BusyCountsAsFailure = false,
    };

    /// <summary>
    /// Meta's Conversions API: one POST of a batch of events, never repeated here. The worker tries a batch again on its
    /// next run, and Meta deduplicates on each event's id, so a lost answer costs nothing.
    /// </summary>
    public static readonly OutboundResilienceOptions MetaConversions = new()
    {
        Provider = OutboundProviders.MetaConversions,
        AttemptTimeout = TimeSpan.FromSeconds(20),
        TotalTimeout = TimeSpan.FromSeconds(25),
        MinimumThroughput = 3,
        BreakDuration = TimeSpan.FromMinutes(2),
    };

    /// <summary>
    /// Meta's WhatsApp Cloud API. A send is a POST that would reach the person twice if repeated, so it is never retried
    /// here (the worker tries a reply again on its next run); the media reads (a file's address, then its bytes, up to
    /// 20 MB) are GETs, retried once. The total covers the largest download on a slow day.
    /// </summary>
    public static readonly OutboundResilienceOptions WhatsApp = new()
    {
        Provider = OutboundProviders.WhatsApp,
        AttemptTimeout = TimeSpan.FromSeconds(30),
        ReadAttemptTimeout = TimeSpan.FromSeconds(30),
        TotalTimeout = TimeSpan.FromSeconds(65),
        MaxRetryAttempts = 1,
        MinimumThroughput = 5,
        BreakDuration = TimeSpan.FromMinutes(1),
    };

    /// <summary>
    /// Gemini writing a WhatsApp chat reply: a short answer someone is waiting for, so half a minute at most, never
    /// repeated here (the chat moves to the next model, then to its rules). A breaker of its own, so the chat never
    /// closes the blog's drafts or the other way round; busy answers do not count against it.
    /// </summary>
    public static readonly OutboundResilienceOptions WhatsAppChat = new()
    {
        Provider = OutboundProviders.WhatsAppChat,
        AttemptTimeout = TimeSpan.FromSeconds(25),
        TotalTimeout = TimeSpan.FromSeconds(30),
        MinimumThroughput = 3,
        BreakDuration = TimeSpan.FromMinutes(2),
        BusyCountsAsFailure = false,
    };

    /// <summary>The scheduled posts' files (up to 95 MB) in and out of the file store: ten minutes, nothing repeated.</summary>
    public static readonly OutboundResilienceOptions SocialFiles = new()
    {
        Provider = OutboundProviders.SocialFiles,
        AttemptTimeout = TimeSpan.FromMinutes(10),
        ReadAttemptTimeout = TimeSpan.FromMinutes(10),
        TotalTimeout = TimeSpan.FromMinutes(10),
    };

    /// <summary>Registers the shared breaker-state tracker (idempotent).</summary>
    public static IServiceCollection AddProviderHealth(this IServiceCollection services)
    {
        services.TryAddSingleton(_ => new CircuitProviderHealth(TimeProvider.System));
        services.TryAddSingleton<IProviderHealth>(sp => sp.GetRequiredService<CircuitProviderHealth>());
        services.TryAddSingleton<IProviderTrips>(sp => sp.GetRequiredService<CircuitProviderHealth>());
        return services;
    }

    /// <summary>Attaches the shared pipeline to a client and lets the pipeline's total timeout govern.</summary>
    public static IHttpClientBuilder AddOutboundResilience(this IHttpClientBuilder builder, OutboundResilienceOptions options)
    {
        builder.Services.AddProviderHealth();
        builder.ConfigureHttpClient(client => client.Timeout = Timeout.InfiniteTimeSpan);
        var handler = builder.AddResilienceHandler(options.Provider, (pipeline, context) =>
            Configure(pipeline, options, context.ServiceProvider.GetRequiredService<CircuitProviderHealth>()));
        if (options.PerAuthority)
            handler.SelectPipelineByAuthority();
        // Inside the pipeline, so it sees each attempt that actually left: see OutboundFailure.NothingSent.
        builder.AddHttpMessageHandler(() => new AttemptMarker());
        return builder;
    }

    internal static void Configure(
        ResiliencePipelineBuilder<HttpResponseMessage> pipeline, OutboundResilienceOptions options, CircuitProviderHealth health)
    {
        pipeline.AddTimeout(new HttpTimeoutStrategyOptions { Name = "Total", Timeout = options.TotalTimeout });

        if (options.MaxRetryAttempts > 0)
        {
            pipeline.AddRetry(new HttpRetryStrategyOptions
            {
                MaxRetryAttempts = options.MaxRetryAttempts,
                Delay = options.RetryDelay,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                // 5xx, 408, 429, network errors and attempt timeouts — and only for a request safe to repeat.
                ShouldHandle = args => ValueTask.FromResult(
                    HttpClientResiliencePredicates.IsTransient(args.Outcome)
                    && IsSafeToRepeat(args.Context.GetRequestMessage(), options)),
            });
        }

        pipeline.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
        {
            FailureRatio = options.FailureRatio,
            MinimumThroughput = options.MinimumThroughput,
            SamplingDuration = options.SamplingDuration,
            BreakDuration = options.BreakDuration,
            ShouldHandle = args => ValueTask.FromResult(
                HttpClientResiliencePredicates.IsTransient(args.Outcome)
                && (options.BusyCountsAsFailure || !IsBusy(args.Outcome.Result))),
            OnOpened = args =>
            {
                health.Opened(options.Provider, args.BreakDuration);
                return default;
            },
            // Half-open lets one probe through, so a batch may try again: if the probe fails it opens again.
            OnHalfOpened = _ =>
            {
                health.Closed(options.Provider);
                return default;
            },
            OnClosed = _ =>
            {
                health.Closed(options.Provider);
                return default;
            },
        });

        pipeline.AddTimeout(new HttpTimeoutStrategyOptions
        {
            Name = "Attempt",
            TimeoutGenerator = args => ValueTask.FromResult(
                options.ReadAttemptTimeout is { } read && IsRead(args.Context.GetRequestMessage())
                    ? read
                    : options.AttemptTimeout),
        });
    }

    private static bool IsRead(HttpRequestMessage? request)
        => request is not null && (request.Method == HttpMethod.Get || request.Method == HttpMethod.Head);

    private static bool IsSafeToRepeat(HttpRequestMessage? request, OutboundResilienceOptions options)
        => request is not null
           && (IsRead(request)
               || request.Method == HttpMethod.Options
               || (options.RetryKeyedWrites && request.Headers.Contains(IdempotencyKeyHeader)));

    private static bool IsBusy(HttpResponseMessage? response)
        => response?.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.TooManyRequests;
}

/// <summary>
/// The open/closed state of every outside provider's breaker, fed by the breakers' own callbacks. Polly only
/// moves an open breaker to half-open on the next call, so "open" here also ends when the break duration has
/// passed — otherwise a batch that waits for the breaker would wait for ever, never making the call that
/// would close it.
/// </summary>
internal sealed class CircuitProviderHealth(TimeProvider clock) : IProviderHealth, IProviderTrips
{
    /// <summary>The trips kept per provider (per host for a per-authority client): enough for the Status page's hour.</summary>
    internal const int TripsKept = 50;

    private readonly ConcurrentDictionary<string, DateTimeOffset> _openUntil = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _trips = new(StringComparer.OrdinalIgnoreCase);

    public bool IsUnavailable(string provider)
        => _openUntil.TryGetValue(provider, out var until) && clock.GetUtcNow() < until;

    public IReadOnlyList<DateTimeOffset> TripsSince(string provider, DateTimeOffset since)
    {
        if (!_trips.TryGetValue(provider, out var trips))
            return [];
        lock (trips)
            return trips.Where(t => t >= since).ToList();
    }

    internal void Opened(string provider, TimeSpan breakDuration)
    {
        var now = clock.GetUtcNow();
        _openUntil[provider] = now + breakDuration;
        var trips = _trips.GetOrAdd(provider, _ => new Queue<DateTimeOffset>());
        lock (trips)
        {
            trips.Enqueue(now);
            while (trips.Count > TripsKept)
                trips.Dequeue();
        }
    }

    internal void Closed(string provider) => _openUntil.TryRemove(provider, out _);
}

/// <summary>Marks a request once any attempt of it has gone out, below the breaker and the timeouts.</summary>
internal sealed class AttemptMarker : DelegatingHandler
{
    internal static readonly HttpRequestOptionsKey<bool> Attempted = new("NoteFusion.Outbound.Attempted");

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Options.Set(Attempted, true);
        return base.SendAsync(request, cancellationToken);
    }
}
