using Microsoft.Extensions.Logging;

namespace NoteFusion.Infrastructure.Email;

/// <summary>
/// Puts each email on its provider (<see cref="NoteFusion.Application.Common.EmailStreams"/>). Transactional mail goes
/// through Cloudflare Email Service when it is set up, and through Resend when Cloudflare refused it or could not be
/// reached before anything left (its daily limit, its setup, an outage), so nobody waits for a code; never after a send
/// that may have landed. Marketing mail (<see cref="EmailMessage.Promotional"/>) goes through Resend only, from
/// <c>Email__PromotionalDomain</c> when set, so a complaint about an offer never costs a code its inbox. With neither
/// provider set up everything is logged, as in development.
/// </summary>
public sealed class RoutingEmailTransport : IEmailTransport
{
    private readonly IEmailTransport? _cloudflare;
    private readonly IEmailTransport? _resend;
    private readonly IEmailTransport _log;
    private readonly EmailSettings _settings;
    private readonly ILogger<RoutingEmailTransport> _logger;

    public RoutingEmailTransport(
        IEmailTransport? cloudflare, IEmailTransport? resend, IEmailTransport log, EmailSettings settings,
        ILogger<RoutingEmailTransport> logger)
    {
        _cloudflare = cloudflare;
        _resend = resend;
        _log = log;
        _settings = settings;
        _logger = logger;
    }

    public async Task<string> SendAsync(EmailMessage message, CancellationToken ct)
    {
        if (message.Promotional)
        {
            if (_resend is not null)
                return await _resend.SendAsync(FromPromotionalDomain(message), ct);
            if (_cloudflare is null)
                return await _log.SendAsync(message, ct);
            // Cloudflare alone: its terms allow no marketing mail, so it is not sent at all.
            throw new EmailDeliveryException(
                $"Marketing mail needs Resend (Email__ApiKey); \"{message.Subject}\" was not sent, as Cloudflare Email Service takes transactional mail only.");
        }

        if (_cloudflare is null)
            return await (_resend ?? _log).SendAsync(message, ct);

        try
        {
            return await _cloudflare.SendAsync(message, ct);
        }
        catch (EmailDeliveryException ex) when ((ex.ProviderUnavailable || ex.Refused) && _resend is not null)
        {
            // Nothing left Cloudflare: Resend sends it, and the quota counts it as Resend's.
            _logger.LogWarning(
                "Cloudflare Email Service did not take \"{Subject}\" ({Reason}); sending it through Resend.",
                message.Subject, ex.Message);
            return await _resend.SendAsync(message, ct);
        }
    }

    /// <summary>
    /// The marketing domain's sender: the same name before the @ on <c>Email__PromotionalDomain</c>, and replies still
    /// going where they went (the original sender when nothing else is set), as the marketing domain has no inbox.
    /// </summary>
    internal EmailMessage FromPromotionalDomain(EmailMessage message)
    {
        var domain = _settings.PromotionalDomain;
        if (string.IsNullOrWhiteSpace(domain))
            return message;
        var from = string.IsNullOrWhiteSpace(message.FromAddress) ? _settings.FromAddress : message.FromAddress!;
        var at = from.LastIndexOf('@');
        if (at <= 0)
            return message;
        return message with
        {
            FromAddress = $"{from[..at]}@{domain}",
            ReplyTo = message.ReplyTo ?? _settings.ReplyTo ?? from,
        };
    }
}
