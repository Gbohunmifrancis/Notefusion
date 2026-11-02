using System.Globalization;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Support;

namespace NoteFusion.Infrastructure.Email;

/// <summary>
/// The support assistant's check-in (<see cref="SupportFollowUpEmail"/>): we answered a problem and heard nothing back, so
/// did it sort it out, and the day the conversation closes if we still hear nothing. The button opens the chat itself
/// (the web app's for an account, the website's for a visitor), where answering keeps it open.
/// </summary>
public sealed partial class BrandedEmailTemplate
{
    public EmailMessage SupportFollowUp(EmailRecipient to, SupportFollowUpEmail email)
    {
        var name = FirstName(to);
        var greeting = name is null ? "Hi there," : $"Hi {name},";
        var closes = email.ClosesOn.ToString("dddd d MMMM", CultureInfo.InvariantCulture);
        var url = _settings.AppUrl.TrimEnd('/') + (email.HasAccount ? "/app?support=1" : "/?support=1");
        var problem = email.Problem.Trim().TrimEnd('.');
        var asked = $"We answered your message about {problem} a couple of days ago and haven't heard back. Did that sort it out?";
        const string keep = "If anything is still not right, reply in the chat and we'll pick it up from there.";
        var close = $"If we don't hear from you by {closes}, we'll close the conversation. Writing to us again opens it at any time.";

        return Compose(
            to,
            subject: "Did that sort it out?",
            preheader: $"About {problem}. We'll close the conversation on {closes} if we don't hear back.",
            heading: "Did that sort it out?",
            bodyHtml: Paragraphs(Encode(greeting), Encode(asked), Encode(keep), Encode(close)),
            cta: new CallToAction("Open the chat", url),
            textBody: Text(greeting, "", asked, "", keep, "", close, "", "Open the chat: " + url));
    }
}
