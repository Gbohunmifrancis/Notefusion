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

    public SendAdminSecurityAlertsCommandHandler(
        IApplicationDbContext db, IWebPushSender webPush, IPushSender push, AdminProbeLog probes, IDateTimeProvider clock,
        ILogger<SendAdminSecurityAlertsCommandHandler> logger, AdminSecurityNotices? notices = null, ISecureTokenGenerator? tokens = null)
    {
        _db = db;
        _webPush = webPush;
        _push = push;
        _probes = probes;
        _clock = clock;
        _logger = logger;
        _notices = notices;
        _tokens = tokens;
    }

    public async Task<Result<AdminSecurityRun>> Handle(SendAdminSecurityAlertsCommand request, CancellationToken ct)
    {
        var (after, until) = (request.AfterUtc, request.UntilUtc);
        var admins = _db.Users.Where(u => u.Role == UserRole.Admin);

        var signIns = await (
                from a in _db.UserActivities.AsNoTracking()
                join u in admins on a.UserId equals u.Id
                where a.Name == UserActivity.SignIn && a.OccurredAtUtc > after && a.OccurredAtUtc <= until
                orderby a.OccurredAtUtc
                select new { u.FullName, a.Detail, a.Client })
            .Take(SendAdminSecurityAlertsCommand.MaxPerRun).ToListAsync(ct);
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
            .Select(u => u.FullName)
            .Take(SendAdminSecurityAlertsCommand.MaxPerRun).ToListAsync(ct);
        var probes = _probes.Drain(_clock.UtcNow);
        var asked = await AskAboutNewDevicesAsync(ct);
        await EmailAsync(probes, lockouts, ct);

        var alerts = new List<WebPushNotification>();
        alerts.AddRange(signIns.Select(s => AdminSecurityAlertCopy.SignIn(s.FullName, s.Detail, s.Client)));
        alerts.AddRange(browsers.Select(b => AdminSecurityAlertCopy.BrowserRemembered(b.FullName, b.Label)));
        alerts.AddRange(passkeys.Select(p => AdminSecurityAlertCopy.PasskeyAdded(p.FullName, p.Name)));
        alerts.AddRange(lockouts.Select(AdminSecurityAlertCopy.LockedOut));
        if (probes.Count > 0)
        {
            // The addresses go to the log, not to a lock screen.
            _logger.LogWarning("Admin routes probed: {Probes}.", string.Join(", ", probes.Select(p => $"{p.Requests} refused from {p.Address}")));
            alerts.Add(AdminSecurityAlertCopy.Probed(probes.Sum(p => p.Requests), probes.Count));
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
    private async Task EmailAsync(IReadOnlyList<AdminProbe> probes, IReadOnlyList<string> lockouts, CancellationToken ct)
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
            await _notices.ProbedAsync(probe.Requests, token, ct);
        }
        foreach (var name in lockouts)
            await _notices.LockedOutAsync(name, ct);
    }
}

/// <summary>What the security alerts say, on the console and on a phone alike (the payment alert's lengths).</summary>
public static class AdminSecurityAlertCopy
{
    public const int TitleMax = PaymentPushCopy.TitleMax;
    public const int BodyMax = PaymentPushCopy.BodyMax;

    private const string Url = "/settings";
    private const string Kind = "security";

    /// <param name="detail">The sign-in's activity detail, <c>method=password</c>.</param>
    /// <param name="client">"phone", "web" or null (<see cref="UserActivity.Client"/>).</param>
    public static WebPushNotification SignIn(string? fullName, string? detail, string? client)
    {
        var how = detail switch
        {
            "method=passkey" => "with a passkey",
            "method=google" => "with Google",
            "method=email_code" => "with an emailed code",
            _ => "with the password",
        };
        var where = client == "phone" ? "on the phone app" : "on the web";
        return New("Admin sign-in", $"{First(fullName)} signed in {where} {how}. Not you? Change the password.", "nf-security-signin");
    }

    public static WebPushNotification BrowserRemembered(string? fullName, string? label)
        => New("New browser remembered",
            $"{(string.IsNullOrWhiteSpace(label) ? "A browser" : label.Trim())} can now open {First(fullName)}’s console. Not you? Forget it in Settings.",
            "nf-security-browser");

    public static WebPushNotification PasskeyAdded(string? fullName, string? name)
        => New("Passkey added",
            $"“{(string.IsNullOrWhiteSpace(name) ? "Passkey" : name.Trim())}” now opens {First(fullName)}’s console. Not you? Remove it in Settings.",
            "nf-security-passkey");

    public static WebPushNotification LockedOut(string? fullName)
        => New("Wrong passwords on an admin account",
            $"{User.MaxFailedLoginAttempts} wrong passwords: {First(fullName)}’s sign-in is locked for {(int)User.LockoutDuration.TotalMinutes} minutes. Was it you?",
            "nf-security-lockout");

    public static WebPushNotification Probed(int requests, int addresses)
        => New("Admin routes are being probed",
            $"{requests} refused requests in {(int)AdminProbeLog.Window.TotalMinutes} minutes from {(addresses == 1 ? "one address" : $"{addresses} addresses")}. Nothing got in.",
            "nf-security-probe");

    private static WebPushNotification New(string title, string body, string tag)
        => new(Clip(title, TitleMax), Clip(body, BodyMax), tag, Url, Kind);

    private static string First(string? fullName)
        => string.IsNullOrWhiteSpace(fullName) ? "An admin" : fullName.Trim().Split(' ')[0];

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
}
