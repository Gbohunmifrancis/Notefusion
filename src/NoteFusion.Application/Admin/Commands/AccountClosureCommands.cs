using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Me;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Commands;

/// <summary>
/// Restores an account its owner closed (<see cref="AccountClosure"/>), within the grace period: open again and able to
/// sign in, its library and everything else as it was; its old sessions stay ended, so every device signs in afresh. The
/// owner cannot do this themselves. In the audit log as <see cref="AdminAuditAction.RestoreAccount"/>.
/// </summary>
public sealed record RestoreAccountCommand(Guid UserId, string? Note = null) : IRequest<Result>;

public sealed class RestoreAccountCommandHandler(IApplicationDbContext db, IAuditLogger audit, IDateTimeProvider clock)
    : IRequestHandler<RestoreAccountCommand, Result>
{
    public async Task<Result> Handle(RestoreAccountCommand request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null)
            return UserErrors.NotFound;
        if (!user.Restore())
            return AdminErrors.AccountNotClosed;

        db.UserActivities.Add(UserActivity.Record(user.Id, UserActivity.AccountRestored, null, null, clock.UtcNow));
        audit.Record(AdminAuditAction.RestoreAccount, user, "Restored the account its owner closed.", request.Note);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

/// <summary>
/// Places a legal hold on an account (<paramref name="Hold"/> true, with <paramref name="Reason"/>: who asked and their
/// reference) or lifts it. While held the account and its data are never erased, closed or not; lifting it lets a closed
/// account past its grace period go on the next run. In the audit log as <see cref="AdminAuditAction.PlaceLegalHold"/> /
/// <see cref="AdminAuditAction.LiftLegalHold"/>.
/// </summary>
public sealed record SetLegalHoldCommand(Guid UserId, bool Hold, string? Reason = null) : IRequest<Result>;

public sealed class SetLegalHoldCommandHandler(IApplicationDbContext db, IAuditLogger audit, IDateTimeProvider clock)
    : IRequestHandler<SetLegalHoldCommand, Result>
{
    public async Task<Result> Handle(SetLegalHoldCommand request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null)
            return UserErrors.NotFound;

        if (request.Hold)
        {
            var reason = request.Reason?.Trim();
            if (string.IsNullOrEmpty(reason) || reason.Length > User.LegalHoldReasonMaxLength)
                return AdminErrors.LegalHoldReasonRequired;
            user.PlaceLegalHold(reason, clock.UtcNow);
            audit.Record(AdminAuditAction.PlaceLegalHold, user, "Placed a legal hold: the account is kept until it is lifted.", reason);
        }
        else
        {
            if (!user.LiftLegalHold())
                return Result.Success();
            audit.Record(AdminAuditAction.LiftLegalHold, user, "Lifted the legal hold.", request.Reason);
        }

        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

/// <summary>One closed or held account, for the console's list.</summary>
public sealed record ClosedAccountDto(
    Guid Id, string FullName, string Email, DateTime? ClosedAtUtc, DateTime? EraseAtUtc, DateTime? LegalHoldAtUtc, string? LegalHoldReason);

/// <summary>Every account closed and waiting to be erased, and every account under a legal hold, newest first.</summary>
public sealed record GetClosedAccountsQuery : IRequest<Result<IReadOnlyList<ClosedAccountDto>>>;

public sealed class GetClosedAccountsQueryHandler(IApplicationDbContext db)
    : IRequestHandler<GetClosedAccountsQuery, Result<IReadOnlyList<ClosedAccountDto>>>
{
    public async Task<Result<IReadOnlyList<ClosedAccountDto>>> Handle(GetClosedAccountsQuery request, CancellationToken ct)
    {
        var rows = await db.Users.AsNoTracking()
            .Where(u => u.ClosedAtUtc != null || u.LegalHoldAtUtc != null)
            .OrderByDescending(u => u.ClosedAtUtc ?? u.LegalHoldAtUtc)
            .Take(500)
            .Select(u => new { u.Id, u.FullName, u.Email, u.ClosedAtUtc, u.LegalHoldAtUtc, u.LegalHoldReason })
            .ToListAsync(ct);
        return rows
            .Select(u => new ClosedAccountDto(u.Id, u.FullName, u.Email, u.ClosedAtUtc,
                u.ClosedAtUtc?.AddDays(AccountClosure.GraceDays), u.LegalHoldAtUtc, u.LegalHoldReason))
            .ToList();
    }
}
