using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.Attention;
using NoteFusion.Application.Admin.Services;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Admin.Status;

/// <summary>
/// One look at every service the console's Status page watches. Never throws for one service: a check that fails is that
/// service's own "down" (or "unknown" when what it needs was itself down), so the rest are still seen.
/// </summary>
public sealed class ServiceChecks
{
    private readonly IApplicationDbContext _db;
    private readonly IDatabaseHealth _database;
    private readonly ITranscriptionApi _transcriber;
    private readonly ISiteProbe _sites;
    private readonly IProviderHealth _providers;
    private readonly ServiceStatusSettings _settings;
    private readonly EmailQuotaSettings _email;
    private readonly IProviderTrips? _trips;
    private readonly IWorkerHeartbeatTracker? _heartbeats;
    private readonly IPushReceipts? _receipts;

    public ServiceChecks(
        IApplicationDbContext db,
        IDatabaseHealth database,
        ITranscriptionApi transcriber,
        ISiteProbe sites,
        IProviderHealth providers,
        ServiceStatusSettings settings,
        EmailQuotaSettings email,
        IProviderTrips? trips = null,
        IWorkerHeartbeatTracker? heartbeats = null,
        IPushReceipts? receipts = null)
    {
        _db = db;
        _database = database;
        _transcriber = transcriber;
        _sites = sites;
        _providers = providers;
        _settings = settings;
        _email = email;
        _trips = trips;
        _heartbeats = heartbeats;
        _receipts = receipts;
    }

    /// <summary>The outside providers watched by their breakers: key, name, breaker name.</summary>
    internal static readonly (string Key, string Name, string Provider)[] Outside =
    [
        ("email-cloudflare", "Email (Cloudflare)", OutboundProviders.EmailCloudflare),
        ("email-resend", "Email (Resend)", OutboundProviders.Email),
        ("push-expo", "Phone notifications (Expo)", OutboundProviders.Push),
        ("push-web", "Web notifications", OutboundProviders.WebPush),
        ("pay-paystack", "Payments (Paystack, naira)", OutboundProviders.Payment(PaymentProvider.Paystack)),
        ("pay-bachs", "Payments (Bachs, dollars)", OutboundProviders.Payment(PaymentProvider.Bachs)),
        ("claude", "Claude (support, Notes, Advisor)", OutboundProviders.Anthropic),
        ("file-store", "File store (R2)", OutboundProviders.FileStore),
        ("whatsapp", "WhatsApp", OutboundProviders.WhatsApp),
    ];

    public async Task<IReadOnlyList<ServiceCheck>> RunAsync(DateTime now, CancellationToken ct)
    {
        // The addresses first and together: each waits on the network, none on the database.
        var api = _sites.ProbeAsync(_settings.ApiUrl, ct);
        var website = _sites.ProbeAsync(_settings.WebsiteUrl, ct);
        var webApp = _sites.ProbeAsync(_settings.WebAppUrl, ct);
        var console = _sites.ProbeAsync(_settings.ConsoleUrl, ct);
        var sheetSage = string.IsNullOrWhiteSpace(_settings.SheetSageUrl) ? null : _sites.ProbeAsync(_settings.SheetSageUrl!, ct);

        var checks = new List<ServiceCheck>();

        var (apiStatus, apiDetail) = ServiceStatusRules.Site(await api);
        checks.Add(new ServiceCheck("api", "API (api.notefusion.studio)", ServiceGroups.Servers, apiStatus, apiDetail, (await api).LatencyMs));

        var database = await Guarded(() => _database.CheckAsync(ct));
        var dbUp = database is { IsReachable: true };
        checks.Add(database switch
        {
            null => new ServiceCheck("database", "Database", ServiceGroups.Servers, ServiceState.Down, "The check itself failed."),
            { IsReachable: false } => new ServiceCheck("database", "Database", ServiceGroups.Servers, ServiceState.Down,
                database.Error ?? "Not answering."),
            { PendingMigrations: > 0 } => new ServiceCheck("database", "Database", ServiceGroups.Servers, ServiceState.Degraded,
                $"{database.PendingMigrations} migration(s) not applied.", database.LatencyMs),
            _ => new ServiceCheck("database", "Database", ServiceGroups.Servers, ServiceState.Healthy,
                $"Answered in {database.LatencyMs} ms", database.LatencyMs),
        });

        var ping = await Guarded(() => _transcriber.PingAsync(ct));
        var workerUp = ping is { IsSuccess: true };
        checks.Add(workerUp
            ? new ServiceCheck("transcriber", "Transcription worker", ServiceGroups.Servers, ServiceState.Healthy,
                $"Answered in {ping!.Value} ms", ping.Value)
            : new ServiceCheck("transcriber", "Transcription worker", ServiceGroups.Servers, ServiceState.Down,
                ping is null ? "The check itself failed." : ping.Error.Message));

        if (workerUp)
        {
            var links = await Guarded(() => _transcriber.GetLinkHealthAsync(ct));
            checks.Add(links is { IsSuccess: true, Value.Rejected: true }
                ? new ServiceCheck("youtube", "YouTube links", ServiceGroups.Servers, ServiceState.Degraded,
                    AdminHealthProblems.YouTubeCookiesDetail(links.Value))
                : new ServiceCheck("youtube", "YouTube links", ServiceGroups.Servers,
                    links is { IsSuccess: true } ? ServiceState.Healthy : ServiceState.Unknown,
                    links is { IsSuccess: true } ? "The worker's sign-in cookies are taken." : "The worker didn't say."));
        }
        else
            checks.Add(new ServiceCheck("youtube", "YouTube links", ServiceGroups.Servers, ServiceState.Unknown,
                "Waiting on the transcription worker."));

        checks.Add(sheetSage is null
            ? new ServiceCheck("sheetsage", "SheetSage (song reader)", ServiceGroups.Servers, ServiceState.Off,
                "Not set up here (Status__SheetSageUrl).")
            : Site("sheetsage", "SheetSage (song reader)", ServiceGroups.Servers, await sheetSage, reachableOnly: true));

        if (dbUp)
        {
            var backups = await Guarded(() => BackupHealth.ReadAsync(_db, now, ct));
            checks.Add(backups is null
                ? new ServiceCheck("backups", "Backups", ServiceGroups.Servers, ServiceState.Unknown, "The check itself failed.")
                : new ServiceCheck("backups", "Backups", ServiceGroups.Servers, backups.Status.Status switch
                {
                    BackupHealth.Down => ServiceState.Down,
                    BackupHealth.Degraded => ServiceState.Degraded,
                    BackupHealth.Off => ServiceState.Off,
                    _ => ServiceState.Healthy,
                }, backups.Status.Summary));
        }
        else
            checks.Add(new ServiceCheck("backups", "Backups", ServiceGroups.Servers, ServiceState.Unknown, "Waiting on the database."));

        checks.Add(Site("website", "Website (notefusion.studio)", ServiceGroups.Websites, await website));
        checks.Add(Site("web-app", "Web app (/app)", ServiceGroups.Websites, await webApp));
        checks.Add(Site("console", "Admin console", ServiceGroups.Websites, await console));

        checks.Add(dbUp
            ? await Payments(now, ct)
            : new ServiceCheck("payments", "Payments applied", ServiceGroups.Background, ServiceState.Unknown, "Waiting on the database."));
        checks.Add(Workers(now));
        checks.Add(PushDelivery(now));

        var sentByProvider = dbUp ? await SentByProvider(now, ct) : null;
        foreach (var (key, name, provider) in Outside)
        {
            if (key == "email-cloudflare" && !_email.SplitStreams)
            {
                checks.Add(new ServiceCheck(key, name, ServiceGroups.Outside, ServiceState.Off,
                    "Not set up: every email goes through Resend (Email__CloudflareAccountId and Email__CloudflareApiToken)."));
                continue;
            }
            var trips = _trips?.TripsSince(provider, now - ServiceStatusRules.TripWindow).Count ?? 0;
            var (status, detail) = ServiceStatusRules.Breaker(_providers.IsUnavailable(provider), trips);
            if (sentByProvider is not null && key.StartsWith("email-", StringComparison.Ordinal))
                detail += $" Sent {sentByProvider.GetValueOrDefault(key == "email-cloudflare" ? "cloudflare" : "resend")} in 24 h.";
            checks.Add(new ServiceCheck(key, name, ServiceGroups.Outside, status, detail));
        }

        return checks;
    }

    private static ServiceCheck Site(string key, string name, string group, SiteProbe probe, bool reachableOnly = false)
    {
        var (status, detail) = reachableOnly ? ServiceStatusRules.Reachable(probe) : ServiceStatusRules.Site(probe);
        return new ServiceCheck(key, name, group, status, detail, probe.LatencyMs);
    }

    private async Task<ServiceCheck> Payments(DateTime now, CancellationToken ct)
    {
        var cutoff = now - AdminHealthProblems.WebhookBacklog;
        var waiting = await _db.WebhookEvents.AsNoTracking()
            .CountAsync(e => e.Status == WebhookStatus.Received && e.ReceivedAtUtc < cutoff
                && !NoteFusion.Core.Entities.Billing.WebhookEvent.EndedUnpaid.Contains(e.EventType), ct);
        return waiting > 0
            ? new ServiceCheck("payments", "Payments applied", ServiceGroups.Background, ServiceState.Down,
                $"{waiting} payment notice{(waiting == 1 ? "" : "s")} waiting over {AdminHealthProblems.WebhookBacklog.TotalMinutes:0} minutes: whoever paid has no Pro yet.")
            : new ServiceCheck("payments", "Payments applied", ServiceGroups.Background, ServiceState.Healthy,
                "Every payment notice is applied.");
    }

    private ServiceCheck Workers(DateTime now)
    {
        var failed = (_heartbeats?.GetAll() ?? [])
            .Where(b => b.Status == "Failed" && now - b.LastRunUtc < AdminHealthProblems.FailedRunFor)
            .Select(b => b.WorkerName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        return failed.Count == 0
            ? new ServiceCheck("workers", "Background workers", ServiceGroups.Background, ServiceState.Healthy,
                "No failed run in the last 2 hours.")
            : new ServiceCheck("workers", "Background workers", ServiceGroups.Background, ServiceState.Degraded,
                $"Failed their last run: {string.Join(", ", failed.Take(5))}{(failed.Count > 5 ? $" and {failed.Count - 5} more" : "")}. See System Health.");
    }

    private ServiceCheck PushDelivery(DateTime now)
    {
        var stats = _receipts?.Stats(now) ?? PushReceiptStats.None;
        return stats.LastErrorCode is { } code && PushProblems.StopsEveryPush(code)
                                               && stats.LastErrorAtUtc is { } at && now - at < AdminHealthProblems.FailedRunFor
            ? new ServiceCheck("push-delivery", "Notifications reaching phones", ServiceGroups.Background, ServiceState.Down,
                PushProblems.Describe(code))
            : new ServiceCheck("push-delivery", "Notifications reaching phones", ServiceGroups.Background, ServiceState.Healthy,
                stats.Checked == 0 ? "Nothing to check yet." : $"{stats.Checked - stats.Refused} of {stats.Checked} delivered in a day.");
    }

    private async Task<Dictionary<string, int>?> SentByProvider(DateTime now, CancellationToken ct)
    {
        var since = now.AddHours(-24);
        var rows = await Guarded(() => _db.EmailSends.AsNoTracking()
            .Where(e => e.SentAtUtc >= since && e.Provider != null)
            .GroupBy(e => e.Provider!)
            .Select(g => new { Provider = g.Key, Count = g.Count() })
            .ToListAsync(ct));
        return rows?.ToDictionary(r => r.Provider, r => r.Count, StringComparer.Ordinal);
    }

    private static async Task<T?> Guarded<T>(Func<Task<T>> check) where T : class
    {
        try
        {
            return await check();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }
}
