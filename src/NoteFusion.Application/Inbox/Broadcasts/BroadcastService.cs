using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Inbox.Templates;
using NoteFusion.Application.Outreach;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Application.Inbox.Broadcasts;

/// <summary>
/// Sends what "Send to everyone" queued (<see cref="EmailBroadcastRecipient"/> rows), one run at a time
/// (<c>EmailBroadcastWorker</c>), oldest send first and, within one, the most recently seen people first.
/// </summary>
/// <remarks>
/// Each person is checked again at their turn: closed, suspended, unverified or gone is skipped
/// (<see cref="BroadcastSkipReason.NoLongerEligible"/>), as is anyone who turned email from us off since
/// (<see cref="BroadcastSkipReason.OptedOut"/>). Then it goes only in their sending hours (09:00 to 19:00 in their own
/// time zone, West Africa's when unknown) and only while the quota allows optional mail
/// (<see cref="EmailKind.Announcement"/>, <see cref="IEmailQuota"/>): the run stops at the first "no", so the rest stays
/// queued for a run with room and a receipt never finds the plan used up. A refused send is tried once more on a later
/// run, then marked failed with its error. Nothing goes while <c>Email__PostalAddress</c> is blank.
/// </remarks>
public sealed class BroadcastService
{
    private readonly IApplicationDbContext _db;
    private readonly IDateTimeProvider _clock;
    private readonly IEmailSender _email;
    private readonly BroadcastSettings _settings;
    private readonly IEmailUnsubscribeTokens _tokens;
    private readonly IProviderHealth _health;
    private readonly IEmailQuota _quota;
    private readonly ILogger<BroadcastService> _logger;

    public BroadcastService(
        IApplicationDbContext db,
        IDateTimeProvider clock,
        IEmailSender email,
        BroadcastSettings settings,
        IEmailUnsubscribeTokens tokens,
        IProviderHealth? health = null,
        IEmailQuota? quota = null,
        ILogger<BroadcastService>? logger = null)
    {
        _db = db;
        _clock = clock;
        _email = email;
        _settings = settings;
        _tokens = tokens;
        _health = health ?? ProviderHealth.AlwaysAvailable;
        _quota = quota ?? EmailBudget.Unlimited;
        _logger = logger ?? NullLogger<BroadcastService>.Instance;
    }

    /// <summary>One run over every send with something queued. Returns how many emails the provider took.</summary>
    public async Task<int> RunAsync(CancellationToken ct)
    {
        if (!_settings.PostalAddressSet)
            return 0;

        var broadcasts = await _db.EmailBroadcasts.AsNoTracking()
            .Where(b => b.StoppedAtUtc == null
                        && _db.EmailBroadcastRecipients.Any(r => r.BroadcastId == b.Id && r.Status == BroadcastRecipientStatus.Queued))
            .ToListAsync(ct);
        var budget = Math.Max(1, _settings.BatchSize);
        var sent = 0;

        foreach (var broadcast in broadcasts.OrderBy(b => b.CreatedAtUtc))
        {
            var (count, stop) = await SendQueueAsync(broadcast, budget - sent, ct);
            sent += count;
            if (stop || sent >= budget)
                break;
        }

        return sent;
    }

    /// <returns>How many went, and whether the run must stop (the batch, the quota or the provider said no).</returns>
    private async Task<(int Sent, bool Stop)> SendQueueAsync(EmailBroadcast broadcast, int budget, CancellationToken ct)
    {
        // The picture was checked when it was sent; a template since taken out of the library sends nothing.
        if (EmailTemplates.Find(broadcast.TemplateKey) is not { } template)
            return (0, false);

        var queue = await _db.EmailBroadcastRecipients
            .Where(r => r.BroadcastId == broadcast.Id && r.Status == BroadcastRecipientStatus.Queued)
            .ToListAsync(ct);
        var ids = queue.Select(r => r.UserId).ToList();
        var users = await _db.Users.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new
            {
                u.Id, u.Email, u.FullName, u.IsActive, u.EmailVerified, u.ClosedAtUtc, u.TimeZone,
                Seen = u.LastSeenAtUtc ?? u.LastLoginAt,
            })
            .ToDictionaryAsync(u => u.Id, ct);
        var optedOut = (await _db.EmailOptOuts.Where(o => ids.Contains(o.UserId)).Select(o => o.UserId).ToListAsync(ct)).ToHashSet();

        var now = _clock.UtcNow;
        var sent = 0;
        foreach (var row in queue.OrderByDescending(r => users.TryGetValue(r.UserId, out var u) ? u.Seen ?? DateTime.MinValue : DateTime.MinValue))
        {
            if (sent >= budget)
                return (sent, true);

            if (!users.TryGetValue(row.UserId, out var user) || !user.IsActive || !user.EmailVerified || user.ClosedAtUtc is not null)
            {
                row.Skip(BroadcastSkipReason.NoLongerEligible);
                await _db.SaveChangesAsync(ct);
                continue;
            }
            if (optedOut.Contains(user.Id))
            {
                row.Skip(BroadcastSkipReason.OptedOut);
                await _db.SaveChangesAsync(ct);
                continue;
            }

            // Their own morning will come round; the quota and the provider are for everyone, so those stop the run.
            if (!OutreachRules.IsSendingHour(now, user.TimeZone))
                continue;
            if (_health.IsUnavailable(OutboundProviders.Email))
            {
                _logger.LogWarning("Emails to everyone paused for this run: the email provider is unavailable.");
                return (sent, true);
            }
            if (!await _quota.AllowsOptionalAsync(EmailKind.Announcement, ct))
                return (sent, true);

            var email = AnnouncementComposer.Build(
                template, broadcast.ImageKey, broadcast.Subject, broadcast.Heading, broadcast.Body, _settings,
                AnnouncementComposer.UnsubscribeUrl(_settings, _tokens, user.Id));
            var result = await _email.SendAnnouncementAsync(new EmailRecipient(user.Email, user.FullName), email, EmailKind.Announcement, ct);
            if (result.IsSuccess)
            {
                row.MarkSent(_clock.UtcNow);
                sent++;
            }
            else if (ProviderErrors.IsUnavailable(result.Error) || EmailBudget.IsHeld(result.Error))
            {
                // Not sent at all: no try is spent, and the rest waits for a run when it can go.
                return (sent, true);
            }
            else
            {
                row.MarkAttemptFailed(result.Error.Message);
                _logger.LogWarning(
                    "Email to everyone {BroadcastId} to {UserId} was refused (try {Attempt} of {Max}): {Error}",
                    broadcast.Id, user.Id, row.Attempts, EmailBroadcastRecipient.MaxAttempts, result.Error.Message);
            }
            await _db.SaveChangesAsync(ct);
        }

        return (sent, false);
    }
}
