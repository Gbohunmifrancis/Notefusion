using System.Globalization;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Outreach;
using NoteFusion.Core.Enums;

namespace NoteFusion.Infrastructure.Email;

/// <summary>
/// The founder's customer-research notes (<see cref="OutreachEmail"/>). Written as a person writes, in the
/// first person and signed with the configured name, sent as "{founder} from NoteFusion" with replies going
/// to the founder. Each carries a one-click unsubscribe link in the footer and the List-Unsubscribe headers
/// mail providers expect on anything that is not transactional.
/// </summary>
public sealed partial class BrandedEmailTemplate
{
    /// <summary>West Africa Time, fixed (no daylight saving), for the "you tried it on" date.</summary>
    private static readonly TimeSpan OutreachOffset = TimeSpan.FromHours(1);

    public EmailMessage Outreach(EmailRecipient to, OutreachEmail email)
    {
        var first = FirstName(to) ?? "there";
        var founder = email.FounderName.Trim();
        var appUrl = _settings.AppUrl.TrimEnd('/') + "/app";

        var (subject, heading, preheader, lines, cta) = email.Segment switch
        {
            OutreachSegment.CheckoutAbandoned => (
                "What stopped you from getting Pro?",
                "A quick question",
                "Was it the price, the payment method, or something else?",
                new[]
                {
                    $"This is {founder}, I built NoteFusion. I saw you were about to get Pro the other day but didn't finish, and that's completely fine.",
                    "Could you tell me what stopped you? Was it the price, the payment method, or something else?",
                    "Just reply to this email. Your answer will directly change what I fix next, and I'll give you a month of Pro free as thanks.",
                },
                (CallToAction?)null),
            OutreachSegment.ActiveUser => (
                "10 minutes to make NoteFusion better?",
                "Thank you for using NoteFusion",
                "I'd love to hear what you use it for.",
                new[]
                {
                    $"{founder} here from NoteFusion. You're one of our most active users. Thank you!",
                    "I'd love a 10-minute call (phone, video or WhatsApp, whichever suits you) to hear what you use it for and what would make it better. As a thank-you I'll give you a free month of Pro.",
                    "Just reply with a time that suits you this week.",
                },
                null),
            OutreachSegment.TrialSpent when email.PayPerSong => (
                "Your free take is done",
                "Your free take is done: here's what comes next",
                "The first 30 seconds are yours to keep.",
                new[]
                {
                    $"{founder} here, I built NoteFusion. You've used this month's free take. I hope it came out well.",
                    $"Its first {PayPerSong.FreeSeconds} seconds are yours to read and keep, and this month's free take comes back on the first of next month.",
                    SongOffer(email),
                    "And if something didn't come out right, just reply. I read every email.",
                },
                new CallToAction("Open NoteFusion", appUrl)),
            OutreachSegment.TrialSpent => (
                "Your Pro transcription is done",
                "Your trial is done: here's what you keep",
                "That sheet keeps playback and Learn my part for good.",
                new[]
                {
                    $"{founder} here, I built NoteFusion. You've used your free transcription with everything Pro has. I hope it came out well.",
                    $"That sheet keeps playback and Learn my part for good. From now on you get {FreeTier.TrialGenerations} free transcription a week: the sheet itself, without playback.",
                    TrialOffer(email),
                    "And if something didn't come out right, just reply. I read every email.",
                },
                new CallToAction("See Pro", appUrl + "?upgrade=1")),
            OutreachSegment.TriedOnce => (
                "Did your sheet come out right?",
                "Did your sheet come out right?",
                "Even a one-line reply helps a lot.",
                new[]
                {
                    $"{founder} from NoteFusion. You tried NoteFusion {TriedOn(email.TriedOnUtc)}. Did the sheet come out the way you hoped?",
                    "Even a one-line reply helps a lot (“it was wrong”, “I only needed one song”, “too expensive”…).",
                    "If you reply, I'll add a free month of Pro to your account.",
                },
                null),
            _ => (
                "Was something in the way?",
                "Can I help with your first song?",
                "Tell me the song you were hoping to write out.",
                new[]
                {
                    $"{founder} from NoteFusion. You signed up but haven't transcribed anything yet. Was something in the way?",
                    "Reply and tell me what song you were hoping to write out, and I'll help you get it done.",
                },
                new CallToAction("Open NoteFusion", appUrl)),
        };

        var greeting = $"Hi {first},";
        var html = Paragraphs([Encode(greeting), .. lines.Select(Encode), $"Thanks,<br>{Encode(founder)}<br>NoteFusion"]);
        var text = Text(
            [
                greeting, "",
                .. lines.SelectMany(l => new[] { l, "" }),
                "Thanks,", founder, "NoteFusion",
                .. cta is null ? Array.Empty<string>() : ["", $"{cta.Label}: {cta.Url}"],
                "", $"Don't want emails like this? Unsubscribe: {email.UnsubscribeUrl}",
            ]);

        return new EmailMessage(
            to.Email,
            to.Name,
            subject,
            Layout(subject, preheader, heading, html, cta, new MarketingFooter(email.UnsubscribeUrl, null, NoteReason)),
            Footer(text),
            ReplyTo: email.ReplyTo,
            FromName: $"{founder} from NoteFusion",
            Headers: new Dictionary<string, string>
            {
                ["List-Unsubscribe"] = $"<{email.UnsubscribeUrl}>",
                ["List-Unsubscribe-Post"] = "List-Unsubscribe=One-Click",
            });
    }

    /// <summary>What Pro adds and what it and one song cost, in the account's own prices when known.</summary>
    private static string TrialOffer(OutreachEmail email)
    {
        var lead = email.ProMonthlyPrice is { } p ? $"Pro is {p} a month:" : "Pro gives you";
        var song = email.SongPrice is { } s ? $" Or buy just one song for {s} when you need it." : " Or buy just one song when you need it.";
        return $"{lead} songs from YouTube and Spotify links, the voice taken out of a recording, six minutes, and playback and Learn my part on every sheet.{song}";
    }

    /// <summary>
    /// Pay per song's offer: Unlock this song for one song's price, five songs for the pack's, or Pro, in the account's own
    /// prices when known.
    /// </summary>
    private static string SongOffer(OutreachEmail email)
    {
        var song = email.SongPrice is { } s ? $" for {s}" : "";
        var pack = email.PackPrice is { } k ? $" Or buy five songs for {k} and unlock them when you need them: song credits never expire." : "";
        var pro = email.ProMonthlyPrice is { } p ? $"Pro is {p} a month" : "Pro";
        return $"To read the whole song, tap Unlock this song{song}.{pack} {pro} opens every song you write out, with playback and Learn my part.";
    }

    private static string TriedOn(DateTime? utc)
        => utc is { } at
            ? "on " + (at + OutreachOffset).ToString("d MMMM", CultureInfo.InvariantCulture)
            : "a little while ago";

    /// <summary>Why a founder's note or an Advisor follow-up came, said in its footer.</summary>
    private const string NoteReason = "You're getting this note because you have a NoteFusion account.";
}
