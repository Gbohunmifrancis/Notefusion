using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Infrastructure.Security;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.WhatsApp;

/// <summary>
/// Connecting WhatsApp from the signed-in account (the app's Settings and the web's Account): the account is shown a code,
/// and the number that sends "link 123456" in its ten minutes is linked to it, through the same rules as the website's
/// link. Only the "link" form counts, a number that keeps guessing is not looked up, and two live codes are never alike.
/// </summary>
public class WhatsAppConnectFromAccountTests
{
    private static readonly DateTime Now = WhatsAppWorld.Now;

    [Fact]
    public async Task A_code_from_the_account_links_the_number_that_sends_it()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account("ada@example.com");

        var started = await Start(w, ada.Id);

        Assert.True(started.IsSuccess);
        var code = started.Value.ConfirmCode!;
        Assert.Matches("^[0-9]{6}$", code);
        Assert.False(started.Value.Linked);
        Assert.Equal("https://wa.me/2349157581398?text=link%20" + code, started.Value.ConfirmUrl);
        Assert.Equal(Now + WhatsAppContact.PendingLinkLifetime, started.Value.ConfirmByUtc);
        Assert.DoesNotContain(code, (await w.H.Db.Users.SingleAsync(u => u.Id == ada.Id)).WhatsAppStartCodeHash);

        await Send(w, "wamid.c1", "link " + code);

        var contact = await w.H.Db.WhatsAppContacts.SingleAsync();
        Assert.Equal(ada.Id, contact.UserId);
        Assert.Equal(WhatsAppReplies.Linked(), w.Client.Texts[^1].Body);
        var change = Assert.Single(await w.H.Db.WhatsAppLinkChanges.ToListAsync());
        Assert.Equal((WhatsAppLinkChangeKind.Connected, WhatsAppLinkChangeBy.App), (change.Kind, change.By));

        // Spent: disconnected and sent again, it links nothing.
        await new UnlinkWhatsAppCommandHandler(w.H.Db, new StubCurrentUser(ada.Id), w.H.Clock, w.Settings)
            .Handle(new UnlinkWhatsAppCommand(), default);
        await Send(w, "wamid.c2", "link " + code);
        Assert.Null(contact.UserId);
    }

    [Fact]
    public async Task A_wrong_or_late_code_links_nothing()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account("ada@example.com");
        var code = (await Start(w, ada.Id)).Value.ConfirmCode!;
        var wrong = code == "000000" ? "111111" : "000000";

        await Send(w, "wamid.w1", "link " + wrong);
        Assert.Null((await w.H.Db.WhatsAppContacts.SingleAsync()).UserId);
        Assert.Equal(WhatsAppReplies.LinkCodeUnknown, w.Client.Texts[^1].Body);

        w.H.Clock.UtcNow = Now + WhatsAppContact.PendingLinkLifetime + TimeSpan.FromSeconds(1);
        await Send(w, "wamid.w2", "link " + code);
        Assert.Null((await w.H.Db.WhatsAppContacts.SingleAsync()).UserId);
        Assert.Equal(WhatsAppReplies.LinkCodeUnknown, w.Client.Texts[^1].Body);
    }

    [Fact]
    public async Task Six_bare_digits_are_not_an_account_code()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account("ada@example.com");
        var code = (await Start(w, ada.Id)).Value.ConfirmCode!;

        await Send(w, "wamid.b1", code);

        Assert.Null((await w.H.Db.WhatsAppContacts.SingleAsync()).UserId);
        Assert.NotNull((await w.H.Db.Users.SingleAsync(u => u.Id == ada.Id)).WhatsAppStartCodeHash); // still live
    }

    [Fact]
    public async Task Five_wrong_tries_a_day_and_the_number_is_not_looked_up()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account("ada@example.com");
        for (var i = 0; i < WhatsAppLinkCode.WrongTriesPerDay; i++)
            await Send(w, $"wamid.g{i}", "link " + (100000 + i));
        var code = (await Start(w, ada.Id)).Value.ConfirmCode!;

        await Send(w, "wamid.g-right", "link " + code);

        Assert.Null((await w.H.Db.WhatsAppContacts.SingleAsync()).UserId);
        Assert.Equal(WhatsAppReplies.LinkCodeUnknown, w.Client.Texts[^1].Body);
    }

    [Fact]
    public async Task A_number_linked_elsewhere_or_a_suspended_account_is_not_linked()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account("ada@example.com");
        var bayo = w.Account("bayo@example.com");
        var contact = w.Contact(linkedTo: bayo.Id);
        var code = (await Start(w, ada.Id)).Value.ConfirmCode!;

        await Send(w, "wamid.e1", "link " + code);
        Assert.Equal(bayo.Id, contact.UserId);

        using var w2 = new WhatsAppWorld();
        var chidi = w2.Account("chidi@example.com");
        var code2 = (await Start(w2, chidi.Id)).Value.ConfirmCode!;
        chidi.Suspend();
        await w2.H.Db.SaveChangesAsync();

        await Send(w2, "wamid.e2", "link " + code2);
        Assert.Null((await w2.H.Db.WhatsAppContacts.SingleAsync()).UserId);
    }

    [Fact]
    public async Task The_same_account_is_told_it_is_already_connected()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account("ada@example.com");
        var contact = w.Contact(linkedTo: ada.Id);
        var code = (await Start(w, ada.Id)).Value.ConfirmCode!;

        await Send(w, "wamid.s1", "link " + code);

        Assert.Equal(ada.Id, contact.UserId);
        Assert.Empty(await w.H.Db.WhatsAppLinkChanges.ToListAsync());
        Assert.Equal(WhatsAppReplies.AlreadyConnected, w.Client.Texts[^1].Body);
    }

    [Fact]
    public async Task A_new_code_replaces_the_old_and_eleven_in_an_hour_are_refused()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account("ada@example.com");
        var first = (await Start(w, ada.Id)).Value.ConfirmCode!;
        var second = (await Start(w, ada.Id)).Value.ConfirmCode!;

        if (first != second)
        {
            await Send(w, "wamid.r1", "link " + first);
            Assert.Null((await w.H.Db.WhatsAppContacts.SingleAsync()).UserId);
        }

        for (var i = 2; i < WhatsAppLinkCode.StartsPerHour; i++)
            Assert.True((await Start(w, ada.Id)).IsSuccess);
        Assert.Equal("WHATSAPP_START_TOO_MANY", (await Start(w, ada.Id)).Error.Code);

        w.H.Clock.UtcNow = Now.AddHours(1).AddMinutes(1);
        Assert.True((await Start(w, ada.Id)).IsSuccess);
    }

    [Fact]
    public async Task Two_live_codes_are_never_alike()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account("ada@example.com");
        var bayo = w.Account("bayo@example.com");
        var tokens = new ScriptedCodes("123456", "123456", "654321");

        var a = await Start(w, ada.Id, tokens);
        var b = await Start(w, bayo.Id, tokens);

        Assert.Equal("123456", a.Value.ConfirmCode);
        Assert.Equal("654321", b.Value.ConfirmCode);
    }

    [Fact]
    public async Task Starting_needs_WhatsApp_set_up_and_me_says_whether_it_is()
    {
        using var w = new WhatsAppWorld();
        var ada = w.Account("ada@example.com");
        var me = new GetMyWhatsAppQueryHandler(w.H.Db, new StubCurrentUser(ada.Id), w.Settings);
        Assert.True((await me.Handle(new GetMyWhatsAppQuery(), default)).Value.Available);

        w.Settings = new WhatsAppSettings();
        Assert.False((await new GetMyWhatsAppQueryHandler(w.H.Db, new StubCurrentUser(ada.Id), w.Settings)
            .Handle(new GetMyWhatsAppQuery(), default)).Value.Available);
        Assert.Equal("WHATSAPP_OFF", (await Start(w, ada.Id)).Error.Code);
    }

    // ---------------------------------------------------------------- helpers

    private static Task<Result<WhatsAppLinkDto>> Start(WhatsAppWorld w, Guid userId, ISecureTokenGenerator? tokens = null)
        => new StartWhatsAppLinkCommandHandler(w.H.Db, new StubCurrentUser(userId), w.H.Clock, tokens ?? w.H.Tokens, w.Settings)
            .Handle(new StartWhatsAppLinkCommand(), default);

    private static async Task Send(WhatsAppWorld w, string id, string text)
    {
        await w.IngestAsync(Payloads.Text(id, text));
        await w.ProcessAsync();
    }

    /// <summary>Hands out the given numeric codes in turn.</summary>
    private sealed class ScriptedCodes(params string[] codes) : ISecureTokenGenerator
    {
        private readonly Queue<string> _codes = new(codes);
        private readonly SecureTokenGenerator _real = new();

        public string GenerateNumericCode(int digits = 6) => _codes.Dequeue();
        public string GenerateToken() => _real.GenerateToken();
    }
}
