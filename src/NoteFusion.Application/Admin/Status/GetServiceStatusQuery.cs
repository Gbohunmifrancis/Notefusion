using System.Collections.Concurrent;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Status;

public sealed record ServiceStatusRowDto(
    string Key, string Name, string Status, string Detail, int? LatencyMs, DateTime? BadSinceUtc, double? Uptime7Days);

public sealed record ServiceStatusGroupDto(string Name, string Status, IReadOnlyList<ServiceStatusRowDto> Services);

public sealed record ServiceIncidentDto(
    Guid Id, string ServiceName, string Status, DateTime StartedAtUtc, DateTime? EndedAtUtc, string Detail, string LastDetail);

public sealed record ServiceStatusDto(
    string Status,
    bool Enabled,
    int IntervalSeconds,
    DateTime? CheckedAtUtc,
    int AdminsAlerted,
    IReadOnlyList<ServiceStatusGroupDto> Groups,
    IReadOnlyList<ServiceIncidentDto> Incidents);

/// <summary>
/// The console's Status page: the last run's looks (a fresh run with <see cref="Fresh"/>, or when none is recent), each
/// service's open incident and week's uptime, and the week's incidents.
/// </summary>
public sealed record GetServiceStatusQuery(bool Fresh = false) : IRequest<Result<ServiceStatusDto>>;

public sealed class GetServiceStatusQueryHandler : IRequestHandler<GetServiceStatusQuery, Result<ServiceStatusDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ServiceStatusRunner _runner;
    private readonly ServiceStatusMemory _memory;
    private readonly ServiceStatusSettings _settings;
    private readonly IDateTimeProvider _clock;

    public GetServiceStatusQueryHandler(
        IApplicationDbContext db, ServiceStatusRunner runner, ServiceStatusMemory memory, ServiceStatusSettings settings,
        IDateTimeProvider clock)
    {
        _db = db;
        _runner = runner;
        _memory = memory;
        _settings = settings;
        _clock = clock;
    }

    public async Task<Result<ServiceStatusDto>> Handle(GetServiceStatusQuery request, CancellationToken ct)
    {
        var stale = _memory.CheckedAtUtc is not { } at || _clock.UtcNow - at > _settings.Interval * 3;
        if (request.Fresh || stale)
            await _runner.RunAsync(ct);

        var now = _clock.UtcNow;
        var checks = _memory.Checks;
        var from = now - ServiceStatusRules.UptimeWindow;

        List<Core.Entities.ServiceIncident> incidents;
        int admins;
        try
        {
            incidents = await _db.ServiceIncidents.AsNoTracking()
                .Where(i => i.EndedAtUtc == null || i.EndedAtUtc >= from)
                .OrderByDescending(i => i.StartedAtUtc)
                .Take(200)
                .ToListAsync(ct);
            admins = await _db.Users.CountAsync(u => u.Role == Core.Enums.UserRole.Admin && u.IsActive, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The database is down: the looks still stand, without history.
            incidents = [];
            admins = 0;
        }

        var groups = ServiceGroups.Order
            .Select(name =>
            {
                var rows = checks.Where(c => c.Group == name).Select(c =>
                {
                    var mine = incidents.Where(i => i.ServiceKey == c.Key).ToList();
                    var openSince = mine.FirstOrDefault(i => i.IsOpen)?.StartedAtUtc;
                    double? uptime = c.Status == ServiceState.Off
                        ? null
                        : ServiceStatusRules.Uptime(mine.Select(i => (i.StartedAtUtc, i.EndedAtUtc, i.Status)), now, ServiceStatusRules.UptimeWindow);
                    return new ServiceStatusRowDto(c.Key, c.Name, c.Status, c.Detail, c.LatencyMs, openSince, uptime);
                }).ToList();
                return new ServiceStatusGroupDto(name, Worst(rows.Select(r => r.Status)), rows);
            })
            .Where(g => g.Services.Count > 0)
            .ToList();

        return new ServiceStatusDto(
            Worst(checks.Select(c => c.Status)),
            _settings.Enabled,
            (int)_settings.Interval.TotalSeconds,
            _memory.CheckedAtUtc,
            admins,
            groups,
            incidents.Take(50).Select(i => new ServiceIncidentDto(
                i.Id, i.ServiceName, i.Status, i.StartedAtUtc, i.EndedAtUtc, i.Detail, i.LastDetail)).ToList());
    }

    private static string Worst(IEnumerable<string> statuses)
        => statuses.Where(s => s != ServiceState.Off).OrderByDescending(ServiceState.Rank).FirstOrDefault() ?? ServiceState.Healthy;
}

/// <summary>The page's "Send a test alert": the status email and pushes to the asking admin alone, once a minute.</summary>
public sealed record SendStatusTestAlertCommand : IRequest<Result<StatusTestAlertDto>>;

public sealed record StatusTestAlertDto(string SentTo, int Phones);

public sealed class SendStatusTestAlertCommandHandler : IRequestHandler<SendStatusTestAlertCommand, Result<StatusTestAlertDto>>
{
    private static readonly ConcurrentDictionary<Guid, DateTime> LastSent = new();

    private readonly IApplicationDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IEmailSender _email;
    private readonly IWebPushSender _webPush;
    private readonly IPushSender _push;
    private readonly ServiceStatusSettings _settings;
    private readonly IDateTimeProvider _clock;

    public SendStatusTestAlertCommandHandler(
        IApplicationDbContext db, ICurrentUser currentUser, IEmailSender email, IWebPushSender webPush, IPushSender push,
        ServiceStatusSettings settings, IDateTimeProvider clock)
    {
        _db = db;
        _currentUser = currentUser;
        _email = email;
        _webPush = webPush;
        _push = push;
        _settings = settings;
        _clock = clock;
    }

    public async Task<Result<StatusTestAlertDto>> Handle(SendStatusTestAlertCommand request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId)
            return Error.Unauthorized("AUTH_REQUIRED", "Sign in again.");
        var now = _clock.UtcNow;
        if (LastSent.TryGetValue(userId, out var last) && now - last < TimeSpan.FromMinutes(1))
            return Error.Conflict("STATUS_TEST_TOO_SOON", "A test alert went less than a minute ago. Try again in a moment.");
        LastSent[userId] = now;

        var me = await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.Email, u.FullName }).FirstOrDefaultAsync(ct);
        if (me is null)
            return Error.NotFound("USER_NOT_FOUND", "Your account wasn't found.");

        var test = new StatusNews(StatusNews.Opened, "Test service", ServiceState.Down,
            "This is a test of the status alerts: nothing is down.", now, null);
        await _email.SendAdminStatusAsync(new EmailRecipient(me.Email, me.FullName),
            ServiceStatusCopy.SubjectPrefix + " Test: status alerts reach you",
            "Status alerts reach you",
            "<p>This is how an alert looks when a service goes down or becomes unhealthy, and again when it's back.</p>"
            + ServiceStatusCopy.BodyHtml([test], now),
            "Open the Status page", _settings.PageUrl, ct);

        await _webPush.SendAsync(userId, new WebPushNotification("Test: status alerts reach you",
            "This is how a service going down is told.", "nf-status-test", "/status", "status"), ct, Core.Entities.WebPushSubscription.ConsoleAudience);

        var phones = await PaymentAlerts.AdminAlertDevices.ReadAsync(
            PaymentAlerts.AdminAlertDevices.Query(_db).Where(t => t.UserId == userId), _db, ct);
        if (phones.Count > 0)
            await _push.SendToDevicesAsync(phones.Select(p => p.Token).ToList(), new PushMessage(
                "Test: status alerts reach you", "This is how a service going down is told.",
                new Dictionary<string, string> { ["kind"] = "status" }, Sound: "default", ChannelId: "admin-activity",
                TimeToLiveSeconds: 3600), ct);

        return new StatusTestAlertDto(me.Email, phones.Count);
    }
}
