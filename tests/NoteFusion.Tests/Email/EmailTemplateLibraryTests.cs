using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Inbox.Broadcasts;
using NoteFusion.Application.Inbox.Commands;
using NoteFusion.Application.Inbox.Templates;
using NoteFusion.Application.Offers;
using NoteFusion.Application.Outreach;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Email;
using NoteFusion.Infrastructure.Outreach;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Email;

/// <summary>
/// Every email in its restyled shell: no dash used as punctuation anywhere in a subject, a body or a plain-text part; the
/// email library (each picture on disk, small, and only ever one its template allows); and Mail's Write sending a
/// template. <c>NF_EMAIL_DUMP_DIR</c> writes every email's HTML there, for screenshots.
/// </summary>
public sealed class EmailTemplateLibraryTests
{
    private static readonly DateTime Now = new(2026, 11, 26, 10, 0, 0, DateTimeKind.Utc);
    private const string Postal = "NoteFusion Ltd, 651 N Broad Street, Middletown, DE 19709, USA";
    private const string Unsubscribe = "https://api.notefusion.studio/api/email/unsubscribe?token=abc";

    private static readonly BrandedEmailTemplate Template = new(new EmailSettings { PostalAddress = Postal });
    private static readonly BrandedEmailTemplate PayPerSongTemplate =
        new(new EmailSettings { PostalAddress = Postal }, new PricingSettings { PayPerSong = true });
    private static readonly BroadcastSettings Settings = new() { PostalAddress = Postal };
    private static readonly EmailRecipient Ada = new("ada@example.com", "Ada Obi");

    /// <summary>Every email the app sends, by name.</summary>
    public static IEnumerable<(string Name, EmailMessage Message)> Gallery()
    {
        var t = Template;
        yield return ("welcome", t.Welcome(Ada));
        yield return ("waitlist", t.WaitlistConfirmation(Ada));
        yield return ("password-changed", t.PasswordChanged(Ada));
        yield return ("account-exists", t.AccountAlreadyExists(Ada));
        yield return ("password-reset", t.PasswordReset(Ada, "https://notefusion.studio/reset-password?token=abc123"));
        yield return ("verification-code", t.VerifyEmail(Ada, "482913"));
        yield return ("admin-code", t.AdminCode(Ada, "551204", setup: true));
        yield return ("admin-phone-added", t.AdminPhoneAdded(Ada, "Pixel 8", Now));
        yield return ("admin-passkey-added", t.AdminPasskeyAdded(Ada, "MacBook Touch ID", Now));
        yield return ("receipt-pro", t.SubscriptionReceipt(Ada, new SubscriptionReceipt("Pro Monthly", 999, "USD", Now.AddDays(30), "NF_7c1d2e")));
        yield return ("receipt-lifetime", t.SubscriptionReceipt(Ada, new SubscriptionReceipt("Pro Lifetime", 9_900, "USD", null, "NF_life1")));
        yield return ("receipt-one-song", t.SubscriptionReceipt(Ada, new SubscriptionReceipt("One song", 199, "USD", null, "NF_song1", OneTranscription: true)));
        yield return ("receipt-one-song-credit", PayPerSongTemplate.SubscriptionReceipt(Ada, new SubscriptionReceipt("One song", 199, "USD", null, "NF_song3", OneTranscription: true)));
        yield return ("receipt-one-song-unlocked", t.SubscriptionReceipt(Ada, new SubscriptionReceipt("One song", 150_000, "NGN", null, "NF_song2", OneTranscription: true, SongUnlocked: true)));
        yield return ("receipt-five-songs", t.SubscriptionReceipt(Ada, new SubscriptionReceipt("5 songs", 799, "USD", null, "NF_song5", OneTranscription: true, Songs: 5)));
        yield return ("receipt-five-songs-unlocked", t.SubscriptionReceipt(Ada, new SubscriptionReceipt("5 songs", 600_000, "NGN", null, "NF_song6", OneTranscription: true, Songs: 5, SongUnlocked: true)));
        yield return ("receipt-notes", t.SubscriptionReceipt(Ada, new SubscriptionReceipt("100 Notes credits", 499, "USD", null, "NF_pack1", NotesCredits: true)));
        yield return ("receipt-carols", t.SubscriptionReceipt(Ada, new SubscriptionReceipt("Christmas carol pack", 499, "USD", null, "NF_carol1", CarolPack: true)));
        yield return ("payment-failed", t.PaymentFailed(Ada, "Pro Monthly"));
        yield return ("checkout-abandoned", t.CheckoutAbandoned(Ada, "Pro Yearly"));
        yield return ("transcription-failed", t.TranscriptionFailed(Ada, onPro: false));
        yield return ("pro-renews", t.SubscriptionExpiring(Ada, new SubscriptionExpiry("NoteFusion Pro (Monthly)", Now.AddDays(3), 3, WillRenew: true, Amount: "$9.99")));
        yield return ("pro-ends", t.SubscriptionExpiring(Ada, new SubscriptionExpiry("Pro Monthly", Now.AddDays(1), 1, WillRenew: false)));
        yield return ("custom-admin-notice", t.Custom(Ada, "Support needs you: a refund", "Support needs you",
            "<p><strong>Ada Obi</strong> wrote in the support chat:</p><blockquote>Can I get a refund?</blockquote><p>Answer them in the console's Support page.</p>",
            "Open Support", "https://admin.notefusion.studio/support"));
        yield return ("custom-plain", t.Custom(Ada, "Your NoteFusion account is closed", "Your account is closed",
            "Your NoteFusion account is closed.\n\nWrite to hello@notefusion.studio within 30 days and we can restore it."));
        yield return ("support-follow-up", t.SupportFollowUp(Ada, new NoteFusion.Application.Support.SupportFollowUpEmail("the missing sheet", new DateOnly(2026, 11, 29), true)));
        yield return ("advisor-follow-up", t.AdvisorFollowUp(Ada, new NoteFusion.Application.Admin.Advisor.AdvisorFollowUpEmail(
            "A question about your choir", ["I saw you tried the four parts.", "Did they help your choir?"], "upgrade", "Francis", "francis@notefusion.studio", Unsubscribe)));
        foreach (var segment in Enum.GetValues<OutreachSegment>())
            yield return ($"outreach-{segment}", t.Outreach(Ada, new OutreachEmail(segment, "Francis", "francis@notefusion.studio", Unsubscribe, Now.AddDays(-6), "$9.99", "$1.99")));
        yield return ("outreach-TrialSpent-pay-per-song", t.Outreach(Ada, new OutreachEmail(OutreachSegment.TrialSpent, "Francis",
            "francis@notefusion.studio", Unsubscribe, null, "$9.99", "$1.99", PayPerSong: true, PackPrice: "$7.99")));
        foreach (var offer in new[] { OfferTemplates.HalloweenTemplate, OfferTemplates.ChristmasTemplate, OfferTemplates.BlackFridayTemplate })
        {
            var content = new OfferEmailContent(
                $"{offer.Template}-2026", offer.Template, offer.Label, 30, offer.Words, new DateOnly(2026, 12, 26),
                [new("Pro Monthly", BillingInterval.Monthly, 999, 699), new("Pro Yearly", BillingInterval.Yearly, 7_900, 5_500)],
                $"https://notefusion.studio/app?offer={offer.Template}-2026&m=tok", Unsubscribe);
            yield return ($"offer-{offer.Template}", t.Offer(Ada, content));
            yield return ($"offer-{offer.Template}-last-call", t.Offer(Ada, content with
            {
                LastCall = true,
                Words = offer.LastCallWords,
                CountdownUrl = "https://api.notefusion.studio/api/offers/countdown?o=x&m=tok",
            }));
        }
        foreach (var template in EmailTemplates.All)
        {
            foreach (var image in template.Images.Append(null))
            {
                yield return ($"template-{template.Key}-{image ?? "no-image"}",
                    t.Announcement(Ada, AnnouncementComposer.Build(template, image, null, null, null, Settings, Unsubscribe)));
            }
        }
    }

    [Fact]
    public void No_email_uses_a_dash_as_punctuation()
    {
        var dump = Environment.GetEnvironmentVariable("NF_EMAIL_DUMP_DIR");
        if (!string.IsNullOrWhiteSpace(dump))
            Directory.CreateDirectory(dump);

        foreach (var (name, message) in Gallery())
        {
            foreach (var (part, text) in new[] { ("subject", message.Subject), ("html", message.HtmlBody), ("text", message.TextBody) })
            {
                Assert.False(text.Contains('—'), $"{name}'s {part} has an em dash");
                Assert.False(text.Contains(" – "), $"{name}'s {part} has an en dash used as a dash");
                Assert.False(text.Contains(" - ") && part != "text", $"{name}'s {part} has a hyphen used as a dash");
            }
            if (!string.IsNullOrWhiteSpace(dump))
                File.WriteAllText(Path.Combine(dump, $"{name}.html"), message.HtmlBody);
        }
    }

    [Fact]
    public void Every_email_is_the_standard_shell_with_one_heading_and_a_short_plain_text_twin()
    {
        foreach (var (name, message) in Gallery())
        {
            Assert.True(message.HtmlBody.Contains("class=\"nf-shell\"", StringComparison.Ordinal), name);
            Assert.True(message.HtmlBody.Contains("max-width:600px", StringComparison.Ordinal), name);
            Assert.Equal(1, CountOf(message.HtmlBody, "<h1 "));
            Assert.False(string.IsNullOrWhiteSpace(message.TextBody), name);
            Assert.DoesNotContain("<", message.TextBody.Replace("<https", "https"));
        }
    }

    [Fact]
    public void Every_library_picture_is_on_disk_small_and_named_by_its_templates()
    {
        var folder = Path.Combine(RepoRoot(), "web-site", "email");
        foreach (var image in EmailTemplates.Images)
        {
            var file = new FileInfo(Path.Combine(folder, image.File));
            Assert.True(file.Exists, $"{image.File} is missing from web-site/email");
            Assert.True(file.Length < 200_000, $"{image.File} is {file.Length} bytes");
            Assert.True(image.Width <= 1200, image.File);
            Assert.False(string.IsNullOrWhiteSpace(image.Alt), image.File);
        }
        Assert.True(File.Exists(Path.Combine(folder, "logo-blue.png")));

        foreach (var template in EmailTemplates.All)
        {
            Assert.NotEmpty(template.Images);
            Assert.All(template.Images, key => Assert.NotNull(EmailTemplates.Image(key)));
            Assert.True(template.Allows(null));
            Assert.True(template.Allows(template.DefaultImage));
            Assert.StartsWith("/", template.ButtonPath);
        }
        Assert.Equal(EmailTemplates.All.Count, EmailTemplates.All.Select(t => t.Key).Distinct().Count());
        Assert.Equal(EmailTemplates.Images.Count, EmailTemplates.Images.Select(i => i.Key).Distinct().Count());
    }

    [Fact]
    public void A_picture_is_only_ever_one_its_template_allows()
    {
        Assert.Equal("EMAIL_TEMPLATE_UNKNOWN", EmailTemplateErrors.Check("no-such-template", null).Error.Code);
        Assert.Equal("EMAIL_IMAGE_NOT_ALLOWED", EmailTemplateErrors.Check(EmailTemplates.ThousandUsers, "xmas-cap").Error.Code);
        Assert.Equal("EMAIL_IMAGE_NOT_ALLOWED", EmailTemplateErrors.Check(EmailTemplates.ThousandUsers, "https://evil.example/x.png").Error.Code);
        Assert.True(EmailTemplateErrors.Check(EmailTemplates.ThousandUsers, "1k-ticket").IsSuccess);
        Assert.True(EmailTemplateErrors.Check(EmailTemplates.MerryChristmas, null).IsSuccess);

        // Even built by hand, a picture the template doesn't allow is left out rather than embedded.
        var thousand = EmailTemplates.Find(EmailTemplates.ThousandUsers)!;
        var email = AnnouncementComposer.Build(thousand, "xmas-cap", null, null, null, Settings, null);
        Assert.Null(email.Image);
    }

    [Fact]
    public void A_song_receipt_names_the_songs_bought_and_the_song_it_unlocked()
    {
        var one = Template.SubscriptionReceipt(Ada, new SubscriptionReceipt("One song", 199, "USD", null, "NF_song1", OneTranscription: true));
        Assert.Contains("One more transcription is on your account", one.TextBody);
        Assert.Contains("Your song is paid for", one.HtmlBody);

        Assert.Contains("ready for any recording or song link", one.TextBody); // switch off: today's words

        // Pay per song: a credit unlocks a song, and the receipt says so.
        var credit = PayPerSongTemplate.SubscriptionReceipt(Ada, new SubscriptionReceipt("One song", 199, "USD", null, "NF_song1", OneTranscription: true));
        Assert.Contains("One song credit is on your account. Use it to unlock the whole sheet of any song you send.", credit.TextBody);
        Assert.Contains("One song credit is ready to use.", credit.HtmlBody);
        Assert.DoesNotContain("transcription", credit.TextBody);
        Assert.DoesNotContain("any recording or song link", credit.TextBody);

        // The pack sells only with pay per song, so its words are a song credit's either way.
        foreach (var t in new[] { Template, PayPerSongTemplate })
        {
            var five = t.SubscriptionReceipt(Ada, new SubscriptionReceipt("5 songs", 799, "USD", null, "NF_song5", OneTranscription: true, Songs: 5));
            Assert.Contains("5 song credits are on your account. Each one unlocks the whole sheet of a song you send.", five.TextBody);
            Assert.Contains("Your 5 songs are paid for", five.HtmlBody);
            Assert.DoesNotContain("One more transcription", five.TextBody);
            Assert.DoesNotContain("any recording or song link", five.TextBody);
            Assert.DoesNotContain("unlocked", five.TextBody);

            var opened = t.SubscriptionReceipt(Ada, new SubscriptionReceipt("5 songs", 600_000, "NGN", null, "NF_song6", OneTranscription: true, Songs: 5, SongUnlocked: true));
            Assert.Contains("The song you chose is unlocked with one of them, and the other 4 are ready to unlock any song you send.", opened.TextBody);
            Assert.DoesNotContain("any recording or song link", opened.TextBody);
        }

        var song = Template.SubscriptionReceipt(Ada, new SubscriptionReceipt("One song", 150_000, "NGN", null, "NF_song2", OneTranscription: true, SongUnlocked: true));
        Assert.Contains("The song you chose is unlocked", song.TextBody);
        Assert.DoesNotContain("One more transcription", song.TextBody);
    }

    [Fact]
    public void The_1000_users_email_carries_its_picture_the_greeting_the_button_and_the_unsubscribe_footer()
    {
        var thousand = EmailTemplates.Find(EmailTemplates.ThousandUsers)!;
        var message = Template.Announcement(Ada, AnnouncementComposer.Build(thousand, "1k-hymn", "Thank you, all 1,000 of you", null, null, Settings, Unsubscribe));

        Assert.Equal("Thank you, all 1,000 of you", message.Subject);
        Assert.Contains("src=\"https://notefusion.studio/email/1k-hymn.jpg\"", message.HtmlBody);
        Assert.Contains("alt=\"Hymn 1000, A Thousand Thanks, written in Tonic Solfa.\"", message.HtmlBody);
        Assert.Contains("Hi Ada,", message.HtmlBody);
        Assert.Contains("href=\"https://notefusion.studio/app\"", message.HtmlBody);
        Assert.Contains($"href=\"{Unsubscribe}\"", message.HtmlBody);
        Assert.Contains(Postal, message.HtmlBody);
        Assert.Equal($"<{Unsubscribe}>", message.Headers!["List-Unsubscribe"]);
        Assert.Equal("hello@notefusion.studio", message.ReplyTo);
        Assert.Contains("Open NoteFusion: https://notefusion.studio/app", message.TextBody);
        Assert.Contains($"Unsubscribe: {Unsubscribe}", message.TextBody);

        var carols = EmailTemplates.Find(EmailTemplates.CarolsReady)!;
        var christmas = Template.Announcement(Ada, AnnouncementComposer.Build(carols, null, null, null, null, Settings, Unsubscribe));
        Assert.Contains("href=\"https://notefusion.studio/app?view=carols\"", christmas.HtmlBody);
        Assert.Contains("href=\"https://notefusion.studio/hymns/occasions/christmas\"", christmas.HtmlBody);
        Assert.DoesNotContain("/email/xmas", christmas.HtmlBody); // "No picture"
    }

    [Fact]
    public async Task Write_sends_a_template_from_the_admins_From_and_skips_an_account_that_turned_email_off()
    {
        using var h = new TestHarness(Now);
        var admin = User.CreateAdmin("Francis Gbohunmi", "francis@notefusion.studio", "hash", Now.AddDays(-90));
        var ada = User.Create("Ada Obi", "ada@example.com", "hash", Now.AddDays(-30));
        var off = User.Create("Bola Ade", "bola@example.com", "hash", Now.AddDays(-30));
        h.Db.Users.AddRange(admin, ada, off);
        h.Db.EmailOptOuts.Add(EmailOptOut.Create(off.Id, Now.AddDays(-1)));
        h.Db.SaveChanges();

        var result = await Compose(h, admin, new ComposeEmailCommand(
            "francis", "Francis from NoteFusion", ["ada@example.com", "bola@example.com", "pastor@church.example"],
            "Thank you!", EmailTemplates.Find(EmailTemplates.ThousandUsers)!.Body, EmailTemplates.ThousandUsers, "1k-pop", "Thank you for being one of our first 1,000"));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(2, result.Value.Sent);
        Assert.Equal(["bola@example.com"], result.Value.Skipped);
        Assert.Equal(["ada@example.com", "pastor@church.example"], h.Email.Announcements.Select(a => a.To.Email));
        Assert.All(h.Email.Announcements, a => Assert.Equal(EmailKind.Custom, a.Kind));
        var toAda = h.Email.Announcements[0].Email;
        Assert.Equal("1k-pop", toAda.Image?.Key);
        Assert.Equal("francis", toAda.FromLocal);
        Assert.StartsWith("https://api.notefusion.studio/api/email/unsubscribe?token=", toAda.UnsubscribeUrl);
        Assert.Null(h.Email.Announcements[1].Email.UnsubscribeUrl); // not an account
        Assert.Contains("template", h.Db.AdminAuditLogs.AsNoTracking().Single().Summary);

        var refused = await Compose(h, admin, new ComposeEmailCommand(
            "francis", "Francis", ["ada@example.com"], "Hi", "Words", EmailTemplates.ThousandUsers, "xmas-cap", null));
        Assert.Equal("EMAIL_IMAGE_NOT_ALLOWED", refused.Error.Code);
    }

    private static Task<NoteFusion.Shared.Results.Result<ComposeEmailResultDto>> Compose(TestHarness h, User admin, ComposeEmailCommand command)
        => new ComposeEmailCommandHandler(h.Db, new StubCurrentUser(admin.Id, UserRole.Admin), h.Email, NoteFusion.Application.Common.EmailBudget.Unlimited,
                h.AuditAs(admin), Settings, new HmacEmailUnsubscribeTokens(h.Keys))
            .Handle(command, default);

    private static int CountOf(string text, string part)
    {
        var count = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + part.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NoteFusion.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Couldn't find the repository root.");
    }
}
