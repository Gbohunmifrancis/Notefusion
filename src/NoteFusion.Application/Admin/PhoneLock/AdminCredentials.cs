using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Application.Admin.PhoneLock;

/// <summary>
/// What outlives a sign-in on an admin's devices: a remembered browser's token and a phone's Admin key, each of which
/// opens the console's lock again without the password. Ending the sessions (the refresh tokens) leaves them standing,
/// so whatever ends the sessions for cause ends these too.
/// </summary>
public static class AdminCredentials
{
    /// <summary>
    /// Forgets every remembered browser and retires every phone key of <paramref name="userId"/>: after a password
    /// reset or change (whoever had the old one may have set them up) and a suspension. Runs at once, as the refresh
    /// tokens' revocation does.
    /// </summary>
    public static async Task RevokeDevicesAsync(IApplicationDbContext db, Guid userId, DateTime utcNow, CancellationToken ct)
    {
        await db.AdminTrustedBrowsers
            .Where(b => b.UserId == userId && b.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(b => b.RevokedAtUtc, (DateTime?)utcNow), ct);
        await db.AdminPhoneKeys
            .Where(k => k.UserId == userId && k.RevokedAtUtc == null)
            .ExecuteUpdateAsync(s => s.SetProperty(k => k.RevokedAtUtc, (DateTime?)utcNow), ct);
    }

    /// <summary>
    /// The same and the passkeys, for an account that stops being an admin: made one again later, it starts with
    /// nothing an earlier holder of the account left behind.
    /// </summary>
    public static async Task RevokeAllAsync(IApplicationDbContext db, Guid userId, DateTime utcNow, CancellationToken ct)
    {
        await RevokeDevicesAsync(db, userId, utcNow, ct);
        await db.Passkeys.Where(p => p.UserId == userId).ExecuteDeleteAsync(ct);
    }
}
