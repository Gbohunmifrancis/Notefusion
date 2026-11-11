using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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

    /// <summary>A turn running this long has stalled (a process stopped mid-turn, or a call that never came back).</summary>
    public static readonly TimeSpan StalledAfter = TimeSpan.FromMinutes(10);

    /// <summary>A turn still queued this long never ran (the worker off or failing): it is released so its credits come back.</summary>
    public static readonly TimeSpan NeverRanAfter = TimeSpan.FromHours(1);

    /// <summary>While any turn runs, how often to look for one queued meanwhile, so no account waits behind another's long turn.</summary>
    public static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(2);

    private const int SweepBatch = 200;

    /// <summary>
    /// Runs every turn that is due, each in its own scope, until none runs and none is due: for each account with no turn
    /// running, its oldest queued one, at most <see cref="MaxAtOnce"/> at once. As a turn ends its account's next one (and any
    /// other waiting) is taken; while turns run, a turn queued meanwhile is looked for every <see cref="LookEvery"/>. A turn
    /// that throws is failed and charged nothing, and the others go on. Nothing while Notes is off. Returns the turns run.
    /// </summary>
    public static async Task<int> RunDueAsync(IServiceScopeFactory scopes, AssistantSettings s, IDateTimeProvider clock, CancellationToken ct)
    {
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
                        running.Add(Task.Run(() => RunOneAsync(scopes, clock, turnId, ct), CancellationToken.None));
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
    /// Fails, charging nothing, turns running longer than <see cref="StalledAfter"/> and turns queued longer than
    /// <see cref="NeverRanAfter"/> (<see cref="AssistantErrors.Stalled"/>), then deletes the pages of turns older than
    /// <see cref="AssistantSettings.UploadDays"/> and forgets them. Returns the turns it changed.
    /// </summary>
    public static async Task<int> SweepAsync(
        IApplicationDbContext db, IAssistantUploads uploads, AssistantSettings s, IDateTimeProvider clock, CancellationToken ct)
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
        var released = 0;
        foreach (var turn in stuck)
        {
            turn.Fail(AssistantErrors.Stalled.Code, now);
            try
            {
                await db.SaveChangesAsync(ct);
                released++;
            }
            catch (DbUpdateConcurrencyException ex)
            {
                // Answered, claimed or deleted as we looked: left as it now is.
                foreach (var entry in ex.Entries)
                    entry.State = EntityState.Detached;
            }
        }

        // Only settled turns: a page is never taken from under a turn still to read it.
        var cutoff = now.AddDays(-s.UploadDays);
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
            await uploads.DeleteAsync(old.Select(t => t.PageUploadKey!).ToList(), ct);
            foreach (var turn in old)
                turn.ForgetPage();
            await db.SaveChangesAsync(ct);
            forgotten += old.Count;
            if (old.Count < SweepBatch)
                break;
        }
        return released + forgotten;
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

    /// <summary>Runs one claimed turn in a scope of its own; anything it throws fails the turn, charging nothing. Never throws.</summary>
    private static async Task RunOneAsync(IServiceScopeFactory scopes, IDateTimeProvider clock, Guid turnId, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AssistantTurnRunner>().RunAsync(turnId, ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The sweep failed the turn, or its conversation was deleted, while it ran: the late answer is dropped.
            Logger(scopes).LogWarning("Notes turn {TurnId} was closed while it ran; its late answer was dropped.", turnId);
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException && ct.IsCancellationRequested)
                Logger(scopes).LogInformation("Notes turn {TurnId} was stopped by shutdown; it is failed and charged nothing.", turnId);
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
/// Notes' turn worker: woken as a turn is queued (<see cref="Work.AssistantTurns"/>), and every 30 seconds besides, it runs the
/// turns that are due (<see cref="AssistantWork.RunDueAsync"/>); every hour it sweeps (<see cref="AssistantWork.SweepAsync"/>).
/// Nothing at all while Notes is off.
/// </summary>
internal sealed class AssistantTurnWorker : BackgroundService
{
    public const string HeartbeatName = "AssistantTurns";
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan SweepEvery = TimeSpan.FromHours(1);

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

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Enabled)
            return;
        try
        {
            await Task.Delay(FirstRunDelay, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        // Two loops: a busy spell of turns never holds up the sweep that releases a stalled one.
        await Task.WhenAll(TurnsAsync(stoppingToken), SweepsAsync(stoppingToken));
    }

    private async Task TurnsAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var ran = await AssistantWork.RunDueAsync(_scopes, _settings, _clock, ct);
                _heartbeats?.RecordHeartbeat(HeartbeatName, sw.ElapsedMilliseconds, "Healthy", $"Ran {ran} turns");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _heartbeats?.RecordHeartbeat(HeartbeatName, sw.ElapsedMilliseconds, "Failed", ex.Message);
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

    private async Task SweepsAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var swept = await AssistantWork.SweepAsync(
                    scope.ServiceProvider.GetRequiredService<IApplicationDbContext>(),
                    scope.ServiceProvider.GetRequiredService<IAssistantUploads>(), _settings, _clock, ct);
                if (swept > 0)
                    _logger.LogInformation("Notes sweep: {Count} stalled turns released or week-old pages deleted.", swept);
                _heartbeats?.RecordHeartbeat(HeartbeatName, sw.ElapsedMilliseconds, "Healthy", $"Swept {swept} turns");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _heartbeats?.RecordHeartbeat(HeartbeatName, sw.ElapsedMilliseconds, "Failed", ex.Message);
                _logger.LogError(ex, "Notes sweep failed.");
            }

            try
            {
                await Task.Delay(SweepEvery, ct);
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
    /// <see cref="OutboundResilience.Wikimedia"/>, the page store (R2 beside the backings when it is set up, else one that keeps
    /// nothing), and the turn worker.
    /// </summary>
    public static IServiceCollection AddAssistant(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton(AssistantSettingsResolver.Resolve(configuration));
        services.AddScoped<SheetTools>();
        services.AddScoped<FixTools>();
        services.AddSingleton(_ => HymnCatalogue.Load());
        services.AddHttpClient<IReference, WikimediaReference>().AddOutboundResilience(OutboundResilience.Wikimedia);
        services.AddScoped<AssistantTools>();
        services.AddScoped<AssistantTurnRunner>();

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
