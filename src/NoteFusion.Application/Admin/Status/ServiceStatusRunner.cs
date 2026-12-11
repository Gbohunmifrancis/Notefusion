using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Admin.ConsoleAlerts;
using NoteFusion.Application.Admin.PaymentAlerts;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.Status;

/// <summary>What one run saw and told.</summary>
public sealed record ServiceStatusRun(int Checked, int Bad, IReadOnlyList<StatusNews> Told);

/// <summary>
/// One look at every service, then the decisions: incidents opened, worsened, reminded and ended by
/// <see cref="ServiceStatusRules"/>, each claimed in the database before the admins are told, so a news item is never
/// emailed twice. The admins get one email a run at the highest priority (<see cref="IEmailSender.SendAdminStatusAsync"/>),
/// beside a console push and a phone push. When the database itself is down nothing can be claimed and nobody can be
/// looked up, so nothing is sent: the page still shows it.
/// </summary>
public sealed class ServiceStatusRunner
{
    private readonly IApplicationDbContext _db;
    private readonly ServiceChecks _checks;
    private readonly ServiceStatusMemory _memory;
    private readonly ServiceStatusSettings _settings;
    private readonly IEmailSender _email;
    private readonly IWebPushSender _webPush;
    private readonly IPushSender _push;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<ServiceStatusRunner> _logger;

    public ServiceStatusRunner(
        IApplicationDbContext db, ServiceChecks checks, ServiceStatusMemory memory, ServiceStatusSettings settings,
        IEmailSender email, IWebPushSender webPush, IPushSender push, IDateTimeProvider clock, ILogger<ServiceStatusRunner> logger)
    {
        _db = db;
        _checks = checks;
        _memory = memory;
        _settings = settings;
        _email = email;
        _webPush = webPush;
        _push = push;
        _clock = clock;
        _logger = logger;
    }

    public async Task<ServiceStatusRun> RunAsync(CancellationToken ct)
    {
        await _memory.RunGate.WaitAsync(ct);
        try
        {
            var now = _clock.UtcNow;
            var checks = await _checks.RunAsync(now, ct);
            _memory.Keep(checks, now);

            List<StatusNews> news;
            try
            {
                news = await DecideAsync(checks, now, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The database is down (it is among the checks): nothing can be claimed, so nothing is sent.
                _logger.LogError(ex, "Status run could not record incidents.");
                return new ServiceStatusRun(checks.Count, checks.Count(c => ServiceState.IsBad(c.Status)), []);
            }

            if (news.Count > 0)
                await TellAsync(news, now, ct);
            return new ServiceStatusRun(checks.Count, checks.Count(c => ServiceState.IsBad(c.Status)), news);
        }
        finally
        {
            _memory.RunGate.Release();
        }
    }

    private async Task<List<StatusNews>> DecideAsync(IReadOnlyList<ServiceCheck> checks, DateTime now, CancellationToken ct)
    {
        var open = await _db.ServiceIncidents.Where(i => i.EndedAtUtc == null).ToListAsync(ct);
        var news = new List<StatusNews>();

        foreach (var check in checks)
        {
            var streak = _memory.Look(check.Key, check.Status);
            var incident = open.FirstOrDefault(i => i.ServiceKey == check.Key);

            if (ServiceStatusRules.Opens(streak, incident is not null))
            {
                var began = now - _settings.Interval * (streak.Bad - 1);
                incident = ServiceIncident.Open(check.Key, check.Name, check.Status, check.Detail, began);
                incident.Alerted(now);
                _db.ServiceIncidents.Add(incident);
                news.Add(new StatusNews(StatusNews.Opened, check.Name, incident.Status, check.Detail, began, null));
            }
            else if (incident is not null && ServiceState.IsBad(check.Status))
            {
                if (incident.Still(check.Status, check.Detail))
                {
                    incident.Alerted(now);
                    news.Add(new StatusNews(StatusNews.Worsened, incident.ServiceName, incident.Status, check.Detail, incident.StartedAtUtc, null));
                }
                else if (incident.AlertedAtUtc is not { } last || now - last >= TimeSpan.FromHours(Math.Max(1, _settings.RemindAfterHours)))
                {
                    incident.Alerted(now);
                    news.Add(new StatusNews(StatusNews.Reminder, incident.ServiceName, incident.Status, check.Detail, incident.StartedAtUtc, null));
                }
            }
            else if (ServiceStatusRules.Closes(streak, incident is not null))
            {
                incident!.End(now);
                incident.RecoveryAlerted(now);
                news.Add(new StatusNews(StatusNews.Recovered, incident.ServiceName, incident.Status, incident.LastDetail,
                    incident.StartedAtUtc, incident.EndedAtUtc));
            }
        }

        // Claimed before anyone is told: a send that fails is not tried again, rather than mailed twice.
        await _db.SaveChangesAsync(ct);
        return news;
    }

    private async Task TellAsync(IReadOnlyList<StatusNews> news, DateTime now, CancellationToken ct)
    {
        var subject = ServiceStatusCopy.Subject(news);
        var heading = ServiceStatusCopy.Heading(news);
        var body = ServiceStatusCopy.BodyHtml(news, now);

        var admins = await _db.Users.AsNoTracking()
            .Where(u => u.Role == UserRole.Admin && u.IsActive)
            .Select(u => new { u.Email, u.FullName })
            .ToListAsync(ct);
        foreach (var admin in admins)
            await _email.SendAdminStatusAsync(new EmailRecipient(admin.Email, admin.FullName), subject, heading, body,
                "Open the Status page", _settings.PageUrl, ct);

        var (title, line) = ServiceStatusCopy.Push(news);
        try
        {
            await AdminConsolePush.SendToAdminsAsync(_db, _webPush,
                new WebPushNotification(title, line, $"nf-status-{now:yyyyMMddHHmm}", "/status", "status"), ct);
            var phones = await AdminAlertDevices.ReadAsync(AdminAlertDevices.Query(_db), _db, ct);
            if (phones.Count > 0)
                await _push.SendToDevicesAsync(phones.Select(p => p.Token).ToList(), new PushMessage(
                    title, line, new Dictionary<string, string> { ["kind"] = "status" },
                    Sound: "default", ChannelId: "admin-activity", TimeToLiveSeconds: 3600), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Status alert pushes failed; the email went.");
        }
    }
}

/// <summary>The worker's minute, and the page's Check now: one run of <see cref="ServiceStatusRunner"/>.</summary>
public sealed record CheckServiceStatusCommand : IRequest<Result<ServiceStatusRun>>;

public sealed class CheckServiceStatusCommandHandler(ServiceStatusRunner runner)
    : IRequestHandler<CheckServiceStatusCommand, Result<ServiceStatusRun>>
{
    public async Task<Result<ServiceStatusRun>> Handle(CheckServiceStatusCommand request, CancellationToken ct)
        => Result.Success(await runner.RunAsync(ct));
}
