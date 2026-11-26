using System.Text.RegularExpressions;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Inbox.Templates;

namespace NoteFusion.Infrastructure.Email;

/// <summary>
/// A template from the email library (<see cref="AnnouncementEmail"/>: the 1,000 users note, the Christmas emails), in the
/// standard shell: the chosen library picture across the top, the heading, "Hi Ada," and the words, one button, an
/// optional small link under it, and, for an account, the marketing footer (why it came, the founder-notes unsubscribe,
/// the postal address). Sent from NoteFusion with replies to support, or, written in Mail's Write, from the admin's own
/// From with replies to it.
/// </summary>
public sealed partial class BrandedEmailTemplate
{
    private const string AnnouncementReason = "You're getting this because you have a NoteFusion account.";

    [GeneratedRegex(@"\r?\n\s*\r?\n")]
    private static partial Regex ParagraphBreak();

    public EmailMessage Announcement(EmailRecipient to, AnnouncementEmail email)
    {
        var rendered = RenderAnnouncement(to, email);
        var from = email.FromLocal is { Length: > 0 } local ? $"{local}@{SendingDomain}" : null;
        return new EmailMessage(
            to.Email,
            to.Name,
            rendered.Subject,
            rendered.Html,
            rendered.Text,
            ReplyTo: from ?? _settings.SupportEmail,
            FromName: email.FromName?.Trim() is { Length: > 0 } name ? name : null,
            Headers: email.UnsubscribeUrl is { } unsubscribe
                ? new Dictionary<string, string>
                {
                    ["List-Unsubscribe"] = $"<{unsubscribe}>",
                    ["List-Unsubscribe-Post"] = "List-Unsubscribe=One-Click",
                }
                : null,
            FromAddress: from);
    }

    public RenderedEmail RenderAnnouncement(EmailRecipient to, AnnouncementEmail email)
    {
        var greeting = Greeting(to);
        var paragraphs = ParagraphBreak().Split(email.Body.Trim())
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();

        var html = Paragraphs([Encode(greeting), .. paragraphs.Select(p => Linkify(Encode(p)).Replace("\n", "<br>"))]);
        var link = email.LinkLabel is { } label && email.LinkUrl is { } url
            ? $"""

                                <p class="nf-muted" style="margin:16px 0 0;font-family:{FontStack};font-size:14px;line-height:1.6;color:{Muted}"><a class="nf-link" href="{Encode(url)}" style="color:{Blue};text-decoration:underline">{Encode(label)}</a></p>
              """
            : string.Empty;
        var hero = email.Image is { } image
            ? new EmailHero(AssetUrl(image.File), image.Width, image.Height, image.Alt)
            : null;
        var marketing = email.UnsubscribeUrl is { } unsubscribeUrl
            ? new MarketingFooter(unsubscribeUrl, email.PostalAddress, AnnouncementReason)
            : null;

        var page = Layout(
            email.Subject,
            email.Preheader,
            email.Heading,
            html,
            new CallToAction(email.ButtonLabel, email.ButtonUrl),
            marketing,
            hero,
            afterButtonHtml: link);

        var text = new List<string> { greeting, "" };
        foreach (var paragraph in paragraphs)
            text.AddRange([paragraph, ""]);
        text.Add($"{email.ButtonLabel}: {email.ButtonUrl}");
        if (email.LinkLabel is { } textLabel && email.LinkUrl is { } textUrl)
            text.Add($"{textLabel}: {textUrl}");
        if (email.UnsubscribeUrl is { } textUnsubscribe)
        {
            text.AddRange(
            [
                "",
                "",
                $"{AnnouncementReason} Questions? Reply to this email or write to {_settings.SupportEmail}.",
                $"Don't want emails like this? Unsubscribe: {textUnsubscribe}",
                $"NoteFusion · {email.PostalAddress ?? _settings.AppUrl}",
            ]);
            return new RenderedEmail(email.Subject, email.Preheader, page, string.Join("\n", text));
        }

        return new RenderedEmail(email.Subject, email.Preheader, page, Footer(string.Join("\n", text)));
    }
}

/// <summary>The console's preview of a template email, rendered by the same <see cref="BrandedEmailTemplate"/> the sender uses.</summary>
public sealed class AnnouncementEmailRenderer : IAnnouncementEmailRenderer
{
    private readonly BrandedEmailTemplate _template;

    public AnnouncementEmailRenderer(BrandedEmailTemplate template) => _template = template;

    public RenderedEmail Render(EmailRecipient to, AnnouncementEmail email) => _template.RenderAnnouncement(to, email);
}
