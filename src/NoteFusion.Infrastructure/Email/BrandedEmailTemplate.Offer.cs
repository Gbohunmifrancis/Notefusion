using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Offers;
using NoteFusion.Core.Enums;

namespace NoteFusion.Infrastructure.Email;

/// <summary>
/// A seasonal offer's email (<see cref="OfferEmailContent"/>, board p-halloween-offer P1) in the standard shell: the
/// season's art on a night band with "Halloween offer · until 31 October" under it, the headline, the greeting and the
/// offer's paragraphs, the price box in the person's own set (the usual price struck, the offer's beside it), three lines
/// on what Pro gives, one blue button, the end in their own time, and the marketing footer: why they got it, the
/// one-click unsubscribe and the company's postal address (<c>Email__PostalAddress</c>).
/// </summary>
/// <remarks>
/// The last call (<see cref="OfferEmailContent.LastCall"/>) is the same email near the end: "ends 31 October" under the
/// art, a live countdown under the headline (an animated GIF the API draws when it is opened, to the person's own
/// midnight), the usual price it goes back to, and a button that says so.
/// Every value from outside (the name, the admin's words, the links) is HTML-encoded here; the words' only markup is
/// the "30% off" made bold after encoding.
/// </remarks>
public sealed partial class BrandedEmailTemplate
{
    /// <summary>What the footer shows until <c>Email__PostalAddress</c> is set (the console refuses Send meanwhile).</summary>
    public const string PostalAddressPlaceholder = "[the company's postal address]";

    private const string OkTick = "#16a34a";

    /// <summary>The night band the season's art sits on.</summary>
    private const string Night = "#0E121A";

    /// <summary>A template's colours: the line under the art, the price box's tint and its label.</summary>
    private sealed record OfferSkin(string Line, string BoxFill, string BoxBorder, string Tag);

    private static readonly OfferSkin HalloweenSkin = new("#EDE6CF", "#FAF3EF", "#EDD6C9", "#AC4E1A");

    private static readonly OfferSkin ChristmasSkin = new("#F3DFB4", "#F1F7F4", "#C7DED4", "#1F6B50");

    /// <summary>Black Friday in NoteFusion's own blue: no season's colour, as it has no season.</summary>
    private static readonly OfferSkin BlackFridaySkin = new("#BFDBFE", "#EFF6FF", "#BFDBFE", "#1D4ED8");

    private static OfferSkin SkinOf(string template) => template switch
    {
        OfferTemplates.Christmas => ChristmasSkin,
        OfferTemplates.BlackFriday => BlackFridaySkin,
        _ => HalloweenSkin,
    };

    /// <summary>Why an offer email came, said in its footer.</summary>
    private const string OfferReason = "You're getting this because you have a NoteFusion account and email from us is switched on.";

    [GeneratedRegex(@"\d{1,2}% off")]
    private static partial Regex PercentOff();

    [GeneratedRegex(@"\r?\n\s*\r?\n")]
    private static partial Regex BlankLine();

    public EmailMessage Offer(EmailRecipient to, OfferEmailContent offer)
    {
        var rendered = RenderOffer(to, offer);
        return new EmailMessage(
            to.Email,
            to.Name,
            rendered.Subject,
            rendered.Html,
            rendered.Text,
            ReplyTo: _settings.SupportEmail,
            Headers: new Dictionary<string, string>
            {
                ["List-Unsubscribe"] = $"<{offer.UnsubscribeUrl}>",
                ["List-Unsubscribe-Post"] = "List-Unsubscribe=One-Click",
            });
    }

    public RenderedOfferEmail RenderOffer(EmailRecipient to, OfferEmailContent offer)
    {
        var skin = SkinOf(offer.Template);
        var pct = offer.PercentOff;
        var subject = OfferTemplates.Fill(offer.Words.Subject, pct);
        var preheader = OfferTemplates.Fill(offer.Words.Preheader, pct);
        var headline = OfferTemplates.Fill(offer.Words.Headline, pct);
        var paragraphs = BlankLine().Split(OfferTemplates.Fill(offer.Words.Body, pct).Trim())
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();
        var first = FirstName(to);
        var greeting = first is null ? "Hello," : $"Hello {first},";
        var until = offer.LastDay.ToString("d MMMM", CultureInfo.InvariantCulture);
        var endsOn = offer.LastDay.ToString("dddd d MMMM", CultureInfo.InvariantCulture);
        var buys = (offer.Prices.Any(p => p.Interval == BillingInterval.Monthly), offer.Prices.Any(p => p.Interval == BillingInterval.Yearly)) switch
        {
            (true, false) => "one month",
            (false, true) => "one year",
            _ => "one month or one year",
        };
        var usual = string.Join(" or ", offer.Prices.Select(p => $"{Usd(p.AmountMinor)} a {(p.Interval == BillingInterval.Yearly ? "year" : "month")}"));
        var endLine = offer.LastCall
            ? $"When the clock runs out at midnight on {endsOn}, your time, Pro goes back to its usual price{(usual.Length > 0 ? $" of {usual}" : string.Empty)}. Each payment buys {buys} of Pro; nothing renews by itself."
            : $"The offer ends at midnight on {endsOn}, your time. Each payment buys {buys} of Pro; nothing renews by itself.";
        var button = offer.LastCall ? $"Get {pct}% off before midnight" : $"Get {pct}% off Pro";
        var headerLine = offer.LastCall ? $"{offer.Label} · ends {until}" : $"{offer.Label} · until {until}";
        var address = string.IsNullOrWhiteSpace(_settings.PostalAddress) ? PostalAddressPlaceholder : _settings.PostalAddress.Trim();

        var body = new StringBuilder();
        // The live countdown (the last call only): a picture, so it plays in every mail app; its words say the same.
        if (offer.CountdownUrl is { } countdownUrl)
        {
            body.Append($"""

                                <table role="presentation" cellpadding="0" cellspacing="0" border="0" width="100%" style="margin:0 0 20px">
                                  <tr>
                                    <td align="center" bgcolor="{Night}" style="padding:12px 8px 8px;border-radius:10px;background-color:{Night}">
                                      <div style="font-family:{FontStack};font-size:12px;font-weight:600;letter-spacing:1.2px;text-transform:uppercase;color:{skin.Line};padding-bottom:6px">The offer ends in</div>
                                      <img src="{Encode(countdownUrl)}" width="480" height="140" alt="{Encode($"Ends at midnight on {endsOn}, your time")}" border="0" style="display:block;margin:0 auto;border:0;outline:none;width:100%;max-width:480px;height:auto" />
                                    </td>
                                  </tr>
                                </table>
                """);
        }
        body.Append(Paragraphs(
        [
            Encode(greeting),
            .. paragraphs.Select(p => PercentOff().Replace(Encode(p).Replace("\n", "<br>"), m => $"<strong style=\"color:{Ink}\">{m.Value}</strong>")),
        ]));

        var rows = new StringBuilder();
        for (var i = 0; i < offer.Prices.Count; i++)
        {
            var price = offer.Prices[i];
            var pad = i == 0 ? "0 0 0" : "12px 0 0";
            var period = price.Interval == BillingInterval.Yearly
                ? $"for one year<br>{Encode(Usd(PerMonth(price.OfferAmountMinor)))} a month"
                : "for one month";
            rows.Append($"""

                              <tr>
                                <td class="nf-ink" style="padding:{pad};font-family:{FontStack};font-size:15px;font-weight:600;color:{Ink};white-space:nowrap;vertical-align:top">{Encode(price.Name)}</td>
                                <td align="right" style="padding:{pad};font-family:{FontStack};vertical-align:top">
                                  <span class="nf-faint" style="font-size:14px;color:{Faint};text-decoration:line-through">{Encode(Usd(price.AmountMinor))}</span>&nbsp;
                                  <span class="nf-ink" style="font-size:18px;font-weight:700;color:{Ink}">{Encode(Usd(price.OfferAmountMinor))}</span>
                                  <div class="nf-muted" style="font-size:12.5px;color:{Muted};padding-top:1px">{period}</div>
                                </td>
                              </tr>
              """);
        }
        body.Append($"""

                                <table role="presentation" cellpadding="0" cellspacing="0" border="0" width="100%" style="margin:4px 0 6px">
                                  <tr>
                                    <td class="nf-box" bgcolor="{skin.BoxFill}" style="padding:18px 20px 20px;background-color:{skin.BoxFill};border:1px solid {skin.BoxBorder};border-radius:10px">
                                      <div class="nf-muted" style="font-family:{FontStack};font-size:12px;font-weight:600;letter-spacing:0.6px;text-transform:uppercase;color:{skin.Tag};padding-bottom:12px">{Encode(offer.Label)} &nbsp;·&nbsp; {pct}% off Pro</div>
                                      <table role="presentation" cellpadding="0" cellspacing="0" border="0" width="100%">{rows}
                                      </table>
                                    </td>
                                  </tr>
                                </table>
            """);

        string Tick(string cell) => $"""

                                  <tr>
                                    <td width="24" valign="top" style="padding:6px 0 0;font-family:{FontStack};font-size:15px;font-weight:700;color:{OkTick};line-height:1.5">&#10003;</td>
                                    <td class="nf-copy" style="padding:6px 0 0;font-family:{FontStack};font-size:15px;line-height:1.5;color:{Body}">{cell}</td>
                                  </tr>
            """;
        var em = $"font-style:normal;color:{Ink}";
        body.Append($"""

                                <table role="presentation" cellpadding="0" cellspacing="0" border="0" width="100%" style="margin:16px 0 0">{Tick("Whole songs up to six minutes, twenty a month")}{Tick($"Alto, tenor and bass under any tune, and <em style=\"{em}\">Learn my part</em> to rehearse yours")}{Tick("The fast lane: your songs never wait in a queue")}
                                </table>
            """);

        var after = $"""

                                <p class="nf-muted" style="margin:16px 0 0;font-family:{FontStack};font-size:14px;line-height:1.6;color:{Muted}">{Encode(endLine)}</p>
            """;
        var caption = $"""<div style="font-family:{FontStack};font-size:13px;font-weight:600;color:{skin.Line};letter-spacing:0.3px;padding-top:6px">{Encode(offer.Label)} &nbsp;·&nbsp; {(offer.LastCall ? "ends" : "until")} {Encode(until)}</div>""";

        var html = Layout(
            subject,
            preheader,
            headline,
            body.ToString(),
            new CallToAction(button, offer.OfferUrl),
            new MarketingFooter(offer.UnsubscribeUrl, address, OfferReason),
            new EmailHero(SeasonArtUrl(offer.Template), 560, 240, string.Empty, Night, 280, caption),
            afterButtonHtml: after,
            pixelUrl: offer.OpenPixelUrl);

        var text = new List<string> { headerLine, "", headline, "" };
        if (offer.LastCall)
            text.AddRange([$"Ends at midnight on {endsOn}, your time.", ""]);
        text.AddRange([greeting, ""]);
        foreach (var paragraph in paragraphs)
            text.AddRange([paragraph, ""]);
        text.Add($"{offer.Label.ToUpperInvariant()} · {pct}% OFF PRO");
        foreach (var price in offer.Prices)
        {
            text.Add(price.Interval == BillingInterval.Yearly
                ? $"{price.Name}: {Usd(price.OfferAmountMinor)} for one year (was {Usd(price.AmountMinor)}), {Usd(PerMonth(price.OfferAmountMinor))} a month"
                : $"{price.Name}: {Usd(price.OfferAmountMinor)} for one month (was {Usd(price.AmountMinor)})");
        }
        text.AddRange(
        [
            "",
            "- Whole songs up to six minutes, twenty a month",
            "- Alto, tenor and bass under any tune, and Learn my part to rehearse yours",
            "- The fast lane: your songs never wait in a queue",
            "",
            $"{button}: {offer.OfferUrl}",
            "",
            endLine,
            "",
            "",
            $"{OfferReason} Questions? Reply to this email or write to {_settings.SupportEmail}.",
            _settings.AppUrl,
            $"Don't want emails like this? Unsubscribe: {offer.UnsubscribeUrl}",
            $"NoteFusion · {address}",
        ]);

        return new RenderedOfferEmail(subject, preheader, html, string.Join("\n", text));
    }

    /// <summary>The season's header art (<c>web-site/email/season-{template}.png</c>, 560×240 shown 280×120), from the email assets' origin.</summary>
    private string SeasonArtUrl(string template)
    {
        var skin = template is OfferTemplates.Christmas or OfferTemplates.BlackFriday ? template : OfferTemplates.Halloween;
        return AssetUrl($"season-{skin}.png");
    }

    /// <summary>A yearly price's month: a twelfth, to the cent.</summary>
    private static long PerMonth(long yearlyMinor) => (long)Math.Round(yearlyMinor / 12m, MidpointRounding.AwayFromZero);

    /// <summary>Dollars as the site writes them: "$6.99", and a whole price without cents ("$55").</summary>
    private static string Usd(long minor)
        => minor % 100 == 0
            ? "$" + (minor / 100).ToString("#,0", CultureInfo.InvariantCulture)
            : "$" + (minor / 100m).ToString("#,0.00", CultureInfo.InvariantCulture);
}
