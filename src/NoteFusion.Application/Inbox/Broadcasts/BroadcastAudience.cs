using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Inbox.Broadcasts;

/// <summary>Who "Send to everyone" would reach now, and who is left out and why.</summary>
/// <param name="UserIds">The accounts, newest seen first (the queue's order).</param>
/// <param name="OptedOut">Turned email from us off (the founder notes' <c>EmailOptOut</c>).</param>
/// <param name="Team">Admins and the team's own accounts, left out unless asked for.</param>
public sealed record BroadcastAudienceReading(IReadOnlyList<Guid> UserIds, int OptedOut, int Team);

/// <summary>
/// The audience of "Send to everyone", read the same way for the console's count and for the queue Send makes: every
/// active account with a verified address that is not closed, less anyone who turned email from us off and, unless the
/// admin ticks them in, the admins and the team's own accounts (<c>IsInternal</c>). The worker checks each person again
/// at their turn.
/// </summary>
public static class BroadcastAudience
{
    public static async Task<BroadcastAudienceReading> ReadAsync(IApplicationDbContext db, bool includeTeam, CancellationToken ct)
    {
        var users = await db.Users.AsNoTracking()
            .Where(u => u.IsActive && u.EmailVerified && u.ClosedAtUtc == null)
            .Select(u => new { u.Id, Team = u.Role == UserRole.Admin || u.IsInternal, Seen = u.LastSeenAtUtc ?? u.LastLoginAt })
            .ToListAsync(ct);
        var optedOut = (await db.EmailOptOuts.Select(o => o.UserId).ToListAsync(ct)).ToHashSet();

        int outCount = 0, team = 0;
        var chosen = new List<(Guid Id, DateTime? Seen)>();
        foreach (var u in users)
        {
            if (optedOut.Contains(u.Id))
            {
                outCount++;
                continue;
            }
            if (u.Team && !includeTeam)
            {
                team++;
                continue;
            }
            chosen.Add((u.Id, u.Seen));
        }

        return new BroadcastAudienceReading(
            chosen.OrderByDescending(c => c.Seen ?? DateTime.MinValue).Select(c => c.Id).ToList(), outCount, team);
    }
}
