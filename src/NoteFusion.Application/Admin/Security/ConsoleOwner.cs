using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Security;

/// <summary>
/// <c>AdminPhoneLock__OwnerOnly</c>: on unless the environment turns it off. While on and an owner is set, the admin
/// routes answer only the owner's account; any other admin gets the bare 404 of a route that is not there.
/// </summary>
public sealed class ConsoleOwnerSettings
{
    public bool OwnerOnly { get; set; } = true;
}

/// <summary>The console's "Only my account can open the console" switch as Settings shows it.</summary>
/// <param name="On">An owner is set.</param>
/// <param name="Overridden">The environment turns the rule off, so the owner is set but not enforced.</param>
public sealed record ConsoleOwnerDto(bool On, bool Overridden, Guid? OwnerId, string? OwnerName, bool IsYou);

public sealed record GetConsoleOwnerQuery : IRequest<Result<ConsoleOwnerDto>>;

public sealed class GetConsoleOwnerQueryHandler(IApplicationDbContext db, ICurrentUser me, ConsoleOwnerSettings? settings = null)
    : IRequestHandler<GetConsoleOwnerQuery, Result<ConsoleOwnerDto>>
{
    public async Task<Result<ConsoleOwnerDto>> Handle(GetConsoleOwnerQuery request, CancellationToken ct)
    {
        var overridden = !(settings ?? new ConsoleOwnerSettings()).OwnerOnly;
        var owner = await db.AdminConsoleOwners.AsNoTracking()
            .Where(o => o.Id == AdminConsoleOwner.RowId)
            .Join(db.Users.AsNoTracking(), o => o.UserId, u => u.Id, (o, u) => new { u.Id, u.FullName })
            .FirstOrDefaultAsync(ct);
        return Result.Success(new ConsoleOwnerDto(
            owner is not null, overridden, owner?.Id, owner?.FullName, owner is not null && owner.Id == me.UserId));
    }
}

/// <summary>Turns the switch on (the caller becomes the owner) or off (no owner). Audited.</summary>
public sealed record SetConsoleOwnerCommand(bool On) : IRequest<Result>;

public sealed class SetConsoleOwnerCommandHandler(
    IApplicationDbContext db, IDateTimeProvider clock, ICurrentUser me, IAuditLogger audit, IUserAccessReset? access = null)
    : IRequestHandler<SetConsoleOwnerCommand, Result>
{
    public async Task<Result> Handle(SetConsoleOwnerCommand request, CancellationToken ct)
    {
        var row = await db.AdminConsoleOwners.FirstOrDefaultAsync(o => o.Id == AdminConsoleOwner.RowId, ct);
        User? caller = me.UserId is { } id ? await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) : null;
        if (caller is null || caller.Role != UserRole.Admin)
            return Error.Forbidden("ADMIN_NOT_AN_ADMIN", "Only an admin can change this.");

        if (request.On)
        {
            if (row is null)
                db.AdminConsoleOwners.Add(AdminConsoleOwner.Set(caller.Id, clock.UtcNow));
            else
                row.Move(caller.Id, clock.UtcNow);
            audit.Record(AdminAuditAction.SetConsoleOwner, caller, "Only this account can open the console now.");
        }
        else
        {
            if (row is not null)
                db.AdminConsoleOwners.Remove(row);
            audit.Record(AdminAuditAction.SetConsoleOwner, caller, "Every admin account can open the console again.");
        }

        await db.SaveChangesAsync(ct);
        access?.ForgetConsoleOwner();
        return Result.Success();
    }
}
