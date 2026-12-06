using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Referrals;

/// <summary>One run of the referral count (<see cref="ReferralRewards.CountDueAsync"/>): how many invited accounts it counted.</summary>
public sealed record CountReferralsCommand : IRequest<Result<int>>;

public sealed class CountReferralsCommandHandler(IApplicationDbContext db, IDateTimeProvider clock)
    : IRequestHandler<CountReferralsCommand, Result<int>>
{
    public async Task<Result<int>> Handle(CountReferralsCommand request, CancellationToken ct)
        => await ReferralRewards.CountDueAsync(db, clock.UtcNow, ct: ct);
}

/// <summary>One invited account as the console shows it: counted, or every reason it does not count (yet).</summary>
public sealed record AdminInvitedAccountDto(
    Guid Id, string FullName, string Email, DateTime JoinedAtUtc, DateTime? CountedAtUtc, DateTime CountsFromUtc,
    IReadOnlyList<AdminReferralReasonDto> Reasons);

public sealed record AdminReferralReasonDto(string Code, string Words);

/// <summary>
/// An account's referrals for the console: its code, whether it is frozen and why, who invited it, the people it invited
/// (newest <see cref="AdminReferralsQuery.Listed"/>, each with its checks) and the weeks paid.
/// </summary>
public sealed record AdminReferralsDto(
    string? Code, DateTime? FrozenAtUtc, string? FrozenReason, Guid? InvitedById, string? InvitedByName,
    int InvitedCount, int CountedCount, int WaitingCount, int WeeksPaid, int PeoplePerWeek,
    IReadOnlyList<AdminInvitedAccountDto> Invited);

public sealed record AdminReferralsQuery(Guid UserId) : IRequest<Result<AdminReferralsDto>>
{
    /// <summary>Invited accounts listed with their checks, newest first.</summary>
    public const int Listed = 50;
}

public sealed class AdminReferralsQueryHandler(IApplicationDbContext db, IDateTimeProvider clock)
    : IRequestHandler<AdminReferralsQuery, Result<AdminReferralsDto>>
{
    public async Task<Result<AdminReferralsDto>> Handle(AdminReferralsQuery request, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking()
            .Where(u => u.Id == request.UserId)
            .Select(u => new { u.Id, u.ReferralCode, u.ReferralFrozenAtUtc, u.ReferralFrozenReason, u.ReferredByUserId })
            .FirstOrDefaultAsync(ct);
        if (user is null)
            return UserErrors.NotFound;

        var now = clock.UtcNow;
        var invitedBy = user.ReferredByUserId is { } by
            ? await db.Users.Where(u => u.Id == by).Select(u => u.FullName).FirstOrDefaultAsync(ct)
            : null;

        var giveUpBefore = now.AddDays(-ReferralChecks.GiveUpAfterDays);
        var invitedCount = await db.Users.CountAsync(u => u.ReferredByUserId == user.Id, ct);
        var counted = await db.Users.CountAsync(u => u.ReferredByUserId == user.Id && u.ReferralCountedAtUtc != null, ct);
        var waiting = await db.Users.CountAsync(
            u => u.ReferredByUserId == user.Id && u.ReferralCountedAtUtc == null && u.CreatedAt > giveUpBefore, ct);
        var weeks = await db.ReferralWeeks.CountAsync(w => w.ReferrerId == user.Id, ct)
                    + await db.Users.CountAsync(u => u.ReferredByUserId == user.Id && u.ReferralPaidOnOldRule, ct);

        var rows = await db.Users.AsNoTracking()
            .Where(u => u.ReferredByUserId == user.Id)
            .OrderByDescending(u => u.CreatedAt)
            .Take(AdminReferralsQuery.Listed)
            .Select(u => new { u.Id, u.FullName, u.Email, u.CreatedAt, u.ReferralCountedAtUtc })
            .ToListAsync(ct);
        var invited = new List<AdminInvitedAccountDto>(rows.Count);
        foreach (var r in rows)
        {
            var reasons = await ReferralChecks.EvaluateAsync(db, r.Id, now, ct) ?? [];
            invited.Add(new AdminInvitedAccountDto(
                r.Id, r.FullName, r.Email, r.CreatedAt, r.ReferralCountedAtUtc, r.CreatedAt.AddDays(ReferralChecks.WaitDays),
                reasons.Select(code => new AdminReferralReasonDto(code, ReferralChecks.Words(code))).ToList()));
        }

        return new AdminReferralsDto(
            user.ReferralCode, user.ReferralFrozenAtUtc, user.ReferralFrozenReason, user.ReferredByUserId, invitedBy,
            invitedCount, counted, waiting, weeks, ReferralRewards.PeoplePerWeek, invited);
    }
}

/// <summary>
/// Freezes an account's invite code (<paramref name="Freeze"/> true, with <paramref name="Reason"/>) or unfreezes it.
/// While frozen no one new is attributed to it, none of its invited accounts is counted and no week is paid. In the audit
/// log as <see cref="AdminAuditAction.FreezeReferrals"/> / <see cref="AdminAuditAction.UnfreezeReferrals"/>.
/// </summary>
public sealed record SetReferralFreezeCommand(Guid UserId, bool Freeze, string? Reason = null) : IRequest<Result>;

public sealed class SetReferralFreezeCommandHandler(IApplicationDbContext db, IAuditLogger audit, IDateTimeProvider clock)
    : IRequestHandler<SetReferralFreezeCommand, Result>
{
    public async Task<Result> Handle(SetReferralFreezeCommand request, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (user is null)
            return UserErrors.NotFound;

        if (request.Freeze)
        {
            var reason = request.Reason?.Trim();
            if (string.IsNullOrEmpty(reason) || reason.Length > User.ReferralFrozenReasonMaxLength)
                return AdminErrors.ReferralFreezeReasonRequired;
            if (!user.FreezeReferrals(reason, clock.UtcNow))
                return Result.Success();
            audit.Record(AdminAuditAction.FreezeReferrals, user,
                "Froze the invite code: no new invites, none counted and no weeks paid until it is unfrozen.", reason);
        }
        else
        {
            if (!user.UnfreezeReferrals())
                return Result.Success();
            audit.Record(AdminAuditAction.UnfreezeReferrals, user, "Unfroze the invite code.", request.Reason);
        }

        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}
