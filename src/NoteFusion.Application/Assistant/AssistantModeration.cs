using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Assistant;

// The console's hand on Notes (AdminAssistantController, api/admin/assistant): who needs a look, the words of only the requests
// Claude declined, and an account's Notes switched off, back on, or its pause cleared. Admins only, whatever Notes' own switches
// say; reading the words and every change want the console's fresh unlock and are written to the audit log. An account the
// database does not hold is USER_NOT_FOUND on every route.

/// <summary>
/// An account on the console's Notes list: what Claude declined of its requests in the last 24 hours and 30 days and the newest
/// of them, whether it is paused now (and until when) or blocked, with the admin's reason. Names and counts only, never words.
/// </summary>
public sealed record AssistantFlagDto(
    Guid UserId, string Name, string Email, int Declined24h, int Declined30d, DateTime? LastDeclinedAtUtc,
    bool Paused, DateTime? PausedUntilUtc, bool Blocked, string? Reason);

/// <summary>
/// One request Claude declined: when, what was asked, and when its conversation was started (which tells requests of one
/// conversation together; never its title, which is the words of a question that was answered). <c>Removed</c> when its owner
/// deleted the conversation: the words are gone, and none are shown.
/// </summary>
public sealed record AssistantDeclinedDto(Guid TurnId, DateTime AtUtc, DateTime ConversationStartedAtUtc, string? Text, bool Removed);

/// <summary>The numbers and rules the console's Notes routes share.</summary>
public static class AssistantModeration
{
    /// <summary>How far back the list and the declined requests reach.</summary>
    public static readonly TimeSpan Lookback = TimeSpan.FromDays(30);

    /// <summary>The newest declined requests an admin reads at once.</summary>
    public const int DeclinedShown = 50;

    public static readonly Error ReasonRequired = Error.Validation(
        AssistantErrors.ValidationCode, $"Say why, in at most {AssistantRestriction.ReasonMaxLength} characters.");

    /// <summary>The account's restriction row, made (and added to the context) when it has none yet.</summary>
    public static async Task<AssistantRestriction> RowAsync(IApplicationDbContext db, Guid userId, CancellationToken ct)
    {
        var row = await db.AssistantRestrictions.FirstOrDefaultAsync(r => r.UserId == userId, ct);
        if (row is not null)
            return row;
        row = AssistantRestriction.For(userId);
        db.AssistantRestrictions.Add(row);
        return row;
    }
}

// ── Who needs a look ─────────────────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// Every account with a request Claude declined in the last 30 days, or a restriction row (blocked, or a pause an admin
/// cleared): the paused first, then the blocked, then by the newest declined request.
/// </summary>
public sealed record GetAssistantFlagsQuery : IRequest<Result<IReadOnlyList<AssistantFlagDto>>>;

public sealed class GetAssistantFlagsQueryHandler(IApplicationDbContext db, IDateTimeProvider clock, AssistantSettings settings)
    : IRequestHandler<GetAssistantFlagsQuery, Result<IReadOnlyList<AssistantFlagDto>>>
{
    public async Task<Result<IReadOnlyList<AssistantFlagDto>>> Handle(GetAssistantFlagsQuery request, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var monthAgo = now - AssistantModeration.Lookback;
        var dayAgo = now - AssistantAbuse.PauseWindow;
        var declined = await db.AssistantTurns.AsNoTracking()
            // Failed first, so the (Status, CreatedAtUtc) index serves it: a declined turn is always a failed one.
            .Where(t => t.Status == AssistantTurnStatus.Failed && t.ErrorCode == AssistantTurn.DeclinedCode
                        && t.CreatedAtUtc > monthAgo && t.CreatedAtUtc <= now)
            .Select(t => new { t.UserId, t.CreatedAtUtc })
            .ToListAsync(ct);
        var restrictions = await db.AssistantRestrictions.AsNoTracking().ToDictionaryAsync(r => r.UserId, ct);
        var ids = declined.Select(d => d.UserId).Concat(restrictions.Keys).Distinct().ToList();
        var users = await db.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.FullName, u.Email, Admin = u.Role == UserRole.Admin && u.IsActive })
            .ToListAsync(ct);

        var byUser = declined.ToLookup(d => d.UserId, d => d.CreatedAtUtc);
        return users
            .Select(u =>
            {
                restrictions.TryGetValue(u.Id, out var restriction);
                var times = byUser[u.Id].ToList();
                var after = AssistantAbuse.CountsAfter(restriction, now);
                // As the send reads it: only what counts since a clear, and never an admin.
                var until = u.Admin ? null : AssistantAbuse.PausedUntil(times.Where(t => t > after), settings);
                var blocked = restriction?.Blocked == true;
                return new AssistantFlagDto(
                    u.Id, u.FullName, u.Email, times.Count(t => t > dayAgo), times.Count, times.Count == 0 ? null : times.Max(),
                    until is not null, until, blocked, blocked ? restriction!.Reason : null);
            })
            .OrderByDescending(f => f.Paused)
            .ThenByDescending(f => f.Blocked)
            .ThenByDescending(f => f.LastDeclinedAtUtc)
            .ToList();
    }
}

/// <summary>
/// The words of the requests Claude declined from one account in the last 30 days, newest first, at most
/// <see cref="AssistantModeration.DeclinedShown"/>: nothing else of any conversation, and never an answer. A request whose
/// conversation its owner deleted shows as removed. Each read is written to the audit log.
/// </summary>
public sealed record GetAssistantDeclinedQuery(Guid UserId) : IRequest<Result<IReadOnlyList<AssistantDeclinedDto>>>;

public sealed class GetAssistantDeclinedQueryHandler(IApplicationDbContext db, IDateTimeProvider clock, IAuditLogger audit)
    : IRequestHandler<GetAssistantDeclinedQuery, Result<IReadOnlyList<AssistantDeclinedDto>>>
{
    public async Task<Result<IReadOnlyList<AssistantDeclinedDto>>> Handle(GetAssistantDeclinedQuery request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null)
            return UserErrors.NotFound;

        var since = clock.UtcNow - AssistantModeration.Lookback;
        var declined = await db.AssistantTurns.AsNoTracking()
            .Where(t => t.UserId == user.Id && t.ErrorCode == AssistantTurn.DeclinedCode && t.CreatedAtUtc > since)
            .Join(db.AssistantConversations.AsNoTracking(), t => t.ConversationId, c => c.Id, (t, c) => new { t, c })
            .OrderByDescending(x => x.t.CreatedAtUtc)
            .Take(AssistantModeration.DeclinedShown)
            .Select(x => new AssistantDeclinedDto(
                x.t.Id,
                x.t.CreatedAtUtc,
                x.c.CreatedAtUtc,
                x.c.DeletedAtUtc == null ? x.t.Text : null,
                x.c.DeletedAtUtc != null))
            .ToListAsync(ct);

        audit.Record(AdminAuditAction.ReadNotesDeclined, user, $"Read {declined.Count} Notes request(s) Claude declined.");
        await db.SaveChangesAsync(ct);
        return declined;
    }
}

// ── An admin's changes ───────────────────────────────────────────────────────────────────────────────────────────────

/// <summary>Switches Notes off on an account, saying why (1 to 300 characters); blocking again replaces the reason.</summary>
public sealed record BlockAssistantCommand(Guid UserId, string? Reason) : IRequest<Result>;

public sealed class BlockAssistantCommandHandler(
    IApplicationDbContext db, ICurrentUser currentUser, IAuditLogger audit, IDateTimeProvider clock)
    : IRequestHandler<BlockAssistantCommand, Result>
{
    public async Task<Result> Handle(BlockAssistantCommand request, CancellationToken ct)
    {
        if (currentUser.UserId is not { } adminId)
            return AdminErrors.NotAuthenticated;
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null)
            return UserErrors.NotFound;
        var reason = request.Reason?.Trim() ?? "";
        if (reason.Length is 0 or > AssistantRestriction.ReasonMaxLength)
            return AssistantModeration.ReasonRequired;

        var row = await AssistantModeration.RowAsync(db, user.Id, ct);
        row.Block(reason, adminId, clock.UtcNow);
        audit.Record(AdminAuditAction.BlockNotes, user, "Switched Notes off on the account.", reason);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

/// <summary>Switches Notes back on. An account that is not blocked is left as it is, and nothing is written.</summary>
public sealed record UnblockAssistantCommand(Guid UserId) : IRequest<Result>;

public sealed class UnblockAssistantCommandHandler(
    IApplicationDbContext db, ICurrentUser currentUser, IAuditLogger audit, IDateTimeProvider clock)
    : IRequestHandler<UnblockAssistantCommand, Result>
{
    public async Task<Result> Handle(UnblockAssistantCommand request, CancellationToken ct)
    {
        if (currentUser.UserId is not { } adminId)
            return AdminErrors.NotAuthenticated;
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null)
            return UserErrors.NotFound;

        var row = await db.AssistantRestrictions.FirstOrDefaultAsync(r => r.UserId == user.Id, ct);
        if (row is not { Blocked: true })
            return Result.Success();
        row.Unblock(adminId, clock.UtcNow);
        audit.Record(AdminAuditAction.UnblockNotes, user, "Switched Notes back on for the account.");
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

/// <summary>
/// Clears an account's automatic pause: the requests Claude declined until now no longer count towards one, so it is not
/// paused again by the same ones (<see cref="AssistantRestriction.ClearedDeclinesAtUtc"/>). A block stays as it is.
/// </summary>
public sealed record ClearAssistantPauseCommand(Guid UserId) : IRequest<Result>;

public sealed class ClearAssistantPauseCommandHandler(
    IApplicationDbContext db, ICurrentUser currentUser, IAuditLogger audit, IDateTimeProvider clock)
    : IRequestHandler<ClearAssistantPauseCommand, Result>
{
    public async Task<Result> Handle(ClearAssistantPauseCommand request, CancellationToken ct)
    {
        if (currentUser.UserId is not { } adminId)
            return AdminErrors.NotAuthenticated;
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null)
            return UserErrors.NotFound;

        var row = await AssistantModeration.RowAsync(db, user.Id, ct);
        row.ClearPause(adminId, clock.UtcNow);
        audit.Record(AdminAuditAction.ClearNotesPause, user, "Cleared the account's Notes pause: the requests declined until now no longer count.");
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}
