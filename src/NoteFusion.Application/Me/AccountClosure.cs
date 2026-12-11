using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Admin.PhoneLock;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Me;

/// <summary>
/// Closing an account (the owner's "Delete account", in the app, the web app or the deletion page) and erasing it.
/// Closing shuts the account out at once and keeps everything for <see cref="GraceDays"/>, in which only an admin can
/// restore it; <see cref="PurgeClosedAccountsCommand"/> then erases it, unless an admin has placed a legal hold
/// (<see cref="User.LegalHoldAtUtc"/>), which keeps the account and its data until the hold is lifted. Payment records
/// are never erased with an account: they carry its id but no link to it, and the law wants them kept.
/// </summary>
public static class AccountClosure
{
    public const int GraceDays = 30;

    /// <summary>When a closed account is erased, unless a legal hold keeps it.</summary>
    public static DateTime? EraseAtUtc(User user) => user.ClosedAtUtc?.AddDays(GraceDays);

    /// <summary>
    /// Closes <paramref name="user"/>: inactive and every token issued before now refused (<see cref="User.Close"/>),
    /// its refresh tokens revoked, its phones and browsers no longer pushed to, an admin's console keys retired, and one
    /// activity row. Staged on <paramref name="db"/>; the caller saves. False when it was closed already.
    /// </summary>
    public static async Task<bool> CloseAsync(IApplicationDbContext db, User user, string via, DateTime utcNow, CancellationToken ct)
    {
        if (!user.Close(utcNow))
            return false;

        foreach (var token in await db.RefreshTokens.Where(t => t.UserId == user.Id && !t.IsRevoked).ToListAsync(ct))
            token.Revoke(utcNow);
        db.DeviceTokens.RemoveRange(await db.DeviceTokens.Where(d => d.UserId == user.Id).ToListAsync(ct));
        db.WebPushSubscriptions.RemoveRange(await db.WebPushSubscriptions.Where(w => w.UserId == user.Id).ToListAsync(ct));
        if (user.Role == UserRole.Admin)
            await AdminCredentials.RevokeDevicesAsync(db, user.Id, utcNow, ct);
        // A naira plan that renews on a saved card charges nothing more.
        await Billing.PaystackRenewals.StopForClosedAccountAsync(db, user.Id, utcNow, ct);

        db.UserActivities.Add(UserActivity.Record(user.Id, UserActivity.AccountClosed, $"via={via}", null, utcNow));
        return true;
    }

    /// <summary>
    /// Erases <paramref name="user"/> and what is theirs: the library, folder links, the phone's events and the activity
    /// log (one nameless row says the account was deleted), and the account itself, whose relations cascade. Staged; the
    /// caller saves.
    /// </summary>
    public static async Task EraseAsync(IApplicationDbContext db, User user, string via, DateTime utcNow, CancellationToken ct)
    {
        // Transcriptions carry a UserId but no navigation, so no cascade fires for them.
        db.Transcriptions.RemoveRange(await db.Transcriptions.Where(t => t.UserId == user.Id).ToListAsync(ct));
        // Folder links have no relationship either; left behind, one would reopen for whoever next registers this
        // address (the id is derived from it).
        db.FolderShares.RemoveRange(await db.FolderShares.Where(f => f.UserId == user.Id).ToListAsync(ct));
        db.AppEvents.RemoveRange(await db.AppEvents.Where(e => e.UserId == user.Id).ToListAsync(ct));
        db.UserActivities.RemoveRange(await db.UserActivities.Where(e => e.UserId == user.Id).ToListAsync(ct));
        db.UserActivities.Add(UserActivity.Record(user.Id, UserActivity.AccountDeleted, $"via={via}", null, utcNow));
        db.Users.Remove(user);
    }
}

/// <summary>
/// Erases the accounts closed <see cref="AccountClosure.GraceDays"/> or more days ago that no legal hold keeps, a batch
/// at a time (run daily by the closed-accounts worker).
/// </summary>
public sealed record PurgeClosedAccountsCommand(int BatchSize = 50) : IRequest<Result<int>>;

public sealed class PurgeClosedAccountsCommandHandler(
    IApplicationDbContext db, IDateTimeProvider clock, ILogger<PurgeClosedAccountsCommandHandler> logger)
    : IRequestHandler<PurgeClosedAccountsCommand, Result<int>>
{
    public async Task<Result<int>> Handle(PurgeClosedAccountsCommand request, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var cutoff = now.AddDays(-AccountClosure.GraceDays);
        var due = await db.Users
            .Where(u => u.ClosedAtUtc != null && u.ClosedAtUtc <= cutoff && u.LegalHoldAtUtc == null)
            .OrderBy(u => u.ClosedAtUtc)
            .Take(Math.Max(1, request.BatchSize))
            .ToListAsync(ct);

        var erased = 0;
        foreach (var user in due)
        {
            // One at a time, so one account that will not go does not keep the others.
            try
            {
                await AccountClosure.EraseAsync(db, user, "closed", now, ct);
                await db.SaveChangesAsync(ct);
                erased++;
            }
            catch (DbUpdateException ex)
            {
                logger.LogError(ex, "Could not erase closed account {UserId}.", user.Id);
                return Result.Failure<int>(Error.Failure("ACCOUNT_ERASE_FAILED", $"Could not erase closed account {user.Id}."));
            }
        }
        return erased;
    }
}
