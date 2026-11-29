using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.WhatsApp;

/// <summary>
/// One WhatsApp number an account: a new number linked replaces the old one (the old let go with its reminders and
/// security codes), every change to the link is kept for the clients' one notice (connected, replaced, disconnected; STOP
/// is none), the inbox hears of a connection or a replacement, and a number let go is told so in its chat.
/// </summary>
public class WhatsAppLinkChangeTests
{
    private static readonly DateTime Now = WhatsAppWorld.Now;
    private const string OldBsuid = "US.20000000000000000002";
    private const string OldPhone = "15550002222";

    // ---------------------------------------------------------------- linking

    [Fact]
    public async Task A_new_number_replaces_the_accounts_number_and_the_change_is_kept()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account();
        var old = w.Contact(linkedTo: ada.Id, bsuid: OldBsuid, phone: OldPhone);
        old.RemindersOn(Now.AddHours(-1));
        old.SecurityCodesOn(Now.AddHours(-1));
        var fresh = w.Contact();
        var token = Token(WhatsAppReplier.IssueLink(fresh, w.H.Tokens, w.Settings, Now));
        await w.H.Db.SaveChangesAsync();

        var opened = await WhatsAppQuotaTests.LinkAndConfirm(w, ada.Id, token, "wamid.R1");

        Assert.True(opened.IsSuccess);
        Assert.Equal("+155 •••• 2222", opened.Value.Replaces); // the website says what it will replace
        Assert.Equal(ada.Id, fresh.UserId);
        Assert.Null(old.UserId);
        Assert.False(old.WantsReminders);
        Assert.False(old.WantsSecurityCodes);
        Assert.Equal(WhatsAppReplies.Linked(), w.Client.Texts[^1].Body);

        var change = Assert.Single(await w.H.Db.WhatsAppLinkChanges.ToListAsync());
        Assert.Equal((WhatsAppLinkChangeKind.Replaced, WhatsAppLinkChangeBy.App, "+155 •••• 1111", "+155 •••• 2222", old.Id),
            (change.Kind, change.By, change.Number, change.PreviousNumber, change.PreviousContactId));

        var mine = (await Mine(w, ada.Id)).LastChange!;
        Assert.Equal(new WhatsAppLinkChangeDto("replaced", Now, "+155 •••• 1111", "+155 •••• 2222", "app"), mine);
    }

    [Fact]
    public async Task Replacing_also_drops_a_link_the_old_number_was_waiting_on()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account();
        var bayo = w.Account("bayo@example.com");
        var old = w.Contact(linkedTo: ada.Id, bsuid: OldBsuid, phone: OldPhone);
        old.AwaitLink(bayo.Id, "hash", Now);
        var fresh = w.Contact();
        var token = Token(WhatsAppReplier.IssueLink(fresh, w.H.Tokens, w.Settings, Now));
        await w.H.Db.SaveChangesAsync();

        await WhatsAppQuotaTests.LinkAndConfirm(w, ada.Id, token, "wamid.R2");

        Assert.Null(old.PendingLinkUserId);
    }

    [Fact]
    public async Task A_first_number_is_connected_and_the_inbox_is_told_but_no_chat_line_goes_to_anyone_else()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account();
        var fresh = w.Contact();
        var token = Token(WhatsAppReplier.IssueLink(fresh, w.H.Tokens, w.Settings, Now));
        await w.H.Db.SaveChangesAsync();

        var opened = await WhatsAppQuotaTests.LinkAndConfirm(w, ada.Id, token, "wamid.C1");
        Assert.Null(opened.Value.Replaces);
        var texts = w.Client.Texts.Count;

        Assert.Equal(1, await Notices(w));

        var mail = Assert.Single(w.H.Email.CustomEmails);
        Assert.Equal(ada.Email, mail.To.Email);
        Assert.Equal("WhatsApp is now connected to your NoteFusion account", mail.Subject);
        Assert.Contains("+155 •••• 1111", mail.BodyHtml);
        Assert.DoesNotContain(WhatsAppWorld.Phone, mail.BodyHtml); // masked only
        Assert.Equal(texts, w.Client.Texts.Count);
        Assert.Equal("connected", (await Mine(w, ada.Id)).LastChange!.Kind);

        // Once: a second run sends nothing more.
        Assert.Equal(0, await Notices(w));
        Assert.Single(w.H.Email.CustomEmails);
    }

    [Fact]
    public async Task A_replacement_emails_the_inbox_and_tells_the_old_number_in_its_chat()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account();
        var old = w.Contact(linkedTo: ada.Id, bsuid: OldBsuid, phone: OldPhone);
        var fresh = w.Contact();
        var token = Token(WhatsAppReplier.IssueLink(fresh, w.H.Tokens, w.Settings, Now));
        await w.H.Db.SaveChangesAsync();
        await WhatsAppQuotaTests.LinkAndConfirm(w, ada.Id, token, "wamid.R3");

        await Notices(w);

        var mail = Assert.Single(w.H.Email.CustomEmails);
        Assert.Equal("Your NoteFusion account now uses a new WhatsApp number", mail.Subject);
        Assert.Contains("+155 •••• 1111 instead of +155 •••• 2222", mail.BodyHtml);
        var line = w.Client.Texts[^1];
        Assert.Equal(SendWhatsAppLinkNoticesCommandHandler.LetGoLine, line.Body);
        Assert.Contains(await w.H.Db.WhatsAppMessages.ToListAsync(),
            m => m.ContactId == old.Id && m.Type == SendWhatsAppLinkNoticesCommandHandler.LetGoKind);
    }

    [Fact]
    public async Task An_account_from_before_the_rule_with_two_numbers_has_both_replaced_at_its_next_link()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account();
        var first = w.Contact(linkedTo: ada.Id, bsuid: OldBsuid, phone: OldPhone);
        var second = w.Contact(linkedTo: ada.Id, bsuid: "US.30000000000000000003", phone: "15550003333");
        var fresh = w.Contact();
        var token = Token(WhatsAppReplier.IssueLink(fresh, w.H.Tokens, w.Settings, Now));
        await w.H.Db.SaveChangesAsync();

        Assert.True((await WhatsAppQuotaTests.LinkAndConfirm(w, ada.Id, token, "wamid.R4")).IsSuccess);

        Assert.Null(first.UserId);
        Assert.Null(second.UserId);
        Assert.Equal(ada.Id, fresh.UserId);
        Assert.Equal(WhatsAppLinkChangeKind.Replaced, Assert.Single(await w.H.Db.WhatsAppLinkChanges.ToListAsync()).Kind);
    }

    [Fact]
    public async Task Set_to_two_numbers_a_second_is_connected_beside_the_first()
    {
        using var w = new WhatsAppWorld();
        w.Settings = WhatsAppQuotaTests.Settings(maxNumbers: 2);
        var ada = w.Account();
        var first = w.Contact(linkedTo: ada.Id, bsuid: OldBsuid, phone: OldPhone);
        var fresh = w.Contact();
        var token = Token(WhatsAppReplier.IssueLink(fresh, w.H.Tokens, w.Settings, Now));
        await w.H.Db.SaveChangesAsync();

        var opened = await WhatsAppQuotaTests.LinkAndConfirm(w, ada.Id, token, "wamid.R5");

        Assert.Null(opened.Value.Replaces);
        Assert.Equal(ada.Id, first.UserId);
        Assert.Equal(ada.Id, fresh.UserId);
        Assert.Equal(WhatsAppLinkChangeKind.Connected, Assert.Single(await w.H.Db.WhatsAppLinkChanges.ToListAsync()).Kind);
    }

    // ---------------------------------------------------------------- disconnecting

    [Fact]
    public async Task Disconnecting_on_the_website_is_kept_tells_the_number_and_sends_no_email()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account();
        var contact = w.Contact(linkedTo: ada.Id);

        var after = await Unlink(w, ada.Id);

        Assert.False(after.Linked);
        Assert.Equal(new WhatsAppLinkChangeDto("disconnected", Now, "+155 •••• 1111", null, "app"), after.LastChange);
        Assert.Equal(w.Settings.ChatUrl, after.ChatUrl);
        Assert.Null(contact.UserId);

        await Notices(w);

        Assert.Empty(w.H.Email.CustomEmails);
        Assert.Equal(SendWhatsAppLinkNoticesCommandHandler.LetGoLine, Assert.Single(w.Client.Texts).Body);
    }

    [Fact]
    public async Task A_number_that_sent_stop_or_whose_window_closed_is_not_written_to()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account();
        var stopped = w.Contact(linkedTo: ada.Id);
        stopped.OptOut(Now.AddHours(-1));
        var bayo = w.Account("bayo@example.com");
        w.Contact(linkedTo: bayo.Id, bsuid: OldBsuid, phone: OldPhone, lastSeen: Now.AddDays(-2));
        await w.H.Db.SaveChangesAsync();

        await Unlink(w, ada.Id);
        await Unlink(w, bayo.Id);
        Assert.Equal(2, await Notices(w));

        Assert.Empty(w.Client.Texts);
    }

    [Fact]
    public async Task Unlinking_from_the_chat_is_kept_as_the_chats_and_answered_there_only()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account();
        w.Contact(linkedTo: ada.Id);

        await w.IngestAsync(Payloads.Text("wamid.U1", "unlink"));
        await w.ProcessAsync();
        await Notices(w);

        Assert.Equal(WhatsAppReplies.Unlinked, Assert.Single(w.Client.Texts).Body);
        Assert.Empty(w.H.Email.CustomEmails);
        Assert.Equal(new WhatsAppLinkChangeDto("disconnected", Now, "+155 •••• 1111", null, "chat"), (await Mine(w, ada.Id)).LastChange);

        // Unlinking a number that is not linked keeps nothing.
        await w.IngestAsync(Payloads.Text("wamid.U2", "unlink"));
        await w.ProcessAsync();
        Assert.Single(await w.H.Db.WhatsAppLinkChanges.ToListAsync());
    }

    [Fact]
    public async Task Stop_is_not_a_disconnect()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account();
        var contact = w.Contact(linkedTo: ada.Id);

        await w.IngestAsync(Payloads.Text("wamid.S1", "STOP"));
        await w.ProcessAsync();

        Assert.Equal(ada.Id, contact.UserId);
        Assert.Empty(await w.H.Db.WhatsAppLinkChanges.ToListAsync());
        var mine = await Mine(w, ada.Id);
        Assert.True(mine.Linked);
        Assert.Null(mine.LastChange);
    }

    // ---------------------------------------------------------------- the notices

    [Fact]
    public async Task A_change_more_than_a_day_old_is_only_marked()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account();
        w.H.Db.WhatsAppLinkChanges.Add(WhatsAppLinkChange.Connected(ada.Id, "+155 •••• 1111", WhatsAppLinkChangeBy.App, Now.AddDays(-2)));
        await w.H.Db.SaveChangesAsync();

        Assert.Equal(0, await Notices(w));

        Assert.Empty(w.H.Email.CustomEmails);
        Assert.NotNull((await w.H.Db.WhatsAppLinkChanges.SingleAsync()).NoticeSentAtUtc);
    }

    [Theory]
    [InlineData(WhatsAppLinkChangeKind.Connected)]
    [InlineData(WhatsAppLinkChangeKind.Replaced)]
    public void The_emails_words_use_no_dash_as_punctuation(WhatsAppLinkChangeKind kind)
    {
        var change = kind == WhatsAppLinkChangeKind.Replaced
            ? WhatsAppLinkChange.Replaced(Guid.NewGuid(), "+234 •••• 1234", "+234 •••• 5678", Guid.NewGuid(), WhatsAppLinkChangeBy.App, Now)
            : WhatsAppLinkChange.Connected(Guid.NewGuid(), "+234 •••• 1234", WhatsAppLinkChangeBy.App, Now);

        var (subject, heading, body) = SendWhatsAppLinkNoticesCommandHandler.Words(change);

        foreach (var text in new[] { subject, heading, body, SendWhatsAppLinkNoticesCommandHandler.LetGoLine })
        {
            Assert.DoesNotContain("—", text);
            Assert.DoesNotContain("–", text);
            Assert.DoesNotContain(" - ", text);
        }
        Assert.Contains("+234 •••• 1234", body);
    }

    // ---------------------------------------------------------------- helpers

    private static string Token(string url) => Uri.UnescapeDataString(url[(url.IndexOf("?wa=", StringComparison.Ordinal) + 4)..].Trim());

    private static async Task<WhatsAppLinkDto> Mine(WhatsAppWorld w, Guid userId)
        => (await new GetMyWhatsAppQueryHandler(w.H.Db, new StubCurrentUser(userId), w.Settings)
            .Handle(new GetMyWhatsAppQuery(), default)).Value;

    private static async Task<WhatsAppLinkDto> Unlink(WhatsAppWorld w, Guid userId)
    {
        var result = await new UnlinkWhatsAppCommandHandler(w.H.Db, new StubCurrentUser(userId), w.H.Clock, w.Settings)
            .Handle(new UnlinkWhatsAppCommand(), default);
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    private static Task<int> Notices(WhatsAppWorld w)
        => new SendWhatsAppLinkNoticesCommandHandler(w.H.Db, w.Client, w.H.Email, w.H.Clock, w.Settings,
                NullLogger<SendWhatsAppLinkNoticesCommandHandler>.Instance)
            .Handle(new SendWhatsAppLinkNoticesCommand(), default);
}
