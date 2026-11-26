using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Inbox.Broadcasts;

namespace NoteFusion.Application.Inbox.Templates;

/// <summary>
/// A template email as it goes to one person: the words, the button, an optional small link under it, the library
/// picture (never an address from outside), and the marketing footer's unsubscribe link and postal address when it is
/// for an account.
/// </summary>
/// <param name="Body">Paragraphs split by blank lines; the greeting is added by the renderer.</param>
/// <param name="UnsubscribeUrl">The founder-notes one-click unsubscribe; null for an address with no account.</param>
/// <param name="PostalAddress">The company's postal address for the footer; null leaves the site's link there instead.</param>
/// <param name="FromLocal">A Write letter's own From (the name before the @, replies to it); null for NoteFusion's own sender.</param>
public sealed record AnnouncementEmail(
    string Subject,
    string Preheader,
    string Heading,
    string Body,
    string ButtonLabel,
    string ButtonUrl,
    EmailImage? Image,
    string? LinkLabel,
    string? LinkUrl,
    string? UnsubscribeUrl,
    string? PostalAddress,
    string? FromLocal = null,
    string? FromName = null);

/// <summary>An email as it goes out: what the console's preview shows and what the sender sends.</summary>
public sealed record RenderedEmail(string Subject, string Preheader, string Html, string Text);

/// <summary>Renders a template email with the same shell the sender uses, for the console's preview.</summary>
public interface IAnnouncementEmailRenderer
{
    RenderedEmail Render(EmailRecipient to, AnnouncementEmail email);
}

/// <summary>Builds an <see cref="AnnouncementEmail"/> from a template, the admin's words and the picture they chose.</summary>
public static class AnnouncementComposer
{
    /// <summary>The unsubscribe link a preview shows: the page with no token, so a click in the console unsubscribes nobody.</summary>
    public static string PreviewUnsubscribeUrl(BroadcastSettings settings) => $"{settings.ApiBaseUrl.TrimEnd('/')}/api/email/unsubscribe";

    public static string UnsubscribeUrl(BroadcastSettings settings, Outreach.IEmailUnsubscribeTokens tokens, Guid userId)
        => $"{settings.ApiBaseUrl.TrimEnd('/')}/api/email/unsubscribe?token={tokens.Create(userId)}";

    public static AnnouncementEmail Build(
        EmailTemplate template,
        string? imageKey,
        string? subject,
        string? heading,
        string? body,
        BroadcastSettings settings,
        string? unsubscribeUrl,
        string? fromLocal = null,
        string? fromName = null)
        => new(
            string.IsNullOrWhiteSpace(subject) ? template.Subject : subject.Trim(),
            template.Preheader,
            string.IsNullOrWhiteSpace(heading) ? template.Heading : heading.Trim(),
            string.IsNullOrWhiteSpace(body) ? template.Body : body.Replace("\r\n", "\n").Trim(),
            template.ButtonLabel,
            EmailTemplates.SiteLink(settings.SiteUrl, template.ButtonPath),
            template.Allows(imageKey) ? EmailTemplates.Image(imageKey) : null,
            template.LinkLabel,
            template.LinkPath is { } path ? EmailTemplates.SiteLink(settings.SiteUrl, path) : null,
            unsubscribeUrl,
            settings.PostalAddressSet ? settings.PostalAddress.Trim() : null,
            fromLocal,
            fromName);
}
