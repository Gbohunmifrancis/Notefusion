using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Billing;
using NoteFusion.Tests.Ai;

namespace NoteFusion.Tests.WhatsApp;

/// <summary>
/// The bot's lists and its other instruments: the "What I can do" list after a greeting (written by the model when one
/// is set up, else the fixed menu), each row's how-to, a thank-you in context, the chat's history both ways, the "Hear
/// it on…" list after a voice note and its rows played back, and the rule that only the piano is everyone's.
/// </summary>
public class WhatsAppMenusAndInstrumentsTests
{
    private static readonly DateTime Now = WhatsAppWorld.Now;
    private const string Site = "https://notefusion.studio";

    // ---------------------------------------------------------------- the lists' shape

    [Fact]
    public void The_capabilities_list_fits_meta_and_every_row_answers()
    {
        var list = WhatsAppReplies.Capabilities(WhatsAppReplies.Help());
        Assert.True(list.Fits());
        Assert.True(WhatsAppReplies.Capabilities(WhatsAppReplies.CapabilitiesBody).Fits());
        var rows = list.Sections.SelectMany(s => s.Rows).ToList();
        Assert.Equal(WhatsAppList.MaxRows, rows.Count);
        foreach (var row in rows)
        {
            var intent = WhatsAppRouter.Tapped(row.Id);
            if (row.Id == WhatsAppRouter.LinkButton)
            {
                Assert.Equal(WhatsAppIntentKind.Link, intent.Kind);
                continue;
            }
            Assert.Equal(WhatsAppIntentKind.Capability, intent.Kind);
            var howTo = WhatsAppReplies.CapabilityHowTo(intent.Query!, Site);
            Assert.NotNull(howTo);
            Assert.DoesNotContain("—", howTo);
            Assert.True(howTo!.Length < 1024, howTo);
        }
        // Every key the list offers has its how-to, and only those route.
        Assert.Equal(WhatsAppReplies.CapabilityKeys.Order(), rows.Where(r => r.Id != "link").Select(r => r.Id[4..]).Order());
        Assert.Equal(WhatsAppIntentKind.Help, WhatsAppRouter.Tapped("cap:nothing").Kind);
    }

    [Theory]
    [InlineData(false, false, null, false, WhatsAppInstruments.Piano)]
    [InlineData(true, true, null, false, WhatsAppInstruments.Piano)]
    [InlineData(true, true, "alto", true, WhatsAppInstruments.Violin)]
    [InlineData(true, false, "bass", false, WhatsAppInstruments.Orchestra)]
    [InlineData(false, true, null, true, WhatsAppInstruments.Guitar)]
    public void The_hear_it_on_list_fits_and_its_rows_play_what_they_say(
        bool hasParts, bool pro, string? voice, bool slow, string instrument)
    {
        var ask = new WhatsAppPlaybackAsk(voice, slow, instrument);
        var list = WhatsAppReplies.PlaybackMenu(ask, hasParts, pro);
        Assert.True(list.Fits());
        Assert.Equal(WhatsAppReplies.PlaybackMenuButton, list.Button);
        var rows = list.Sections.Single().Rows;

        // Every other instrument is offered, the orchestra only with parts, never the one that just played.
        var offered = rows.Select(r => WhatsAppRouter.Tapped(r.Id))
            .Where(i => i.Kind == WhatsAppIntentKind.Playback && i.Slow == slow && i.Voice == voice).Select(i => i.Instrument).ToList();
        var expected = WhatsAppInstruments.All.Concat(hasParts ? [WhatsAppInstruments.Orchestra] : []).Where(i => i != instrument);
        Assert.Equal(expected.Order(), offered.Order()!);
        foreach (var row in rows.Where(r => WhatsAppRouter.Tapped(r.Id).Instrument is { } i && i != instrument && WhatsAppInstruments.IsPro(i)))
            Assert.Equal(!pro, row.Description?.Contains(WhatsAppReplies.WithPro) == true);

        // The other speed keeps the instrument and the part.
        var speed = rows.Select(r => WhatsAppRouter.Tapped(r.Id)).Single(i => i.Kind == WhatsAppIntentKind.Playback && i.Slow != slow);
        Assert.Equal((instrument, voice), (speed.Instrument, speed.Voice));

        var parts = rows.Select(r => WhatsAppRouter.Tapped(r.Id)).Where(i => i.Kind == WhatsAppIntentKind.PlaybackParts).ToList();
        Assert.Equal(hasParts ? 1 : 0, parts.Count);
        if (hasParts)
        {
            Assert.Equal((instrument, slow), (parts[0].Instrument, parts[0].Slow));
            var chooser = WhatsAppReplies.PartsMenu(ask);
            Assert.True(chooser.Fits());
            Assert.Equal([null, "soprano", "alto", "tenor", "bass"],
                chooser.Sections.Single().Rows.Select(r => WhatsAppRouter.Tapped(r.Id).Voice));
        }
        Assert.Equal(voice is not null, rows.Any(r => r.Title == "The tune alone"));
    }

    [Theory]
    [InlineData("pb:kazoo:-:0")]
    [InlineData("pb:violin:baritone:0")]
    [InlineData("pb:violin:-:2")]
    [InlineData("pb:parts:violin")]
    [InlineData("pb:")]
    [InlineData("whatever")]
    public void A_row_id_we_never_sent_is_the_menu(string id)
        => Assert.Equal(WhatsAppIntentKind.Help, WhatsAppRouter.Tapped(id).Kind);

    [Fact]
    public void The_worker_is_told_the_instrument_and_the_orchestra_one_a_part()
    {
        var plain = WhatsAppPlaybackRules.Request(Sheet(), new WhatsAppPlaybackAsk(Instrument: WhatsAppInstruments.Cello))!;
        Assert.Equal((WhatsAppInstruments.Cello, (IReadOnlyDictionary<string, string>?)null), (plain.Instrument, plain.Instruments));

        var band = WhatsAppPlaybackRules.Request(Sheet(parts: true), new WhatsAppPlaybackAsk("alto", Instrument: WhatsAppInstruments.Orchestra))!;
        Assert.Equal(new Dictionary<string, string> { ["soprano"] = "violin", ["alto"] = "trumpet", ["tenor"] = "sax", ["bass"] = "cello" },
            band.Instruments);

        var tuneAlone = WhatsAppPlaybackRules.Request(Sheet(), new WhatsAppPlaybackAsk(Instrument: WhatsAppInstruments.Orchestra))!;
        Assert.Equal(WhatsAppInstruments.Violin, tuneAlone.Instruments!["melody"]);
        Assert.Equal(WhatsAppInstruments.Piano, WhatsAppPlaybackRules.Request(Sheet(), new WhatsAppPlaybackAsk())!.Instrument);
    }

    // ---------------------------------------------------------------- greetings, how-tos and thanks

    [Fact]
    public async Task A_greeting_with_no_model_is_the_list_under_the_fixed_menu()
    {
        using var w = new WhatsAppWorld();
        w.Contact();
        await w.IngestAsync(Payloads.Text("wamid.G1", "Good morning"));

        await w.ProcessAsync();

        var (_, list) = Assert.Single(w.Client.Lists);
        Assert.Equal(WhatsAppReplies.Help(), list.Body);
        Assert.Empty(w.Client.Texts);
        Assert.Equal(ProcessWhatsAppInboxCommandHandler.HelpKind,
            (await w.H.Db.WhatsAppMessages.SingleAsync(m => m.Direction == WhatsAppDirection.Out)).Type);
    }

    [Fact]
    public async Task A_greeting_is_greeted_back_by_the_model_then_the_list_and_its_words_are_kept()
    {
        using var w = new WhatsAppWorld();
        var claude = new FakeClaude("""{"reply":"Good morning, Ada! 🎵 Lovely to hear from you.","hymns":[]}""");
        w.Claude = claude;
        w.Contact(linkedTo: w.Account().Id);
        await w.IngestAsync(Payloads.Text("wamid.G2", "good morning"));

        await w.ProcessAsync();

        Assert.Equal("Good morning, Ada! 🎵 Lovely to hear from you.", Assert.Single(w.Client.Texts).Body);
        Assert.Equal(WhatsAppReplies.CapabilitiesBody, Assert.Single(w.Client.Lists).List.Body);
        var ask = Assert.Single(claude.Asks);
        Assert.Equal("medium", ask.Effort);
        Assert.Contains("<moment>\ngreeting\n</moment>", ask.Text);
        var kept = await w.H.Db.WhatsAppMessages.SingleAsync(m => m.Direction == WhatsAppDirection.Out && m.Type == WhatsAppChatKinds.Claude);
        Assert.Equal("Good morning, Ada! 🎵 Lovely to hear from you.", kept.Text);
        // The list itself is never kept with words.
        Assert.Null((await w.H.Db.WhatsAppMessages.SingleAsync(m => m.Type == ProcessWhatsAppInboxCommandHandler.HelpKind)).Text);
    }

    [Fact]
    public async Task A_greeting_past_the_days_chat_is_the_list_alone_and_asks_no_model()
    {
        using var w = new WhatsAppWorld();
        w.Settings = new WhatsAppSettings
        {
            Enabled = true, PhoneNumberId = "100000000000001", AccessToken = "t", AppSecret = "s", VerifyToken = "v",
            ChatRepliesPerDayUnlinked = 1,
        };
        var claude = new FakeClaude("""{"reply":"Hello again!","hymns":[]}""");
        w.Claude = claude;
        var contact = w.Contact();
        w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(contact.Id, WhatsAppChatKinds.Claude, "wamid.prior.c", Now.AddMinutes(-5)));
        await w.H.Db.SaveChangesAsync();
        await w.IngestAsync(Payloads.Text("wamid.G3", "hi"));

        await w.ProcessAsync();

        Assert.Empty(claude.Asks);
        Assert.Empty(w.Client.Texts);
        Assert.Equal(WhatsAppReplies.Help(), Assert.Single(w.Client.Lists).List.Body);
    }

    [Fact]
    public async Task A_tapped_capability_is_answered_with_how_and_link_my_account_sends_the_link()
    {
        using var w = new WhatsAppWorld();
        var contact = w.Contact();
        w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(contact.Id, "help", "wamid.menu", Now.AddMinutes(-1)));
        await w.H.Db.SaveChangesAsync();

        await w.IngestAsync(Payloads.ListReply("wamid.T1", "cap:instruments", "wamid.menu"));
        await w.ProcessAsync();
        Assert.Equal(WhatsAppReplies.CapabilityHowTo("instruments", Site), w.Client.Texts[^1].Body);

        await w.IngestAsync(Payloads.ListReply("wamid.T2", "link", "wamid.menu"));
        await w.ProcessAsync();
        Assert.Contains("https://notefusion.studio/app?wa=", w.Client.Texts[^1].Body);
    }

    [Fact]
    public async Task Thanks_is_answered_in_the_conversations_terms_and_the_history_reads_both_ways()
    {
        using var w = new WhatsAppWorld();
        var claude = new FakeClaude("""{"reply":"You're so welcome! Glad the alto track helped. 🎶","hymns":[]}""");
        w.Claude = claude;
        var contact = w.Contact();
        w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(contact.Id, WhatsAppChatKinds.Claude, "wamid.prior.1", Now.AddMinutes(-10),
            text: "Here's how to get a part track: send *alto silent night*."));
        w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(contact.Id, ProcessWhatsAppInboxCommandHandler.PartTrackKind, "wamid.prior.2",
            Now.AddMinutes(-5)));
        await w.H.Db.SaveChangesAsync();
        await w.IngestAsync(Payloads.Text("wamid.TH", "thanks"));

        await w.ProcessAsync();

        Assert.Equal("You're so welcome! Glad the alto track helped. 🎶", Assert.Single(w.Client.Texts).Body);
        var question = Assert.Single(claude.Asks).Text;
        Assert.Contains("NoteFusion: Here's how to get a part track: send *alto silent night*.", question);
        Assert.Contains("NoteFusion: [sent a carol part track]", question);
        Assert.Contains("<moment>\nthanks\n</moment>", question);
    }

    [Fact]
    public async Task Thanks_with_no_model_is_the_fixed_line()
    {
        using var w = new WhatsAppWorld();
        var contact = w.Contact();
        w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(contact.Id, "help", "wamid.menu", Now.AddMinutes(-1)));
        await w.H.Db.SaveChangesAsync();
        await w.IngestAsync(Payloads.Text("wamid.TH2", "great"));

        await w.ProcessAsync();

        Assert.Equal(WhatsAppReplies.Thanks, Assert.Single(w.Client.Texts).Body);
    }

    [Fact]
    public async Task A_chat_reply_by_the_rules_keeps_no_words_and_one_by_a_model_does()
    {
        using var w = new WhatsAppWorld();
        var contact = w.Contact();
        w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(contact.Id, "help", "wamid.menu", Now.AddMinutes(-1)));
        await w.H.Db.SaveChangesAsync();
        await w.IngestAsync(Payloads.Text("wamid.CH1", "what is doh in tonic solfa"));
        await w.ProcessAsync();
        Assert.Null((await w.H.Db.WhatsAppMessages.SingleAsync(m => m.Type == WhatsAppChatKinds.Rules)).Text);

        w.Claude = new FakeClaude("""{"reply":"Doh is the key's home note. 🎵","hymns":[]}""");
        await w.IngestAsync(Payloads.Text("wamid.CH2", "and what is lah"));
        await w.ProcessAsync();
        Assert.Equal("Doh is the key's home note. 🎵",
            (await w.H.Db.WhatsAppMessages.SingleAsync(m => m.Type == WhatsAppChatKinds.Claude)).Text);
    }

    // ---------------------------------------------------------------- instruments: Pro's, the piano everyone's

    [Fact]
    public async Task A_voice_note_after_a_sheet_comes_with_the_hear_it_on_list()
    {
        using var w = new WhatsAppWorld();
        var user = await ProAsync(w);
        var contact = w.Contact(linkedTo: user.Id);
        Waiting(w, contact, "job-m1");
        Settle(w, user, "job-m1", Sheet(parts: true));

        await w.FollowAsync();

        var (_, list) = Assert.Single(w.Client.Lists);
        Assert.Equal(Json(WhatsAppReplies.PlaybackMenu(new WhatsAppPlaybackAsk(), hasParts: true, pro: true)), Json(list));
        var menu = await w.H.Db.WhatsAppMessages.SingleAsync(m => m.Type == WhatsAppPlayback.MenuKind);
        Assert.Equal("job-m1", menu.JobId);
    }

    [Fact]
    public async Task A_pro_member_taps_the_violin_and_hears_that_sheet_on_it()
    {
        using var w = new WhatsAppWorld();
        var user = await ProAsync(w);
        var contact = w.Contact(linkedTo: user.Id);
        Waiting(w, contact, "job-m2");
        Settle(w, user, "job-m2", Sheet(tempo: 60, parts: true));
        Waiting(w, contact, "job-m3");
        Settle(w, user, "job-m3", Sheet(tempo: 120, parts: true));
        await w.FollowAsync();
        var menuOf2 = await w.H.Db.WhatsAppMessages
            .Where(m => m.Type == WhatsAppPlayback.MenuKind && m.JobId == "job-m2").Select(m => m.WaMessageId!).FirstAsync();

        await w.IngestAsync(Payloads.ListReply("wamid.L1", WhatsAppRouter.PlaybackId(WhatsAppInstruments.Violin, "alto", true), menuOf2));
        await w.ProcessAsync();

        var render = w.Worker.Renders[^1];
        Assert.Equal((60, 0.75, WhatsAppInstruments.Violin, 1.0), (render.Tempo, render.Speed, render.Instrument, render.Gains["alto"]));
        Assert.StartsWith("▶ *Your tune* on the violin at 75% speed · Alto loud", w.Client.Texts[^1].Body);
        Assert.Equal(WhatsAppMessageStatus.Replied, (await Row(w, "wamid.L1")).Status);

        // "Choose a part" lists the parts on that instrument and speed, about the same sheet.
        await w.IngestAsync(Payloads.ListReply("wamid.L2", WhatsAppRouter.PartsId(WhatsAppInstruments.Violin, true), menuOf2));
        await w.ProcessAsync();
        Assert.Equal(Json(WhatsAppReplies.PartsMenu(new WhatsAppPlaybackAsk(null, true, WhatsAppInstruments.Violin))), Json(w.Client.Lists[^1].List));
        Assert.Equal("job-m2", (await w.H.Db.WhatsAppMessages.OrderBy(m => m.CreatedAtUtc).LastAsync(m => m.Type == WhatsAppPlayback.PartsMenuKind)).JobId);

        // Typed words: "cello alto" plays the last sheet's alto on the cello.
        await w.IngestAsync(Payloads.Text("wamid.L3", "cello alto"));
        await w.ProcessAsync();
        Assert.Equal((120, WhatsAppInstruments.Cello), (w.Worker.Renders[^1].Tempo, w.Worker.Renders[^1].Instrument));
    }

    [Fact]
    public async Task A_number_without_pro_asking_for_the_sax_hears_the_piano_and_is_told_kindly()
    {
        using var w = new WhatsAppWorld();
        var user = w.Account();
        var contact = w.Contact(linkedTo: user.Id);
        Waiting(w, contact, "job-m4");
        Settle(w, user, "job-m4", Sheet(), job => job.StartTrial(null)); // the trial's sheet: playback open, Pro not
        await w.FollowAsync();
        Assert.Equal(Json(WhatsAppReplies.PlaybackMenu(new WhatsAppPlaybackAsk(), hasParts: false, pro: false)), Json(w.Client.Lists[^1].List));

        await w.IngestAsync(Payloads.Text("wamid.S1", "play on sax"));
        await w.ProcessAsync();

        Assert.Equal(WhatsAppInstruments.Piano, w.Worker.Renders[^1].Instrument);
        Assert.Null(w.Worker.Renders[^1].Instruments);
        Assert.Equal(WhatsAppReplies.PlaybackNote("Your tune", "Doh is G · 3/4 · 92 BPM", null, false, proSite: Site), w.Client.Texts[^1].Body);
        Assert.Equal(WhatsAppMessageStatus.Replied, (await Row(w, "wamid.S1")).Status);
    }

    [Fact]
    public async Task A_choir_seat_counts_as_pro_for_the_instruments()
    {
        using var w = new WhatsAppWorld();
        var singer = ChoirSinger(w);
        var contact = w.Contact(linkedTo: singer.Id);
        Waiting(w, contact, "job-m5");
        Settle(w, singer, "job-m5", Sheet());
        await w.FollowAsync();

        await w.IngestAsync(Payloads.Text("wamid.S2", "guitar"));
        await w.ProcessAsync();

        Assert.Equal(WhatsAppInstruments.Guitar, w.Worker.Renders[^1].Instrument);
    }

    [Fact]
    public async Task A_carol_part_track_on_an_instrument_is_pros_and_the_piano_for_the_rest()
    {
        using var w = new WhatsAppWorld();
        var free = w.Contact();
        w.H.Db.WhatsAppMessages.Add(WhatsAppMessage.Outbound(free.Id, "help", "wamid.menu", Now.AddMinutes(-1)));
        await w.H.Db.SaveChangesAsync();
        await w.IngestAsync(Payloads.Text("wamid.K1", "alto silent night on violin"));
        await w.ProcessAsync();

        Assert.Equal(WhatsAppInstruments.Piano, w.Worker.Renders[^1].Instrument);
        Assert.Contains("The other instruments come with Pro, so this one is on the piano.", w.Client.Texts[^1].Body);

        var pro = await ProAsync(w);
        var member = w.Contact(linkedTo: pro.Id, bsuid: "US.9", phone: "15550009191");
        var row = WhatsAppMessage.Inbound(member.Id, "wamid.K2", "text", "tenor silent night with the cello", null, null, null, false, Now);
        w.H.Db.WhatsAppMessages.Add(row);
        await w.H.Db.SaveChangesAsync();
        await w.ProcessAsync();

        var render = w.Worker.Renders[^1];
        Assert.Equal((WhatsAppInstruments.Cello, 1.0), (render.Instrument, render.Gains["tenor"]));
        Assert.StartsWith("*Tenor loud · Silent Night* on the cello", w.Client.Texts[^1].Body);
    }

    // ---------------------------------------------------------------- the caps' words

    [Fact]
    public void The_caps_are_said_kindly_without_a_long_dash()
    {
        foreach (var line in new[] { WhatsAppReplies.PlaybacksDayUsed, WhatsAppReplies.PartTracksDayUsed, WhatsAppReplies.ChatDayUsed })
        {
            Assert.Contains("tomorrow", line);
            Assert.DoesNotContain("—", line);
        }
        Assert.True(WhatsAppReplies.Help().Length <= WhatsAppList.MaxBody);
    }

    // ---------------------------------------------------------------- fixtures

    private static string Json(WhatsAppList list) => JsonSerializer.Serialize(list);

    private static Task<WhatsAppMessage> Row(WhatsAppWorld w, string wamid)
        => w.H.Db.WhatsAppMessages.SingleAsync(m => m.WaMessageId == wamid);

    private static WhatsAppMessage Waiting(WhatsAppWorld w, WhatsAppContact contact, string jobId)
    {
        var row = WhatsAppMessage.Inbound(contact.Id, "wamid." + jobId, "audio", null, "media", "audio/ogg", null, true, Now.AddMinutes(-3));
        row.Begin(Now.AddMinutes(-3));
        row.WaitFor(jobId, false, Now.AddMinutes(-3));
        w.H.Db.WhatsAppMessages.Add(row);
        w.H.Db.SaveChanges();
        return row;
    }

    private static void Settle(WhatsAppWorld w, User user, string jobId, TranscriptionResultDto result, Action<TranscriptionJob>? shape = null)
    {
        var job = TranscriptionJob.Record(jobId, user.Id, Now.AddMinutes(-2), "device");
        shape?.Invoke(job);
        job.Settle(TranscriptionResultCache.Serialize(result), Now.AddMinutes(-1));
        w.H.Db.TranscriptionJobs.Add(job);
        w.H.Db.SaveChanges();
    }

    private static TranscriptionResultDto Sheet(int tempo = 92, bool parts = false)
    {
        var notes = Enumerable.Range(0, 3).Select(b => new NoteEventDto(67 + b, b, 1, 1, "d", "", 0.9)).ToList();
        var result = new TranscriptionResultDto("G major", 0.9, tempo, "3/4", "<score/>", "", notes, ["Doh is G  3/4", "| d :- :m |"], 0.85);
        if (!parts)
            return result;
        var part = new PartDto(notes, ["| d :- :m |"]);
        return result with
        {
            Parts = new Dictionary<string, PartDto> { ["soprano"] = part, ["alto"] = part, ["tenor"] = part, ["bass"] = part },
            PartsSource = "written",
        };
    }

    private static async Task<User> ProAsync(WhatsAppWorld w)
    {
        var services = new ServiceCollection();
        services.AddSingleton(w.H.Db);
        services.AddSingleton<IDateTimeProvider>(w.H.Clock);
        if (!await w.H.Db.Plans.AnyAsync())
            await new BillingSeeder(services.BuildServiceProvider(), NullLogger<BillingSeeder>.Instance).StartAsync(default);
        var user = w.Account("pro" + Guid.NewGuid().ToString("N")[..6] + "@example.com");
        var monthly = w.H.Db.Plans.Single(p => p.Code == "pro_monthly_ngn");
        w.H.Db.Subscriptions.Add(Subscription.Start(user.Id, monthly.Id, PaymentProvider.Paystack, Now.AddDays(-10), Now.AddDays(20), null, Now.AddDays(-10)));
        await w.H.Db.SaveChangesAsync();
        return user;
    }

    private static User ChoirSinger(WhatsAppWorld w)
    {
        var director = w.Account("director@example.com");
        var singer = w.Account();
        var choir = Choir.Start(director.Id, "St Mary's", "ABCDEFGH", Guid.NewGuid(), 25, PaymentProvider.Paystack,
            Now.AddDays(-5), Now.AddDays(25), Now.AddDays(-5));
        w.H.Db.Choirs.Add(choir);
        w.H.Db.ChoirMembers.Add(ChoirMember.Create(choir.Id, singer.Id, Now.AddDays(-4)));
        w.H.Db.SaveChanges();
        return singer;
    }
}
