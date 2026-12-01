namespace NoteFusion.Infrastructure.Email;

/// <summary>A rendered email, ready to hand to a provider.</summary>
/// <remarks>
/// Both bodies are always supplied. The plain-text part is not optional politeness: an HTML-only
/// message scores worse with spam filters, and text-only clients would otherwise show nothing.
/// </remarks>
/// <param name="ReplyTo">Where replies go for this message; null means <c>Email__ReplyTo</c>.</param>
/// <param name="FromName">Sender display name for this message; null means <c>Email__FromName</c>.</param>
/// <param name="Headers">Extra headers (List-Unsubscribe on outreach); null for none.</param>
/// <param name="FromAddress">Sender address for this message, on the sending domain; null means <c>Email__FromAddress</c>.</param>
/// <param name="Promotional">
/// Marketing mail (an offer, a template sent to everyone, a founder's note): never handed to Cloudflare, whose terms allow
/// transactional mail only, and sent from <c>Email__PromotionalDomain</c> when that is set (<see cref="RoutingEmailTransport"/>).
/// Set by <see cref="EmailSender"/>, which knows what each email is.
/// </param>
public sealed record EmailMessage(
    string ToEmail,
    string? ToName,
    string Subject,
    string HtmlBody,
    string TextBody,
    string? ReplyTo = null,
    string? FromName = null,
    IReadOnlyDictionary<string, string>? Headers = null,
    string? FromAddress = null,
    bool Promotional = false);

/// <summary>
/// Delivers a rendered message. Kept separate from <see cref="NoteFusion.Application.Common.Interfaces.IEmailSender"/>
/// so the provider can be swapped (or silenced in development) without touching the branding, and so
/// the branding can be tested without any provider at all.
/// </summary>
public interface IEmailTransport
{
    /// <summary>
    /// Sends it and answers the provider that took it (<see cref="NoteFusion.Application.Common.EmailProviders"/>), which
    /// the quota records. Throws on failure; the caller decides whether a failed email matters.
    /// </summary>
    Task<string> SendAsync(EmailMessage message, CancellationToken ct);
}
