using NoteFusion.Application.Admin.Advisor;
using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Infrastructure.Email;

/// <summary>
/// A follow-up sent from the console's Advisor (<see cref="AdvisorFollowUpEmail"/>): the founder's personal note, written
/// as the outreach notes are (first person, signed, from "{name} from NoteFusion", replies to the founder), its words the
/// admin's, with at most one button and the founder-notes unsubscribe in the footer and headers.
/// </summary>
public sealed partial class BrandedEmailTemplate
{
    public EmailMessage AdvisorFollowUp(EmailRecipient to, AdvisorFollowUpEmail email)
    {
        var first = FirstName(to) ?? "there";
        var appUrl = _settings.AppUrl.TrimEnd('/') + "/app";
        var cta = email.Cta switch
        {
            "upgrade" => new CallToAction("See the plans", appUrl + "?upgrade=1"),
            "app" => new CallToAction("Open NoteFusion", appUrl),
            _ => null,
        };
        var greeting = $"Hi {first},";
        var preheader = email.Paragraphs.Count > 0 ? email.Paragraphs[0] : email.Subject;
        if (preheader.Length > 110)
            preheader = preheader[..109] + "…";
        var html = Paragraphs([Encode(greeting), .. email.Paragraphs.Select(Encode), $"Thanks,<br>{Encode(email.FromName)}<br>NoteFusion"]);
        var text = Text(
            [
                greeting, "",
                .. email.Paragraphs.SelectMany(p => new[] { p, "" }),
                "Thanks,", email.FromName, "NoteFusion",
                .. cta is null ? Array.Empty<string>() : ["", $"{cta.Label}: {cta.Url}"],
                "", $"Don't want emails like this? Unsubscribe: {email.UnsubscribeUrl}",
            ]);

        return new EmailMessage(
            to.Email,
            to.Name,
            email.Subject,
            Layout(email.Subject, preheader, email.Subject, html, cta, new MarketingFooter(email.UnsubscribeUrl, null, NoteReason)),
            Footer(text),
            ReplyTo: email.ReplyTo,
            FromName: $"{email.FromName} from NoteFusion",
            Headers: new Dictionary<string, string>
            {
                ["List-Unsubscribe"] = $"<{email.UnsubscribeUrl}>",
                ["List-Unsubscribe-Post"] = "List-Unsubscribe=One-Click",
            });
    }
}
