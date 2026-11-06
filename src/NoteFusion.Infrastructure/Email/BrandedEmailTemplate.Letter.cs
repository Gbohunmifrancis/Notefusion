using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Infrastructure.Email;

/// <summary>
/// A letter written in the console's Mail (<see cref="OutgoingLetter"/>): a plain email as a person writes one, no logo, banner or
/// button, the admin's own words and signature, from the address they chose on the sending domain, replies to that address.
/// Links in the words are made clickable; nothing else is added.
/// </summary>
public sealed partial class BrandedEmailTemplate
{
    /// <summary>The domain every email goes from (<c>Email__FromAddress</c>'s): a letter's From is a name on it.</summary>
    public string SendingDomain => _settings.FromAddress.Split('@') is [_, var domain] ? domain.Trim().ToLowerInvariant() : "notefusion.studio";

    public EmailMessage Letter(OutgoingLetter letter)
    {
        var from = $"{letter.FromLocal}@{SendingDomain}";
        var body = letter.Body.Replace("\r\n", "\n").Trim();
        var html = new StringBuilder()
            .Append("<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"></head>")
            .Append("<body style=\"margin:0;padding:16px;font-family:Arial,Helvetica,sans-serif;font-size:15px;line-height:1.55;color:#1f2937;background:#ffffff\">");
        foreach (var paragraph in Regex.Split(body, @"\n\s*\n"))
            html.Append("<p style=\"margin:0 0 14px\">").Append(Linkify(WebUtility.HtmlEncode(paragraph.Trim())).Replace("\n", "<br>")).Append("</p>");
        html.Append("</body></html>");
        return new EmailMessage(
            letter.To.Email,
            letter.To.Name,
            letter.Subject.Trim(),
            html.ToString(),
            body,
            ReplyTo: from,
            FromName: letter.FromName.Trim(),
            FromAddress: from);
    }

    /// <summary>http(s) addresses in already-encoded text, made links (the text stays as written).</summary>
    private static string Linkify(string encoded)
        => Regex.Replace(encoded, @"https?://[^\s<>&""]+(?:&amp;[^\s<>&""]+)*", m =>
            $"<a href=\"{m.Value}\" style=\"color:#2563eb\">{m.Value}</a>");
}
