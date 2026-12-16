using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Api.Common;
using NoteFusion.Application.Common;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;

namespace NoteFusion.Tests.WhatsApp;

/// <summary>
/// The front of the WhatsApp integration: Meta's signature checked on the exact bytes, deliveries stored once however
/// often Meta sends them, every kind of message read into a row, what a message asks for, and who the submit commands
/// act for when no request is in flight.
/// </summary>
public class WhatsAppWebhookTests
{
    private const string Secret = "test-app-secret";

    // ---------------------------------------------------------------- the signature

    [Fact]
    public void A_body_signed_with_the_app_secret_passes_and_nothing_else_does()
    {
        var body = Encoding.UTF8.GetBytes(Payloads.Text("wamid.A", "hello"));
        var good = WhatsAppWorld.Signed(Encoding.UTF8.GetString(body), Secret);

        Assert.True(WhatsAppSignature.IsValid(body, good, Secret));
        Assert.True(WhatsAppSignature.IsValid(body, good.ToUpperInvariant().Replace("SHA256=", "sha256="), Secret));
        Assert.False(WhatsAppSignature.IsValid(body, good, "another-secret"));
        Assert.False(WhatsAppSignature.IsValid(body, null, Secret));
        Assert.False(WhatsAppSignature.IsValid(body, "", Secret));
        Assert.False(WhatsAppSignature.IsValid(body, good["sha256=".Length..], Secret)); // no prefix
        var tampered = (byte[])body.Clone();
        tampered[^2] ^= 1;
        Assert.False(WhatsAppSignature.IsValid(tampered, good, Secret));
    }

    // ---------------------------------------------------------------- the deliveries

    [Fact]
    public async Task Each_kind_of_message_is_stored_as_a_row_with_its_contact()
    {
        using var w = new WhatsAppWorld();

        Assert.Equal(1, await w.IngestAsync(Payloads.Text("wamid.T", "Amazing grace")));
        Assert.Equal(1, await w.IngestAsync(Payloads.Voice("wamid.V")));
        Assert.Equal(1, await w.IngestAsync(Payloads.Image("wamid.I", "solfa please")));
        Assert.Equal(1, await w.IngestAsync(Payloads.Pdf("wamid.P")));
        Assert.Equal(1, await w.IngestAsync(Payloads.Button("wamid.B", "link")));

        var contact = Assert.Single(await w.H.Db.WhatsAppContacts.ToListAsync());
        Assert.Equal(WhatsAppWorld.Bsuid, contact.UserKey);
        Assert.Equal(WhatsAppWorld.Phone, contact.WaId);
        Assert.Equal("Ada", contact.Name);
        Assert.True(contact.InWindow(WhatsAppWorld.Now));

        var rows = await w.H.Db.WhatsAppMessages.ToDictionaryAsync(m => m.WaMessageId!);
        Assert.All(rows.Values, r => Assert.Equal((WhatsAppDirection.In, WhatsAppMessageStatus.Received, contact.Id), (r.Direction, r.Status, r.ContactId)));
        Assert.Equal(("text", "Amazing grace"), (rows["wamid.T"].Type, rows["wamid.T"].Text));
        Assert.Equal(("audio", "media-voice", "audio/ogg; codecs=opus", true), (rows["wamid.V"].Type, rows["wamid.V"].MediaId, rows["wamid.V"].MimeType, rows["wamid.V"].IsVoice));
        Assert.Equal(("image", "solfa please", "image/jpeg"), (rows["wamid.I"].Type, rows["wamid.I"].Text, rows["wamid.I"].MimeType));
        Assert.Equal(("document", "application/pdf", "hymn.pdf"), (rows["wamid.P"].Type, rows["wamid.P"].MimeType, rows["wamid.P"].FileName));
        Assert.Equal(("interactive", "link"), (rows["wamid.B"].Type, rows["wamid.B"].Text));
    }

    [Fact]
    public async Task A_reply_keeps_which_message_it_answers()
    {
        using var w = new WhatsAppWorld();

        Assert.Equal(1, await w.IngestAsync(Payloads.TextReply("wamid.R", "alto", "wamid.sheet.1")));

        var row = await w.H.Db.WhatsAppMessages.SingleAsync(m => m.WaMessageId == "wamid.R");
        Assert.Equal("wamid.sheet.1", row.RepliedToWaMessageId);
    }

    [Fact]
    public async Task A_redelivered_message_is_stored_once_and_a_status_report_stores_nothing()
    {
        using var w = new WhatsAppWorld();
        var body = Payloads.Voice("wamid.SAME");

        Assert.Equal(1, await w.IngestAsync(body));
        Assert.Equal(0, await w.IngestAsync(body));
        Assert.Equal(0, await w.IngestAsync(Payloads.Statuses()));
        Assert.Equal(0, await w.IngestAsync("not json at all"));
        Assert.Equal(0, await w.IngestAsync("""{"object":"page","entry":[]}"""));

        Assert.Equal(1, await w.H.Db.WhatsAppMessages.CountAsync());
        Assert.Equal(1, await w.H.Db.WhatsAppContacts.CountAsync());
    }

    [Fact]
    public async Task A_message_to_another_number_on_the_app_is_not_ours()
    {
        using var w = new WhatsAppWorld();
        Assert.Equal(0, await w.IngestAsync(Payloads.Text("wamid.X", "hi", phoneNumberId: "999")));
    }

    [Fact]
    public async Task A_user_without_a_number_is_known_by_their_business_scoped_id()
    {
        using var w = new WhatsAppWorld();
        Assert.Equal(1, await w.IngestAsync(Payloads.Text("wamid.U", "hi", phone: null)));
        var contact = await w.H.Db.WhatsAppContacts.SingleAsync();
        Assert.Equal(WhatsAppWorld.Bsuid, contact.UserKey);
        Assert.Null(contact.WaId);
    }

    // ---------------------------------------------------------------- what a message asks for

    [Theory]
    [InlineData("help", WhatsAppIntentKind.Help)]
    [InlineData("  Hi!  ", WhatsAppIntentKind.Help)]
    [InlineData("?", WhatsAppIntentKind.Help)]
    [InlineData("MENU", WhatsAppIntentKind.Help)]
    [InlineData("link", WhatsAppIntentKind.Link)]
    [InlineData("Connect", WhatsAppIntentKind.Link)]
    [InlineData("STOP", WhatsAppIntentKind.Stop)]
    [InlineData("unsubscribe", WhatsAppIntentKind.Stop)]
    [InlineData("start", WhatsAppIntentKind.Start)]
    [InlineData("thank you", WhatsAppIntentKind.Thanks)]
    [InlineData("Amazing Grace", WhatsAppIntentKind.HymnLookup)]
    [InlineData("x", WhatsAppIntentKind.Help)]
    [InlineData("Listen to this https://youtu.be/abc123XYZ please", WhatsAppIntentKind.LinkJob)]
    public void Text_is_a_command_a_link_or_a_hymn(string text, WhatsAppIntentKind kind)
        => Assert.Equal(kind, WhatsAppRouter.Route(Row("text", text), optedOut: false).Kind);

    [Fact]
    public void A_long_text_is_the_chat_not_a_hymn_search_and_a_link_is_passed_on_bare()
    {
        Assert.Equal(WhatsAppIntentKind.Chat, WhatsAppRouter.Route(Row("text", new string('a', 81)), false).Kind);
        var link = WhatsAppRouter.Route(Row("text", "check (https://open.spotify.com/track/xyz)."), false);
        Assert.Equal("https://open.spotify.com/track/xyz", link.Url);
    }

    [Fact]
    public void Recordings_and_pages_are_transcriptions_with_their_captions_modes()
    {
        Assert.Equal((WhatsAppIntentKind.AudioJob, TranscriptionMode.Melody), Kind(Row("audio", null, "audio/ogg; codecs=opus")));
        Assert.Equal((WhatsAppIntentKind.AudioJob, TranscriptionMode.Chords), Kind(Row("audio", "my chords", "audio/mp4")));
        Assert.Equal((WhatsAppIntentKind.AudioJob, TranscriptionMode.Choir), Kind(Row("document", "Choir rehearsal", "audio/mpeg")));
        Assert.Equal((WhatsAppIntentKind.ScoreJob, TranscriptionMode.Melody), Kind(Row("image", null, "image/jpeg")));
        Assert.Equal((WhatsAppIntentKind.ScoreJob, TranscriptionMode.Melody), Kind(Row("document", null, "application/pdf")));
        Assert.Equal(WhatsAppIntentKind.Unsupported, WhatsAppRouter.Route(Row("document", null, "application/zip"), false).Kind);
        Assert.Equal(WhatsAppIntentKind.Unsupported, WhatsAppRouter.Route(Row("sticker", null, "image/webp"), false).Kind);
        Assert.Equal(WhatsAppIntentKind.Unsupported, WhatsAppRouter.Route(Row("location", null), false).Kind);

        Assert.True(WhatsAppRouter.Route(Row("image", "Solfa!", "image/png"), false).SolfaPage);
        Assert.True(WhatsAppRouter.Route(Row("document", "tonic solfa page", "application/pdf"), false).SolfaPage);
        Assert.False(WhatsAppRouter.Route(Row("image", "the score", "image/png"), false).SolfaPage);

        static (WhatsAppIntentKind, TranscriptionMode) Kind(WhatsAppMessage m)
        {
            var intent = WhatsAppRouter.Route(m, false);
            return (intent.Kind, intent.Mode);
        }
    }

    [Fact]
    public void Buttons_are_help_or_link_and_an_opted_out_contact_is_heard_only_for_start()
    {
        Assert.Equal(WhatsAppIntentKind.Link, WhatsAppRouter.Route(Row("interactive", "link"), false).Kind);
        Assert.Equal(WhatsAppIntentKind.Help, WhatsAppRouter.Route(Row("interactive", "help"), false).Kind);

        Assert.Equal(WhatsAppIntentKind.Start, WhatsAppRouter.Route(Row("text", "Start"), optedOut: true).Kind);
        Assert.Equal(WhatsAppIntentKind.Ignore, WhatsAppRouter.Route(Row("text", "help"), optedOut: true).Kind);
        Assert.Equal(WhatsAppIntentKind.Ignore, WhatsAppRouter.Route(Row("audio", null, "audio/ogg"), optedOut: true).Kind);
    }

    // ---------------------------------------------------------------- who a background job acts as

    [Fact]
    public void With_no_request_in_flight_the_caller_is_the_acting_identity()
    {
        var acting = new ActingIdentity();
        var none = new HttpContextAccessor();
        var user = new CurrentUser(none, acting);
        var device = new RequestDeviceFingerprint(none, acting);

        Assert.Null(user.UserId);
        Assert.False(user.IsAuthenticated);
        Assert.Null(device.Current);

        var id = Guid.NewGuid();
        acting.UserId = id;
        acting.DeviceId = "whatsapp:" + WhatsAppWorld.Bsuid;
        Assert.Equal(id, user.UserId);
        Assert.True(user.IsAuthenticated);
        Assert.Equal(RequestDeviceFingerprint.Hash("whatsapp:" + WhatsAppWorld.Bsuid), device.Current);
        Assert.NotNull(device.Current);
    }

    [Fact]
    public void A_request_in_flight_is_never_read_as_the_acting_identity()
    {
        var acting = new ActingIdentity { UserId = Guid.NewGuid(), DeviceId = "whatsapp:" + WhatsAppWorld.Bsuid };
        var context = new DefaultHttpContext();
        context.Request.Headers[RequestDeviceFingerprint.HeaderName] = "the-phones-own-id";
        var accessor = new HttpContextAccessor { HttpContext = context };

        var user = new CurrentUser(accessor, acting);
        Assert.Null(user.UserId); // an anonymous request stays anonymous
        Assert.False(user.IsAuthenticated);
        Assert.Equal(RequestDeviceFingerprint.Hash("the-phones-own-id"), new RequestDeviceFingerprint(accessor, acting).Current);

        context.Request.Headers.Remove(RequestDeviceFingerprint.HeaderName);
        Assert.Null(new RequestDeviceFingerprint(accessor, acting).Current);
    }

    private static WhatsAppMessage Row(string type, string? text, string? mime = null)
        => WhatsAppMessage.Inbound(Guid.NewGuid(), "wamid." + Guid.NewGuid().ToString("N"), type, text,
            mime is null ? null : "media-1", mime, null, false, WhatsAppWorld.Now);
}

/// <summary>Webhook bodies as Meta sends them, with made-up numbers and ids.</summary>
internal static class Payloads
{
    private static string Envelope(string message, string? phone = WhatsAppWorld.Phone, string phoneNumberId = "100000000000001")
    {
        var waId = phone is null ? "" : $"\"wa_id\":\"{phone}\",";
        var from = phone is null ? "" : $"\"from\":\"{phone}\",";
        return $$$"""
        {"object":"whatsapp_business_account","entry":[{"id":"200000000000002","changes":[{"field":"messages","value":{
          "messaging_product":"whatsapp",
          "metadata":{"display_phone_number":"15550009999","phone_number_id":"{{{phoneNumberId}}}"},
          "contacts":[{"profile":{"name":"Ada"},{{{waId}}}"user_id":"{{{WhatsAppWorld.Bsuid}}}"}],
          "messages":[{ {{{from}}}"from_user_id":"{{{WhatsAppWorld.Bsuid}}}", {{{message}}} }]
        }}]}]}
        """;
    }

    private static string Stamp(DateTime at) => new DateTimeOffset(at).ToUnixTimeSeconds().ToString();

    public static string Text(string id, string body, string? phone = WhatsAppWorld.Phone, string phoneNumberId = "100000000000001")
        => Envelope($$$"""
            "id":"{{{id}}}","timestamp":"{{{Stamp(WhatsAppWorld.Now)}}}","type":"text","text":{"body":{{{System.Text.Json.JsonSerializer.Serialize(body)}}} }
            """, phone, phoneNumberId);

    /// <summary>A text message replying to another message, as Meta sends a quoted reply (context.id).</summary>
    public static string TextReply(string id, string body, string repliedTo)
        => Envelope($$$"""
            "id":"{{{id}}}","timestamp":"{{{Stamp(WhatsAppWorld.Now)}}}","type":"text",
            "context":{"from":"15550009999","id":"{{{repliedTo}}}"},
            "text":{"body":{{{System.Text.Json.JsonSerializer.Serialize(body)}}} }
            """);

    public static string Voice(string id)
        => Envelope($$$"""
            "id":"{{{id}}}","timestamp":"{{{Stamp(WhatsAppWorld.Now)}}}","type":"audio",
            "audio":{"mime_type":"audio/ogg; codecs=opus","sha256":"abc","id":"media-voice","url":"https://lookaside.example/x","voice":true}
            """);

    public static string Image(string id, string caption)
        => Envelope($$$"""
            "id":"{{{id}}}","timestamp":"{{{Stamp(WhatsAppWorld.Now)}}}","type":"image",
            "image":{"caption":"{{{caption}}}","mime_type":"image/jpeg","sha256":"abc","id":"media-image","url":"https://lookaside.example/y"}
            """);

    public static string Pdf(string id)
        => Envelope($$$"""
            "id":"{{{id}}}","timestamp":"{{{Stamp(WhatsAppWorld.Now)}}}","type":"document",
            "document":{"filename":"hymn.pdf","mime_type":"application/pdf","sha256":"abc","id":"media-pdf","url":"https://lookaside.example/z"}
            """);

    public static string Button(string id, string buttonId)
        => Envelope($$$"""
            "id":"{{{id}}}","timestamp":"{{{Stamp(WhatsAppWorld.Now)}}}","type":"interactive",
            "context":{"from":"15550009999","id":"wamid.earlier"},
            "interactive":{"type":"button_reply","button_reply":{"id":"{{{buttonId}}}","title":"Link my account"}}
            """);

    /// <summary>A row of an interactive list tapped, quoting the list message it came in.</summary>
    public static string ListReply(string id, string rowId, string repliedTo)
        => Envelope($$$"""
            "id":"{{{id}}}","timestamp":"{{{Stamp(WhatsAppWorld.Now)}}}","type":"interactive",
            "context":{"from":"15550009999","id":"{{{repliedTo}}}"},
            "interactive":{"type":"list_reply","list_reply":{"id":"{{{rowId}}}","title":"A row"}}
            """);

    public static string Statuses() => $$$"""
        {"object":"whatsapp_business_account","entry":[{"id":"200000000000002","changes":[{"field":"messages","value":{
          "messaging_product":"whatsapp",
          "metadata":{"display_phone_number":"15550009999","phone_number_id":"100000000000001"},
          "statuses":[
            {"id":"wamid.out.1","status":"delivered","timestamp":"{{{Stamp(WhatsAppWorld.Now)}}}","recipient_id":"{{{WhatsAppWorld.Phone}}}","recipient_user_id":"{{{WhatsAppWorld.Bsuid}}}"},
            {"id":"wamid.out.2","status":"failed","timestamp":"{{{Stamp(WhatsAppWorld.Now)}}}","recipient_id":"{{{WhatsAppWorld.Phone}}}",
             "errors":[{"code":131047,"title":"Re-engagement message"}]}
          ]
        }}]}]}
        """;
}
