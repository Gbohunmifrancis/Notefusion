using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Practice;
using NoteFusion.Core.Entities;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.LiveSolfa;

/// <summary>
/// Live Tonic Solfa's meter (Pro, the web app's live view, <c>assets/live-solfa-view.js</c>): the singing is read in the
/// member's browser, and the server decides how long it may run. A session runs at most <see cref="SessionSeconds"/>, a
/// member <see cref="DailySeconds"/> a local day (their stored time zone, else the one the client sends, else Lagos), and
/// the client beats every <see cref="BeatSeconds"/> and stops when a beat says so or goes unanswered.
/// </summary>
public static class LiveSolfaRules
{
    public const int SessionSeconds = 180;
    public const int DailySeconds = 30 * 60;
    public const int BeatSeconds = 15;

    /// <summary>The seconds a new session is given: a session's length, or what is left of the day when that is less.</summary>
    public static int AllowedFor(int secondsLeftToday) => Math.Max(0, Math.Min(SessionSeconds, secondsLeftToday));
}

/// <summary>What the live view shows before it starts: whether this account may use it and what is left of today.</summary>
public sealed record LiveSolfaDto(bool Pro, int SessionSeconds, int DailySeconds, int SecondsLeftToday, DateTime ResetsAtUtc, int BeatSeconds);

public sealed record LiveSolfaSessionDto(Guid Id, int AllowedSeconds, int SecondsLeftToday, int BeatSeconds);

/// <param name="Go">Keep listening. False: stop now, for <paramref name="Stopped"/>.</param>
/// <param name="Stopped">"session" (its minutes are up), "day" (the day's are), "ended" (stopped, or another session took over) or "pro" (Pro ended).</param>
public sealed record LiveSolfaBeatDto(bool Go, int SecondsLeft, int SecondsLeftToday, string? Stopped);

internal static class LiveSolfaMeter
{
    public static async Task<(DateOnly Day, DateTime ResetsAtUtc)> TodayAsync(
        IApplicationDbContext db, IClientTimeZone clientZone, Guid userId, DateTime utcNow, CancellationToken ct)
    {
        var stored = await db.Users.Where(u => u.Id == userId).Select(u => u.TimeZone).FirstOrDefaultAsync(ct);
        var zone = PracticeTime.Resolve(stored ?? clientZone.Current);
        var day = PracticeTime.LocalDate(utcNow, zone);
        return (day, PracticeTime.NextMidnightUtc(day, zone));
    }

    public static async Task<int> UsedAsync(IApplicationDbContext db, Guid userId, DateOnly day, CancellationToken ct)
        => await db.LiveSolfaSessions.Where(s => s.UserId == userId && s.LocalDate == day).SumAsync(s => s.Seconds, ct);
}

// ---------------------------------------------------------------- GET api/live-solfa

public sealed record GetLiveSolfaQuery : IRequest<Result<LiveSolfaDto>>;

public sealed class GetLiveSolfaQueryHandler(IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, IClientTimeZone zone)
    : IRequestHandler<GetLiveSolfaQuery, Result<LiveSolfaDto>>
{
    public async Task<Result<LiveSolfaDto>> Handle(GetLiveSolfaQuery request, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
            return UserErrors.NotFound;
        var now = clock.UtcNow;
        var pro = await ProStatus.IsProAsync(db, clock, userId, ct);
        var (day, resets) = await LiveSolfaMeter.TodayAsync(db, zone, userId, now, ct);
        var left = Math.Max(0, LiveSolfaRules.DailySeconds - await LiveSolfaMeter.UsedAsync(db, userId, day, ct));
        return new LiveSolfaDto(pro, LiveSolfaRules.SessionSeconds, LiveSolfaRules.DailySeconds, left, resets, LiveSolfaRules.BeatSeconds);
    }
}

// ---------------------------------------------------------------- POST api/live-solfa/sessions

public sealed record StartLiveSolfaCommand : IRequest<Result<LiveSolfaSessionDto>>;

public sealed class StartLiveSolfaCommandHandler(IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock, IClientTimeZone zone)
    : IRequestHandler<StartLiveSolfaCommand, Result<LiveSolfaSessionDto>>
{
    public async Task<Result<LiveSolfaSessionDto>> Handle(StartLiveSolfaCommand request, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
            return UserErrors.NotFound;
        if (!await ProStatus.IsProAsync(db, clock, userId, ct))
            return LiveSolfaErrors.ProOnly;

        var now = clock.UtcNow;
        // One at a time: a session still running (another tab, a page closed without its last beat) ends here, counted
        // to its latest beat, before the day's use is read.
        var running = await db.LiveSolfaSessions.Where(s => s.UserId == userId && s.EndedAtUtc == null).ToListAsync(ct);
        foreach (var s in running)
            s.End(s.LastBeatAtUtc);
        if (running.Count > 0)
            await db.SaveChangesAsync(ct);

        var (day, _) = await LiveSolfaMeter.TodayAsync(db, zone, userId, now, ct);
        var left = Math.Max(0, LiveSolfaRules.DailySeconds - await LiveSolfaMeter.UsedAsync(db, userId, day, ct));
        var allowed = LiveSolfaRules.AllowedFor(left);
        if (allowed <= 0)
            return LiveSolfaErrors.DayUsed;

        var session = LiveSolfaSession.Start(userId, day, allowed, now);
        db.LiveSolfaSessions.Add(session);
        await db.SaveChangesAsync(ct);
        return new LiveSolfaSessionDto(session.Id, allowed, left, LiveSolfaRules.BeatSeconds);
    }
}

// ---------------------------------------------------------------- POST api/live-solfa/sessions/{id}/beat | /end

/// <param name="End">The member stopped: count to now and end it.</param>
public sealed record BeatLiveSolfaCommand(Guid SessionId, bool End = false) : IRequest<Result<LiveSolfaBeatDto>>;

public sealed class BeatLiveSolfaCommandHandler(IApplicationDbContext db, ICurrentUser currentUser, IDateTimeProvider clock)
    : IRequestHandler<BeatLiveSolfaCommand, Result<LiveSolfaBeatDto>>
{
    public async Task<Result<LiveSolfaBeatDto>> Handle(BeatLiveSolfaCommand request, CancellationToken ct)
    {
        if (currentUser.UserId is not { } userId)
            return UserErrors.NotFound;
        var session = await db.LiveSolfaSessions.FirstOrDefaultAsync(s => s.Id == request.SessionId && s.UserId == userId, ct);
        if (session is null)
            return LiveSolfaErrors.NotFound;

        var now = clock.UtcNow;
        var wasRunning = session.Running;
        string? stopped = null;
        if (request.End)
        {
            session.End(now);
            stopped = "ended";
        }
        else if (!wasRunning)
            stopped = session.RunOut ? "session" : "ended";
        else if (!await ProStatus.IsProAsync(db, clock, userId, ct))
        {
            session.End(now);
            stopped = "pro";
        }
        else
        {
            session.Beat(now);
            if (session.RunOut)
                stopped = "session";
        }
        if (wasRunning)
            await db.SaveChangesAsync(ct);

        var used = await LiveSolfaMeter.UsedAsync(db, userId, session.LocalDate, ct);
        var leftToday = Math.Max(0, LiveSolfaRules.DailySeconds - used);
        // A session cut short by the day's end, not its own: said as the day, so the view says when they come back.
        if (stopped == "session" && session.AllowedSeconds < LiveSolfaRules.SessionSeconds && leftToday == 0)
            stopped = "day";
        return new LiveSolfaBeatDto(stopped is null, Math.Max(0, session.AllowedSeconds - session.Seconds), leftToday, stopped);
    }
}
