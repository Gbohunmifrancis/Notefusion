using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Admin.ConsoleAlerts;
using NoteFusion.Application.Admin.PaymentAlerts;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Security;

/// <summary>What one run of the security alert told the admins.</summary>
/// <param name="Asked">Admin sign-ins from a new device or network the admin was emailed about.</param>
public sealed record AdminSecurityRun(int SignIns, int Browsers, int Passkeys, int Probes, int Lockouts = 0, int Asked = 0)
{
    public static readonly AdminSecurityRun Nothing = new(0, 0, 0, 0);
    public int Total => SignIns + Browsers + Passkeys + Probes + Lockouts + Asked;
}

/// <summary>
/// Tells every admin, on the console and on their phones, what an intruder would have to do to get in, as it happens:
/// an admin signed in, a browser was remembered, a passkey was added (rows created in
/// (<paramref name="AfterUtc"/>, <paramref name="UntilUtc"/>], the worker keeping the window moving so each is told
/// once), an admin account locked by wrong passwords, and admin routes being probed (<see cref="AdminProbeLog"/>). The admin's own are told too: that it was them is
/// theirs to say. Best effort: a push that fails is not tried again, and the audit log and activity log hold it anyway.
/// </summary>
public sealed record SendAdminSecurityAlertsCommand(DateTime AfterUtc, DateTime UntilUtc) : IRequest<Result<AdminSecurityRun>>
{
    /// <summary>At most this many of each kind in one run.</summary>
    public const int MaxPerRun = 5;

    public const int TimeToLiveSeconds = 3600;
}

public sealed class SendAdminSecurityAlertsCommandHandler : IRequestHandler<SendAdminSecurityAlertsCommand, Result<AdminSecurityRun>>
{
    private readonly IApplicationDbContext _db;
    private readonly IWebPushSender _webPush;
    private readonly IPushSender _push;
    private readonly AdminProbeLog _probes;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<SendAdminSecurityAlertsCommandHandler> _logger;
    private readonly AdminSecurityNotices? _notices;
    private readonly ISecureTokenGenerator? _tokens;
    private readonly AdminAlertPlaces? _places;
    private readonly AdminFailedSignIns? _failed;

    public SendAdminSecurityAlertsCommandHandler(
        IApplicationDbContext db, IWebPushSender webPush, IPushSender push, AdminProbeLog probes, IDateTimeProvider clock,
        ILogger<SendAdminSecurityAlertsCommandHandler> logger, AdminSecurityNotices? notices = null, ISecureTokenGenerator? tokens = null,
        AdminAlertPlaces? places = null, AdminFailedSignIns? failed = null)
    {
        _failed = failed;
        _db = db;
        _webPush = webPush;
        _push = push;
        _probes = probes;
        _clock = clock;
        _logger = logger;
        _notices = notices;
        _tokens = tokens;
        _places = places;
    }

    public async Task<Result<AdminSecurityRun>> Handle(SendAdminSecurityAlertsCommand request, CancellationToken ct)
    {
        var (after, until) = (request.AfterUtc, request.UntilUtc);
        var admins = _db.Users.Where(u => u.Role == UserRole.Admin);

        var signInRows = await (
                from a in _db.AdminSessions
                join u in admins on a.UserId equals u.Id
                where a.StartedAtUtc > after && a.StartedAtUtc <= until
                orderby a.StartedAtUtc
                select new { Session = a, u.FullName })
            .Take(SendAdminSecurityAlertsCommand.MaxPerRun).ToListAsync(ct);
        var signIns = new List<WebPushNotification>();
        foreach (var row in signInRows)
        {
            var s = row.Session;
            // The admin's own device on a network it signed in on before (known or confirmed) rings no one: only a
            // sign-in the alerts have not seen is told. The Security page still lists every session.
            if (s.SignInId is { } signInId
                && await _db.AdminSignIns.FirstOrDefaultAsync(x => x.Id == signInId, ct) is { } signIn
                && await AdminSignInRules.IsFamiliarAsync(_db, signIn, ct))
                continue;
            var place = _places is null ? null : AdminAlertPlaces.Short(await _places.ForSessionAsync(s, ct));
            signIns.Add(AdminSecurityAlertCopy.SignIn(row.FullName, s.Method, s.Client, place, s.DeviceDetail ?? s.Device));
        }
        if (signInRows.Count > 0)
            await _db.SaveChangesAsync(ct);
        var browsers = await (
                from b in _db.AdminTrustedBrowsers.AsNoTracking()
                join u in admins on b.UserId equals u.Id
                where b.CreatedAtUtc > after && b.CreatedAtUtc <= until
                orderby b.CreatedAtUtc
                select new { u.FullName, b.Label })
            .Take(SendAdminSecurityAlertsCommand.MaxPerRun).ToListAsync(ct);
        var passkeys = await (
                from p in _db.Passkeys.AsNoTracking()
                join u in admins on p.UserId equals u.Id
                where p.CreatedAtUtc > after && p.CreatedAtUtc <= until
                orderby p.CreatedAtUtc
                select new { u.FullName, p.Name })
            .Take(SendAdminSecurityAlertsCommand.MaxPerRun).ToListAsync(ct);
        // Five wrong passwords lock an account's sign-in until LockoutEndAt: the moment it locked is that less the
        // lockout's length. On an admin's account that is someone guessing (or the admin, who then knows).
        var (lockedAfter, lockedUntil) = (after + User.LockoutDuration, until + User.LockoutDuration);
        var lockouts = await admins.AsNoTracking()
            .Where(u => u.LockoutEndAt > lockedAfter && u.LockoutEndAt <= lockedUntil)
            .OrderBy(u => u.LockoutEndAt)
            .Select(u => new LockedAccount(u.Id, u.FullName))
            .Take(SendAdminSecurityAlertsCommand.MaxPerRun).ToListAsync(ct);
        var probes = _probes.Drain(_clock.UtcNow);
        var asked = await AskAboutNewDevicesAsync(ct);
        await EmailAsync(probes, lockouts, ct);

        var alerts = new List<WebPushNotification>();
        alerts.AddRange(signIns);
        alerts.AddRange(browsers.Select(b => AdminSecurityAlertCopy.BrowserRemembered(b.FullName, b.Label)));
        alerts.AddRange(passkeys.Select(p => AdminSecurityAlertCopy.PasskeyAdded(p.FullName, p.Name)));
        foreach (var locked in lockouts)
            alerts.Add(AdminSecurityAlertCopy.LockedOut(locked.FullName, await LastAttemptAsync(locked.Id, ct)));
        if (probes.Count > 0)
        {
            // The addresses go to the log, not to a lock screen.
            _logger.LogWarning("Admin routes probed: {Probes}.", string.Join(", ", probes.Select(p => $"{p.Requests} refused from {p.Address}")));
            var place = probes.Count == 1 && _places is not null
                ? AdminAlertPlaces.Short(await _places.ForAddressAsync(probes[0].LastAddress ?? probes[0].Address, ct))
                : null;
            alerts.Add(AdminSecurityAlertCopy.Probed(probes.Sum(p => p.Requests), probes.Count, place));
        }
        if (alerts.Count == 0)
            return AdminSecurityRun.Nothing with { Asked = asked };

        var phones = await AdminAlertDevices.ReadAsync(AdminAlertDevices.Query(_db), _db, ct);
        foreach (var alert in alerts)
        {
            await AdminConsolePush.SendToAdminsAsync(_db, _webPush, alert, ct);
            if (phones.Count > 0)
                await _push.SendToDevicesAsync(phones.Select(p => p.Token).ToList(), new PushMessage(
                    alert.Title, alert.Body, new Dictionary<string, string> { ["kind"] = "security" },
                    Sound: "default", ChannelId: "admin-activity", TimeToLiveSeconds: SendAdminSecurityAlertsCommand.TimeToLiveSeconds), ct);
        }
        return new AdminSecurityRun(signIns.Count, browsers.Count, passkeys.Count, probes.Count, lockouts.Count, asked);
    }

    /// <summary>
    /// Each new admin sign-in: known when it is the admin's own device on a network they have used, else asked about by
    /// email (the account's own admin with a link to answer, every other admin told).
    /// </summary>
    private async Task<int> AskAboutNewDevicesAsync(CancellationToken ct)
    {
        if (_notices is null || _tokens is null)
            return 0;
        var fresh = await _db.AdminSignIns.Where(s => s.Status == AdminSignInStatus.New)
            .OrderBy(s => s.AtUtc).Take(SendAdminSecurityAlertsCommand.MaxPerRun * 4).ToListAsync(ct);
        var asks = new List<(AdminSignIn SignIn, string Token)>();
        foreach (var signIn in fresh)
        {
            if (await AdminSignInRules.IsFamiliarAsync(_db, signIn, ct))
            {
                signIn.MarkKnown();
                continue;
            }
            var token = _tokens.GenerateToken();
            signIn.Ask(AdminSecurityLinks.Hash(token), _clock.UtcNow);
            asks.Add((signIn, token));
        }
        if (fresh.Count == 0)
            return 0;
        // Saved before the email goes, so a link is never sent for a question that is not on record.
        await _db.SaveChangesAsync(ct);
        foreach (var (signIn, token) in asks)
        {
            var owner = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == signIn.UserId, ct);
            if (owner is not null)
                await _notices.NewDeviceAsync(owner, signIn, token, ct);
        }
        return asks.Count;
    }

    /// <summary>The quick mail beside the pushes: a probing address (with a block to start) and an account locked by wrong passwords.</summary>
    private async Task EmailAsync(IReadOnlyList<AdminProbe> probes, IReadOnlyList<LockedAccount> lockouts, CancellationToken ct)
    {
        if (_notices is null || _tokens is null)
            return;
        var now = _clock.UtcNow;
        foreach (var probe in probes)
        {
            var key = AdminNetworkKeys.AddressKey(probe.Address);
            if (key is null || await _db.BlockedAddresses.AnyAsync(b => b.AddressKey == key && b.BlockedAtUtc != null && b.UntilUtc > now, ct))
                continue;
            var token = _tokens.GenerateToken();
            _db.BlockedAddresses.Add(BlockedAddress.Propose(key,
                $"{probe.Requests} refused admin requests in {(int)AdminProbeLog.Window.TotalMinutes} minutes", AdminSecurityLinks.Hash(token), now));
            await _db.SaveChangesAsync(ct);
            await _notices.ProbedAsync(probe, _places is null ? null : await _places.ForAddressAsync(probe.LastAddress ?? probe.Address, ct), token, ct);
        }

        foreach (var locked in lockouts)
        {
            var attempts = new List<(AdminFailedAttempt Attempt, GeoPlace? Place)>();
            foreach (var attempt in _failed?.Recent(locked.Id) ?? [])
                attempts.Add((attempt, _places is null ? null : await _places.ForAddressAsync(attempt.Address, ct)));
            await _notices.LockedOutAsync(locked.FullName, attempts, ct);
        }
    }

    private sealed record LockedAccount(Guid Id, string FullName);

    /// <summary>The newest wrong password's place and device for a lock screen ("Ikeja, Nigeria, curl/8.4.0"), never its address.</summary>
    private async Task<string?> LastAttemptAsync(Guid userId, CancellationToken ct)
    {
        if (_failed?.Recent(userId) is not { Count: > 0 } recent)
            return null;
        var attempt = recent[0];
        var place = _places is null ? null : AdminAlertPlaces.Short(await _places.ForAddressAsync(attempt.Address, ct));
        var parts = new[] { place, AdminDevice.Quoted(attempt.Device) }.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

}

/// <summary>What the security alerts say, on the console and on a phone alike (the payment alert's lengths).</summary>
public static class AdminSecurityAlertCopy
{
    public const int TitleMax = PaymentPushCopy.TitleMax;
    public const int BodyMax = PaymentPushCopy.BodyMax;

    private const string Url = "/settings";
    private const string Kind = "security";

    /// <param name="method">The sign-in's method, with or without the activity detail's <c>method=</c> prefix.</param>
    /// <param name="client">The session's client: <see cref="ClientKinds.App"/>, <see cref="ClientKinds.Web"/> or null.</param>
    /// <param name="place">Where it was ("Ikeja, Nigeria"), never an address.</param>
    /// <param name="device">The device line ("Chrome 131 on Windows 11"), told as the device's own word; "Unknown device" is none.</param>
    public static WebPushNotification SignIn(string? fullName, string? method, string? client, string? place = null, string? device = null)
    {
        var how = (method?.StartsWith("method=", StringComparison.Ordinal) == true ? method["method=".Length..] : method) switch
        {
            "passkey" => "a passkey",
            "google" => "Google",
            "email_code" => "an emailed code",
            _ => "the password",
        };
        place = string.IsNullOrWhiteSpace(place) ? null : place.Trim();
        device = AdminDevice.Quoted(device);
        if (place is null && device is null)
        {
            var where = client == ClientKinds.App ? "on the phone app" : "on the web";
            return New("Admin sign-in", $"{First(fullName)} signed in {where} with {how}. Not you? Change the password.", "nf-security-signin");
        }
        var body = $"{First(fullName)} signed in with {how}" + (place is null ? "" : $" from {place}") + (device is null ? "" : place is null ? $" {device}" : $", {device}") + ".";
        const string Ask = " Not you? Change the password.";
        if (body.Length + Ask.Length <= BodyMax)
            body += Ask;
        return New("Admin sign-in", body, "nf-security-signin");
    }

    public static WebPushNotification BrowserRemembered(string? fullName, string? label)
        => New("New browser remembered",
            $"{(string.IsNullOrWhiteSpace(label) ? "A browser" : label.Trim())} can now open {First(fullName)}’s console. Not you? Forget it in Settings.",
            "nf-security-browser");

    public static WebPushNotification PasskeyAdded(string? fullName, string? name)
        => New("Passkey added",
            $"“{(string.IsNullOrWhiteSpace(name) ? "Passkey" : name.Trim())}” now opens {First(fullName)}’s console. Not you? Remove it in Settings.",
            "nf-security-passkey");

    /// <param name="last">Where and on what device the newest wrong password came from ("Ikeja, Nigeria, on “curl/8.4.0”"), never an address.</param>
    public static WebPushNotification LockedOut(string? fullName, string? last = null)
        => New("Wrong passwords on an admin account",
            $"{User.MaxFailedLoginAttempts} wrong passwords: {First(fullName)}’s sign-in is locked for {(int)User.LockoutDuration.TotalMinutes} minutes. "
            + (string.IsNullOrWhiteSpace(last) ? "Was it you?" : $"Last: {last.Trim()}."),
            "nf-security-lockout");

    public static WebPushNotification Probed(int requests, int addresses, string? place = null)
        => New("Admin routes are being probed",
            $"{requests} refused requests in {(int)AdminProbeLog.Window.TotalMinutes} minutes from {(addresses == 1 ? place ?? "one address" : $"{addresses} addresses")}. Nothing got in.",
            "nf-security-probe");

    private static WebPushNotification New(string title, string body, string tag)
        => new(Clip(title, TitleMax), Clip(body, BodyMax), tag, Url, Kind);

    private static string First(string? fullName)
        => string.IsNullOrWhiteSpace(fullName) ? "An admin" : fullName.Trim().Split(' ')[0];

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
}
