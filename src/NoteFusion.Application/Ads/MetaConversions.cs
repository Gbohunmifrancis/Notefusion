using System.Security.Cryptography;
using System.Text;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Ads;

/// <summary>
/// Meta's Conversions API (section <c>MetaConversions</c>): the dataset (pixel) id and a system user's access token from Events
/// Manager. Off until both are set; <c>TestEventCode</c> sends to Events Manager's Test events tab instead of the live data.
/// </summary>
public sealed class MetaConversionsSettings
{
    public string DatasetId { get; init; } = string.Empty;
    public string AccessToken { get; init; } = string.Empty;
    public string? TestEventCode { get; init; }
    public string GraphVersion { get; init; } = "v24.0";

    /// <summary>The page a website event is said to happen on.</summary>
    public string SiteUrl { get; init; } = "https://notefusion.studio/app";

    public bool Enabled => DatasetId.Length > 0 && AccessToken.Length > 0;
}

/// <summary>What Meta is told of the person: everything hashed (SHA-256) but the click id and the browser's User-Agent.</summary>
public sealed record MetaUserData(string EmailHash, string ExternalIdHash, string Fbc, string? UserAgent, string? CountryHash);

/// <summary>One event as Meta's Conversions API takes it (<c>action_source</c> "website").</summary>
public sealed record MetaEvent(
    string EventName, DateTime EventTimeUtc, string EventId, string SourceUrl, MetaUserData User,
    decimal? Value = null, string? Currency = null, string? ContentName = null);

/// <summary>Sends a batch of events to Meta: the Infrastructure's <c>MetaConversionsClient</c>.</summary>
public interface IMetaConversionsApi
{
    Task<Result> SendAsync(IReadOnlyList<MetaEvent> events, CancellationToken ct);
}

/// <summary>The rules for who and what Meta is told of.</summary>
public static class MetaConversionRules
{
    /// <summary>Meta takes a website event up to 7 days after it happened.</summary>
    public static readonly TimeSpan OldestEvent = TimeSpan.FromDays(7);

    public const int Batch = 50;

    /// <summary>SHA-256 in lowercase hex of the trimmed, lowercased value, as Meta wants its matching keys.</summary>
    public static string Hash(string value)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value.Trim().ToLowerInvariant())));

    public static string EventName(MetaConversionKind kind) => kind switch
    {
        MetaConversionKind.CompleteRegistration => "CompleteRegistration",
        MetaConversionKind.InitiateCheckout => "InitiateCheckout",
        _ => "Purchase",
    };
}

/// <summary>
/// The worker's run: what accounts that came from a Meta ad did (a sign-up within Meta's 7-day click window of the click, then
/// any web checkout started and payment made while the click is kept) is staged once as a <see cref="MetaConversion"/> and sent
/// to Meta in batches; clicks older than <see cref="MetaAdClick.KeepDays"/> are deleted, User-Agent and all. Nobody who did not
/// come from a Meta ad is ever sent, and nothing runs while <see cref="MetaConversionsSettings.Enabled"/> is false.
/// </summary>
public sealed record SendMetaConversionsCommand : IRequest<MetaConversionsRun>;

public sealed record MetaConversionsRun(int Staged, int Sent, int Failed, int Purged)
{
    public static readonly MetaConversionsRun Off = new(0, 0, 0, 0);
}

public sealed class SendMetaConversionsCommandHandler : IRequestHandler<SendMetaConversionsCommand, MetaConversionsRun>
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly MetaConversionsSettings _settings;
    private readonly IMetaConversionsApi _meta;
    private readonly IProviderHealth _health;

    public SendMetaConversionsCommandHandler(IApplicationDbContext db, IDateTimeProvider clock, MetaConversionsSettings settings,
        IMetaConversionsApi meta, IProviderHealth? health = null)
    {
        _db = db;
        _clock = clock;
        _settings = settings;
        _meta = meta;
        _health = health ?? ProviderHealth.AlwaysAvailable;
    }

    public async Task<MetaConversionsRun> Handle(SendMetaConversionsCommand request, CancellationToken ct)
    {
        if (!_settings.Enabled)
            return MetaConversionsRun.Off;
        var now = _clock.UtcNow;
        var purged = await _db.MetaAdClicks.Where(c => c.ClickedAtUtc < now.AddDays(-MetaAdClick.KeepDays)).ExecuteDeleteAsync(ct);
        var staged = await StageAsync(now, ct);
        var (sent, failed) = await SendAsync(now, ct);
        return new MetaConversionsRun(staged, sent, failed, purged);
    }

    private async Task<int> StageAsync(DateTime now, CancellationToken ct)
    {
        var since = now - MetaConversionRules.OldestEvent;
        // Each account's first kept click; admins' and the team's own accounts are never told of.
        var clicks = await _db.MetaAdClicks.AsNoTracking()
            .Where(c => c.UserId != null)
            .GroupBy(c => c.UserId!.Value)
            .Select(g => new { UserId = g.Key, First = g.Min(c => c.ClickedAtUtc) })
            .ToListAsync(ct);
        if (clicks.Count == 0)
            return 0;
        var userIds = clicks.Select(c => c.UserId).ToList();
        var users = await _db.Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id) && u.Role != UserRole.Admin && !u.IsInternal)
            .Select(u => new { u.Id, u.CreatedAt })
            .ToDictionaryAsync(u => u.Id, ct);
        var have = (await _db.MetaConversions.AsNoTracking().Where(m => userIds.Contains(m.UserId))
            .Select(m => new { m.Kind, m.SourceId }).ToListAsync(ct)).Select(x => (x.Kind, x.SourceId)).ToHashSet();

        var add = new List<MetaConversion>();
        foreach (var click in clicks)
        {
            if (!users.TryGetValue(click.UserId, out var user))
                continue;
            // A sign-up the ad led to: after the click, within Meta's click window, and recent enough for Meta to take.
            if (user.CreatedAt >= click.First && user.CreatedAt <= click.First.AddDays(MetaAdClick.ClickWindowDays)
                && user.CreatedAt >= since && !have.Contains((MetaConversionKind.CompleteRegistration, user.Id)))
                add.Add(MetaConversion.For(user.Id, MetaConversionKind.CompleteRegistration, user.Id, user.CreatedAt, now));
        }

        // Web checkouts (never Google Play's: the app pays there and Meta has no click for it) after the click.
        var payments = await _db.PaymentTransactions.AsNoTracking()
            .Where(t => userIds.Contains(t.UserId) && t.Provider != PaymentProvider.GooglePlay && t.UpdatedAtUtc >= since)
            .Select(t => new
            {
                t.Id, t.UserId, t.CreatedAtUtc, t.UpdatedAtUtc, t.Status, t.AmountMinor, t.Currency,
                Plan = _db.Plans.Where(p => p.Id == t.PlanId).Select(p => p.Name).FirstOrDefault(),
            })
            .ToListAsync(ct);
        var first = clicks.ToDictionary(c => c.UserId, c => c.First);
        foreach (var t in payments)
        {
            if (!users.ContainsKey(t.UserId) || t.CreatedAtUtc < first[t.UserId])
                continue;
            if (t.CreatedAtUtc >= since && !have.Contains((MetaConversionKind.InitiateCheckout, t.Id)))
                add.Add(MetaConversion.For(t.UserId, MetaConversionKind.InitiateCheckout, t.Id, t.CreatedAtUtc, now, t.AmountMinor, t.Currency, t.Plan));
            if (t.Status == PaymentStatus.Completed && !have.Contains((MetaConversionKind.Purchase, t.Id)))
                add.Add(MetaConversion.For(t.UserId, MetaConversionKind.Purchase, t.Id, t.UpdatedAtUtc, now, t.AmountMinor, t.Currency, t.Plan));
        }
        if (add.Count == 0)
            return 0;
        _db.MetaConversions.AddRange(add);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Another run staged the same ones (unique kind + source): theirs stand.
            _db.MetaConversions.RemoveRange(add);
            return 0;
        }
        return add.Count;
    }

    private async Task<(int Sent, int Failed)> SendAsync(DateTime now, CancellationToken ct)
    {
        var since = now - MetaConversionRules.OldestEvent;
        var due = await _db.MetaConversions
            .Where(m => m.SentAtUtc == null && m.Attempts < MetaConversion.MaxAttempts)
            // In the order they happened; at the same moment, sign-up, then checkout, then purchase.
            .OrderBy(m => m.EventTimeUtc).ThenBy(m => m.Kind)
            .Take(MetaConversionRules.Batch)
            .ToListAsync(ct);
        if (due.Count == 0)
            return (0, 0);

        // Too old for Meta to take: never sent, said so.
        foreach (var old in due.Where(m => m.EventTimeUtc < since))
        {
            while (old.IsDue)
                old.Failed("Older than the 7 days Meta takes.");
        }
        var fresh = due.Where(m => m.EventTimeUtc >= since).ToList();
        if (fresh.Count == 0 || _health.IsUnavailable(OutboundProviders.MetaConversions))
        {
            await _db.SaveChangesAsync(ct);
            return (0, 0);
        }

        var userIds = fresh.Select(m => m.UserId).Distinct().ToList();
        var people = await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.Email, u.Country }).ToDictionaryAsync(u => u.Id, ct);
        // The account's latest kept click: its click id and the browser it was on.
        var latest = (await _db.MetaAdClicks.AsNoTracking().Where(c => c.UserId != null && userIds.Contains(c.UserId!.Value))
                .Select(c => new { c.UserId, c.ClickedAtUtc, c.Fbc, c.UserAgent }).ToListAsync(ct))
            .GroupBy(c => c.UserId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.ClickedAtUtc).First());

        var events = new List<MetaEvent>();
        var sending = new List<MetaConversion>();
        foreach (var m in fresh)
        {
            if (!people.TryGetValue(m.UserId, out var person) || !latest.TryGetValue(m.UserId, out var click))
            {
                while (m.IsDue)
                    m.Failed("The account or its ad click is gone.");
                continue;
            }
            var user = new MetaUserData(
                MetaConversionRules.Hash(person.Email), MetaConversionRules.Hash(person.Id.ToString()), click.Fbc, click.UserAgent,
                string.IsNullOrWhiteSpace(person.Country) ? null : MetaConversionRules.Hash(person.Country));
            events.Add(new MetaEvent(
                MetaConversionRules.EventName(m.Kind), m.EventTimeUtc, m.Id.ToString("N"), _settings.SiteUrl, user,
                m.AmountMinor is { } minor ? minor / 100m : null, m.Currency, m.ContentName));
            sending.Add(m);
        }

        var sent = 0;
        var failed = 0;
        if (events.Count > 0)
        {
            var result = await _meta.SendAsync(events, ct);
            // Meta's breaker was open: nothing went, so no try is spent; the next run sends them.
            if (result.IsFailure && result.Error.Code == ProviderErrors.UnavailableCode)
            {
                await _db.SaveChangesAsync(ct);
                return (0, 0);
            }
            foreach (var m in sending)
            {
                if (result.IsSuccess)
                {
                    m.Sent(now);
                    sent++;
                }
                else
                {
                    m.Failed(result.Error.Message);
                    failed++;
                }
            }
        }
        await _db.SaveChangesAsync(ct);
        return (sent, failed);
    }
}
