using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.WhatsApp;

/// <summary>
/// The console's hand on the bot: a blocked number and a paused bot answered by nothing (STOP and START excepted while
/// paused), a message written by an admin only inside the 24-hour window and kept with its words, a conversation read with
/// the person's own words and the look audited, and the switches saved and read back.
/// </summary>
public class WhatsAppAdminTests
{
    [Fact]
    public async Task A_blocked_number_is_answered_by_nothing()
    {
        using var w = new WhatsAppWorld();
        var contact = w.Contact();
        contact.Block("Spam", WhatsAppWorld.Now.AddHours(-1));
        w.H.Db.SaveChanges();

        await w.IngestAsync(Payloads.Text("wamid.B1", "abide with me"));
        await w.ProcessAsync();

        var row = await w.H.Db.WhatsAppMessages.SingleAsync(m => m.WaMessageId == "wamid.B1");
        Assert.Equal((WhatsAppMessageStatus.Skipped, WhatsAppControls.BlockedReason), (row.Status, row.Error));
        Assert.Empty(w.Client.Texts);
        Assert.Empty(w.Client.Buttons);
        Assert.Empty(w.Client.Lists);
        Assert.Empty(w.Client.Documents);
    }

    [Fact]
    public async Task A_paused_bot_answers_nothing_but_stop_still_works()
    {
        using var w = new WhatsAppWorld();
        w.Contact();
        var admin = w.Account("admin@example.com");
        var saved = await Controls(w, admin, answer: false);
        Assert.True(saved.IsSuccess);
        Assert.False(saved.Value.AnswerMessages);

        await w.IngestAsync(Payloads.Text("wamid.P1", "abide with me"));
        await w.ProcessAsync();
        var row = await w.H.Db.WhatsAppMessages.SingleAsync(m => m.WaMessageId == "wamid.P1");
        Assert.Equal((WhatsAppMessageStatus.Skipped, WhatsAppControls.PausedReason), (row.Status, row.Error));
        Assert.Empty(w.Client.Texts);

        await w.IngestAsync(Payloads.Text("wamid.P2", "STOP"));
        await w.ProcessAsync();
        Assert.True((await w.H.Db.WhatsAppContacts.SingleAsync()).OptedOut);
        Assert.Equal(WhatsAppReplies.Stopped, Assert.Single(w.Client.Texts).Body);

        Assert.Contains(w.H.Db.AdminAuditLogs.AsNoTracking(), a => a.Action == AdminAuditAction.SetWhatsAppControls);
        Assert.False((await WhatsAppControls.ReadAsync(w.H.Db, default)).AnswerMessages);
    }

    [Fact]
    public async Task Reminders_switched_off_send_none()
    {
        using var w = new WhatsAppWorld();
        var admin = w.Account("admin@example.com");
        Assert.True((await Controls(w, admin, reminders: false)).IsSuccess);

        Assert.Equal(0, await w.RemindAsync());
        Assert.Empty(w.Client.Texts);
        Assert.Empty(w.Client.Templates);
    }

    [Fact]
    public async Task An_admins_message_goes_inside_the_window_and_is_kept_with_its_words()
    {
        using var w = new WhatsAppWorld();
        var contact = w.Contact(lastSeen: WhatsAppWorld.Now.AddHours(-2));
        var admin = w.Account("admin@example.com");

        var sent = await Send(w, admin, contact.Id, "  Hello from the team.  ");

        Assert.True(sent.IsSuccess);
        Assert.Equal("Hello from the team.", Assert.Single(w.Client.Texts).Body);
        var row = await w.H.Db.WhatsAppMessages.SingleAsync();
        Assert.Equal((WhatsAppDirection.Out, WhatsAppMessage.AdminKind, "Hello from the team."), (row.Direction, row.Type, row.Text));
        var entry = Assert.Single(w.H.Db.AdminAuditLogs.AsNoTracking());
        Assert.Equal(AdminAuditAction.SendWhatsAppMessage, entry.Action);
    }

    [Fact]
    public async Task An_admins_message_is_refused_outside_the_window_and_to_a_blocked_number()
    {
        using var w = new WhatsAppWorld();
        var admin = w.Account("admin@example.com");
        var quiet = w.Contact(lastSeen: WhatsAppWorld.Now.AddHours(-30));
        var blocked = w.Contact(bsuid: "US.10000000000000000002", phone: "15550002222");
        blocked.Block("Abuse", WhatsAppWorld.Now);
        w.H.Db.SaveChanges();

        Assert.Equal("WHATSAPP_WINDOW_CLOSED", (await Send(w, admin, quiet.Id, "Hi")).Error.Code);
        Assert.Equal("WHATSAPP_BLOCKED", (await Send(w, admin, blocked.Id, "Hi")).Error.Code);
        Assert.Equal("WHATSAPP_REPLY_TEXT", (await Send(w, admin, quiet.Id, "   ")).Error.Code);
        Assert.Empty(w.Client.Texts);
        Assert.Empty(await w.H.Db.WhatsAppMessages.ToListAsync());
    }

    [Fact]
    public async Task A_conversation_shows_their_words_never_the_bots_and_the_look_is_audited()
    {
        using var w = new WhatsAppWorld();
        var contact = w.Contact();
        var admin = w.Account("admin@example.com");
        w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Inbound(
            contact.Id, "wamid.T1", "text", "abide with me please", null, null, null, false, WhatsAppWorld.Now.AddMinutes(-5)));
        w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(contact.Id, "hymn", "wamid.T2", WhatsAppWorld.Now.AddMinutes(-4)));
        w.H.Db.SaveChanges();

        var thread = await new GetWhatsAppThreadQueryHandler(w.H.Db, w.H.AuditAs(admin), w.H.Clock)
            .Handle(new GetWhatsAppThreadQuery(contact.Id), default);

        Assert.True(thread.IsSuccess);
        Assert.Equal(new[] { "in", "out" }, thread.Value.Messages.Select(m => m.Direction).ToArray());
        Assert.Equal("abide with me please", thread.Value.Messages[0].Text);
        Assert.Null(thread.Value.Messages[1].Text);
        Assert.Equal(AdminAuditAction.ReadWhatsAppMessages, Assert.Single(w.H.Db.AdminAuditLogs.AsNoTracking()).Action);
    }

    [Fact]
    public async Task Blocking_needs_a_reason_and_unblocking_lets_them_back()
    {
        using var w = new WhatsAppWorld();
        var contact = w.Contact();
        var admin = w.Account("admin@example.com");
        var handler = new SetWhatsAppBlockCommandHandler(w.H.Db, w.H.AuditAs(admin), w.H.Clock);

        Assert.Equal("WHATSAPP_BLOCK_REASON", (await handler.Handle(new SetWhatsAppBlockCommand(contact.Id, true, " "), default)).Error.Code);

        var blocked = await handler.Handle(new SetWhatsAppBlockCommand(contact.Id, true, "Sending spam"), default);
        Assert.True(blocked.Value.Blocked);
        Assert.Equal("Sending spam", blocked.Value.BlockedReason);

        var listed = await new GetWhatsAppContactsQueryHandler(w.H.Db, w.H.Clock)
            .Handle(new GetWhatsAppContactsQuery(Filter: "blocked"), default);
        Assert.Equal(contact.Id, Assert.Single(listed.Value.Items).Id);

        var back = await handler.Handle(new SetWhatsAppBlockCommand(contact.Id, false), default);
        Assert.False(back.Value.Blocked);
        Assert.Equal(
            new[] { AdminAuditAction.BlockWhatsAppNumber, AdminAuditAction.UnblockWhatsAppNumber },
            w.H.Db.AdminAuditLogs.AsNoTracking().OrderBy(a => a.OccurredAtUtc).Select(a => a.Action).ToArray());
    }

    private static Task<NoteFusion.Shared.Results.Result<WhatsAppThreadMessageDto>> Send(
        WhatsAppWorld w, User admin, Guid contactId, string text)
        => new SendWhatsAppAdminMessageCommandHandler(w.H.Db, w.Client, w.Settings, w.H.AuditAs(admin), w.H.Clock)
            .Handle(new SendWhatsAppAdminMessageCommand(contactId, text), default);

    private static Task<NoteFusion.Shared.Results.Result<WhatsAppSwitches>> Controls(
        WhatsAppWorld w, User admin, bool? answer = null, bool? chat = null, bool? reminders = null)
        => new SetWhatsAppControlsCommandHandler(
                w.H.Db, new StubCurrentUser(admin.Id, admin.Role, admin.Email, admin.FullName), w.H.AuditAs(admin), w.H.Clock)
            .Handle(new SetWhatsAppControlsCommand(answer, chat, reminders), default);
}
