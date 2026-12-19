using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Offers;
using NoteFusion.Application.Outreach;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Infrastructure.Email;

/// <summary>
/// Turns account events into branded, delivered email. Renders with
/// <see cref="BrandedEmailTemplate"/> and hands the result to whichever
/// <see cref="IEmailTransport"/> is configured.
/// </summary>
/// <remarks>
/// <para>
/// Nothing here throws. Every send is wrapped, because the events that trigger email are events that
/// already happened: the account exists, the password changed, the money moved. Surfacing a mail
/// failure to the caller would turn a delivered outcome into an error the client reports as one — and
/// in the payment case would strand a settled charge. A failure is a logged warning instead.
/// </para>
/// <para>
/// Every send names its <see cref="EmailKind"/>. An optional one asks the sending quota first and is skipped
/// when the quota holds it (<see cref="EmailBudget"/>); every one the provider accepts is recorded.
/// </para>
/// </remarks>
public sealed class EmailSender : IEmailSender
{
    private readonly BrandedEmailTemplate _template;
    private readonly IEmailTransport _transport;
    private readonly ILogger<EmailSender> _logger;
    private readonly IEmailQuota _quota;

    public EmailSender(
        BrandedEmailTemplate template, IEmailTransport transport, ILogger<EmailSender> logger, IEmailQuota? quota = null)
    {
        _template = template;
        _transport = transport;
        _logger = logger;
        _quota = quota ?? EmailBudget.Unlimited;
    }

    public Task SendWelcomeAsync(EmailRecipient to, CancellationToken ct = default)
        => TrySendAsync(EmailKind.Welcome, _template.Welcome(to), ct);

    public string SendingDomain => _template.SendingDomain;

    public async Task<Result> SendLetterAsync(OutgoingLetter letter, CancellationToken ct = default)
    {
        var message = _template.Letter(letter);
        string? provider = null;
        try
        {
            provider = await _transport.SendAsync(message with { Promotional = false }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not send the letter \"{Subject}\" to {Recipient}.", message.Subject, message.ToEmail);
            return Result.Failure(ex is EmailDeliveryException { ProviderUnavailable: true }
                ? ProviderErrors.Unavailable
                : Error.Failure("EMAIL_DELIVERY_FAILED", "the email service refused it."));
        }

        await _quota.RecordSentAsync(EmailKind.Custom, null, provider);
        return Result.Success();
    }

    public async Task<Result> SendAnnouncementAsync(
        EmailRecipient to, NoteFusion.Application.Inbox.Templates.AnnouncementEmail email, EmailKind kind, CancellationToken ct = default)
    {
        // Held by the quota: nothing went, and the queue keeps it for a run with room.
        if (EmailBudget.IsOptional(kind) && !await _quota.AllowsOptionalAsync(kind, ct))
            return Result.Failure(EmailBudget.Held);

        var message = _template.Announcement(to, email);
        string? provider = null;
        try
        {
            provider = await _transport.SendAsync(message with { Promotional = true }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not send the template email \"{Subject}\" to {Recipient}.", message.Subject, message.ToEmail);
            // Not sent at all: the queue keeps it for a later run instead of spending a try.
            if (ex is EmailDeliveryException { ProviderUnavailable: true })
                return Result.Failure(ProviderErrors.Unavailable);
            return Result.Failure(Error.Failure("EMAIL_DELIVERY_FAILED", "the email service refused it."));
        }

        await _quota.RecordSentAsync(kind, null, provider);
        return Result.Success();
    }

    public Task SendWaitlistConfirmationAsync(EmailRecipient to, CancellationToken ct = default)
        => TrySendAsync(EmailKind.WaitlistConfirmation, _template.WaitlistConfirmation(to), ct);

    public Task SendPasswordChangedAsync(EmailRecipient to, CancellationToken ct = default)
        => TrySendAsync(EmailKind.PasswordChanged, _template.PasswordChanged(to), ct);

    public Task SendPasswordChangeCodeAsync(EmailRecipient to, string code, CancellationToken ct = default)
        => TrySendAsync(EmailKind.PasswordChangeCode, _template.PasswordChangeCode(to, code), ct);

    public Task SendSubscriptionReceiptAsync(
        EmailRecipient to, SubscriptionReceipt receipt, CancellationToken ct = default)
        => TrySendAsync(EmailKind.Receipt, _template.SubscriptionReceipt(to, receipt), ct);

    public Task SendPaymentFailedAsync(EmailRecipient to, string planName, CancellationToken ct = default)
        => TrySendAsync(EmailKind.PaymentFailed, _template.PaymentFailed(to, planName), ct);

    public Task SendCheckoutAbandonedAsync(EmailRecipient to, string planName, CancellationToken ct = default)
        => TrySendAsync(EmailKind.CheckoutReminder, _template.CheckoutAbandoned(to, planName), ct);

    public Task SendSubscriptionExpiringAsync(
        EmailRecipient to, SubscriptionExpiry expiry, CancellationToken ct = default)
        => TrySendAsync(EmailKind.SubscriptionExpiring, _template.SubscriptionExpiring(to, expiry), ct);

    public Task SendAccountAlreadyExistsAsync(EmailRecipient to, CancellationToken ct = default)
        => TrySendAsync(EmailKind.AccountAlreadyExists, _template.AccountAlreadyExists(to), ct);

    public Task SendPasswordResetAsync(EmailRecipient to, string resetUrl, CancellationToken ct = default)
        => TrySendAsync(EmailKind.PasswordReset, _template.PasswordReset(to, resetUrl), ct);

    public Task SendEmailVerificationAsync(EmailRecipient to, string code, CancellationToken ct = default)
        => TrySendAsync(EmailKind.Verification, _template.VerifyEmail(to, code), ct);

    public Task SendAdminCodeAsync(EmailRecipient to, string code, bool setup, CancellationToken ct = default)
        => TrySendAsync(EmailKind.AdminCode, _template.AdminCode(to, code, setup), ct);

    public Task SendAdminPhoneAddedAsync(EmailRecipient to, string phoneLabel, DateTime atUtc, CancellationToken ct = default)
        => TrySendAsync(EmailKind.AdminPhoneAdded, _template.AdminPhoneAdded(to, phoneLabel, atUtc), ct);

    public Task SendAdminPasskeyAddedAsync(EmailRecipient to, string passkeyName, DateTime atUtc, CancellationToken ct = default)
        => TrySendAsync(EmailKind.AdminPasskeyAdded, _template.AdminPasskeyAdded(to, passkeyName, atUtc), ct);

    public Task SendTranscriptionFailedAsync(EmailRecipient to, bool onPro, CancellationToken ct = default)
        => TrySendAsync(EmailKind.TranscriptionTips, _template.TranscriptionFailed(to, onPro), ct);

    public Task SendSupportFollowUpAsync(EmailRecipient to, NoteFusion.Application.Support.SupportFollowUpEmail email, CancellationToken ct = default)
        => TrySendAsync(EmailKind.SupportFollowUp, _template.SupportFollowUp(to, email), ct);

    public Task SendCustomEmailAsync(
        EmailRecipient to,
        string subject,
        string heading,
        string bodyHtml,
        string? ctaText = null,
        string? ctaUrl = null,
        CancellationToken ct = default)
        => TrySendAsync(EmailKind.Custom, _template.Custom(to, subject, heading, bodyHtml, ctaText, ctaUrl), ct);

    public Task SendAdminNoticeAsync(
        EmailRecipient to, string subject, string heading, string bodyHtml, string? ctaText = null, string? ctaUrl = null,
        CancellationToken ct = default)
        => TrySendAsync(EmailKind.AdminNotice, _template.Custom(to, subject, heading, bodyHtml, ctaText, ctaUrl), ct);

    public Task SendAdminSecurityAsync(
        EmailRecipient to, string subject, string heading, string bodyHtml, string? ctaText = null, string? ctaUrl = null,
        CancellationToken ct = default)
        => TrySendAsync(EmailKind.AdminSecurity, _template.Custom(to, subject, heading, bodyHtml, ctaText, ctaUrl), ct);

    public Task SendAdminStatusAsync(
        EmailRecipient to, string subject, string heading, string bodyHtml, string? ctaText = null, string? ctaUrl = null,
        CancellationToken ct = default)
        => TrySendAsync(EmailKind.AdminStatus,
            _template.Custom(to, subject, heading, bodyHtml, ctaText, ctaUrl) with { Headers = HighestPriority }, ct);

    /// <summary>
    /// The headers mail apps read as "urgent": Outlook and Apple Mail flag it, and a Gmail filter can mark it important
    /// (docs/DEPLOYMENT.md, "Status alerts"). <c>X-</c> headers only: Cloudflare Email Service refuses a whole send that
    /// carries a header neither on its allowlist nor starting <c>X-</c>, and a refusal that is
    /// its answer to us is never retried through Resend.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> HighestPriority = new Dictionary<string, string>
    {
        ["X-Priority"] = "1 (Highest)",
        ["X-MSMail-Priority"] = "High",
    };

    public Task SendSecurityNoticeAsync(
        EmailRecipient to, string subject, string heading, string bodyHtml, string? ctaText = null, string? ctaUrl = null,
        CancellationToken ct = default)
        => TrySendAsync(EmailKind.SecurityNotice, _template.Custom(to, subject, heading, bodyHtml, ctaText, ctaUrl), ct);

    public Task SendAccountDeletionAsync(
        EmailRecipient to, string subject, string heading, string bodyHtml, string? ctaText = null, string? ctaUrl = null,
        CancellationToken ct = default)
        => TrySendAsync(EmailKind.AccountDeletion, _template.Custom(to, subject, heading, bodyHtml, ctaText, ctaUrl), ct);

    public async Task<Result> SendOutreachAsync(EmailRecipient to, OutreachEmail email, CancellationToken ct = default)
    {
        // Held by the quota: nothing went, so the outreach keeps the message for a later run, as below.
        if (!await _quota.AllowsOptionalAsync(EmailKind.Outreach, ct))
            return Result.Failure(EmailBudget.Held);

        var message = _template.Outreach(to, email);
        string? provider = null;
        try
        {
            provider = await _transport.SendAsync(message with { Promotional = true }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not send outreach \"{Subject}\" to {Recipient}.", message.Subject, message.ToEmail);
            // Not sent at all, so the outreach keeps the message for a later run instead of spending a try.
            if (ex is EmailDeliveryException { ProviderUnavailable: true })
                return Result.Failure(ProviderErrors.Unavailable);
            return Result.Failure(Error.Failure("EMAIL_DELIVERY_FAILED", ex.Message));
        }

        await _quota.RecordSentAsync(EmailKind.Outreach, null, provider);
        return Result.Success();
    }

    public async Task<Result> SendAdvisorFollowUpAsync(
        EmailRecipient to, NoteFusion.Application.Admin.Advisor.AdvisorFollowUpEmail email, CancellationToken ct = default)
    {
        // Held by the quota: nothing went, and the admin is told so to try later.
        if (!await _quota.AllowsOptionalAsync(EmailKind.AdvisorFollowUp, ct))
            return Result.Failure(EmailBudget.Held);

        var message = _template.AdvisorFollowUp(to, email);
        string? provider = null;
        try
        {
            provider = await _transport.SendAsync(message with { Promotional = true }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not send an Advisor follow-up \"{Subject}\" to {Recipient}.", message.Subject, message.ToEmail);
            return Result.Failure(ex is EmailDeliveryException { ProviderUnavailable: true }
                ? ProviderErrors.Unavailable
                : Error.Failure("EMAIL_DELIVERY_FAILED", "the email service refused it."));
        }

        await _quota.RecordSentAsync(EmailKind.AdvisorFollowUp, null, provider);
        return Result.Success();
    }

    public async Task<Result> SendOfferAsync(
        EmailRecipient to, OfferEmailContent email, bool test = false, CancellationToken ct = default)
    {
        // A test goes to the admin who asked for it, whatever the quota: written for one case, as an admin's message is.
        var kind = test ? EmailKind.Custom : EmailKind.Offer;
        if (!test && !await _quota.AllowsOptionalAsync(kind, ct))
            return Result.Failure(EmailBudget.Held);

        var message = _template.Offer(to, email);
        string? provider = null;
        try
        {
            provider = await _transport.SendAsync(message with { Promotional = true }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not send offer email \"{Subject}\" to {Recipient}.", message.Subject, message.ToEmail);
            // Not sent at all: the queue keeps it for a later run instead of spending a try.
            if (ex is EmailDeliveryException { ProviderUnavailable: true })
                return Result.Failure(ProviderErrors.Unavailable);
            return Result.Failure(Error.Failure("EMAIL_DELIVERY_FAILED", ex.Message));
        }

        await _quota.RecordSentAsync(kind, null, provider);
        return Result.Success();
    }

    private async Task TrySendAsync(EmailKind kind, EmailMessage message, CancellationToken ct)
    {
        string? provider = null;
        try
        {
            // The quota logs the hold. An inline optional email has nothing to retry it later; mail a stranger can
            // cause (a code, a reset link, a hand-over notice) is held once it has used its share, so it can never be
            // what leaves a receipt or an admin's code without room.
            if (!await _quota.AllowsAsync(kind, message.ToEmail, ct))
                return;

            provider = await _transport.SendAsync(message with { Promotional = EmailStreams.IsPromotional(kind) }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown, or the client hung up. Not a delivery problem worth a warning.
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex, "Could not send \"{Subject}\" to {Recipient}.", message.Subject, message.ToEmail);
            return;
        }

        await _quota.RecordSentAsync(kind, message.ToEmail, provider);
    }
}
