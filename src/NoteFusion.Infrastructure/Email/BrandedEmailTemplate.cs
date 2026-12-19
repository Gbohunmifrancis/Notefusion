using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Inbox.Sent;

namespace NoteFusion.Infrastructure.Email;

/// <summary>
/// Renders every NoteFusion email in one standard shell: the blue mark and wordmark over a white card, an optional
/// picture across the card's top, a short heading, a few short paragraphs, one button and a quiet footer. Colours are
/// the design system's (<c>mobile/src/design/theme.ts</c>, <c>web-admin/src/app/globals.css</c>).
/// </summary>
/// <remarks>
/// <para>
/// Email HTML is not web HTML. The rules this file follows, each because a real client breaks otherwise: tables for
/// layout (Outlook has no flexbox or grid), every style inline (a <c>&lt;style&gt;</c> block is only the phone and
/// dark-mode extras, which clients may drop), a solid <c>bgcolor</c> under anything coloured, a 600 px card that shrinks
/// on a phone, and a table-cell button whose whole cell is the link's colour (the bulletproof button).
/// </para>
/// <para>
/// The words are short on purpose and never use a dash as punctuation: commas, colons and full stops read the same in
/// every mail app and every language. Everything interpolated is HTML-encoded: a display name arrives from Google or a
/// sign-up form and is not ours to trust.
/// </para>
/// </remarks>
public sealed partial class BrandedEmailTemplate
{
    // ── Design tokens ────────────────────────────────────────────────────────────
    private const string Blue = "#2563eb";
    private const string BlueDeep = "#1d4ed8";
    private const string Ink = "#0f172a";
    private const string Body = "#334155";
    private const string Muted = "#64748b";
    private const string Faint = "#94a3b8";
    private const string Canvas = "#f3f5f9";
    private const string Surface = "#ffffff";
    private const string Border = "#e2e8f0";
    private const string SurfaceAlt = "#f5f7fb";
    private const string Danger = "#dc2626";

    private const string FontStack =
        "-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,Helvetica,Arial,sans-serif";

    private const string Mono = "ui-monospace,SFMono-Regular,Menlo,Consolas,monospace";

    private readonly EmailSettings _settings;

    private readonly PricingSettings _pricing;

    public BrandedEmailTemplate(EmailSettings settings, PricingSettings? pricing = null)
    {
        _settings = settings;
        _pricing = pricing ?? new PricingSettings();
    }

    public EmailMessage Welcome(EmailRecipient to)
    {
        var greeting = Greeting(to);
        const string lead = "Thanks for joining. Sing, play or upload any melody and NoteFusion writes it out in Tonic Solfa and staff notation, in any key.";
        const string tip = "Start with something short, like a hymn line or a voice memo. Fifteen seconds is plenty.";

        return Compose(
            to,
            subject: "Welcome to NoteFusion",
            preheader: "Turn any melody into Tonic Solfa and staff notation.",
            heading: "Welcome to NoteFusion",
            bodyHtml: Paragraphs(Encode(greeting),
                "Thanks for joining. Sing, play or upload any melody and NoteFusion writes it out in <strong>Tonic Solfa</strong> and <strong>staff notation</strong>, in any key.",
                Encode(tip)),
            cta: new CallToAction("Open NoteFusion", _settings.AppUrl),
            textBody: Text(greeting, "", lead, "", tip, "", _settings.AppUrl));
    }

    public EmailMessage WaitlistConfirmation(EmailRecipient to)
    {
        var greeting = Greeting(to);
        const string lead = "Thanks for joining the NoteFusion waitlist. We'll email you an invitation as soon as early access opens.";
        var questions = $"Questions in the meantime? Write to {_settings.SupportEmail}.";

        return Compose(
            to,
            subject: "You're on the NoteFusion waitlist",
            preheader: "We'll email you when early access opens.",
            heading: "You're on the waitlist",
            bodyHtml: Paragraphs(Encode(greeting), Encode(lead),
                $"Questions in the meantime? Write to {MailLink(_settings.SupportEmail)}."),
            cta: new CallToAction("Visit NoteFusion", _settings.AppUrl),
            textBody: Text(greeting, "", lead, "", questions, "", _settings.AppUrl));
    }

    public EmailMessage PasswordChanged(EmailRecipient to)
    {
        const string lead = "The password on your NoteFusion account was just changed, and your other devices were signed out.";
        const string fine = "If this was you, there's nothing to do.";
        var notYou = $"Not you? Reset your password now and write to {_settings.SupportEmail}.";

        return Compose(
            to,
            subject: "Your NoteFusion password was changed",
            preheader: "If this wasn't you, reset your password now.",
            heading: "Your password was changed",
            bodyHtml: Paragraphs(Encode(lead), Encode(fine))
                + Callout($"Not you? Reset your password now and write to {MailLink(_settings.SupportEmail)}.", Danger),
            cta: null,
            textBody: Text(lead, "", fine, "", notYou));
    }

    public EmailMessage PasswordChangeCode(EmailRecipient to, string code)
    {
        var greeting = Greeting(to);
        const string lead = "Enter this code in NoteFusion to change your password.";
        const string expires = "It expires in 15 minutes and works once.";
        var notYou = $"Didn't ask for it? Someone has your NoteFusion password. Change it now and write to {_settings.SupportEmail}.";

        return Compose(
            to,
            // The code in the subject, as the sign-up code is: SentMailPrivacy masks it and keeps the body back.
            subject: code + SentMailPrivacy.VerificationCodeSuffix,
            preheader: "Enter this code to change your password. It expires in 15 minutes.",
            heading: "Change your password",
            bodyHtml: Paragraphs(Encode(greeting), Encode(lead))
                + CodeBlock(code, "Verification code")
                + Paragraphs("It expires in <strong>15 minutes</strong> and works once.")
                + Callout($"Didn't ask for it? Someone has your NoteFusion password. Change it now and write to {MailLink(_settings.SupportEmail)}.", Danger),
            cta: null,
            textBody: Text(greeting, "", lead, "", $"    {code}", "", expires, "", notYou));
    }

    public EmailMessage AccountAlreadyExists(EmailRecipient to)
    {
        var greeting = Greeting(to);
        const string lead = "Someone tried to sign up with this email address. You already have a NoteFusion account, so nothing changed.";
        const string signIn = "If it was you, sign in instead. Forgot your password? Choose a new one with Forgot password on the sign-in screen.";
        const string notYou = "If it wasn't you, ignore this email. Nobody can get in without your password.";

        return Compose(
            to,
            subject: "You already have a NoteFusion account",
            preheader: "Sign in, or reset your password if you've forgotten it.",
            heading: "You already have an account",
            bodyHtml: Paragraphs(Encode(greeting), Encode(lead),
                    "If it was you, sign in instead. Forgot your password? Choose a new one with <strong>Forgot password</strong> on the sign-in screen.")
                + Callout(Encode(notYou), Blue),
            cta: new CallToAction("Sign in", _settings.AppUrl),
            textBody: Text(greeting, "", lead, "", signIn, "", notYou, "", _settings.AppUrl));
    }

    public EmailMessage PasswordReset(EmailRecipient to, string resetUrl)
    {
        var greeting = Greeting(to);
        const string lead = "Use the button below to choose a new NoteFusion password. The link works once and expires in 1 hour.";
        const string notYou = "Didn't ask for this? Ignore this email and your password stays the same.";

        return Compose(
            to,
            subject: SentMailPrivacy.PasswordResetSubject,
            preheader: "This link expires in 1 hour.",
            heading: "Reset your password",
            bodyHtml: Paragraphs(Encode(greeting),
                    "Use the button below to choose a new NoteFusion password. The link works once and expires in <strong>1 hour</strong>.",
                    Encode(notYou)),
            cta: new CallToAction("Reset password", resetUrl),
            textBody: Text(greeting, "", lead, "", resetUrl, "", notYou),
            afterButtonHtml: LinkFallback(resetUrl));
    }

    public EmailMessage VerifyEmail(EmailRecipient to, string code)
    {
        var greeting = Greeting(to);
        const string lead = "Enter this code in NoteFusion to confirm your email address.";
        const string expires = "It expires in 10 minutes. Didn't sign up? Ignore this email.";

        return Compose(
            to,
            // Some clients preview the subject only, so the code goes in it: one glance from the
            // notification shade is enough to type it, without opening the mail at all.
            subject: code + SentMailPrivacy.VerificationCodeSuffix,
            preheader: "Enter this code to confirm your email. It expires in 10 minutes.",
            heading: "Confirm your email",
            bodyHtml: Paragraphs(Encode(greeting), Encode(lead))
                + CodeBlock(code, "Verification code")
                + Paragraphs("It expires in <strong>10 minutes</strong>. Didn't sign up? Ignore this email."),
            // No button on purpose. A link that verifies would have to carry the code, and a code that
            // travels in a URL is a code that ends up in a browser history and a referrer header.
            cta: null,
            textBody: Text(greeting, "", lead, "", $"    {code}", "", expires));
    }

    public EmailMessage AdminCode(EmailRecipient to, string code, bool setup)
    {
        var what = setup ? "set Admin up on a phone" : "open Admin on your phone";
        var lead = $"Enter this code in the NoteFusion app to {what}.";
        const string expires = "It expires in 10 minutes and works once.";
        var notYou = $"Didn't ask for it? Someone has your NoteFusion password. Change it now and write to {_settings.SupportEmail}.";

        return Compose(
            to,
            subject: code + SentMailPrivacy.AdminCodeSuffix,
            preheader: $"Enter it in the app to {what}. It expires in 10 minutes.",
            heading: setup ? "Set up Admin on a phone" : "Open Admin",
            bodyHtml: Paragraphs(Encode(lead))
                + CodeBlock(code, "Admin code")
                + Paragraphs("It expires in <strong>10 minutes</strong> and works once.")
                + Callout($"Didn't ask for it? Someone has your NoteFusion password. Change it now and write to {MailLink(_settings.SupportEmail)}.", Danger),
            // No button: a code that travels in a link ends up in a browser history.
            cta: null,
            textBody: Text(lead, "", $"    {code}", "", expires, "", notYou));
    }

    public EmailMessage AdminPhoneAdded(EmailRecipient to, string phoneLabel, DateTime atUtc)
    {
        var when = WestAfricaWhen(atUtc);
        const string lead = "Admin was set up on a phone. From now on, that phone's fingerprint or face lock opens it.";
        var notYou = $"Not you? Someone has your password and your email. Change your password now and write to {_settings.SupportEmail}.";

        return Compose(
            to,
            subject: "Admin was set up on a phone",
            preheader: "If this wasn't you, act now.",
            heading: "A phone can open Admin",
            bodyHtml: Paragraphs(Encode(lead))
                + FactTable(("Phone", Encode(phoneLabel)), ("When", Encode(when)))
                + Callout($"Not you? Someone has your password and your email. Change your password now and write to {MailLink(_settings.SupportEmail)}.", Danger),
            cta: null,
            textBody: Text(lead, "", $"Phone: {phoneLabel}", $"When: {when}", "", notYou));
    }

    public EmailMessage AdminPasskeyAdded(EmailRecipient to, string passkeyName, DateTime atUtc)
    {
        var when = WestAfricaWhen(atUtc);
        const string lead = "A passkey was added to your admin account. It now signs in to the admin console without a password.";
        var notYou = $"Not you? Remove it in the console under Settings > Passkeys, change your password and write to {_settings.SupportEmail}.";

        return Compose(
            to,
            subject: "A passkey was added to your admin account",
            preheader: "If this wasn't you, act now.",
            heading: "A new passkey can sign in",
            bodyHtml: Paragraphs(Encode(lead))
                + FactTable(("Passkey", Encode(passkeyName)), ("When", Encode(when)))
                + Callout($"Not you? Remove it in the console under Settings › Passkeys, change your password and write to {MailLink(_settings.SupportEmail)}.", Danger),
            cta: null,
            textBody: Text(lead, "", $"Passkey: {passkeyName}", $"When: {when}", "", notYou));
    }

    public EmailMessage SubscriptionReceipt(EmailRecipient to, SubscriptionReceipt receipt)
    {
        var amount = FormatAmount(receipt.AmountMinor, receipt.Currency);

        // One transcription bought, not Pro time: a different receipt with nothing about a membership.
        if (receipt.OneTranscription)
            return OneTranscriptionReceipt(to, receipt, amount);

        // Notes credits bought, not Pro time: the same, for the pack.
        if (receipt.NotesCredits)
            return NotesCreditsReceipt(to, receipt, amount);

        // The Christmas carol pack: the same again, with where to find it.
        if (receipt.CarolPack)
            return CarolPackReceipt(to, receipt, amount);

        // A one-off purchase has no next charge, so every line that would name one says so instead. The two shapes are
        // built together because they are the same receipt: only the renewal fact differs.
        var renews = receipt.RenewsAtUtc?.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        var renewsLabel = renews is null ? "Access" : "Pro until";
        var renewsValue = renews ?? "Lifetime, never expires";
        const string lead = "Thanks for your payment. Your NoteFusion Pro membership is active.";
        var closing = renews is null
            ? "Keep this email as your receipt. Pro is yours for good: nothing to renew and nothing to cancel."
            : "Keep this email as your receipt. Pro runs until the date above and nothing renews by itself. Add more time from the app whenever you like.";

        return Compose(
            to,
            subject: ReceiptSubject(amount),
            preheader: renews is null
                ? $"{receipt.PlanName} is active for life."
                : $"{receipt.PlanName} is active until {renews}.",
            heading: "You're on Pro",
            bodyHtml: Paragraphs(Encode(lead))
                + FactTable(
                    ("Plan", Encode(receipt.PlanName)),
                    ("Amount paid", Encode(amount)),
                    (renewsLabel, Encode(renewsValue)),
                    ("Reference", MonoText(receipt.Reference)))
                + Paragraphs(Encode(closing)),
            cta: new CallToAction("Open NoteFusion", _settings.AppUrl),
            textBody: Text(
                lead,
                "",
                $"Plan:        {receipt.PlanName}",
                $"Amount paid: {amount}",
                $"{renewsLabel + ':',-13}{renewsValue}",
                $"Reference:   {receipt.Reference}",
                "",
                closing));
    }

    private EmailMessage OneTranscriptionReceipt(EmailRecipient to, SubscriptionReceipt receipt, string amount)
    {
        // One song as it always read (pay per song: a song credit, which unlocks a song); a pack, sold only with pay per song,
        // names its song credits; a checkout that named a take says that song is open.
        var songs = Math.Max(1, receipt.Songs);
        var lead = (songs, receipt.SongUnlocked) switch
        {
            (1, false) when _pricing.PayPerSong => "Thanks for your payment. One song credit is on your account. Use it to unlock the whole sheet of any song you send. It never expires.",
            (1, false) => "Thanks for your payment. One more transcription is on your account, ready for any recording or song link. It never expires.",
            (1, true) => "Thanks for your payment. The song you chose is unlocked, and its whole sheet is yours to keep.",
            (_, false) => $"Thanks for your payment. {songs} song credits are on your account. Each one unlocks the whole sheet of a song you send. They never expire.",
            (_, true) => $"Thanks for your payment. {songs} song credits are on your account. The song you chose is unlocked with one of them, and the other {songs - 1} are ready to unlock any song you send. They never expire.",
        };
        var preheader = (songs, receipt.SongUnlocked) switch
        {
            (_, true) => "The song you chose is unlocked.",
            (1, false) when _pricing.PayPerSong => "One song credit is ready to use.",
            (1, false) => "One more transcription is ready to use.",
            _ => $"{songs} song credits are ready to use.",
        };
        const string closing = "Keep this email as your receipt. This was a one-off payment: there is no subscription and nothing will be charged again.";

        return Compose(
            to,
            subject: ReceiptSubject(amount),
            preheader: preheader,
            heading: songs == 1 ? "Your song is paid for" : $"Your {songs} songs are paid for",
            bodyHtml: Paragraphs(Encode(lead))
                + PurchaseFacts(receipt, amount)
                + Paragraphs(Encode(closing)),
            cta: new CallToAction("Open NoteFusion", _settings.AppUrl),
            textBody: Text([lead, "", .. PurchaseFactLines(receipt, amount), "", closing]));
    }

    private EmailMessage NotesCreditsReceipt(EmailRecipient to, SubscriptionReceipt receipt, string amount)
    {
        var lead = $"Thanks for your payment. {receipt.PlanName} are on your account. Bought credits never expire, and they are used after your month's credits.";
        const string closing = "Keep this email as your receipt. This was a one-off payment: there is no subscription and nothing will be charged again.";

        return Compose(
            to,
            subject: ReceiptSubject(amount),
            preheader: $"{receipt.PlanName} are ready to use in Notes.",
            heading: "Your Notes credits are in",
            bodyHtml: Paragraphs(Encode(lead))
                + PurchaseFacts(receipt, amount)
                + Paragraphs(Encode(closing)),
            cta: new CallToAction("Open NoteFusion", _settings.AppUrl),
            textBody: Text([lead, "", .. PurchaseFactLines(receipt, amount), "", closing]));
    }

    private EmailMessage CarolPackReceipt(EmailRecipient to, SubscriptionReceipt receipt, string amount)
    {
        var lead = $"Thanks for your payment, and merry Christmas! The {receipt.PlanName} is yours for good.";
        const string how = "Open Carols in the NoteFusion web app for every carol's soprano, alto, tenor and bass, in your choir's key, to play or save and send to your singers.";
        const string closing = "Keep this email as your receipt. This was a one-off payment: there is no subscription and nothing will be charged again.";
        var carolsUrl = _settings.AppUrl.TrimEnd('/') + "?view=carols";

        return Compose(
            to,
            subject: ReceiptSubject(amount),
            preheader: "Every carol's part tracks, ready for your choir.",
            heading: "Your carol part tracks are ready",
            bodyHtml: Paragraphs(Encode(lead), Encode(how))
                + PurchaseFacts(receipt, amount)
                + Paragraphs(Encode(closing)),
            cta: new CallToAction("Open the carols", carolsUrl),
            textBody: Text([lead, "", how, carolsUrl, "", .. PurchaseFactLines(receipt, amount), "", closing]));
    }

    public EmailMessage PaymentFailed(EmailRecipient to, string planName)
    {
        var lead = $"Your payment for {planName} didn't go through, so nothing was charged and your account is unchanged.";
        const string why = "This is usually a bank block on online or international payments. Try again, or use another card.";

        return Compose(
            to,
            subject: "Your NoteFusion payment didn't go through",
            preheader: "Nothing was charged. You can try again.",
            heading: "Your payment didn't go through",
            bodyHtml: Paragraphs(
                    $"Your payment for <strong>{Encode(planName)}</strong> didn't go through, so nothing was charged and your account is unchanged.")
                + Callout(Encode(why), Blue),
            cta: new CallToAction("Try again", _settings.AppUrl),
            textBody: Text(lead, "", why, "", _settings.AppUrl));
    }

    public EmailMessage CheckoutAbandoned(EmailRecipient to, string planName)
    {
        // Opens the plans in the web app; the account's own sign-in brings them straight back to it.
        var plansUrl = _settings.AppUrl.TrimEnd('/') + "/app?upgrade=1";
        var lead = $"You started checking out {planName}, but the payment didn't finish. Nothing was charged.";
        const string pro = "Pro gives you whole songs, alto, tenor and bass under any tune, and PDF, MusicXML and MIDI downloads for your choir.";
        var help = $"Something went wrong? Reply to this email or write to {_settings.SupportEmail}. A person reads every message and will help you finish.";

        return Compose(
            to,
            subject: "Your NoteFusion Pro checkout didn't finish",
            preheader: "Nothing was charged. Pick up where you left off.",
            heading: "Still want Pro?",
            bodyHtml: Paragraphs(
                    $"You started checking out <strong>{Encode(planName)}</strong>, but the payment didn't finish. Nothing was charged.",
                    Encode(pro))
                + Callout($"Something went wrong? Reply to this email or write to {MailLink(_settings.SupportEmail)}. A person reads every message and will help you finish.", Blue),
            cta: new CallToAction("Finish upgrading", plansUrl),
            textBody: Text(lead, "", pro, "", help, "", "Finish upgrading: " + plansUrl));
    }

    public EmailMessage TranscriptionFailed(EmailRecipient to, bool onPro)
    {
        var appUrl = _settings.AppUrl.TrimEnd('/') + "/app";
        var cost = onPro
            ? "It didn't use anything from your Pro allowance."
            : "It didn't count against your free tries.";
        string[] tips =
        [
            "Record about an arm's length away, somewhere quiet.",
            "One voice or one instrument at a time.",
            "Keep it under about two minutes, or pick just the part of a song you need.",
        ];
        var list = $"<ul class=\"nf-copy\" style=\"margin:0 0 16px;padding-left:20px;font-family:{FontStack};font-size:16px;line-height:1.6;color:{Body}\">"
            + string.Concat(tips.Select(t => $"<li style=\"margin:0 0 6px\">{Encode(t)}</li>"))
            + "</ul>";

        return Compose(
            to,
            subject: "Your transcription didn't come through",
            preheader: cost + " Three tips for the next one.",
            heading: "Let's try that again",
            bodyHtml: Paragraphs("Your last transcription couldn't be finished. " + Encode(cost), "For the next one:") + list,
            cta: new CallToAction("Open NoteFusion", appUrl),
            textBody: Text(
                "Your last transcription couldn't be finished. " + cost,
                "",
                "For the next one:",
                "- " + tips[0],
                "- " + tips[1],
                "- " + tips[2],
                "",
                "Open NoteFusion: " + appUrl));
    }

    public EmailMessage SubscriptionExpiring(EmailRecipient to, SubscriptionExpiry expiry)
    {
        var ends = expiry.ExpiresAtUtc.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        var window = expiry.DaysLeft == 1 ? "tomorrow" : $"in {expiry.DaysLeft} days";

        // The one line that must not be wrong. An active subscription is about to take money; a
        // cancelled one is about to stop working. Same date, opposite thing to do about it.
        var (lead, callout, cta) = expiry.WillRenew
            ? ($"Your {expiry.PlanName} renews automatically {window}.",
               (expiry.Amount is { } amount
                   ? $"We'll charge {amount} to your card on {ends} and your plan carries on."
                   : $"We'll charge your card on {ends} and your plan carries on.")
               + " Don't want it to renew? Open Account and choose Stop auto-renew before then; you keep the time you've paid for.",
               "Manage auto-renew")
            : ($"Your {expiry.PlanName} ends {window}.",
               "Nothing renews by itself, so Pro switches off on that date unless you add more time. A month or a year added now starts when your current time ends.",
               "Add more Pro time");
        const string kept = "Everything you've transcribed stays in your library either way.";
        var dateLabel = expiry.WillRenew ? "Renews on" : "Ends on";
        var ctaUrl = expiry.WillRenew ? _settings.AppUrl.TrimEnd('/') + "/app?view=account" : _settings.AppUrl;
        var facts = expiry.WillRenew && expiry.Amount is { } charge
            ? FactTable(("Plan", Encode(expiry.PlanName)), (dateLabel, Encode(ends)), ("Amount", Encode(charge)))
            : FactTable(("Plan", Encode(expiry.PlanName)), (dateLabel, Encode(ends)));

        return Compose(
            to,
            subject: expiry.WillRenew
                ? $"Your {expiry.PlanName} renews {window}"
                : $"Your NoteFusion Pro ends {window}",
            preheader: $"{expiry.PlanName} {(expiry.WillRenew ? "renews" : "ends")} on {ends}.",
            heading: expiry.WillRenew ? "Renewing soon" : "Ending soon",
            bodyHtml: Paragraphs(Encode(lead))
                + facts
                + Callout(Encode(callout), expiry.WillRenew ? Blue : Danger)
                + Paragraphs(Encode(kept)),
            cta: new CallToAction(cta, ctaUrl),
            textBody: Text(lead, "", $"Plan: {expiry.PlanName}", $"{dateLabel}: {ends}",
                expiry.WillRenew && expiry.Amount is { } a ? $"Amount: {a}" : "", "", callout, "", kept, "", ctaUrl));
    }

    /// <summary>
    /// A message written for one case (an admin's email to an account, an inbox reply, the admins' own notices) inside the
    /// same shell. Plain words split on blank lines become paragraphs; HTML keeps its markup, its bare tags given the
    /// shell's styles.
    /// </summary>
    public EmailMessage Custom(
        EmailRecipient to,
        string subject,
        string heading,
        string bodyHtml,
        string? ctaText = null,
        string? ctaUrl = null)
    {
        var name = FirstName(to);
        CallToAction? cta = !string.IsNullOrWhiteSpace(ctaText) && !string.IsNullOrWhiteSpace(ctaUrl)
            ? new CallToAction(ctaText, ctaUrl)
            : null;

        var isHtml = bodyHtml.Contains("<p", StringComparison.OrdinalIgnoreCase)
                     || bodyHtml.Contains("<div", StringComparison.OrdinalIgnoreCase)
                     || bodyHtml.Contains("<table", StringComparison.OrdinalIgnoreCase)
                     || bodyHtml.Contains("<ul", StringComparison.OrdinalIgnoreCase);
        var formattedBody = isHtml
            ? StyleBareTags(bodyHtml)
            : Paragraphs(bodyHtml.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim().Replace("\n", "<br>")).ToArray());

        return Compose(
            to,
            subject: subject,
            preheader: heading,
            heading: heading,
            bodyHtml: formattedBody,
            cta: cta,
            textBody: Text(
                $"Hello{(name is null ? "" : $" {name}")},",
                "",
                PlainText(bodyHtml),
                cta is not null ? $"\n{cta.Label}: {cta.Url}" : ""));
    }

    // ── Shell ────────────────────────────────────────────────────────────────────

    private sealed record CallToAction(string Label, string Url);

    /// <summary>
    /// A picture across the top of the card: <paramref name="Width"/>×<paramref name="Height"/> is the file's own size
    /// (shown at most 600 wide, or <paramref name="DisplayWidth"/>, centred on <paramref name="Background"/>), with
    /// <paramref name="CaptionHtml"/> under it on the same band.
    /// </summary>
    private sealed record EmailHero(
        string Url, int Width, int Height, string Alt, string? Background = null, int DisplayWidth = 600, string? CaptionHtml = null);

    /// <summary>
    /// The footer of mail that is not about the account's own activity (offers, announcements, founder notes): why it
    /// came, the one-click unsubscribe and, when given, the company's postal address.
    /// </summary>
    private sealed record MarketingFooter(string UnsubscribeUrl, string? PostalAddress, string Reason);

    private EmailMessage Compose(
        EmailRecipient to,
        string subject,
        string preheader,
        string heading,
        string bodyHtml,
        CallToAction? cta,
        string textBody,
        string? afterButtonHtml = null)
        => new(to.Email, to.Name, subject,
            Layout(subject, preheader, heading, bodyHtml, cta, afterButtonHtml: afterButtonHtml),
            Footer(textBody));

    private string Layout(
        string title,
        string preheader,
        string heading,
        string bodyHtml,
        CallToAction? cta,
        MarketingFooter? marketing = null,
        EmailHero? hero = null,
        string? eyebrow = null,
        string? afterButtonHtml = null,
        string? pixelUrl = null)
    {
        var site = SiteLabel();
        var heroRow = hero is null ? string.Empty : HeroRow(hero);
        var eyebrowHtml = eyebrow is null
            ? string.Empty
            : $"""<div class="nf-muted" style="margin:0 0 8px;font-family:{FontStack};font-size:13px;font-weight:600;letter-spacing:0.2px;color:{Muted}">{eyebrow}</div>""";
        var pixel = pixelUrl is null
            ? string.Empty
            : $"<img src=\"{Encode(pixelUrl)}\" width=\"1\" height=\"1\" alt=\"\" style=\"display:block;width:1px;height:1px;border:0\" />";

        var footer = marketing is null
            ? $"""
               <p class="nf-faint" style="margin:0 0 6px;font-family:{FontStack};font-size:12px;line-height:1.6;color:{Muted}">Questions? Reply to this email or write to <a class="nf-faint" href="mailto:{Encode(_settings.SupportEmail)}" style="color:{Muted};text-decoration:underline">{Encode(_settings.SupportEmail)}</a>.</p>
               <p class="nf-faint" style="margin:0;font-family:{FontStack};font-size:12px;line-height:1.6;color:{Muted}">NoteFusion &middot; <a class="nf-faint" href="{Encode(_settings.AppUrl)}" style="color:{Muted};text-decoration:underline">{Encode(site)}</a></p>
               """
            : $"""
               <p class="nf-faint" style="margin:0 0 6px;font-family:{FontStack};font-size:12px;line-height:1.6;color:{Muted}">{Encode(marketing.Reason)} Questions? Reply or write to <a class="nf-faint" href="mailto:{Encode(_settings.SupportEmail)}" style="color:{Muted};text-decoration:underline">{Encode(_settings.SupportEmail)}</a>.</p>
               <p class="nf-faint" style="margin:0 0 6px;font-family:{FontStack};font-size:12px;line-height:1.6;color:{Muted}">Don't want emails like this? <a class="nf-faint" href="{Encode(marketing.UnsubscribeUrl)}" style="color:{Muted};text-decoration:underline">Unsubscribe</a>.</p>
               <p class="nf-faint" style="margin:0;font-family:{FontStack};font-size:12px;line-height:1.6;color:{Muted}">NoteFusion &middot; {(marketing.PostalAddress is { } address ? Encode(address) : $"<a class=\"nf-faint\" href=\"{Encode(_settings.AppUrl)}\" style=\"color:{Muted};text-decoration:underline\">{Encode(site)}</a>")}</p>
               """;

        return $$"""
            <!DOCTYPE html>
            <html lang="en" xmlns="http://www.w3.org/1999/xhtml">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width,initial-scale=1" />
              <meta name="x-apple-disable-message-reformatting" />
              <meta name="color-scheme" content="light dark" />
              <meta name="supported-color-schemes" content="light dark" />
              <title>{{Encode(title)}}</title>
              <style>
                :root { color-scheme: light dark; supported-color-schemes: light dark; }
                a { color: {{Blue}}; }
                @media only screen and (max-width:620px) {
                  .nf-shell { width: 100% !important; }
                  .nf-pad { padding-left: 24px !important; padding-right: 24px !important; }
                  .nf-h1 { font-size: 22px !important; }
                }
                /* Dark mode, where the client honours it (Apple Mail, iOS Mail, Outlook for Mac). Gmail's apps invert the
                   light body themselves; the explicit backgrounds keep the text readable either way. */
                @media (prefers-color-scheme: dark) {
                  .nf-canvas { background-color:#0b0f17 !important; }
                  .nf-card { background-color:#121826 !important; border-color:#1f2937 !important; }
                  .nf-ink, .nf-h1, .nf-wordmark { color:#f3f6fb !important; }
                  .nf-copy, .nf-copy p, .nf-copy li { color:#c4ccda !important; }
                  .nf-copy strong, .nf-ink strong { color:#f3f6fb !important; }
                  .nf-muted, .nf-faint, a.nf-faint { color:#8b95a8 !important; }
                  .nf-box { background-color:#182033 !important; border-color:#263048 !important; }
                  a.nf-link { color:#7aa7ff !important; }
                }
              </style>
            </head>
            <body class="nf-canvas" style="margin:0;padding:0;background-color:{{Canvas}};font-family:{{FontStack}};-webkit-font-smoothing:antialiased">
              <!-- Preheader: the line clients show next to the subject. Hidden in the body, and padded so the message
                   text isn't dragged into the preview. -->
              <div style="display:none;font-size:1px;color:{{Canvas}};line-height:1px;max-height:0;max-width:0;opacity:0;overflow:hidden">{{Encode(preheader)}}&#8203;&#8203;&#8203;&#8203;&#8203;&#8203;&#8203;&#8203;&#8203;&#8203;</div>

              <table role="presentation" class="nf-canvas" cellpadding="0" cellspacing="0" border="0" width="100%" bgcolor="{{Canvas}}" style="background-color:{{Canvas}}">
                <tr>
                  <td align="center" style="padding:28px 12px 32px">

                    <table role="presentation" class="nf-shell" cellpadding="0" cellspacing="0" border="0" width="600" style="width:600px;max-width:600px">

                      <!-- Brand: the mark and the wordmark (live text, so it reads with images off). -->
                      <tr>
                        <td class="nf-pad" style="padding:0 40px 18px">
                          <a href="{{Encode(_settings.AppUrl)}}" style="text-decoration:none">
                            <table role="presentation" cellpadding="0" cellspacing="0" border="0">
                              <tr>
                                <td style="padding:0 8px 0 0;vertical-align:middle"><img src="{{Encode(AssetUrl("logo-blue.png"))}}" width="21" height="28" alt="" border="0" style="display:block;border:0;outline:none;width:21px;height:28px" /></td>
                                <td class="nf-wordmark" style="vertical-align:middle;font-family:{{FontStack}};font-size:20px;font-weight:700;letter-spacing:-0.4px;color:{{Ink}}">Notefusion</td>
                              </tr>
                            </table>
                          </a>
                        </td>
                      </tr>

                      <!-- The card. -->
                      <tr>
                        <td class="nf-card" bgcolor="{{Surface}}" style="background-color:{{Surface}};border:1px solid {{Border}};border-radius:12px;overflow:hidden">
                          <table role="presentation" cellpadding="0" cellspacing="0" border="0" width="100%">{{heroRow}}
                            <tr>
                              <td class="nf-pad" style="padding:34px 40px 36px">
                                {{eyebrowHtml}}<h1 class="nf-h1 nf-ink" style="margin:0 0 16px;font-family:{{FontStack}};font-size:24px;font-weight:700;letter-spacing:-0.3px;color:{{Ink}};line-height:1.3">{{Encode(heading)}}</h1>
                                {{bodyHtml}}{{Button(cta)}}{{afterButtonHtml}}
                              </td>
                            </tr>
                          </table>
                        </td>
                      </tr>

                      <!-- Footer. -->
                      <tr>
                        <td class="nf-pad" style="padding:22px 40px 0">
                          {{footer}}
                        </td>
                      </tr>

                    </table>

                  </td>
                </tr>
              </table>
              {{pixel}}
            </body>
            </html>
            """;
    }

    private static string HeroRow(EmailHero hero)
    {
        var shown = Math.Min(hero.DisplayWidth, 600);
        var height = (int)Math.Round(hero.Height * (shown / (double)hero.Width));
        var img = $"""<img src="{Encode(hero.Url)}" width="{shown}" height="{height}" alt="{Encode(hero.Alt)}" border="0" style="display:block;margin:0 auto;border:0;outline:none;width:100%;max-width:{shown}px;height:auto" />""";
        return hero.Background is { } background
            ? $"""

                            <tr>
                              <td align="center" bgcolor="{background}" style="padding:22px 16px 20px;background-color:{background};border-radius:12px 12px 0 0">{img}{hero.CaptionHtml}</td>
                            </tr>
              """
            : $"""

                            <tr>
                              <td align="center" style="padding:0;line-height:0;font-size:0;border-radius:12px 12px 0 0;overflow:hidden">{img}</td>
                            </tr>
              """;
    }

    /// <summary>The bulletproof button: the padded cell is the button's colour, so Outlook draws it too.</summary>
    private static string Button(CallToAction? cta) => cta is null
        ? string.Empty
        : $"""

                                <table role="presentation" cellpadding="0" cellspacing="0" border="0" style="margin:26px 0 4px">
                                  <tr>
                                    <td align="center" bgcolor="{Blue}" style="border-radius:8px;background-color:{Blue};mso-padding-alt:14px 28px">
                                      <a href="{Encode(cta.Url)}" style="display:inline-block;padding:14px 28px;font-family:{FontStack};font-size:16px;font-weight:600;line-height:1.2;color:#ffffff;text-decoration:none;border-radius:8px;background-color:{Blue};border:1px solid {BlueDeep}">{Encode(cta.Label)}</a>
                                    </td>
                                  </tr>
                                </table>
          """;

    /// <summary>The same sign-off as the HTML footer, so the two parts read as one message.</summary>
    private string Footer(string textBody) => $"""
        {textBody}

        NoteFusion · Tonic Solfa and staff notation from any melody
        {_settings.AppUrl}
        Questions? {_settings.SupportEmail}
        """;

    // ── Body blocks ──────────────────────────────────────────────────────────────

    /// <summary>Body copy. Already-safe HTML by contract: callers encode anything they interpolate.</summary>
    private static string Paragraphs(params string[] html) => string.Concat(html.Select(p =>
        $"""
        <p class="nf-copy" style="margin:0 0 16px;font-family:{FontStack};font-size:16px;line-height:1.6;color:{Body}">{p}</p>
        """));

    /// <summary>A tinted aside for the one line in the email that must not be skimmed past.</summary>
    private static string Callout(string html, string accent) => $"""
        <table role="presentation" cellpadding="0" cellspacing="0" border="0" width="100%" style="margin:8px 0 4px">
          <tr>
            <td class="nf-box nf-ink" bgcolor="{SurfaceAlt}" style="padding:14px 16px;background-color:{SurfaceAlt};border-left:3px solid {accent};border-radius:0 8px 8px 0;font-family:{FontStack};font-size:14px;line-height:1.6;color:{Ink}">{html}</td>
          </tr>
        </table>
        """;

    /// <summary>
    /// A one-time code, set large and spaced so it can be read off a screen and typed into a phone without a second
    /// look. Monospaced because 0/O and 1/l are the whole risk in a code you retype. Not a link: the code is the secret,
    /// so it stays something the reader copies deliberately (<c>user-select:all</c> grabs it in one tap where honoured).
    /// </summary>
    private static string CodeBlock(string code, string label) => $"""
        <table role="presentation" cellpadding="0" cellspacing="0" border="0" width="100%" style="margin:4px 0 20px">
          <tr>
            <td align="center" class="nf-box" bgcolor="{SurfaceAlt}" style="padding:20px 16px;background-color:{SurfaceAlt};border:1px solid {Border};border-radius:10px">
              <div style="font-family:{Mono};font-size:32px;font-weight:700;letter-spacing:8px;line-height:1.2;color:{Blue};-webkit-user-select:all;user-select:all">{Encode(code)}</div>
              <div class="nf-muted" style="font-family:{FontStack};font-size:12px;font-weight:600;letter-spacing:0.4px;color:{Muted};padding-top:8px;text-transform:uppercase">{Encode(label)}</div>
            </td>
          </tr>
        </table>
        """;

    /// <summary>Label/value rows: a receipt's facts, where alignment is the whole point.</summary>
    private static string FactTable(params (string Label, string Value)[] rows)
    {
        var cells = string.Concat(rows.Select((r, i) => $"""
            <tr>
              <td class="nf-muted" style="padding:{(i == 0 ? "0" : "10px")} 12px 0 0;font-family:{FontStack};font-size:14px;color:{Muted};white-space:nowrap;vertical-align:top">{Encode(r.Label)}</td>
              <td class="nf-ink" align="right" style="padding:{(i == 0 ? "0" : "10px")} 0 0;font-family:{FontStack};font-size:15px;font-weight:600;color:{Ink};vertical-align:top">{r.Value}</td>
            </tr>
            """));

        return $"""
            <table role="presentation" cellpadding="0" cellspacing="0" border="0" width="100%" style="margin:4px 0 20px">
              <tr>
                <td class="nf-box" bgcolor="{SurfaceAlt}" style="padding:18px 20px;background-color:{SurfaceAlt};border:1px solid {Border};border-radius:10px">
                  <table role="presentation" cellpadding="0" cellspacing="0" border="0" width="100%">{cells}</table>
                </td>
              </tr>
            </table>
            """;
    }

    private static string PurchaseFacts(SubscriptionReceipt receipt, string amount) => FactTable(
        ("Bought", Encode(receipt.PlanName)),
        ("Amount paid", Encode(amount)),
        ("Reference", MonoText(receipt.Reference)));

    private static string[] PurchaseFactLines(SubscriptionReceipt receipt, string amount) =>
    [
        $"Bought:      {receipt.PlanName}",
        $"Amount paid: {amount}",
        $"Reference:   {receipt.Reference}",
    ];

    /// <summary>Under a button: its link written out, for the mail apps that will not open it.</summary>
    private static string LinkFallback(string url) => $"""

                                <p class="nf-muted" style="margin:18px 0 0;font-family:{FontStack};font-size:13px;line-height:1.6;color:{Muted};word-break:break-all">Button not working? Copy this link into your browser:<br><a class="nf-link" href="{Encode(url)}" style="color:{Blue}">{Encode(url)}</a></p>
          """;

    private static string MonoText(string value)
        => $"<span style=\"font-family:{Mono}\">{Encode(value)}</span>";

    private static string MailLink(string address)
        => $"<a class=\"nf-link\" href=\"mailto:{Encode(address)}\" style=\"color:{Blue};text-decoration:underline\">{Encode(address)}</a>";

    [GeneratedRegex(@"<(p|ul|ol|li|blockquote|code)>", RegexOptions.IgnoreCase)]
    private static partial Regex BareTag();

    /// <summary>Gives the bare tags of a written message (<c>&lt;p&gt;</c>, lists, quotes) the shell's own styles.</summary>
    private static string StyleBareTags(string html) => BareTag().Replace(html, m => m.Groups[1].Value.ToLowerInvariant() switch
    {
        "p" => $"<p class=\"nf-copy\" style=\"margin:0 0 16px;font-family:{FontStack};font-size:16px;line-height:1.6;color:{Body}\">",
        "ul" => $"<ul class=\"nf-copy\" style=\"margin:0 0 16px;padding-left:20px;font-family:{FontStack};font-size:16px;line-height:1.6;color:{Body}\">",
        "ol" => $"<ol class=\"nf-copy\" style=\"margin:0 0 16px;padding-left:20px;font-family:{FontStack};font-size:16px;line-height:1.6;color:{Body}\">",
        "li" => "<li style=\"margin:0 0 6px\">",
        "blockquote" => $"<blockquote class=\"nf-box nf-ink\" style=\"margin:0 0 16px;padding:12px 16px;background-color:{SurfaceAlt};border-left:3px solid {Border};font-family:{FontStack};font-size:15px;line-height:1.6;color:{Ink}\">",
        _ => $"<code style=\"font-family:{Mono};font-size:14px\">",
    });

    [GeneratedRegex(@"<br\s*/?>|</p>|</li>|</blockquote>|</h\d>|</div>", RegexOptions.IgnoreCase)]
    private static partial Regex BlockEnd();

    [GeneratedRegex(@"<li[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ListItem();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex AnyTag();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ManyBlankLines();

    /// <summary>A written message's HTML as the plain-text part reads it: lines kept, tags gone, entities decoded.</summary>
    private static string PlainText(string html)
    {
        var text = BlockEnd().Replace(html.Replace("\r\n", "\n"), m => m.Value.StartsWith("<br", StringComparison.OrdinalIgnoreCase) ? "\n" : m.Value + "\n");
        text = ListItem().Replace(text, "- ");
        text = WebUtility.HtmlDecode(AnyTag().Replace(text, string.Empty));
        return ManyBlankLines().Replace(string.Join("\n", text.Split('\n').Select(l => l.TrimEnd())), "\n\n").Trim();
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────

    /// <summary>A file on the email assets' origin (<c>web-site/email/</c>, served at <c>{site}/email/</c>).</summary>
    private string AssetUrl(string file)
    {
        var origin = _settings.AssetBaseUrl?.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(origin) || origin.Contains("herokuapp.com", StringComparison.OrdinalIgnoreCase))
            origin = "https://notefusion.studio";
        return $"{origin}/email/{file}";
    }

    /// <summary>The site's address without its scheme, for the footer's link text.</summary>
    private string SiteLabel() => _settings.AppUrl.Replace("https://", string.Empty).Replace("http://", string.Empty).TrimEnd('/');

    private static string ReceiptSubject(string amount) => $"Your NoteFusion receipt for {amount}";

    private static string WestAfricaWhen(DateTime atUtc)
        => (atUtc + FreeTier.WestAfricaOffset).ToString("ddd d MMM yyyy, HH:mm", CultureInfo.InvariantCulture) + " (West Africa Time)";

    private static string Text(params string[] lines) => string.Join("\n", lines);

    private static string Encode(string value) => WebUtility.HtmlEncode(value);

    /// <summary>"Hi Ada," or "Hi there,".</summary>
    private static string Greeting(EmailRecipient to) => FirstName(to) is { } name ? $"Hi {name}," : "Hi there,";

    /// <summary>First name only: a greeting, not a form field. Null when there is nothing usable.</summary>
    private static string? FirstName(EmailRecipient to)
    {
        var name = to.Name?.Trim();
        if (string.IsNullOrEmpty(name)) return null;

        // Google accounts without a name fall back to the email address, which reads badly as a
        // greeting ("You're in, ada@example.com").
        if (name.Contains('@')) return null;

        return name.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
    }

    /// <summary>Minor units to something a person reads. USD gets its symbol; anything else its code.</summary>
    private static string FormatAmount(long amountMinor, string currency)
    {
        var major = (amountMinor / 100m).ToString("N2", CultureInfo.InvariantCulture);
        var code = currency.ToUpperInvariant();
        return code == "USD" ? $"${major}" : $"{code} {major}";
    }
}
