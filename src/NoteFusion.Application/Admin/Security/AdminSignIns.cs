using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.ConsoleAlerts;
using NoteFusion.Application.Admin.PaymentAlerts;
using NoteFusion.Application.Admin.PhoneLock;
using NoteFusion.Application.Auth.Services;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Application.Outreach;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Security;

// Telling an admin's own sign-ins from an intruder's, and what happens when it was an intruder.
//
// Every sign-in to an admin account is recorded (AdminSignIn: the device as the browser names itself, hashes of the
// address). The security alert looks at each: the same device on the same network as a sign-in the admin made before is
// theirs; anything else is asked about by email, to every admin, the account's own with a link to answer. "It was me"
// makes that device and network known. "It was not me" secures the account at once (AdminLockdown): every session
// ended, access tokens included; remembered browsers and phone keys retired; any passkey added since that sign-in
// removed; the password replaced and a reset link sent to the admin's inbox; that address kept away from the admin
// routes and admin accounts for 30 days. The admin gets back in with their own passkey, or the reset link.
// An address that probes the admin routes is offered for the same block, from the email.

/// <summary>Hashes of a caller's address: the subscriber (to block) and its wider network (to recognise).</summary>
public static class AdminNetworkKeys
{
    /// <summary>The subscriber's hash: the address, or an IPv6 /64 (<see cref="NetworkAddress.Subscriber"/>).</summary>
    public static string? AddressKey(string? address) => Hash("address", NetworkAddress.Subscriber(address));

    /// <summary>
    /// The wider network's hash: an IPv4 /16 or an IPv6 /48, so a phone handed a new address by its carrier, or a laptop
    /// on the same office's line, is still the same place.
    /// </summary>
    public static string? NetworkKey(string? address)
    {
        if (string.IsNullOrWhiteSpace(address) || !IPAddress.TryParse(address.Trim(), out var ip))
            return Hash("network", address?.Trim());
        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();
        var bytes = ip.GetAddressBytes();
        var keep = ip.AddressFamily == AddressFamily.InterNetworkV6 ? 6 : 2;
        Array.Clear(bytes, keep, bytes.Length - keep);
        return Hash("network", $"{new IPAddress(bytes)}/{keep * 8}");
    }

    private static string? Hash(string kind, string? value)
        => string.IsNullOrWhiteSpace(value)
            ? null
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"nf-admin-{kind}:{value}"))).ToLowerInvariant();
}

/// <summary>The single-use links in the security emails: random, and only their hash is kept.</summary>
public static class AdminSecurityLinks
{
    public static string Hash(string token)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    public static string SignIn(string apiBaseUrl, string token) => $"{apiBaseUrl.TrimEnd('/')}/api/security/sign-ins/{Uri.EscapeDataString(token)}";

    public static string Block(string apiBaseUrl, string token) => $"{apiBaseUrl.TrimEnd('/')}/api/security/blocks/{Uri.EscapeDataString(token)}";
}

public static class AdminSignInRules
{
    /// <summary>How long a device and network stay known after the admin last used them.</summary>
    public static readonly TimeSpan Remember = TimeSpan.FromDays(180);

    /// <summary>
    /// The same device on the same network as one of the admin's own sign-ins in the last <see cref="Remember"/> (one
    /// that was known or that they confirmed). A sign-in with no address to read is never familiar.
    /// </summary>
    public static Task<bool> IsFamiliarAsync(IApplicationDbContext db, AdminSignIn signIn, CancellationToken ct)
    {
        if (signIn.NetworkKey is null)
            return Task.FromResult(false);
        var since = signIn.AtUtc - Remember;
        return db.AdminSignIns.AnyAsync(s =>
            s.Id != signIn.Id && s.UserId == signIn.UserId && s.AtUtc >= since && s.AtUtc <= signIn.AtUtc
            && (s.Status == AdminSignInStatus.Known || s.Status == AdminSignInStatus.Confirmed)
            && s.Device == signIn.Device && s.NetworkKey == signIn.NetworkKey, ct);
    }
}

/// <summary>Records a sign-in to an admin account, for the security alert to look at. Nothing for anyone else.</summary>
public static class AdminSignInRecorder
{
    public static AdminSignIn? Record(IApplicationDbContext db, User user, string method, string? client, IClientApp? app, IClientIpAddress? ip, DateTime utcNow)
    {
        if (user.Role != UserRole.Admin)
            return null;
        var address = ip?.Current;
        var signIn = AdminSignIn.Record(
            user.Id, method, client, app?.Platform ?? (client == "phone" ? "Phone app" : null),
            AdminNetworkKeys.AddressKey(address), AdminNetworkKeys.NetworkKey(address), utcNow);
        db.AdminSignIns.Add(signIn);
        return signIn;
    }
}

/// <summary>
/// The addresses kept away from the admin routes and admin accounts now, read again every <see cref="Refresh"/> (or at
/// once after a block). Single instance, as the probe log is.
/// </summary>
public sealed class BlockedAddresses
{
    public static readonly TimeSpan Refresh = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private HashSet<string> _keys = new(StringComparer.Ordinal);
    private DateTime _readAtUtc = DateTime.MinValue;

    public async Task<bool> IsBlockedAsync(IApplicationDbContext db, string? addressKey, DateTime utcNow, CancellationToken ct)
    {
        if (addressKey is null)
            return false;
        HashSet<string> keys;
        lock (_gate)
            keys = utcNow - _readAtUtc < Refresh && utcNow >= _readAtUtc ? _keys : null!;
        if (keys is null)
        {
            var read = await db.BlockedAddresses.AsNoTracking()
                .Where(b => b.BlockedAtUtc != null && b.UntilUtc > utcNow)
                .Select(b => b.AddressKey).ToListAsync(ct);
            keys = new HashSet<string>(read, StringComparer.Ordinal);
            lock (_gate)
            {
                _keys = keys;
                _readAtUtc = utcNow;
            }
        }
        return keys.Contains(addressKey);
    }

    /// <summary>A block was just made or started: read again on the next request.</summary>
    public void Forget()
    {
        lock (_gate)
            _readAtUtc = DateTime.MinValue;
    }
}

/// <summary>What the email's page shows about a sign-in, and whether it can still be answered.</summary>
public sealed record AdminSignInAskDto(string Admin, string Device, string Method, DateTime AtUtc, AdminSignInStatus Status, bool CanAnswer);

/// <summary>The sign-in a security email's link names, for its page (the link only asks; the page's buttons answer).</summary>
public sealed record GetAdminSignInAskQuery(string Token) : IRequest<Result<AdminSignInAskDto>>;

public sealed class GetAdminSignInAskQueryHandler : IRequestHandler<GetAdminSignInAskQuery, Result<AdminSignInAskDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;

    public GetAdminSignInAskQueryHandler(IApplicationDbContext db, IDateTimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<Result<AdminSignInAskDto>> Handle(GetAdminSignInAskQuery request, CancellationToken ct)
    {
        var hash = AdminSecurityLinks.Hash(request.Token ?? string.Empty);
        var found = await (
                from x in _db.AdminSignIns.AsNoTracking()
                join u in _db.Users.AsNoTracking() on x.UserId equals u.Id
                where x.TokenHash == hash
                select new { SignIn = x, u.FullName })
            .FirstOrDefaultAsync(ct);
        if (found is null)
            return AdminSecurityErrors.LinkNotFound;
        var s = found.SignIn;
        return new AdminSignInAskDto(found.FullName, s.Device, s.Method, s.AtUtc, s.Status, s.CanAnswer(hash, _clock.UtcNow));
    }
}

/// <summary>The account's admin answers the email: <paramref name="ItWasMe"/>, or the account is secured.</summary>
public sealed record AnswerAdminSignInCommand(string Token, bool ItWasMe) : IRequest<Result<AdminSignInStatus>>;

public sealed class AnswerAdminSignInCommandHandler : IRequestHandler<AnswerAdminSignInCommand, Result<AdminSignInStatus>>
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly AdminLockdown _lockdown;

    public AnswerAdminSignInCommandHandler(IApplicationDbContext db, IDateTimeProvider clock, AdminLockdown lockdown)
    {
        _db = db;
        _clock = clock;
        _lockdown = lockdown;
    }

    public async Task<Result<AdminSignInStatus>> Handle(AnswerAdminSignInCommand request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var hash = AdminSecurityLinks.Hash(request.Token ?? string.Empty);
        var signIn = await _db.AdminSignIns.FirstOrDefaultAsync(s => s.TokenHash == hash, ct);
        if (signIn is null)
            return AdminSecurityErrors.LinkNotFound;
        if (!signIn.CanAnswer(hash, now))
            return AdminSecurityErrors.LinkUsed;
        if (request.ItWasMe)
        {
            signIn.Confirm(now);
            await _db.SaveChangesAsync(ct);
            return AdminSignInStatus.Confirmed;
        }
        signIn.Deny(now);
        await _lockdown.SecureAsync(signIn, ct);
        return AdminSignInStatus.Denied;
    }
}

/// <summary>
/// "It was not me": the account is secured at once, and every admin is told. See the note at the top of this file.
/// </summary>
public sealed class AdminLockdown
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IPasswordHasher _hasher;
    private readonly ISecureTokenGenerator _tokens;
    private readonly IEmailSender _email;
    private readonly AuthSettings _auth;
    private readonly BlockedAddresses _blocked;
    private readonly AdminSecurityNotices _notices;

    public AdminLockdown(
        IApplicationDbContext db, IDateTimeProvider clock, IPasswordHasher hasher, ISecureTokenGenerator tokens, IEmailSender email,
        AuthSettings auth, BlockedAddresses blocked, AdminSecurityNotices notices)
    {
        _db = db;
        _clock = clock;
        _hasher = hasher;
        _tokens = tokens;
        _email = email;
        _auth = auth;
        _blocked = blocked;
        _notices = notices;
    }

    /// <summary>The passkeys this close before the sign-in still count as the intruder's (a clock's few seconds).</summary>
    private static readonly TimeSpan PasskeySlack = TimeSpan.FromMinutes(1);

    /// <param name="byAdmin">
    /// The admin who locked the account down from the console's Security page; null when the account's own admin said a
    /// sign-in was not them.
    /// </param>
    /// <returns>The admin sessions it ended.</returns>
    public async Task<IReadOnlyList<Guid>> SecureAsync(AdminSignIn signIn, CancellationToken ct, User? byAdmin = null)
    {
        var now = _clock.UtcNow;
        var user = await _db.Users.FirstAsync(u => u.Id == signIn.UserId, ct);

        // Every session: the refresh tokens, and the access tokens in hand (refused from now by their issue time).
        user.EndSessions(now);
        await RefreshTokenRevocation.RevokeAllAsync(_db, user.Id, now, ct);
        var sessions = await AdminSessionEnding.EndAllAsync(_db, null, user.Id, byAdmin?.Id, "The account was locked down", now, ct);
        await AdminCredentials.RevokeDevicesAsync(_db, user.Id, now, ct);
        var since = signIn.AtUtc - PasskeySlack;
        var passkeys = await _db.Passkeys.Where(p => p.UserId == user.Id && p.CreatedAtUtc >= since).ExecuteDeleteAsync(ct);

        // The password the intruder used no longer opens anything; the admin chooses a new one from their inbox.
        user.ChangePassword(_hasher.Hash(_tokens.GenerateToken()), now);
        var resetToken = _tokens.GenerateToken();
        user.SetPasswordResetToken(ResetHash(resetToken), now);

        var blocked = false;
        if (signIn.AddressKey is { } key && !await _db.BlockedAddresses.AnyAsync(b => b.AddressKey == key && b.BlockedAtUtc != null && b.UntilUtc > now, ct))
        {
            _db.BlockedAddresses.Add(BlockedAddress.Block(key, $"A sign-in to {user.FullName}'s admin account they said was not them", null, now));
            blocked = true;
        }
        var done = $"every session ended, devices retired, {passkeys} new passkey(s) removed, the password reset{(blocked ? ", the address blocked for 30 days" : "")}.";
        _db.AdminAuditLogs.Add(AdminAuditLog.Record(
            byAdmin?.Id ?? user.Id, byAdmin?.Email ?? user.Email, AdminAuditAction.SecureAdminAccount, user.Id, user.Email, null,
            byAdmin is null ? $"Said a sign-in ({signIn.Device}, {signIn.Method}) was not them: {done}" : $"Locked the account down from the Security page: {done}",
            null, now));
        await _db.SaveChangesAsync(ct);
        _blocked.Forget();

        var resetUrl = $"{_auth.ResetPasswordUrl.TrimEnd('/')}?token={Uri.EscapeDataString(resetToken)}&email={Uri.EscapeDataString(user.Email)}";
        await _email.SendPasswordResetAsync(new EmailRecipient(user.Email, user.FullName), resetUrl, ct);
        await _notices.SecuredAsync(user, signIn, passkeys, blocked, ct, byAdmin);
        return sessions;
    }

    /// <summary>The reset link's hash, as <c>ForgotPasswordCommand</c> keeps it.</summary>
    private static string ResetHash(string token)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
}

/// <summary>What the email's page shows about a proposed block.</summary>
public sealed record BlockAskDto(string Reason, DateTime CreatedAtUtc, bool Blocked, bool CanBlock);

public sealed record GetBlockAskQuery(string Token) : IRequest<Result<BlockAskDto>>;

public sealed class GetBlockAskQueryHandler : IRequestHandler<GetBlockAskQuery, Result<BlockAskDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;

    public GetBlockAskQueryHandler(IApplicationDbContext db, IDateTimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    public async Task<Result<BlockAskDto>> Handle(GetBlockAskQuery request, CancellationToken ct)
    {
        var hash = AdminSecurityLinks.Hash(request.Token ?? string.Empty);
        var block = await _db.BlockedAddresses.AsNoTracking().FirstOrDefaultAsync(b => b.TokenHash == hash, ct);
        if (block is null)
            return AdminSecurityErrors.LinkNotFound;
        var now = _clock.UtcNow;
        return new BlockAskDto(block.Reason, block.CreatedAtUtc, block.IsActive(now), block.CanStart(hash, now));
    }
}

/// <summary>An admin blocks an address that probed the admin routes, from the security email.</summary>
public sealed record StartBlockCommand(string Token) : IRequest<Result>;

public sealed class StartBlockCommandHandler : IRequestHandler<StartBlockCommand, Result>
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly BlockedAddresses _blocked;

    public StartBlockCommandHandler(IApplicationDbContext db, IDateTimeProvider clock, BlockedAddresses blocked)
    {
        _db = db;
        _clock = clock;
        _blocked = blocked;
    }

    public async Task<Result> Handle(StartBlockCommand request, CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var hash = AdminSecurityLinks.Hash(request.Token ?? string.Empty);
        var block = await _db.BlockedAddresses.FirstOrDefaultAsync(b => b.TokenHash == hash, ct);
        if (block is null)
            return AdminSecurityErrors.LinkNotFound;
        if (!block.CanStart(hash, now))
            return AdminSecurityErrors.LinkUsed;
        block.Start(null, now);
        // The audit log names an actor: the emailed link is the admins', so the first admin stands for them.
        var admin = await _db.Users.AsNoTracking().Where(u => u.Role == UserRole.Admin).OrderBy(u => u.CreatedAt)
            .Select(u => new { u.Id, u.Email }).FirstOrDefaultAsync(ct);
        if (admin is not null)
            _db.AdminAuditLogs.Add(AdminAuditLog.Record(admin.Id, admin.Email, AdminAuditAction.BlockAddress, null, null, null,
                $"Blocked an address from the admin routes and admin accounts for 30 days, from the security email: {block.Reason}.", null, now));
        await _db.SaveChangesAsync(ct);
        _blocked.Forget();
        return Result.Success();
    }
}

public static class AdminSecurityErrors
{
    public static readonly Error LinkNotFound = Error.NotFound("SECURITY_LINK_NOT_FOUND", "That link doesn't work. Use the newest email we sent.");
    public static readonly Error LinkUsed = Error.Validation("SECURITY_LINK_USED", "That link has been used or has run out.");
}

/// <summary>
/// The security emails, to every admin (and the console and phones for the account being secured): written here, sent by
/// the security alert and by <see cref="AdminLockdown"/>.
/// </summary>
public sealed class AdminSecurityNotices
{
    private readonly IApplicationDbContext _db;
    private readonly IEmailSender _email;
    private readonly IWebPushSender _webPush;
    private readonly IPushSender _push;
    private readonly OutreachSettings _links;
    private readonly AdminAlertPlaces? _places;

    public AdminSecurityNotices(IApplicationDbContext db, IEmailSender email, IWebPushSender webPush, IPushSender push, OutreachSettings links,
        AdminAlertPlaces? places = null)
    {
        _places = places;
        _db = db;
        _email = email;
        _webPush = webPush;
        _push = push;
        _links = links;
    }

    private Task<List<User>> AdminsAsync(CancellationToken ct)
        => _db.Users.AsNoTracking().Where(u => u.Role == UserRole.Admin && u.IsActive).ToListAsync(ct);

    private static string When(DateTime utc) => $"{utc:ddd d MMM, HH:mm} UTC";

    private static string Enc(string s) => WebUtility.HtmlEncode(s);

    /// <summary>The device row of an alert email, in the device's own words ("On a device that says it is …").</summary>
    private static string DeviceRow(string? device)
        => AdminDevice.Known(device) is { } d
            ? $"<p>{char.ToUpperInvariant(AdminDevice.SaysItIs[0])}{AdminDevice.SaysItIs[1..]} <strong>{Enc(d)}</strong></p>"
            : "<p>The device did not say what it is.</p>";

    /// <summary>A sign-in from a device or network the admin has not used: theirs to answer, everyone told.</summary>
    public async Task NewDeviceAsync(User owner, AdminSignIn signIn, string token, CancellationToken ct)
    {
        var session = await _db.AdminSessions.FirstOrDefaultAsync(s => s.SignInId == signIn.Id, ct);
        var rows = new List<string> { DeviceRow(session?.DeviceDetail ?? AdminDevice.Known(session?.Device) ?? signIn.Device) };
        if (!string.IsNullOrWhiteSpace(session?.IpAddress))
            rows.Add($"<p>Address: <strong>{Enc(session.IpAddress)}</strong></p>");
        if (session is not null && _places is not null)
        {
            var place = AdminAlertPlaces.Long(await _places.ForSessionAsync(session, ct));
            if (place is not null)
                rows.Add($"<p>Place: <strong>{Enc(place)}</strong></p>");
            await _db.SaveChangesAsync(ct);
        }
        rows.Add($"<p>Signed in with {Enc(MethodWords(signIn.Method))}, {Enc(When(signIn.AtUtc))}.</p>");
        var facts = string.Concat(rows);
        foreach (var admin in await AdminsAsync(ct))
        {
            var mine = admin.Id == owner.Id;
            await _email.SendAdminSecurityAsync(
                new EmailRecipient(admin.Email, admin.FullName),
                mine ? "Was this you? A new sign-in to your NoteFusion admin account" : $"New sign-in to {First(owner)}'s admin account",
                mine ? "Was this you?" : $"{First(owner)} signed in from a new device",
                mine
                    ? facts + "<p>This device and network haven't signed in to your admin account before. If it was you, say so and it won't be asked again. If it wasn't, we'll sign out every session, reset your password and block that address.</p>"
                    : facts + $"<p>{Enc(First(owner))} has been asked whether it was them. If they say no, the account is secured at once and you'll get another email.</p>",
                mine ? "Review this sign-in" : null,
                mine ? AdminSecurityLinks.SignIn(_links.ApiBaseUrl, token) : null,
                ct);
        }
    }

    /// <summary>An address probing the admin routes, with a link to block it.</summary>
    public async Task ProbedAsync(AdminProbe probe, GeoPlace? place, string token, CancellationToken ct)
    {
        var rows = new List<string> { $"<p>Address: <strong>{Enc(probe.LastAddress ?? probe.Address)}</strong></p>" };
        if (AdminAlertPlaces.Long(place) is { } where)
            rows.Add($"<p>Place: <strong>{Enc(where)}</strong></p>");
        if (AdminDevice.Known(probe.LastDevice) is not null)
            rows.Add(DeviceRow(probe.LastDevice));
        if (probe.Paths is { Count: > 0 })
            rows.Add("<p>Tried:</p><ul>" + string.Concat(probe.Paths.Select(p => $"<li>{Enc(p)}</li>")) + "</ul>");
        var facts = string.Concat(rows);
        foreach (var admin in await AdminsAsync(ct))
            await _email.SendAdminSecurityAsync(
                new EmailRecipient(admin.Email, admin.FullName),
                "Someone is trying the NoteFusion admin routes",
                "Admin routes are being probed",
                $"<p>{probe.Requests} requests to admin routes were turned away in {(int)AdminProbeLog.Window.TotalMinutes} minutes from one address. Nothing got in: no admin account was used.</p>{facts}<p>You can keep that address away from the admin routes and every admin account for 30 days.</p>",
                "Review and block",
                AdminSecurityLinks.Block(_links.ApiBaseUrl, token),
                ct);
    }

    /// <summary>An admin account locked by wrong passwords.</summary>
    public async Task LockedOutAsync(string fullName, IReadOnlyList<(AdminFailedAttempt Attempt, GeoPlace? Place)> attempts, CancellationToken ct)
    {
        var list = attempts.Count == 0
            ? ""
            : "<p>The wrong passwords, newest first:</p><ul>" + string.Concat(attempts.Select(a =>
            {
                var bits = new List<string?> { a.Attempt.Address, AdminAlertPlaces.Long(a.Place), AdminDevice.Said(a.Attempt.Device), $"at {When(a.Attempt.AtUtc)}", $"on {a.Attempt.Where}" };
                return $"<li>{string.Join(" · ", bits.Where(b => !string.IsNullOrWhiteSpace(b)).Select(b => Enc(b!)))}</li>";
            })) + "</ul>";
        foreach (var admin in await AdminsAsync(ct))
            await _email.SendAdminSecurityAsync(
                new EmailRecipient(admin.Email, admin.FullName),
                $"Wrong passwords on {FirstName(fullName)}'s admin account",
                "Wrong passwords on an admin account",
                $"<p>{User.MaxFailedLoginAttempts} wrong passwords in a row: {Enc(FirstName(fullName))}'s sign-in is locked for {(int)User.LockoutDuration.TotalMinutes} minutes. If that wasn't {Enc(FirstName(fullName))}, someone has the address and is guessing; a passkey keeps them out of the console.</p>{list}",
                null, null, ct);
    }

    /// <summary>The account was secured: everyone told, by email, on the console and on their phones.</summary>
    public async Task SecuredAsync(User owner, AdminSignIn signIn, int passkeysRemoved, bool blocked, CancellationToken ct, User? byAdmin = null)
    {
        var done = "<ul><li>Every session was signed out, on every device.</li><li>Remembered browsers and phone keys were retired.</li>"
                   + (passkeysRemoved > 0 ? $"<li>{passkeysRemoved} passkey(s) added since that sign-in were removed.</li>" : "")
                   + "<li>The password was replaced; a link to choose a new one went to the account's inbox.</li>"
                   + (blocked ? "<li>That address can't reach the admin routes or any admin account for 30 days.</li>" : "")
                   + "</ul>";
        foreach (var admin in await AdminsAsync(ct))
        {
            var mine = admin.Id == owner.Id;
            await _email.SendAdminSecurityAsync(
                new EmailRecipient(admin.Email, admin.FullName),
                mine ? "Your NoteFusion admin account is secured" : $"{First(owner)}'s admin account was secured",
                mine ? "Your account is secured" : $"{First(owner)}'s account was secured",
                (byAdmin is null
                    ? $"<p>{Enc(mine ? "You said" : First(owner) + " said")} the sign-in from <strong>{Enc(signIn.Device)}</strong> ({Enc(When(signIn.AtUtc))}) wasn't them.</p>{done}"
                    : $"<p>{Enc(admin.Id == byAdmin.Id ? "You" : First(byAdmin))} locked {Enc(mine ? "your" : First(owner) + "'s")} admin account down from the console's Security page.</p>{done}")
                + (mine ? "<p>Sign back in with your passkey, or choose a new password from the reset email.</p>" : ""),
                null, null, ct);
        }
        var alert = new WebPushNotification("Admin account secured",
            byAdmin is null
                ? $"{First(owner)} said a sign-in wasn't them: every session ended, the password reset."
                : $"{First(byAdmin)} locked {First(owner)}'s account down: every session ended, the password reset.",
            "nf-security-secured", "/security", "security");
        await AdminConsolePush.SendToAdminsAsync(_db, _webPush, alert, ct);
        var phones = await AdminAlertDevices.ReadAsync(AdminAlertDevices.Query(_db), _db, ct);
        if (phones.Count > 0)
            await _push.SendToDevicesAsync(phones.Select(p => p.Token).ToList(), new PushMessage(
                alert.Title, alert.Body, new Dictionary<string, string> { ["kind"] = "security" },
                Sound: "default", ChannelId: "admin-activity", TimeToLiveSeconds: SendAdminSecurityAlertsCommand.TimeToLiveSeconds), ct);
    }

    private static string MethodWords(string method) => method switch
    {
        "passkey" => "a passkey",
        "google" => "Google",
        "email_code" => "an emailed code",
        _ => "the password",
    };

    private static string First(User u) => FirstName(u.FullName);

    private static string FirstName(string? fullName) => string.IsNullOrWhiteSpace(fullName) ? "An admin" : fullName.Trim().Split(' ')[0];
}
