using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using NoteFusion.Application.Admin.Security;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Enums;

namespace NoteFusion.Api.Auth;

/// <summary>What the database currently says about an account, as far as letting a request in goes.</summary>
/// <param name="Exists">False when the account has been deleted since its token was issued.</param>
/// <param name="IsActive">False when the account has been suspended.</param>
/// <param name="Role">The role the account holds now, whatever its token says.</param>
/// <param name="SessionsEndedAtUtc">Tokens issued before this are refused (an admin's "not me").</param>
/// <param name="BarredByOwner">An owner is set and this is not that account: an admin by role, shut out of the admin routes.</param>
public sealed record UserAccess(
    bool Exists, bool IsActive, UserRole Role, DateTime? SessionsEndedAtUtc = null, bool BarredByOwner = false)
{
    public static readonly UserAccess Missing = new(false, false, UserRole.User);

    /// <summary>
    /// Whether a token issued at <paramref name="issuedAtUtc"/> came after the sessions were ended. A token's issue time is
    /// in whole seconds, so one issued in the same second as the end is refused too.
    /// </summary>
    public bool IssuedAfterSessionsEnded(DateTime issuedAtUtc)
        => SessionsEndedAtUtc is not { } ended
           || issuedAtUtc > new DateTime(ended.Ticks - ended.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc);

    /// <summary>True when an access token for this account may still be honoured at all.</summary>
    public bool CanSignIn => Exists && IsActive;

    /// <summary>
    /// True when the account may still use the admin routes and the console pass: an active admin that the console's owner
    /// rule (<see cref="BarredByOwner"/>) does not shut out. Nothing else reads it: the role itself is still <see cref="Role"/>.
    /// </summary>
    public bool IsAdmin => CanSignIn && Role == UserRole.Admin && !BarredByOwner;
}

/// <summary>
/// A short-lived, per-instance memory of each account's active flag and role, so the checks that keep a
/// suspended or demoted account from using an access token it already holds cost one indexed read per
/// account per <see cref="Lifetime"/>, not one per request.
/// </summary>
/// <remarks>
/// An access token is valid for up to an hour and carries the role it was issued with. Suspension and
/// demotion revoke the refresh tokens, which stops new access tokens, but without a look at the database
/// the one in hand would keep working until it expired. This bounds that window to <see cref="Lifetime"/>.
/// </remarks>
public sealed class UserAccessCache : IUserAccessReset
{
    /// <summary>How long an answer is reused. Also the longest a suspension or demotion takes to bite.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);

    private readonly IMemoryCache _cache;

    private const string OwnerKey = "console-owner";

    private readonly ConsoleOwnerSettings _owner;

    // Bumped when the owner is set or cleared, so every account's cached answer (which says whether it is barred) is read afresh.
    private int _ownerVersion;

    public UserAccessCache(IMemoryCache cache, ConsoleOwnerSettings? owner = null)
    {
        _cache = cache;
        _owner = owner ?? new ConsoleOwnerSettings();
    }

    public async Task<UserAccess> GetAsync(Guid userId, IApplicationDbContext db, CancellationToken ct)
    {
        var key = Key(userId);
        if (_cache.TryGetValue(key, out UserAccess? cached) && cached is not null)
            return cached;

        var owner = await OwnerAsync(db, ct);
        var access = await db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new UserAccess(true, u.IsActive, u.Role, u.SessionsEndedAtUtc, owner != null && owner != userId))
            .FirstOrDefaultAsync(ct) ?? UserAccess.Missing;

        _cache.Set(key, access, Lifetime);
        return access;
    }

    /// <summary>A change just saved (an admin signed out everywhere): read the account afresh on its next request.</summary>
    public void Forget(Guid userId)
    {
        _cache.Remove(Key(userId));
        _cache.Remove(OwnerKey);
    }

    /// <summary>The owner was set or cleared: every account's answer depends on it, so they are all read afresh.</summary>
    public void ForgetConsoleOwner()
    {
        _cache.Remove(OwnerKey);
        Interlocked.Increment(ref _ownerVersion);
    }

    /// <summary>
    /// The account the admin routes are kept for, or null when the rule is off, no owner is set, or the owner is not an
    /// active admin now (a demoted, suspended or deleted owner must never lock every admin out).
    /// </summary>
    private async Task<Guid?> OwnerAsync(IApplicationDbContext db, CancellationToken ct)
    {
        if (!_owner.OwnerOnly)
            return null;
        if (_cache.TryGetValue(OwnerKey, out Guid? cached))
            return cached;

        var owner = await db.AdminConsoleOwners.AsNoTracking()
            .Where(o => o.Id == NoteFusion.Core.Entities.AdminConsoleOwner.RowId)
            .Join(db.Users.AsNoTracking().Where(u => u.IsActive && u.Role == UserRole.Admin), o => o.UserId, u => u.Id, (o, u) => (Guid?)u.Id)
            .FirstOrDefaultAsync(ct);
        _cache.Set(OwnerKey, owner, Lifetime);
        return owner;
    }

    private string Key(Guid userId) => $"user-access:{_ownerVersion}:{userId}";
}
