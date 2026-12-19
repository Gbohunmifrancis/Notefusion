using System.Collections.Concurrent;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Auth.Services;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Security;

// The console's Security page: who is signed in to the admin accounts, from where, and the way to put an intruder out.
//
// Every sign-in to an admin account starts an AdminSession (TokenIssuer.IssueForSignIn). Its id is the access token's
// `sid` claim and the refresh token's SessionId, both carried through every refresh, so the session is the whole chain.
// Ending it revokes its refresh tokens and puts its id in EndedAdminSessions, which ActiveAccountChecks reads on every
// request: the access token in the intruder's hands is refused on its next request, not when it runs out. An admin
// token with no `sid` (issued before sessions were kept) is not refused by this; it lasts its 15 minutes, and "Sign out
// everywhere" refuses it too (User.SessionsEndedAtUtc). The address is kept as it is, with where it appears to be
// (IGeoPlaceLookup, looked up after the sign-in by FillAdminSessionPlacesCommand, never holding the sign-in up), for
// AdminSession.KeepPlaceFor; then only its hash stays (ForgetOldAdminSessionPlacesCommand).

/// <summary>Starts an admin's session as their sign-in is issued its tokens. Nothing for anyone else.</summary>
public static class AdminSessionRecorder
{
    public static AdminSession? Start(
        IApplicationDbContext db, Guid sessionId, User user, AdminSignIn? signIn, string method, IClientApp? app, IClientIpAddress? ip, DateTime utcNow)
    {
        if (user.Role != UserRole.Admin)
            return null;
        var client = app?.Current;
        var address = ip?.Current;
        var session = AdminSession.Start(
            sessionId, user.Id, signIn?.Id, method, client,
            signIn?.Device ?? app?.Platform ?? (client == ClientKinds.App ? "Phone app" : null),
            address, AdminNetworkKeys.AddressKey(address), utcNow, app?.DeviceDetail);
        db.AdminSessions.Add(session);
        return session;
    }
}

/// <summary>
/// The admin sessions ended from the console, so a request with one of their access tokens is refused at once (they are
/// otherwise good for <see cref="AuthSettings.AccessTokenMinutes"/>). Filled as a session is ended, and from the database
/// the first time it is asked after a start (the sessions ended within an access token's lifetime). Single instance, as
/// the blocked addresses are.
/// </summary>
public sealed class EndedAdminSessions
{
    private readonly ConcurrentDictionary<Guid, DateTime> _ended = new();
    private readonly SemaphoreSlim _loading = new(1, 1);
    private readonly TimeSpan _remember;
    private volatile bool _loaded;

    public EndedAdminSessions(AuthSettings auth)
        => _remember = TimeSpan.FromMinutes(Math.Max(1, auth.AccessTokenMinutes)) + TimeSpan.FromMinutes(1);

    /// <summary>How long an ended session is remembered: past it, every access token it was given has run out.</summary>
    public TimeSpan Remember => _remember;

    public void Add(Guid sessionId, DateTime endedAtUtc) => _ended[sessionId] = endedAtUtc;

    public async ValueTask<bool> IsEndedAsync(Guid sessionId, IApplicationDbContext db, DateTime utcNow, CancellationToken ct)
    {
        if (!_loaded)
            await LoadAsync(db, utcNow, ct);
        if (!_ended.TryGetValue(sessionId, out var endedAt))
            return false;
        if (utcNow - endedAt > _remember)
        {
            Prune(utcNow);
            return false;
        }
        return true;
    }

    private async Task LoadAsync(IApplicationDbContext db, DateTime utcNow, CancellationToken ct)
    {
        await _loading.WaitAsync(ct);
        try
        {
            if (_loaded)
                return;
            var since = utcNow - _remember;
            var ended = await db.AdminSessions.AsNoTracking()
                .Where(s => s.EndedAtUtc != null && s.EndedAtUtc >= since)
                .Select(s => new { s.Id, s.EndedAtUtc })
                .ToListAsync(ct);
            foreach (var s in ended)
                _ended.TryAdd(s.Id, s.EndedAtUtc!.Value);
            _loaded = true;
        }
        finally
        {
            _loading.Release();
        }
    }

    private void Prune(DateTime utcNow)
    {
        foreach (var (id, at) in _ended)
            if (utcNow - at > _remember)
                _ended.TryRemove(id, out _);
    }
}

public static class AdminSessionErrors
{
    public static readonly Error NotFound = Error.NotFound("ADMIN_SESSION_NOT_FOUND", "That session isn't one of an admin account's.");
    public static readonly Error NotAnAdmin = Error.NotFound("ADMIN_ACCOUNT_NOT_FOUND", "That account isn't an admin account.");
    public static readonly Error NoAddress = Error.Validation("ADMIN_SESSION_NO_ADDRESS", "That session's address wasn't recorded, so it can't be blocked. End the session instead.");
    public static readonly Error OwnAddress = Error.Validation("ADMIN_BLOCK_OWN_ADDRESS", "That's the address you're using now. Blocking it would lock you out too.");
}

/// <summary>Ending sessions: the rows, their refresh tokens, and the memory that refuses their access tokens.</summary>
public static class AdminSessionEnding
{
    /// <summary>Ends one session (tracked; the caller saves): its row, its refresh tokens now, its access tokens from now.</summary>
    public static async Task<bool> EndAsync(
        IApplicationDbContext db, EndedAdminSessions? ended, AdminSession session, Guid? byUserId, string reason, DateTime utcNow, CancellationToken ct)
    {
        var changed = session.End(utcNow, byUserId, reason);
        ended?.Add(session.Id, session.EndedAtUtc ?? utcNow);
        var sessionId = session.Id;
        await db.RefreshTokens
            .Where(t => t.SessionId == sessionId && !t.IsRevoked)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.IsRevoked, true)
                .SetProperty(t => t.RevokedAt, utcNow), ct);
        return changed;
    }

    /// <summary>Marks every session of an admin that has not ended as ended (tracked; the caller saves). Their ids.</summary>
    public static async Task<IReadOnlyList<Guid>> EndAllAsync(
        IApplicationDbContext db, EndedAdminSessions? ended, Guid userId, Guid? byUserId, string reason, DateTime utcNow, CancellationToken ct)
    {
        var open = await db.AdminSessions.Where(s => s.UserId == userId && s.EndedAtUtc == null).ToListAsync(ct);
        foreach (var s in open)
        {
            s.End(utcNow, byUserId, reason);
            ended?.Add(s.Id, utcNow);
        }
        return open.Select(s => s.Id).ToList();
    }
}

// ------------------------------------------------------------------------------------------------- the page's list

public sealed record AdminSessionDto(
    Guid Id,
    string Device,
    string? Client,
    string Method,
    string? IpAddress,
    string? City,
    string? Region,
    string? Country,
    string? Network,
    bool PlacePending,
    DateTime StartedAtUtc,
    DateTime LastSeenAtUtc,
    bool Current,
    bool AddressBlocked,
    DateTime? EndedAtUtc,
    string? EndReason,
    string? EndedBy,
    string? DeviceDetail = null);

public sealed record AdminAccountSessionsDto(
    Guid Id,
    string FullName,
    string Email,
    string? ProfilePictureUrl,
    string Status,
    bool IsYou,
    DateTime? LastSignInAtUtc,
    string? LastSignInMethod,
    DateTime? LastSeenAtUtc,
    IReadOnlyList<AdminSessionDto> Open,
    IReadOnlyList<AdminSessionDto> Ended);

public sealed record AdminSecurityDto(IReadOnlyList<AdminAccountSessionsDto> Admins, DateTime NowUtc);

/// <summary>
/// Every admin account, its sessions signed in now (the one asking marked <c>current</c>) and those that ended in the
/// last <see cref="EndedWindow"/>. A session is signed in while its chain holds a refresh token that works, or an access
/// token it was given has not run out; it has ended when an admin ended it, every session of the account was ended
/// after it began, it signed out, or its tokens ran out.
/// </summary>
public sealed record GetAdminSessionsQuery : IRequest<Result<AdminSecurityDto>>
{
    public static readonly TimeSpan EndedWindow = TimeSpan.FromDays(7);
}

public sealed class GetAdminSessionsQueryHandler(
    IApplicationDbContext db, IDateTimeProvider clock, ICurrentUser me, AuthSettings auth)
    : IRequestHandler<GetAdminSessionsQuery, Result<AdminSecurityDto>>
{
    public async Task<Result<AdminSecurityDto>> Handle(GetAdminSessionsQuery request, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var accessLife = TimeSpan.FromMinutes(auth.AccessTokenMinutes);
        // A session that ended within the window began at most a refresh token's life before it.
        var since = now - GetAdminSessionsQuery.EndedWindow - TimeSpan.FromDays(Math.Max(auth.RefreshTokenDays, 1));

        var admins = await db.Users.AsNoTracking()
            .Where(u => u.Role == UserRole.Admin)
            .OrderBy(u => u.FullName)
            .ToListAsync(ct);
        var ids = admins.Select(a => a.Id).ToList();

        var sessions = await db.AdminSessions.AsNoTracking()
            .Where(s => ids.Contains(s.UserId) && (s.EndedAtUtc == null || s.EndedAtUtc >= since) && s.LastSeenAtUtc >= since)
            .ToListAsync(ct);
        var sessionIds = sessions.Select(s => s.Id).ToList();
        var tokens = (await db.RefreshTokens.AsNoTracking()
                .Where(t => t.SessionId != null && sessionIds.Contains(t.SessionId.Value))
                .Select(t => new { SessionId = t.SessionId!.Value, t.IssuedAt, t.ExpiresAt, t.IsRevoked, t.RevokedAt })
                .ToListAsync(ct))
            .ToLookup(t => t.SessionId);
        var lastSignIns = (await db.AdminSignIns.AsNoTracking()
                .Where(s => ids.Contains(s.UserId))
                .GroupBy(s => s.UserId)
                .Select(g => g.OrderByDescending(s => s.AtUtc).Select(s => new { s.UserId, s.AtUtc, s.Method }).First())
                .ToListAsync(ct))
            .ToDictionary(s => s.UserId);
        var enders = sessions.Where(s => s.EndedByUserId != null).Select(s => s.EndedByUserId!.Value).Distinct().ToList();
        var enderNames = await db.Users.AsNoTracking().Where(u => enders.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u.FullName, ct);
        var keys = sessions.Where(s => s.AddressKey != null).Select(s => s.AddressKey!).Distinct().ToList();
        var blocked = (await db.BlockedAddresses.AsNoTracking()
                .Where(b => keys.Contains(b.AddressKey) && b.BlockedAtUtc != null && b.UntilUtc > now)
                .Select(b => b.AddressKey).ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);

        var accounts = new List<AdminAccountSessionsDto>();
        foreach (var admin in admins)
        {
            var open = new List<AdminSessionDto>();
            var ended = new List<AdminSessionDto>();
            foreach (var s in sessions.Where(s => s.UserId == admin.Id))
            {
                var (endedAt, reason) = EndOf(s, admin, tokens[s.Id].Select(t => (t.IssuedAt, t.ExpiresAt, t.IsRevoked, t.RevokedAt)).ToList(), now, accessLife);
                var dto = new AdminSessionDto(
                    s.Id, s.Device, s.Client, s.Method, s.IpAddress, s.City, s.Region, s.Country, s.Network,
                    s.PlaceLookedUpAtUtc is null, s.StartedAtUtc, s.LastSeenAtUtc,
                    s.Id == me.SessionId && endedAt is null,
                    s.AddressKey is not null && blocked.Contains(s.AddressKey),
                    endedAt, reason,
                    s.EndedByUserId is { } by && enderNames.TryGetValue(by, out var name) ? name : null,
                    s.DeviceDetail);
                if (endedAt is null)
                    open.Add(dto);
                else if (now - endedAt.Value <= GetAdminSessionsQuery.EndedWindow)
                    ended.Add(dto);
            }
            lastSignIns.TryGetValue(admin.Id, out var last);
            accounts.Add(new AdminAccountSessionsDto(
                admin.Id, admin.FullName, admin.Email, admin.ProfilePictureUrl, StatusOf(admin, now), admin.Id == me.UserId,
                last?.AtUtc ?? admin.LastLoginAt, last?.Method, admin.LastSeenAtUtc,
                open.OrderByDescending(d => d.Current).ThenByDescending(d => d.LastSeenAtUtc).ToList(),
                ended.OrderByDescending(d => d.EndedAtUtc).ToList()));
        }
        // The one asking first, then whoever has the most signed in.
        var ordered = accounts.OrderByDescending(a => a.IsYou).ThenByDescending(a => a.Open.Count).ThenBy(a => a.FullName).ToList();
        return new AdminSecurityDto(ordered, now);
    }

    /// <summary>When and why a session ended, or (null, null) while it is signed in.</summary>
    internal static (DateTime? At, string? Reason) EndOf(
        AdminSession s, User owner, IReadOnlyList<(DateTime IssuedAt, DateTime ExpiresAt, bool IsRevoked, DateTime? RevokedAt)> chain,
        DateTime now, TimeSpan accessLife)
    {
        if (s.EndedAtUtc is { } ended)
            return (ended, s.EndReason ?? "Ended");
        if (owner.SessionsEndedAtUtc is { } all && all >= s.StartedAtUtc)
            return (all, "Every session of the account was ended");
        if (!owner.IsActive)
            return (s.LastSeenAtUtc, owner.ClosedAtUtc is null ? "The account was suspended" : "The account was closed");
        if (chain.Any(t => !t.IsRevoked && t.ExpiresAt > now))
            return (null, null);
        // Signed out, or its refresh token ran out: the last access token it was given still works until it runs out.
        var lastIssued = chain.Count == 0 ? s.StartedAtUtc : chain.Max(t => t.IssuedAt);
        if (lastIssued + accessLife > now)
            return (null, null);
        var revoked = chain.Where(t => t.IsRevoked && t.RevokedAt != null).Select(t => t.RevokedAt!.Value).DefaultIfEmpty().Max();
        var expired = chain.Count == 0 ? s.LastSeenAtUtc : chain.Max(t => t.ExpiresAt);
        return revoked != default && revoked <= expired ? (revoked, "Signed out") : (expired, "Timed out");
    }

    private static string StatusOf(User u, DateTime now)
    {
        if (u.ClosedAtUtc is not null) return "Closed";
        if (!u.IsActive) return "Suspended";
        if (u.IsLockedOut(now)) return "Locked";
        return "Active";
    }
}

// ------------------------------------------------------------------------------------------------- the page's actions

/// <summary>Ends one admin session: its refresh tokens revoked and its access tokens refused at once. Audited.</summary>
public sealed record EndAdminSessionCommand(Guid SessionId, string? Reason = null) : IRequest<Result>;

public sealed class EndAdminSessionCommandHandler(
    IApplicationDbContext db, IDateTimeProvider clock, ICurrentUser me, IAuditLogger audit, EndedAdminSessions ended)
    : IRequestHandler<EndAdminSessionCommand, Result>
{
    public async Task<Result> Handle(EndAdminSessionCommand request, CancellationToken ct)
    {
        var session = await db.AdminSessions.FirstOrDefaultAsync(s => s.Id == request.SessionId, ct);
        if (session is null)
            return AdminSessionErrors.NotFound;
        var owner = await db.Users.FirstOrDefaultAsync(u => u.Id == session.UserId, ct);
        if (owner is null || owner.Role != UserRole.Admin)
            return AdminSessionErrors.NotFound;

        var now = clock.UtcNow;
        var reason = AdminSessionWords.Reason(request.Reason, "Ended from the Security page");
        if (await AdminSessionEnding.EndAsync(db, ended, session, me.UserId, reason, now, ct))
            audit.Record(AdminAuditAction.EndAdminSession, owner, $"Ended {AdminSessionWords.Describe(session)}.", request.Reason);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }
}

/// <summary>
/// Signs an admin account out everywhere: every session and refresh token ended, and every access token issued before
/// now refused (with a session or without). Audited.
/// </summary>
public sealed record SignOutAdminEverywhereCommand(Guid UserId, string? Reason = null) : IRequest<Result>;

public sealed class SignOutAdminEverywhereCommandHandler(
    IApplicationDbContext db, IDateTimeProvider clock, ICurrentUser me, IAuditLogger audit, EndedAdminSessions ended,
    IUserAccessReset? access = null)
    : IRequestHandler<SignOutAdminEverywhereCommand, Result>
{
    public async Task<Result> Handle(SignOutAdminEverywhereCommand request, CancellationToken ct)
    {
        var owner = await db.Users.FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (owner is null || owner.Role != UserRole.Admin)
            return AdminSessionErrors.NotAnAdmin;

        var now = clock.UtcNow;
        owner.EndSessions(now);
        await RefreshTokenRevocation.RevokeAllAsync(db, owner.Id, now, ct);
        var reason = AdminSessionWords.Reason(request.Reason, "Signed out everywhere from the Security page");
        var endedIds = await AdminSessionEnding.EndAllAsync(db, ended, owner.Id, me.UserId, reason, now, ct);
        audit.Record(AdminAuditAction.SignOutAdminEverywhere, owner,
            $"Signed the account out everywhere: {endedIds.Count} session(s) ended, every token refused.", request.Reason);
        await db.SaveChangesAsync(ct);
        access?.Forget(owner.Id);
        return Result.Success();
    }
}

/// <summary>
/// Ends an admin session and keeps its address away from the admin routes and admin accounts for
/// <see cref="BlockedAddress.BlockFor"/>. Refused for the caller's own address. Audited as a block.
/// </summary>
public sealed record BlockAdminSessionAddressCommand(Guid SessionId, string? Reason = null) : IRequest<Result>;

public sealed class BlockAdminSessionAddressCommandHandler(
    IApplicationDbContext db, IDateTimeProvider clock, ICurrentUser me, IAuditLogger audit, EndedAdminSessions ended,
    BlockedAddresses blocked, IClientIpAddress? ip = null)
    : IRequestHandler<BlockAdminSessionAddressCommand, Result>
{
    public async Task<Result> Handle(BlockAdminSessionAddressCommand request, CancellationToken ct)
    {
        var session = await db.AdminSessions.FirstOrDefaultAsync(s => s.Id == request.SessionId, ct);
        if (session is null)
            return AdminSessionErrors.NotFound;
        var owner = await db.Users.FirstOrDefaultAsync(u => u.Id == session.UserId, ct);
        if (owner is null || owner.Role != UserRole.Admin)
            return AdminSessionErrors.NotFound;
        if (session.AddressKey is not { } key)
            return AdminSessionErrors.NoAddress;
        if (AdminNetworkKeys.AddressKey(ip?.Current) == key)
            return AdminSessionErrors.OwnAddress;

        var now = clock.UtcNow;
        await AdminSessionEnding.EndAsync(db, ended, session, me.UserId,
            AdminSessionWords.Reason(request.Reason, "Ended and its address blocked from the Security page"), now, ct);
        if (!await db.BlockedAddresses.AnyAsync(b => b.AddressKey == key && b.BlockedAtUtc != null && b.UntilUtc > now, ct))
            db.BlockedAddresses.Add(BlockedAddress.Block(key,
                AdminSessionWords.Reason(request.Reason, $"Blocked from the Security page: a session of {owner.FullName}'s admin account"),
                me.UserId, now));
        audit.Record(AdminAuditAction.BlockAddress, owner,
            $"Ended {AdminSessionWords.Describe(session)} and blocked its address for {BlockedAddress.BlockFor.TotalDays:0} days.", request.Reason);
        await db.SaveChangesAsync(ct);
        blocked.Forget();
        return Result.Success();
    }
}

/// <summary>
/// Locks an admin account down from the Security page (<see cref="AdminLockdown"/>): every session ended, devices
/// retired, the password reset with a link to the account's inbox; with <paramref name="SessionId"/>, the passkeys added
/// since that session's sign-in removed and its address blocked. Audited as <see cref="AdminAuditAction.SecureAdminAccount"/>.
/// </summary>
public sealed record LockDownAdminCommand(Guid UserId, Guid? SessionId = null) : IRequest<Result>;

public sealed class LockDownAdminCommandHandler(
    IApplicationDbContext db, IDateTimeProvider clock, ICurrentUser me, AdminLockdown lockdown, EndedAdminSessions ended,
    IUserAccessReset? access = null)
    : IRequestHandler<LockDownAdminCommand, Result>
{
    public async Task<Result> Handle(LockDownAdminCommand request, CancellationToken ct)
    {
        var owner = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == request.UserId, ct);
        if (owner is null || owner.Role != UserRole.Admin)
            return AdminSessionErrors.NotAnAdmin;
        if (me.UserId is not { } actorId || await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == actorId, ct) is not { } actor)
            return AdminSessionErrors.NotAnAdmin;

        AdminSignIn? signIn = null;
        if (request.SessionId is { } sessionId)
        {
            var session = await db.AdminSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == owner.Id, ct);
            if (session is null)
                return AdminSessionErrors.NotFound;
            if (session.SignInId is { } signInId)
                signIn = await db.AdminSignIns.FirstOrDefaultAsync(s => s.Id == signInId, ct);
        }
        // Without a session named: nothing reached back for (no passkeys removed) and nothing blocked.
        signIn ??= AdminSignIn.Record(owner.Id, "console", null, "the Security page", null, null, clock.UtcNow);

        var endedIds = await lockdown.SecureAsync(signIn, ct, actor);
        foreach (var id in endedIds)
            ended.Add(id, clock.UtcNow);
        access?.Forget(owner.Id);
        return Result.Success();
    }
}

internal static class AdminSessionWords
{
    public static string Reason(string? given, string fallback)
        => string.IsNullOrWhiteSpace(given) ? fallback : given.Trim();

    public static string Describe(AdminSession s)
    {
        var place = string.Join(", ", new[] { s.City, s.Region, s.Country }.Where(p => !string.IsNullOrWhiteSpace(p)));
        var where = s.IpAddress is null ? "" : $" from {s.IpAddress}{(place.Length > 0 ? $" ({place})" : "")}";
        return $"a session ({s.Device}{where}, signed in {s.StartedAtUtc:d MMM HH:mm} UTC)";
    }
}

// ------------------------------------------------------------------------------------------------- where it is

/// <summary>
/// Looks up where the sessions waiting for it signed in from (<see cref="IGeoPlaceLookup"/>), a few a run, after the
/// sign-in has answered. A lookup that fails is tried again on the next run for an hour, then left unknown. The number
/// placed.
/// </summary>
public sealed record FillAdminSessionPlacesCommand : IRequest<Result<int>>
{
    public const int Batch = 20;
    public static readonly TimeSpan RetryFor = TimeSpan.FromHours(1);
}

public sealed class FillAdminSessionPlacesCommandHandler(IApplicationDbContext db, IDateTimeProvider clock, IGeoPlaceLookup places)
    : IRequestHandler<FillAdminSessionPlacesCommand, Result<int>>
{
    public async Task<Result<int>> Handle(FillAdminSessionPlacesCommand request, CancellationToken ct)
    {
        var waiting = await db.AdminSessions
            .Where(s => s.PlaceLookedUpAtUtc == null && s.IpAddress != null)
            .OrderBy(s => s.StartedAtUtc)
            .Take(FillAdminSessionPlacesCommand.Batch)
            .ToListAsync(ct);
        var placed = 0;
        foreach (var s in waiting)
        {
            var now = clock.UtcNow;
            var place = await places.PlaceForAsync(s.IpAddress!, ct);
            if (place is not null)
            {
                s.SetPlace(place.City, place.Region, place.Country, place.Network, now);
                placed++;
            }
            else if (now - s.StartedAtUtc > FillAdminSessionPlacesCommand.RetryFor)
            {
                s.SetPlace(null, null, null, null, now);
            }
        }
        if (waiting.Count > 0)
            await db.SaveChangesAsync(ct);
        return placed;
    }
}

/// <summary>Forgets the address and place of every admin session older than <see cref="AdminSession.KeepPlaceFor"/>.</summary>
public sealed record ForgetOldAdminSessionPlacesCommand : IRequest<Result<int>>;

public sealed class ForgetOldAdminSessionPlacesCommandHandler(IApplicationDbContext db, IDateTimeProvider clock)
    : IRequestHandler<ForgetOldAdminSessionPlacesCommand, Result<int>>
{
    public async Task<Result<int>> Handle(ForgetOldAdminSessionPlacesCommand request, CancellationToken ct)
    {
        var now = clock.UtcNow;
        var before = now - AdminSession.KeepPlaceFor;
        var forgotten = await db.AdminSessions
            .Where(s => s.StartedAtUtc < before && s.PlaceForgottenAtUtc == null)
            .ExecuteUpdateAsync(u => u
                .SetProperty(s => s.IpAddress, (string?)null)
                .SetProperty(s => s.City, (string?)null)
                .SetProperty(s => s.Region, (string?)null)
                .SetProperty(s => s.Country, (string?)null)
                .SetProperty(s => s.Network, (string?)null)
                .SetProperty(s => s.PlaceLookedUpAtUtc, s => s.PlaceLookedUpAtUtc ?? now)
                .SetProperty(s => s.PlaceForgottenAtUtc, now), ct);
        return forgotten;
    }
}
