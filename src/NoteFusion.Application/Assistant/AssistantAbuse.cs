using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Assistant;

/// <summary>
/// Where one account stands with Notes' misuse rules: <paramref name="Blocked"/> by an admin (with the admin's
/// <paramref name="Reason"/>), or <paramref name="Paused"/> until <paramref name="PausedUntilUtc"/> because Claude declined
/// <see cref="AssistantSettings.DeclinedPausesAt"/> of its requests in 24 hours (<paramref name="DeclinedToday"/>, counted since
/// an admin last cleared its pause), and the messages it has sent this UTC day, whatever came of them.
/// </summary>
public sealed record AssistantRestrictionState(
    bool Blocked, bool Paused, DateTime? PausedUntilUtc, int DeclinedToday, int MessagesToday, string? Reason);

/// <summary>
/// Notes' misuse rules, read off the turn rows and the account's <see cref="AssistantRestriction"/> as the credits are read
/// (<see cref="AssistantCredits"/>), never kept in a counter. A declined request is a turn failed with
/// <see cref="AssistantTurn.DeclinedCode"/>; a turn that failed for any other reason is not one. An admin is never paused.
/// </summary>
public static class AssistantAbuse
{
    /// <summary>How long a declined request counts towards the pause.</summary>
    public static readonly TimeSpan PauseWindow = TimeSpan.FromHours(24);

    public static async Task<AssistantRestrictionState> StateAsync(
        IApplicationDbContext db, Guid userId, AssistantSettings settings, DateTime now, CancellationToken ct)
    {
        var restriction = await db.AssistantRestrictions.AsNoTracking().FirstOrDefaultAsync(r => r.UserId == userId, ct);
        var since = CountsAfter(restriction, now);
        var declined = await db.AssistantTurns.AsNoTracking()
            .Where(t => t.UserId == userId && t.ErrorCode == AssistantTurn.DeclinedCode && t.CreatedAtUtc > since && t.CreatedAtUtc <= now)
            .Select(t => t.CreatedAtUtc)
            .ToListAsync(ct);
        var day = now.Date;
        var messages = await db.AssistantTurns.CountAsync(
            t => t.UserId == userId && t.CreatedAtUtc >= day && t.CreatedAtUtc < day.AddDays(1), ct);
        var admin = await db.Users.AnyAsync(u => u.Id == userId && u.Role == UserRole.Admin && u.IsActive, ct);

        var blocked = restriction?.Blocked == true;
        var until = admin ? null : PausedUntil(declined, settings);
        return new AssistantRestrictionState(
            blocked, until is not null, until, declined.Count, messages, blocked ? restriction!.Reason : null);
    }

    /// <summary>
    /// The moment after which a declined request counts: 24 hours before <paramref name="now"/>, or the admin's last clear of
    /// the pause when that is later.
    /// </summary>
    public static DateTime CountsAfter(AssistantRestriction? restriction, DateTime now)
    {
        var window = now - PauseWindow;
        return restriction?.ClearedDeclinesAtUtc is { } cleared && cleared > window ? cleared : window;
    }

    /// <summary>
    /// Until when the requests declined at <paramref name="declinedAt"/> (each one that still counts) pause the account: the
    /// moment all but <see cref="AssistantSettings.DeclinedPausesAt"/> − 1 of them are a day old. Null when they do not pause
    /// it, or the pause is off.
    /// </summary>
    public static DateTime? PausedUntil(IEnumerable<DateTime> declinedAt, AssistantSettings settings)
    {
        if (settings.DeclinedPausesAt <= 0)
            return null;
        var times = declinedAt.Order().ToList();
        return times.Count < settings.DeclinedPausesAt ? null : times[^settings.DeclinedPausesAt] + PauseWindow;
    }
}
