using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Persistence;

namespace NoteFusion.Infrastructure.Email;

/// <summary>
/// <see cref="IEmailQuota"/> over the <c>email_sends</c> rows: one COUNT per capped window, against
/// <see cref="EmailBudget"/>'s rules.
/// </summary>
/// <remarks>
/// A send is recorded on a context of its own, not the request's: saving the request's context would also save
/// whatever the caller had staged and not yet committed.
/// </remarks>
public sealed class EmailQuota : IEmailQuota
{
    private readonly ApplicationDbContext _db;
    private readonly DbContextOptions<ApplicationDbContext> _options;
    private readonly EmailQuotaSettings _settings;
    private readonly IDateTimeProvider _clock;
    private readonly ILogger<EmailQuota> _logger;

    public EmailQuota(
        ApplicationDbContext db,
        DbContextOptions<ApplicationDbContext> options,
        EmailQuotaSettings settings,
        IDateTimeProvider clock,
        ILogger<EmailQuota> logger)
    {
        _db = db;
        _options = options;
        _settings = settings;
        _clock = clock;
        _logger = logger;
    }

    public async Task<bool> AllowsOptionalAsync(EmailKind kind, CancellationToken ct)
    {
        try
        {
            return await WithinShareAsync(kind, _clock.UtcNow, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Unreadable(ex, kind);
        }
    }

    public async Task<bool> AllowsAsync(EmailKind kind, string recipient, CancellationToken ct)
    {
        try
        {
            var now = _clock.UtcNow;
            if (!await WithinShareAsync(kind, now, ct))
                return false;

            var dayAgo = now - EmailBudget.Day;
            if (EmailBudget.DailyCeiling(kind) is int ceiling)
            {
                var notices = await _db.EmailSends.CountAsync(s => s.Kind == kind && s.SentAtUtc > dayAgo, ct);
                if (notices < ceiling)
                    return true;
                _logger.LogWarning(
                    "{EmailKind} email held back: {EmailsSent} sent in 24 hours (at most {EmailLimit}). The console and phones are still told.",
                    kind, notices, ceiling);
                return false;
            }

            if (!EmailBudget.IsSignUp(kind) && !EmailBudget.IsAccountMail(kind))
                return true;
            var inbox = EmailSend.HashOf(recipient);
            var toInbox = await _db.EmailSends.CountAsync(
                s => s.RecipientHash == inbox && s.SentAtUtc > dayAgo
                    && (s.Kind == EmailKind.Verification || s.Kind == EmailKind.AccountAlreadyExists
                        || s.Kind == EmailKind.PasswordReset || s.Kind == EmailKind.PasswordChanged
                        || s.Kind == EmailKind.PaymentFailed || s.Kind == EmailKind.AccountDeletion
                        || s.Kind == EmailKind.SecurityNotice), ct);
            if (toInbox < EmailBudget.PerRecipientDaily)
                return true;
            // The address stays out of the log, as it stays out of the table.
            _logger.LogWarning(
                "{EmailKind} email held back: that inbox has been sent {EmailsSent} sign-up and account emails in 24 hours (at most {EmailLimit}).",
                kind, toInbox, EmailBudget.PerRecipientDaily);
            return false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Unreadable(ex, kind);
        }
    }

    /// <summary>Whether every capped window is under the share mail of <paramref name="kind"/> stops at.</summary>
    private async Task<bool> WithinShareAsync(EmailKind kind, DateTime now, CancellationToken ct)
    {
        var share = EmailBudget.Share(kind, _settings);
        if (share >= 1)
            return true;
        var stream = EmailBudget.StreamOf(kind, _settings);
        foreach (var window in EmailBudget.WindowsOf(stream, _settings))
        {
            var sent = await CountAsync(window, stream, now, ct);
            if (EmailBudget.AllowsOptional(sent, window.Limit, share))
                continue;

            _logger.Log(
                EmailBudget.IsOptional(kind) ? LogLevel.Information : LogLevel.Warning,
                "Email held back: {EmailKind}, {EmailWindow} window at {EmailsSent}/{EmailLimit} (this kind stops at {OptionalCeiling}).",
                kind, window.Name, sent, window.Limit, EmailBudget.OptionalCeiling(window.Limit, share));
            return false;
        }
        return true;
    }

    /// <summary>
    /// Unknown usage: optional mail waits rather than risk the essential mail's room; a code or a reset link goes,
    /// as it always did, rather than be refused on a count nobody could read.
    /// </summary>
    private bool Unreadable(Exception ex, EmailKind kind)
    {
        var optional = EmailBudget.IsOptional(kind);
        _logger.LogWarning(ex, "Could not read the email quota; {EmailKind} mail is {Outcome}.", kind, optional ? "held back" : "sent anyway");
        return !optional;
    }

    public async Task RecordSentAsync(EmailKind kind, string? recipient = null, string? provider = null)
    {
        try
        {
            await using var db = new ApplicationDbContext(_options);
            db.EmailSends.Add(EmailSend.Record(kind, _clock.UtcNow, recipient, provider));
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not record a sent {EmailKind} email; the quota will count one fewer.", kind);
        }
    }

    public async Task<IReadOnlyList<EmailWindowUsage>> ReadUsageAsync(CancellationToken ct)
    {
        var now = _clock.UtcNow;
        var usage = new List<EmailWindowUsage>();
        string?[] streams = _settings.SplitStreams ? [EmailStreams.Transactional, EmailStreams.Promotional] : [null];
        foreach (var stream in streams)
        {
            foreach (var window in EmailBudget.WindowsOf(stream, _settings))
            {
                usage.Add(new EmailWindowUsage(
                    window.Name,
                    await CountAsync(window, stream, now, ct),
                    window.Limit,
                    EmailBudget.OptionalCeiling(window.Limit, _settings.OptionalShare),
                    stream));
            }
        }
        return usage;
    }

    /// <summary>
    /// Sends in the window: after <c>now - length</c>, so one sent exactly a window ago has left it. Of one stream while
    /// the streams are split: the transactional stream is what Cloudflare took, the promotional what it did not (Resend,
    /// a transactional email Cloudflare refused included, and rows from before the provider was kept).
    /// </summary>
    private Task<int> CountAsync(EmailWindow window, string? stream, DateTime now, CancellationToken ct)
    {
        var after = now - window.Length;
        var sends = _db.EmailSends.Where(s => s.SentAtUtc > after);
        sends = stream switch
        {
            EmailStreams.Transactional => sends.Where(s => s.Provider == EmailProviders.Cloudflare),
            EmailStreams.Promotional => sends.Where(s => s.Provider == null || s.Provider != EmailProviders.Cloudflare),
            _ => sends,
        };
        return sends.CountAsync(ct);
    }
}
