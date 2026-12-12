using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.Services;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Admin.Attention;

/// <summary>Something down, as the bell and System Health's badge say it: never a line for "all is well".</summary>
public sealed record HealthProblemDto(string Key, string Title, string Detail);

/// <summary>
/// What is down right now, for the console's bell: the transcriber not answering (two looks in a row, so one dropped ping
/// is not an outage), YouTube turning its sign-in cookies down (<see cref="ITranscriptionApi.GetLinkHealthAsync"/>),
/// payments waiting to be applied past <see cref="WebhookBacklog"/>, the backups down, and a background
/// worker whose last run failed within <see cref="FailedRunFor"/>. Read at most once per <see cref="Fresh"/> for every
/// console (<see cref="AdminHealthMemory"/>), so the 2-minute badge reads do not each ping the worker.
/// </summary>
public static class AdminHealthProblems
{
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(60);

    /// <summary>System Health calls a backlog this old degraded: a customer who paid is waiting for Pro.</summary>
    public static readonly TimeSpan WebhookBacklog = TimeSpan.FromMinutes(5);

    /// <summary>A worker's failed run counts this long; workers that run daily say so until the next run.</summary>
    public static readonly TimeSpan FailedRunFor = TimeSpan.FromHours(2);

    public static async Task<IReadOnlyList<HealthProblemDto>> ReadAsync(
        IApplicationDbContext db,
        ITranscriptionApi? transcriber,
        IWorkerHeartbeatTracker? heartbeats,
        AdminHealthMemory memory,
        DateTime now,
        CancellationToken ct)
    {
        if (memory.Read(now) is { } kept)
            return kept;

        var problems = new List<HealthProblemDto>();

        if (transcriber is not null)
        {
            var ping = await transcriber.PingAsync(ct);
            if (memory.Worker(ping.IsSuccess, now) is { } since)
                problems.Add(new HealthProblemDto("transcriber", "The transcriber isn't answering",
                    $"Since {since:HH:mm} UTC: transcriptions wait until it's back. {(ping.IsFailure ? ping.Error.Message : "")}".Trim()));

            if (ping.IsSuccess && await transcriber.GetLinkHealthAsync(ct) is { IsSuccess: true, Value.Rejected: true } links)
                problems.Add(YouTubeCookies(links.Value));
        }

        var cutoff = now - WebhookBacklog;
        var waiting = await db.WebhookEvents.AsNoTracking()
            .CountAsync(e => e.Status == WebhookStatus.Received && e.ReceivedAtUtc < cutoff
                && !NoteFusion.Core.Entities.Billing.WebhookEvent.EndedUnpaid.Contains(e.EventType), ct);
        if (waiting > 0)
            problems.Add(new HealthProblemDto("webhook-backlog", "Payments aren't being applied",
                $"{waiting} payment notice{(waiting == 1 ? "" : "s")} waiting over {WebhookBacklog.TotalMinutes:0} minutes: whoever paid has no Pro yet."));

        var backups = await BackupHealth.ReadAsync(db, now, ct);
        if (backups.Status.Status == BackupHealth.Down)
            problems.Add(new HealthProblemDto("backups", "Backups are failing",
                backups.Problems.FirstOrDefault()?.Message ?? backups.Status.Summary));

        foreach (var beat in heartbeats?.GetAll() ?? [])
        {
            if (beat.Status == "Failed" && now - beat.LastRunUtc < FailedRunFor)
                problems.Add(new HealthProblemDto($"worker-{beat.WorkerName}", $"{beat.WorkerName} failed its last run",
                    beat.Detail is { Length: > 0 } d ? (d.Length > 160 ? d[..160] + "…" : d) : "See System Health."));
        }

        memory.Keep(problems, now);
        return problems;
    }

    /// <summary>YouTube turned the worker's sign-in cookies down: the songs it refuses a data-centre address now fail.</summary>
    public static HealthProblemDto YouTubeCookies(LinkHealth links)
        => new("youtube-cookies", "YouTube links are failing", YouTubeCookiesDetail(links));

    public static string YouTubeCookiesDetail(LinkHealth links)
        => $"YouTube rejected the sign-in cookies{(links.SinceUtc is { } at ? $" ({at:d MMM HH:mm} UTC)" : "")}: many linked songs "
           + "fail until fresh ones are in the YTDLP_COOKIES secret and the API is redeployed.";
}

/// <summary>The last health reading and when the transcriber began failing, shared by every console (one API instance).</summary>
public sealed class AdminHealthMemory
{
    private readonly object _gate = new();
    private DateTime _at = DateTime.MinValue;
    private IReadOnlyList<HealthProblemDto> _problems = [];
    private DateTime? _workerFailingSince;
    private int _workerFailures;

    public IReadOnlyList<HealthProblemDto>? Read(DateTime now)
    {
        lock (_gate)
            return now - _at < AdminHealthProblems.Fresh ? _problems : null;
    }

    public void Keep(IReadOnlyList<HealthProblemDto> problems, DateTime now)
    {
        lock (_gate)
        {
            _problems = problems;
            _at = now;
        }
    }

    /// <summary>When the transcriber began failing, once it has failed two looks in a row; null while it answers.</summary>
    public DateTime? Worker(bool answered, DateTime now)
    {
        lock (_gate)
        {
            if (answered)
            {
                _workerFailingSince = null;
                _workerFailures = 0;
                return null;
            }
            _workerFailingSince ??= now;
            _workerFailures++;
            return _workerFailures >= 2 ? _workerFailingSince : null;
        }
    }
}
