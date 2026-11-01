using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;

namespace NoteFusion.Application.Common;

/// <summary>
/// An account re-created for an address that was deleted before. User ids are derived from the address, so
/// transcription jobs and ledger entries already carry over; what lives only on the user row (the one free
/// harmony try) is carried over here, so deleting and signing up again cannot be used to get it back. Known by
/// the account's <see cref="UserActivity.AccountDeleted"/> row, kept as long as the activity log keeps any
/// (<see cref="UserActivity.RetentionDays"/>, as the privacy policy says).
/// </summary>
public static class ReturningAccount
{
    public static async Task ApplyAsync(IApplicationDbContext db, User user, DateTime utcNow, CancellationToken ct = default)
    {
        var deletedBefore = await db.UserActivities.AnyAsync(
            a => a.UserId == user.Id && a.Name == UserActivity.AccountDeleted, ct);
        if (deletedBefore)
            user.UseFreeHarmony(utcNow);
    }
}
