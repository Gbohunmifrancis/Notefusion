using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Music;
using NoteFusion.Core.Entities;
using NoteFusion.Infrastructure.Common;

namespace NoteFusion.Infrastructure.Music;

/// <summary>What one run of the music worker did.</summary>
public sealed record MusicRun(int Ran, int Moved, bool Waiting);

/// <summary>
/// What the music worker does, apart from its loop so a test can drive it: run the songs' and grooves' due steps
/// (<see cref="MusicSteps"/>), at most <see cref="MusicSettings.AtOnce"/> at once and one step a row a run.
/// </summary>
public static class MusicWork
{
    /// <summary>While steps run, how often to look for a row asked for meanwhile.</summary>
    public static readonly TimeSpan LookEvery = TimeSpan.FromSeconds(2);

    private enum Kind { Song, Groove }

    /// <summary>
    /// How long the host waits for running work on a stop: past ElevenLabs' 180 s answer (<c>OutboundResilience.ElevenLabs</c>)
    /// with room to store the song and save its row. The Api raises the host's <c>HostOptions.ShutdownTimeout</c> to this
    /// when the host's own is shorter.
    /// </summary>
    public static readonly TimeSpan ShutdownTimeout = TimeSpan.FromMinutes(4);

    /// <summary>
    /// Runs the due steps, each in its own scope, until none runs and none is due: songs to plan, compose or send to be read, and
    /// grooves, oldest first. A compose (a Queued or Planned song, a groove) is taken only while the maker is set up; nothing at all
    /// while music is off. A step that throws or runs past <paramref name="stepDeadline"/> is abandoned
    /// (<see cref="MusicSteps.AbandonSongAsync"/>): a compose is never sent again, and a song is not taken again before its wait.
    /// </summary>
    /// <remarks>
    /// <paramref name="ct"/> (the host stopping) stops new rows being taken, never a step already running: a compose is paid
    /// for, and cutting it off would throw its song away. A running step ends on its own deadline, and the host waits for it
    /// (<see cref="ShutdownTimeout"/>), so a deploy lets a compose on the wire land.
    /// </remarks>
    public static async Task<MusicRun> RunDueAsync(
        IServiceScopeFactory scopes, MusicSettings settings, CancellationToken ct, TimeSpan? stepDeadline = null)
    {
        if (!settings.Enabled || settings.AtOnce <= 0)
            return new MusicRun(0, 0, false);
        var deadline = stepDeadline ?? MusicSteps.StepDeadline;
        var running = new List<Task<MusicStepOutcome>>();
        var tried = new List<Guid>();
        int ran = 0, moved = 0;
        var waiting = false;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                foreach (var done in running.Where(t => t.IsCompleted).ToList())
                {
                    running.Remove(done);
                    var outcome = await done;
                    moved += outcome is MusicStepOutcome.Moved or MusicStepOutcome.Ended ? 1 : 0;
                    waiting |= outcome == MusicStepOutcome.Waiting;
                }
                if (running.Count < settings.AtOnce)
                {
                    foreach (var (kind, id) in await DueAsync(scopes, settings.AtOnce - running.Count, tried, ct))
                    {
                        tried.Add(id);
                        running.Add(Task.Run(() => RunOneAsync(scopes, kind, id, deadline), CancellationToken.None));
                        ran++;
                    }
                }
                if (running.Count == 0)
                    break;
                await Task.WhenAny(Task.WhenAny(running), Task.Delay(LookEvery, ct));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Stopping: nothing new is taken; the steps already running are waited for below.
        }
        finally
        {
            await Task.WhenAll(running);
        }
        return new MusicRun(ran, moved, waiting);
    }

    /// <summary>Up to <paramref name="places"/> unclaimed rows at a step, oldest first, none of <paramref name="tried"/>.</summary>
    private static async Task<List<(Kind Kind, Guid Id)>> DueAsync(
        IServiceScopeFactory scopes, int places, List<Guid> tried, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        var composing = scope.ServiceProvider.GetRequiredService<IMusicGenerator>().Ready;
        var now = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>().UtcNow;

        var songs = await db.MusicSongs.AsNoTracking()
            .Where(s => s.ClaimedAtUtc == null && !tried.Contains(s.Id) && (s.RetryAtUtc == null || s.RetryAtUtc <= now)
                        && (s.Status == MusicStatus.Composed
                            || (composing && (s.Status == MusicStatus.Queued || s.Status == MusicStatus.Planned))))
            .OrderBy(s => s.CreatedAtUtc)
            .Select(s => new { s.Id, s.CreatedAtUtc })
            .Take(places)
            .ToListAsync(ct);
        var grooves = composing
            ? await db.MusicGrooves.AsNoTracking()
                .Where(g => g.ClaimedAtUtc == null && g.Status == MusicStatus.Queued && !tried.Contains(g.Id))
                .OrderBy(g => g.CreatedAtUtc)
                .Select(g => new { g.Id, g.CreatedAtUtc })
                .Take(places)
                .ToListAsync(ct)
            : [];
        return songs.Select(s => (Kind.Song, s.Id, s.CreatedAtUtc))
            .Concat(grooves.Select(g => (Kind.Groove, g.Id, g.CreatedAtUtc)))
            .OrderBy(r => r.CreatedAtUtc)
            .Take(places)
            .Select(r => (r.Item1, r.Id))
            .ToList();
    }

    /// <summary>One step in a scope of its own, stopped at <paramref name="deadline"/>. Never throws.</summary>
    private static async Task<MusicStepOutcome> RunOneAsync(
        IServiceScopeFactory scopes, Kind kind, Guid id, TimeSpan deadline)
    {
        // Its own deadline only, never the host's stopping: a stop lets a paid compose finish rather than throw it away.
        using var timeout = new CancellationTokenSource(deadline);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var steps = scope.ServiceProvider.GetRequiredService<MusicSteps>();
            return kind == Kind.Song
                ? await steps.RunSongStepAsync(id, timeout.Token)
                : await steps.RunGrooveStepAsync(id, timeout.Token);
        }
        catch (Exception ex)
        {
            var logger = Logger(scopes);
            if (ex is OperationCanceledException && timeout.IsCancellationRequested)
                logger.LogWarning("Music {Kind} {Id}: its step ran past its {Deadline} deadline", kind, id, deadline);
            else if (ex is DbUpdateConcurrencyException)
                logger.LogWarning("Music {Kind} {Id}: the row was changed while its step ran", kind, id);
            else
                logger.LogError(ex, "Music {Kind} {Id}: its step stopped on an error", kind, id);
            await AbandonAsync(scopes, kind, id);
            return MusicStepOutcome.Ended;
        }
    }

    /// <summary>The abandoned step's row, dealt with as a stale claim is (<see cref="MusicSteps.AbandonSongAsync"/>).</summary>
    private static async Task AbandonAsync(IServiceScopeFactory scopes, Kind kind, Guid id)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var steps = scope.ServiceProvider.GetRequiredService<MusicSteps>();
            if (kind == Kind.Song)
                await steps.AbandonSongAsync(id, CancellationToken.None);
            else
                await steps.AbandonGrooveAsync(id, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Left claimed: the sweep deals with it once the claim is stale.
            Logger(scopes).LogError("Music {Kind} {Id} could not be abandoned ({Error}); the sweep will", kind, id, ex.GetType().Name);
        }
    }

    private static ILogger Logger(IServiceScopeFactory scopes)
    {
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger(typeof(MusicWork).FullName!) ?? NullLogger.Instance;
    }
}

/// <summary>
/// The music worker. While music is on, woken as a song or groove is asked for (<see cref="Work.Music"/>) and every 30 seconds
/// besides, it runs the due steps (<see cref="MusicWork.RunDueAsync"/>), at once again while rows move and nothing waits on a
/// busy maker. Whether music is on or off, every <see cref="SweepEvery"/> it deals with stale claims and rows that waited too long
/// and follows songs being read (<see cref="MusicSteps.SweepAsync"/>).
/// </summary>
internal sealed class MusicWorker : BackgroundService
{
    public const string StepsHeartbeat = "MusicSteps";
    public const string SweepHeartbeat = "MusicSweep";
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan SweepEvery = TimeSpan.FromMinutes(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly MusicSettings _settings;
    private readonly ILogger<MusicWorker> _logger;
    private readonly IWorkerHeartbeatTracker? _heartbeats;
    private readonly WorkSignals? _signals;

    public MusicWorker(
        IServiceScopeFactory scopes, MusicSettings settings, ILogger<MusicWorker> logger,
        IWorkerHeartbeatTracker? heartbeats = null, WorkSignals? signals = null)
    {
        _scopes = scopes;
        _settings = settings;
        _logger = logger;
        _heartbeats = heartbeats;
        _signals = signals;
    }

    /// <summary>How long after start the first run waits.</summary>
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
        var loops = new List<Task> { SweepAsync(stoppingToken) };
        if (_settings.Enabled)
            loops.Add(StepsAsync(stoppingToken));
        await Task.WhenAll(loops);
    }

    private async Task StepsAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var sw = Stopwatch.StartNew();
            var again = false;
            try
            {
                var run = await MusicWork.RunDueAsync(_scopes, _settings, ct);
                _heartbeats?.RecordHeartbeat(StepsHeartbeat, sw.ElapsedMilliseconds, "Healthy", $"Ran {run.Ran} steps");
                again = run.Moved > 0 && !run.Waiting;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _heartbeats?.RecordHeartbeat(StepsHeartbeat, sw.ElapsedMilliseconds, "Failed", ex.GetType().Name);
                _logger.LogError(ex, "Music worker: a run failed.");
            }

            if (again)
                continue;
            try
            {
                await WorkSignals.Between(_signals, Work.Music, Every, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                await using var scope = _scopes.CreateAsyncScope();
                var changed = await scope.ServiceProvider.GetRequiredService<MusicSteps>().SweepAsync(ct);
                if (changed > 0)
                    _logger.LogInformation("Music sweep changed {Count} rows.", changed);
                _heartbeats?.RecordHeartbeat(SweepHeartbeat, sw.ElapsedMilliseconds, "Healthy", $"Changed {changed} rows");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _heartbeats?.RecordHeartbeat(SweepHeartbeat, sw.ElapsedMilliseconds, "Failed", ex.GetType().Name);
                _logger.LogError(ex, "Music sweep failed.");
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
