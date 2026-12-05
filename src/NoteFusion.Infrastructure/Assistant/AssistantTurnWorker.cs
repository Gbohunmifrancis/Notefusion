using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Assistant.Tools;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Common;
using NoteFusion.Infrastructure.Http;
using NoteFusion.Infrastructure.Media;

namespace NoteFusion.Infrastructure.Assistant;

/// <summary>
/// What the turn worker does, apart from its loop so a test can drive it: run the turns that are due, and sweep what stalled
/// or is a week old.
/// </summary>
/// <remarks>
/// A turn's status is a concurrency token (<c>AssistantTurnConfiguration</c>), so every write lands only on the status it was
/// read with. The claim (queued to running) therefore takes a turn only while it is still queued, and once the sweep has
/// failed a turn, the runner's next save of it (a stage, or its answer) throws <see cref="DbUpdateConcurrencyException"/>
/// instead of overwriting it: the late answer is dropped, and nothing is charged.
/// </remarks>
public static class AssistantWork
{
    /// <summary>Turns run at once, across accounts; an account's own run one at a time.</summary>
    public const int MaxAtOnce = 4;

    /// <summary>
    /// A turn running this long has stalled (a process stopped mid-turn): every turn's own run is stopped at
    /// <see cref="TurnDeadline"/>, before this.
    /// </summary>
    public static readonly TimeSpan StalledAfter = TimeSpan.FromMinutes(25);

    /// <summary>
    /// The longest one turn runs. Past it its work is stopped and the turn failed, charging nothing, so a turn never outlives
    /// <see cref="StalledAfter"/>, when the sweep would let the account's next turn start beside it.
    /// </summary>
    public static readonly TimeSpan TurnDeadline = TimeSpan.FromMinutes(20);

    /// <summary>A turn still queued this long never ran (the worker off or failing): it is released so its credits come back.</summary>
    public static readonly TimeSpan NeverRanAfter = TimeSpan.FromHours(1);

    /// <summary>While any turn runs, how often to look for one queued meanwhile, so no account waits behind another's long turn.</summary>
    public static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(2);

    private const int SweepBatch = 200;

    /// <summary>
    /// Runs every turn that is due, each in its own scope, until none runs and none is due: for each account with no turn
    /// running, its oldest queued one, at most <see cref="MaxAtOnce"/> at once. As a turn ends its account's next one (and any
    /// other waiting) is taken; while turns run, a turn queued meanwhile is looked for every <see cref="LookEvery"/>. A turn
    /// that throws, or runs past <paramref name="turnDeadline"/>, is failed and charged nothing, and the others go on. Nothing while
    /// Notes is off. Returns the turns run.
    /// </summary>
    /// <param name="turnDeadline">How long one turn may run; <see cref="TurnDeadline"/> unless a test says otherwise.</param>
    public static async Task<int> RunDueAsync(
        IServiceScopeFactory scopes, AssistantSettings s, IDateTimeProvider clock, CancellationToken ct, TimeSpan? turnDeadline = null)
    {
        var deadline = turnDeadline ?? TurnDeadline;
        if (!s.Enabled)
            return 0;
        var running = new List<Task>();
        var ran = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                running.RemoveAll(t => t.IsCompleted);
                if (running.Count < MaxAtOnce)
                {
                    foreach (var turnId in await ClaimAsync(scopes, clock, MaxAtOnce - running.Count, ct))
                    {
                        // On the thread pool, so a turn's synchronous stretches never hold up the others or the next look.
                        running.Add(Task.Run(() => RunOneAsync(scopes, clock, turnId, deadline, ct), CancellationToken.None));
                        ran++;
                    }
                }
                if (running.Count == 0)
                    break;
                await Task.WhenAny(Task.WhenAny(running), Task.Delay(LookEvery, ct));
            }
        }
        finally
        {
            // RunOneAsync never throws; on shutdown each fails its own turn.
            await Task.WhenAll(running);
        }
        return ran;
    }

    /// <summary>
    /// The whole sweep: <see cref="ReleaseStalledAsync"/>, then <see cref="DeleteOldPagesAsync"/>. Returns the turns it changed.
    /// </summary>
    public static async Task<int> SweepAsync(
        IApplicationDbContext db, IAssistantUploads uploads, AssistantSettings s, IDateTimeProvider clock, CancellationToken ct,
        IJobEvents? events = null, IProviderHealth? health = null)
        => await ReleaseStalledAsync(db, clock, ct, events) + await DeleteOldPagesAsync(db, uploads, s, clock, ct, health);

    /// <summary>
    /// Fails, charging nothing, turns running longer than <see cref="StalledAfter"/> and turns queued longer than
    /// <see cref="NeverRanAfter"/> (<see cref="AssistantErrors.Stalled"/>), so their accounts and held credits are free again,
    /// and tells each one's conversation (<paramref name="events"/>), so a client watching learns at once. Returns the turns it failed.
    /// </summary>
    public static async Task<int> ReleaseStalledAsync(
        IApplicationDbContext db, IDateTimeProvider clock, CancellationToken ct, IJobEvents? events = null)
    {
        var now = clock.UtcNow;
        var stalled = now - StalledAfter;
        var neverRan = now - NeverRanAfter;
        var stuck = await db.AssistantTurns
            .Where(t => (t.Status == AssistantTurnStatus.Running && t.StartedAtUtc < stalled)
                        || (t.Status == AssistantTurnStatus.Queued && t.CreatedAtUtc < neverRan))
            .OrderBy(t => t.CreatedAtUtc)
            .Take(SweepBatch)
            .ToListAsync(ct);
        var released = new List<Guid>();
        foreach (var turn in stuck)
        {
            turn.Fail(AssistantErrors.Stalled.Code, now);
            try
            {
                await db.SaveChangesAsync(ct);
                released.Add(turn.ConversationId);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                // Answered, claimed or deleted as we looked: left as it now is.
                foreach (var entry in ex.Entries)
                    entry.State = EntityState.Detached;
            }
        }
        // Told once every failure is saved, so a stream that breaks cannot stop a release.
        foreach (var conversation in released.Distinct())
            events?.Publish(AssistantEvents.Key(conversation), new JobEvent(AssistantEvents.Turn));
        return released.Count;
    }

    /// <summary>
    /// Deletes the pages of settled turns older than <see cref="AssistantSettings.UploadDays"/> from the store and forgets them
    /// on the turn, only once the store has deleted the file: a page the store could not delete keeps its key and is tried
    /// again on the next run. Nothing at all while <paramref name="health"/> says the file store is down. Returns the turns it changed.
    /// </summary>
    public static async Task<int> DeleteOldPagesAsync(
        IApplicationDbContext db, IAssistantUploads uploads, AssistantSettings s, IDateTimeProvider clock, CancellationToken ct,
        IProviderHealth? health = null)
    {
        if (health?.IsUnavailable(OutboundProviders.FileStore) == true)
            return 0;
        // Only settled turns: a page is never taken from under a turn still to read it.
        var cutoff = clock.UtcNow.AddDays(-s.UploadDays);
        var forgotten = 0;
        while (true)
        {
            var old = await db.AssistantTurns
                .Where(t => t.PageUploadKey != null && t.CreatedAtUtc < cutoff
                            && (t.Status == AssistantTurnStatus.Answered || t.Status == AssistantTurnStatus.Failed))
                .OrderBy(t => t.CreatedAtUtc)
                .Take(SweepBatch)
                .ToListAsync(ct);
            if (old.Count == 0)
                break;
            // Deleted first: should the save then fail, the keys are still there to delete next time.
            var kept = (await uploads.DeleteAsync(old.Select(t => t.PageUploadKey!).ToList(), ct)).ToHashSet(StringComparer.Ordinal);
            var deleted = old.Where(t => !kept.Contains(t.PageUploadKey!)).ToList();
            foreach (var turn in deleted)
                turn.ForgetPage();
            await db.SaveChangesAsync(ct);
            forgotten += deleted.Count;
            // A store refusing some is struggling: the rest wait for the next run rather than be asked again now.
            if (kept.Count > 0 || old.Count < SweepBatch)
                break;
        }
        return forgotten;
    }

    /// <summary>
    /// Takes up to <paramref name="places"/> turns, oldest first: each account's oldest queued turn, for accounts with none
    /// running. Taking one is saving it as running on the status it was read with, so a turn the sweep failed meanwhile stays failed.
    /// </summary>
    private static async Task<List<Guid>> ClaimAsync(IServiceScopeFactory scopes, IDateTimeProvider clock, int places, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        var accounts = await db.AssistantTurns
            .Where(t => t.Status == AssistantTurnStatus.Queued
                        && !db.AssistantTurns.Any(r => r.UserId == t.UserId && r.Status == AssistantTurnStatus.Running))
            .GroupBy(t => t.UserId)
            .Select(g => new { UserId = g.Key, Since = g.Min(t => t.CreatedAtUtc) })
            .OrderBy(a => a.Since)
            .Take(places)
            .ToListAsync(ct);

        var claimed = new List<Guid>();
        foreach (var account in accounts)
        {
            var turn = await db.AssistantTurns
                .Where(t => t.UserId == account.UserId && t.Status == AssistantTurnStatus.Queued)
                .OrderBy(t => t.CreatedAtUtc).ThenBy(t => t.Index)
                .FirstOrDefaultAsync(ct);
            if (turn is null)
                continue;
            turn.Start(clock.UtcNow);
            try
            {
                await db.SaveChangesAsync(ct);
                claimed.Add(turn.Id);
            }
            catch (DbUpdateConcurrencyException ex)
            {
                // The sweep failed it, or its conversation was deleted, as we looked: not ours to run.
                foreach (var entry in ex.Entries)
                    entry.State = EntityState.Detached;
            }
        }
        return claimed;
    }

    /// <summary>
    /// Runs one claimed turn in a scope of its own, stopped at <paramref name="deadline"/>; anything it throws, a stop included,
    /// fails the turn, charging nothing. Never throws.
    /// </summary>
    private static async Task RunOneAsync(
        IServiceScopeFactory scopes, IDateTimeProvider clock, Guid turnId, TimeSpan deadline, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(deadline);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AssistantTurnRunner>().RunAsync(turnId, timeout.Token);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The sweep failed the turn, or its conversation was deleted, while it ran: the late answer is dropped. Failing it
            // here is a no-op then (it is no longer running), and ends it when the conflict was another row in the same save.
            Logger(scopes).LogWarning("Notes turn {TurnId} was closed while it ran; its late answer was dropped.", turnId);
            await FailAsync(scopes, clock, turnId);
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException && ct.IsCancellationRequested)
                Logger(scopes).LogInformation("Notes turn {TurnId} was stopped by shutdown; it is failed and charged nothing.", turnId);
            else if (ex is OperationCanceledException && timeout.IsCancellationRequested)
                Logger(scopes).LogWarning("Notes turn {TurnId} ran past its {Deadline} deadline; it is failed and charged nothing.",
                    turnId, deadline);
            else
                Logger(scopes).LogError(ex, "Notes turn {TurnId} stopped on an error; it is failed and charged nothing.", turnId);
            await FailAsync(scopes, clock, turnId);
        }
    }

    /// <summary>Fails a turn that is still queued or running with <see cref="AssistantErrors.Stalled"/>, and tells its conversation.</summary>
    private static async Task FailAsync(IServiceScopeFactory scopes, IDateTimeProvider clock, Guid turnId)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            var turn = await db.AssistantTurns.FirstOrDefaultAsync(
                t => t.Id == turnId && (t.Status == AssistantTurnStatus.Queued || t.Status == AssistantTurnStatus.Running));
            if (turn is null)
                return;
            turn.Fail(AssistantErrors.Stalled.Code, clock.UtcNow);
            await db.SaveChangesAsync();
            try
            {
                scope.ServiceProvider.GetRequiredService<IJobEvents>()
                    .Publish(AssistantEvents.Key(turn.ConversationId), new JobEvent(AssistantEvents.Turn));
            }
            catch (Exception ex)
            {
                Logger(scopes).LogWarning(ex, "Notes turn {TurnId} was failed, but its conversation could not be told.", turnId);
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            // It ended another way meanwhile.
        }
        catch (Exception ex)
        {
            Logger(scopes).LogError(ex, "Notes turn {TurnId} could not be failed; the sweep will release it.", turnId);
        }
    }

    private static ILogger Logger(IServiceScopeFactory scopes)
    {
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger(typeof(AssistantWork).FullName!) ?? NullLogger.Instance;
    }
}

/// <summary>
/// Notes' turn worker. While Notes is on, woken as a turn is queued (<see cref="Work.AssistantTurns"/>) and every 30 seconds
/// besides, it runs the turns that are due (<see cref="AssistantWork.RunDueAsync"/>). Whether Notes is on or off, every
/// <see cref="StalledEvery"/> it releases stalled turns (<see cref="AssistantWork.ReleaseStalledAsync"/>) and every
/// <see cref="PagesEvery"/> it deletes week-old pages (<see cref="AssistantWork.DeleteOldPagesAsync"/>), both once at start too:
/// switching Notes off stops new answers, never the 7-day promise or the release of held credits.
/// </summary>
internal sealed class AssistantTurnWorker : BackgroundService
{
    /// <summary>Each loop's own heartbeat, so a failing sweep is never hidden by a healthy turn run.</summary>
    public const string TurnsHeartbeat = "AssistantTurns";
    public const string StalledHeartbeat = "AssistantStalled";
    public const string PagesHeartbeat = "AssistantPages";
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan StalledEvery = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan PagesEvery = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly AssistantSettings _settings;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<AssistantTurnWorker> _logger;
    private readonly IWorkerHeartbeatTracker? _heartbeats;
    private readonly WorkSignals? _signals;

    public AssistantTurnWorker(
        IServiceScopeFactory scopes, AssistantSettings settings, IDateTimeProvider clock, ILogger<AssistantTurnWorker> logger,
        IWorkerHeartbeatTracker? heartbeats = null, WorkSignals? signals = null)
    {
        _scopes = scopes;
        _settings = settings;
        _clock = clock;
        _logger = logger;
        _heartbeats = heartbeats;
        _signals = signals;
    }

    /// <summary>How long after start the first run waits (a test's worker starts at once).</summary>
    internal TimeSpan FirstRunDelay { get; init; } = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstRunDelay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        // Loops of their own: a busy spell of turns never holds up the sweep that releases a stalled one.
        var loops = new List<Task>
        {
            SweepEveryAsync(StalledEvery, StalledHeartbeat, "Released {Count} stalled Notes turns.",
                sp => AssistantWork.ReleaseStalledAsync(sp.GetRequiredService<IApplicationDbContext>(), _clock, stoppingToken,
                    sp.GetService<IJobEvents>()), stoppingToken),
            SweepEveryAsync(PagesEvery, PagesHeartbeat, "Deleted {Count} week-old Notes pages.",
                sp => AssistantWork.DeleteOldPagesAsync(sp.GetRequiredService<IApplicationDbContext>(),
                    sp.GetRequiredService<IAssistantUploads>(), _settings, _clock, stoppingToken, sp.GetService<IProviderHealth>()),
                stoppingToken),
        };
        if (_settings.Enabled)
            loops.Add(TurnsAsync(stoppingToken));
        await Task.WhenAll(loops);
    }

    private async Task TurnsAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var ran = await AssistantWork.RunDueAsync(_scopes, _settings, _clock, ct);
                _heartbeats?.RecordHeartbeat(TurnsHeartbeat, sw.ElapsedMilliseconds, "Healthy", $"Ran {ran} turns");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _heartbeats?.RecordHeartbeat(TurnsHeartbeat, sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "Notes turn worker: a run failed.");
            }

            try
            {
                await WorkSignals.Between(_signals, Work.AssistantTurns, Every, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
    }

    /// <summary>Runs one part of the sweep in a scope of its own, now and then every <paramref name="every"/>.</summary>
    private async Task SweepEveryAsync(
        TimeSpan every, string heartbeat, string done, Func<IServiceProvider, Task<int>> sweep, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var count = await sweep(scope.ServiceProvider);
                if (count > 0)
                    _logger.LogInformation(done, count);
                _heartbeats?.RecordHeartbeat(heartbeat, sw.ElapsedMilliseconds, "Healthy", $"Swept {count} turns");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _heartbeats?.RecordHeartbeat(heartbeat, sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "Notes sweep failed.");
            }

            try
            {
                await Task.Delay(every, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
    }
}

public static class AssistantDependencyInjection
{
    /// <summary>
    /// Notes: its settings (<see cref="AssistantSettingsResolver"/>), the turn runner and its tools, Wikipedia and Commons on
    /// <see cref="OutboundResilience.Wikimedia"/>, a sent page's preparation for Claude, the page store (R2 beside the backings
    /// when it is set up, else one that keeps nothing), and the turn worker.
    /// </summary>
    public static IServiceCollection AddAssistant(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(AssistantSettingsResolver.Resolve(configuration));
        services.AddScoped<SheetTools>();
        services.AddScoped<FixTools>();
        services.AddSingleton(_ => HymnCatalogue.Load());
        services.AddHttpClient<IReference, WikimediaReference>().AddOutboundResilience(OutboundResilience.Wikimedia);
        // web_search is offered only while Exa is set up (Research.ResearchDependencyInjection); none registered, none offered.
        services.TryAddSingleton<Application.Common.Research.IWebResearch>(Application.Common.Research.NoWebResearch.Instance);
        services.AddScoped<AssistantTools>();
        services.AddScoped<AssistantTurnRunner>();
        services.AddSingleton<IPageImages, Ai.PageImages>();

        var r2 = R2Settings.Resolve(configuration);
        if (r2.IsConfigured)
        {
            services.AddHttpClient(R2AssistantUploads.HttpClientName).AddOutboundResilience(OutboundResilience.FileStore);
            services.AddSingleton<IAssistantUploads>(sp => new R2AssistantUploads(
                r2, sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<ILogger<R2AssistantUploads>>()));
        }
        else
        {
            services.AddSingleton<IAssistantUploads, LoggingAssistantUploads>();
        }

        services.AddHostedService<AssistantTurnWorker>();
        return services;
    }
}
