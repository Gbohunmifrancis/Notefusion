using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Blog.Drafting;
using NoteFusion.Application.Blog.Publishing;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Infrastructure.Common;

namespace NoteFusion.Infrastructure.Blog;

/// <summary>
/// Scheduled posts whose time has come go live, and pending rebuild requests become one dispatch of the website's
/// deploy workflow (<see cref="BlogSitePublisher"/>). Rung as a rebuild request is saved, then every
/// <see cref="WaitingInterval"/> while requests wait for their dispatch; with none, a sweep every
/// <see cref="Interval"/> for the scheduled posts (it ran two queries every 15 seconds, changes or not). Kept apart
/// from the draft worker so a long batch of drafts never holds up a publish.
/// </summary>
internal sealed class BlogSiteWorker : BackgroundService
{
    /// <summary>How often it looks when nothing rang and nothing waits: a scheduled post goes live within this long.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    /// <summary>How often it looks while rebuild requests wait out their quiet time, the gap after a dispatch, or a retry.</summary>
    public static readonly TimeSpan WaitingInterval = TimeSpan.FromSeconds(15);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<BlogSiteWorker> _logger;
    private readonly IWorkerHeartbeatTracker? _heartbeat;
    private readonly WorkSignals? _signals;

    public BlogSiteWorker(
        IServiceScopeFactory scopes, ILogger<BlogSiteWorker> logger, IWorkerHeartbeatTracker? heartbeat = null,
        WorkSignals? signals = null)
    {
        _scopes = scopes;
        _logger = logger;
        _heartbeat = heartbeat;
        _signals = signals;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using (var scope = _scopes.CreateScope())
        {
            var github = scope.ServiceProvider.GetRequiredService<IGitHubActions>();
            if (github.IsConfigured)
                _logger.LogInformation("Blog site rebuilds are on: {Target}.", github.Target);
            else
                _logger.LogWarning("Blog site rebuilds are off: GitHub__Token is not set. Posts still publish; the website shows them at its next deploy.");
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var waiting = false;
            try
            {
                using var scope = _scopes.CreateScope();
                var publisher = scope.ServiceProvider.GetRequiredService<BlogSitePublisher>();
                var published = await publisher.PublishDueAsync(stoppingToken);
                var dispatched = await publisher.DispatchRebuildIfDueAsync(stoppingToken);
                waiting = publisher.RebuildWaiting;
                _heartbeat?.RecordHeartbeat("BlogSite", sw.ElapsedMilliseconds, "Healthy",
                    $"{published} scheduled post(s) published; rebuild {(dispatched ? "dispatched" : "not needed")}");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _heartbeat?.RecordHeartbeat("BlogSite", sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "Blog site sweep failed.");
            }

            try
            {
                // A request still waiting is looked at again soon; a new one rings, and is kept while this waits.
                if (waiting)
                    await Task.Delay(WaitingInterval, stoppingToken);
                else
                    await WorkSignals.Between(_signals, Work.BlogSite, Interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}

/// <summary>
/// Writes the queued batches of drafts one at a time and queues the scheduled batches (five a day)
/// (<see cref="BlogGenerationRunner"/>). At start it closes a batch a restart interrupted.
/// </summary>
internal sealed class BlogDraftWorker : BackgroundService
{
    /// <summary>
    /// How often the queue is read when nothing rang: a batch asked for in the console rings the worker as it is saved;
    /// this sweep is for the scheduled batches and anything left by a restart.
    /// </summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(60);

    private readonly IServiceScopeFactory _scopes;
    private readonly IGeminiClient _gemini;
    private readonly IBlogClaude _claude;
    private readonly ILogger<BlogDraftWorker> _logger;
    private readonly IWorkerHeartbeatTracker? _heartbeat;
    private readonly WorkSignals? _signals;

    public BlogDraftWorker(
        IServiceScopeFactory scopes, IGeminiClient gemini, IBlogClaude claude, ILogger<BlogDraftWorker> logger,
        IWorkerHeartbeatTracker? heartbeat = null, WorkSignals? signals = null)
    {
        _scopes = scopes;
        _gemini = gemini;
        _claude = claude;
        _logger = logger;
        _heartbeat = heartbeat;
        _signals = signals;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(_claude.Ready
            ? "Blog drafting is on: Claude writes the posts and plans the topics."
            : _gemini.IsConfigured
                ? "Blog drafting is on: Gemini writes the posts (set Anthropic__ApiKey for Claude)."
                : "Blog drafting is off: neither Anthropic__ApiKey nor Gemini__ApiKey is set.");

        var first = true;
        while (!stoppingToken.IsCancellationRequested)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                using var scope = _scopes.CreateScope();
                var runner = scope.ServiceProvider.GetRequiredService<BlogGenerationRunner>();
                if (first)
                {
                    await runner.CloseInterruptedAsync(stoppingToken);
                    await runner.PublishWaitingDraftsAsync(stoppingToken);
                    await runner.AddMissingCoversAsync(stoppingToken);
                    first = false;
                }
                await runner.QueueScheduledIfDueAsync(stoppingToken);
                var ran = await runner.RunNextAsync(stoppingToken);
                _heartbeat?.RecordHeartbeat("BlogDrafts", sw.ElapsedMilliseconds, "Healthy", ran ? "Wrote a batch of drafts" : "Idle");
                if (ran)
                    continue; // another batch may be waiting
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _heartbeat?.RecordHeartbeat("BlogDrafts", sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "Blog drafting failed.");
            }

            try
            {
                await WorkSignals.Between(_signals, Work.BlogDrafts, Interval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
