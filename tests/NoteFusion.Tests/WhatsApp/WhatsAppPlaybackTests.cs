using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Billing;

namespace NoteFusion.Tests.WhatsApp;

/// <summary>
/// The sheet's tune as a WhatsApp voice note: after a ready sheet when its owner may hear it played (the app's
/// <c>proFeatures</c> rule: Pro, a choir seat, the trial's, a bought or a rewarded job; a website-style preview), one line
/// about Pro when not (the week's free sheet); and "play", "slow" or a voice's name about the last sheet, by the same rules,
/// a day's cap per number and per account, never past fifteen minutes, a failed render never taking back the sheet.
/// </summary>
public class WhatsAppPlaybackTests
{
    private static readonly DateTime Now = WhatsAppWorld.Now;
    private const string Site = "https://notefusion.studio";

    // ---------------------------------------------------------------- the words

    [Theory]
    [InlineData("play", null, false)]
    [InlineData("Play", null, false)]
    [InlineData("PLAY!", null, false)]
    [InlineData("slow", null, true)]
    [InlineData("Slow.", null, true)]
    [InlineData("tune", "tune", false)]
    [InlineData("Soprano", "soprano", false)]
    [InlineData("alto", "alto", false)]
    [InlineData("tenor", "tenor", false)]
    [InlineData("bass", "bass", false)]
    public void Only_the_exact_words_ask_for_a_playback(string text, string? voice, bool slow)
    {
        var intent = WhatsAppRouter.Route(Text(text), optedOut: false);
        Assert.Equal((WhatsAppIntentKind.Playback, voice, slow), (intent.Kind, intent.Voice, intent.Slow));
    }

    [Theory]
    [InlineData("play amazing grace")]
    [InlineData("slow down")]
    [InlineData("can you play guitar?")]
    [InlineData("double bass")]
    [InlineData("my part")]
    [InlineData("alto tenor")]
    [InlineData("violin cello")]
    public void Other_words_stay_what_they_were(string text)
        => Assert.NotEqual(WhatsAppIntentKind.Playback, WhatsAppRouter.Route(Text(text), optedOut: false).Kind);

    [Theory]
    [InlineData("please play it", null, false, null)]
    [InlineData("slowly", null, true, null)]
    [InlineData("altos", "alto", false, null)]
    [InlineData("the tune", WhatsAppPlaybackRules.TuneVoice, false, null)]
    [InlineData("violin", null, false, WhatsAppInstruments.Violin)]
    [InlineData("on violin", null, false, WhatsAppInstruments.Violin)]
    [InlineData("Play on sax!", null, false, WhatsAppInstruments.Sax)]
    [InlineData("sax slow", null, true, WhatsAppInstruments.Sax)]
    [InlineData("cello alto", "alto", false, WhatsAppInstruments.Cello)]
    [InlineData("bass on guitar", "bass", false, WhatsAppInstruments.Guitar)]
    [InlineData("play it on the saxophone please", null, false, WhatsAppInstruments.Sax)]
    [InlineData("hear the tenor part on the trumpet slower", "tenor", true, WhatsAppInstruments.Trumpet)]
    [InlineData("orchestra", null, false, WhatsAppInstruments.Orchestra)]
    [InlineData("piano", null, false, WhatsAppInstruments.Piano)]
    public void A_playback_in_a_few_words_names_its_part_speed_and_instrument(string text, string? voice, bool slow, string? instrument)
    {
        var intent = WhatsAppRouter.Route(Text(text), optedOut: false);
        Assert.Equal((WhatsAppIntentKind.Playback, voice, slow, instrument), (intent.Kind, intent.Voice, intent.Slow, intent.Instrument));
    }

    [Theory]
    [InlineData("alto silent night on violin", "alto", "silent night", WhatsAppInstruments.Violin)]
    [InlineData("tenor o holy night with the cello", "tenor", "o holy night", WhatsAppInstruments.Cello)]
    [InlineData("all parts joy to the world on sax", WhatsAppRouter.AllVoices, "joy to the world", WhatsAppInstruments.Sax)]
    [InlineData("alto silent night", "alto", "silent night", null)]
    public void A_part_track_may_name_an_instrument(string text, string voice, string query, string? instrument)
    {
        var intent = WhatsAppRouter.Route(Text(text), optedOut: false);
        Assert.Equal((WhatsAppIntentKind.PartTrack, voice, query, instrument), (intent.Kind, intent.Voice, intent.Query, intent.Instrument));
    }

    [Fact]
    public void A_voice_and_a_carol_is_still_a_part_track_and_stop_still_silences_play()
    {
        Assert.Equal(WhatsAppIntentKind.PartTrack, WhatsAppRouter.Route(Text("alto silent night"), optedOut: false).Kind);
        Assert.Equal(WhatsAppIntentKind.Ignore, WhatsAppRouter.Route(Text("play"), optedOut: true).Kind);
    }

    // ---------------------------------------------------------------- the rules

    [Fact]
    public void A_track_is_as_long_as_the_renderer_makes_it()
    {
        // 4/4 at 60: a bar of clicks from beat -4, the notes to beat 4, then the ring-out.
        var request = WhatsAppPlaybackRules.Request(Sheet(tempo: 60, beats: 4, meter: "4/4"), new WhatsAppPlaybackAsk())!;
        Assert.Equal(9.6, WhatsAppPlaybackRules.Seconds(request), 6);
        Assert.Equal(8 / 0.75 + 1.6, WhatsAppPlaybackRules.Seconds(request with { Speed = 0.75 }), 6);
        Assert.False(WhatsAppPlaybackRules.TooLong(request));

        // Twelve minutes of notes fit at full speed and not at 75%.
        var long12 = WhatsAppPlaybackRules.Request(Sheet(tempo: 60, beats: 720, meter: "4/4"), new WhatsAppPlaybackAsk())!;
        Assert.False(WhatsAppPlaybackRules.TooLong(long12));
        Assert.True(WhatsAppPlaybackRules.TooLong(WhatsAppPlaybackRules.Request(Sheet(tempo: 60, beats: 720, meter: "4/4"), new WhatsAppPlaybackAsk(Slow: true))!));
    }

    [Fact]
    public void The_tune_plays_alone_and_a_part_loud_with_the_others_soft()
    {
        var plain = WhatsAppPlaybackRules.Request(Sheet(), new WhatsAppPlaybackAsk())!;
        Assert.Equal(["melody"], plain.Parts.Keys);
        Assert.Equal(1.0, plain.Gains["melody"]);
        Assert.True(plain.CountIn);
        Assert.Equal(1, plain.Speed);

        var withParts = Sheet(parts: true);
        var alto = WhatsAppPlaybackRules.Request(withParts, new WhatsAppPlaybackAsk("alto"))!;
        Assert.Equal(["soprano", "alto", "tenor", "bass"], alto.Parts.Keys);
        Assert.Equal((1.0, 0.3, 0.3, 0.3), (alto.Gains["alto"], alto.Gains["soprano"], alto.Gains["tenor"], alto.Gains["bass"]));

        var tune = WhatsAppPlaybackRules.Request(withParts, new WhatsAppPlaybackAsk(WhatsAppPlaybackRules.TuneVoice))!;
        Assert.Equal(1.0, tune.Gains["soprano"]);
        Assert.Equal(0.3, tune.Gains["bass"]);

        Assert.True(WhatsAppPlaybackRules.WantsMissingPart(Sheet(), new WhatsAppPlaybackAsk("bass")));
        Assert.False(WhatsAppPlaybackRules.WantsMissingPart(Sheet(), new WhatsAppPlaybackAsk(WhatsAppPlaybackRules.TuneVoice)));
        Assert.Equal(["melody"], WhatsAppPlaybackRules.Request(Sheet(), new WhatsAppPlaybackAsk(WhatsAppPlaybackRules.TuneVoice))!.Parts.Keys);
    }

    [Fact]
    public void The_lines_say_what_it_is_without_a_long_dash()
    {
        Assert.Equal("▶ *Amazing Grace* · Doh is G · 3/4 · 92 BPM",
            WhatsAppReplies.PlaybackNote("Amazing Grace", "Doh is G · 3/4 · 92 BPM", null, slow: false));
        Assert.Equal("▶ *Amazing Grace* at 75% speed · Doh is G",
            WhatsAppReplies.PlaybackNote("Amazing Grace", "Doh is G", null, slow: true));
        Assert.Equal("▶ *Amazing Grace* · Alto loud · Doh is G",
            WhatsAppReplies.PlaybackNote("Amazing Grace", "Doh is G", "Alto", slow: false));
        Assert.Equal("▶ *Amazing Grace* on the violin at 75% speed · Alto loud · Doh is G",
            WhatsAppReplies.PlaybackNote("Amazing Grace", "Doh is G", "Alto", slow: true, WhatsAppInstruments.Violin));
        Assert.Equal("▶ *Amazing Grace* · Doh is G\nThe other instruments come with Pro, so here it is on the piano. 🎹 Pro: https://notefusion.studio/app?upgrade=1",
            WhatsAppReplies.PlaybackNote("Amazing Grace", "Doh is G", null, slow: false, proSite: Site));
        Assert.Equal("Hear it played with Pro: https://notefusion.studio/app?upgrade=1", WhatsAppReplies.PlaybackLocked(Site));
        foreach (var line in new[] { WhatsAppReplies.PlaybackNoSheet, WhatsAppReplies.PlaybackNoParts, WhatsAppReplies.PlaybacksDayUsed,
                     WhatsAppReplies.PlaybackFailed, WhatsAppReplies.PlaybackTooLong(Site + "/app") })
            Assert.DoesNotContain("—", line);
    }

    // ---------------------------------------------------------------- after a ready sheet: who may hear it

    public enum PlanKind { Pro, ChoirSeat, Trial, Bought, Rewarded, FreeWeek }

    [Theory]
    [InlineData(PlanKind.Pro, true)]
    [InlineData(PlanKind.ChoirSeat, true)]
    [InlineData(PlanKind.Trial, true)]
    [InlineData(PlanKind.Bought, true)]
    [InlineData(PlanKind.Rewarded, true)]
    [InlineData(PlanKind.FreeWeek, false)]
    public async Task A_ready_sheet_is_played_when_its_owner_may_hear_it(PlanKind plan, bool played)
    {
        using var w = new WhatsAppWorld();
        var user = plan switch
        {
            PlanKind.Pro => await ProAsync(w),
            PlanKind.ChoirSeat => ChoirSinger(w),
            _ => w.Account(),
        };
        var contact = w.Contact(linkedTo: user.Id);
        Waiting(w, contact, "job-1");
        Settle(w, user, "job-1", Sheet(), job =>
        {
            if (plan == PlanKind.Trial) job.StartTrial(null);
            if (plan == PlanKind.Rewarded) job.UnlockByReward(Now);
        }, paid: plan == PlanKind.Bought);

        await w.FollowAsync();

        Assert.StartsWith("🎵 *Your tune*", w.Client.Texts[0].Body);
        Assert.Single(w.Client.Documents); // the PDF went first whatever came after
        if (played)
        {
            Assert.Single(w.Client.Audios);
            var render = Assert.Single(w.Worker.Renders);
            Assert.Equal((92, "3/4", 1.0), (render.Tempo, render.TimeSignature, render.Speed));
            Assert.StartsWith("▶ *Your tune* · Doh is G · 3/4 · 92 BPM", w.Client.Texts[^1].Body);
        }
        else
        {
            Assert.Empty(w.Worker.Renders);
            Assert.Empty(w.Client.Audios);
            Assert.Equal(WhatsAppReplies.PlaybackLocked(Site), w.Client.Texts[^1].Body);
        }
    }

    [Fact]
    public async Task A_sheet_too_long_for_a_voice_note_points_to_the_app()
    {
        using var w = new WhatsAppWorld();
        var user = await ProAsync(w);
        var contact = w.Contact(linkedTo: user.Id);
        Waiting(w, contact, "job-2");
        Settle(w, user, "job-2", Sheet(tempo: 40, beats: 620));

        await w.FollowAsync();

        Assert.Empty(w.Worker.Renders);
        Assert.Equal(WhatsAppReplies.PlaybackTooLong(Site + "/app?job=job-2"), w.Client.Texts[^1].Body);
    }

    [Fact]
    public async Task A_failed_render_after_the_sheet_is_said_and_never_takes_the_sheet_back()
    {
        using var w = new WhatsAppWorld();
        var user = await ProAsync(w);
        var contact = w.Contact(linkedTo: user.Id);
        var row = Waiting(w, contact, "job-3");
        Settle(w, user, "job-3", Sheet());
        w.Worker.Rendered = TranscriptionErrors.ServiceUnavailable;

        var run = await w.FollowAsync();
        await w.FollowAsync();

        Assert.Equal(1, run.Replied);
        Assert.Equal(WhatsAppMessageStatus.Replied, row.Status);
        Assert.Single(w.Client.Documents); // sent once: the next run did not send the sheet again
        Assert.Equal(WhatsAppReplies.PlaybackFailed, w.Client.Texts[^1].Body);
        Assert.Single(w.Worker.Renders);
    }

    [Fact]
    public async Task Outside_the_window_or_after_stop_nothing_is_played()
    {
        using var w = new WhatsAppWorld();
        var user = await ProAsync(w);
        var late = w.Contact(linkedTo: user.Id, lastSeen: Now.AddHours(-25));
        Waiting(w, late, "job-4");
        Settle(w, user, "job-4", Sheet());
        var stopped = w.Contact(linkedTo: user.Id, bsuid: "US.2", phone: "15550002222");
        stopped.OptOut(Now.AddMinutes(-1));
        Waiting(w, stopped, "job-5");
        Settle(w, user, "job-5", Sheet());
        await w.H.Db.SaveChangesAsync();

        await w.FollowAsync();

        Assert.Empty(w.Worker.Renders);
        Assert.Empty(w.Client.Audios);
        Assert.Empty(w.Client.Texts);
    }

    // ---------------------------------------------------------------- "play", "slow", a part

    [Fact]
    public async Task Play_with_no_sheet_in_the_last_week_says_so()
    {
        using var w = new WhatsAppWorld();
        var user = await ProAsync(w);
        var contact = w.Contact(linkedTo: user.Id);
        var old = WhatsAppMessage.Inbound(contact.Id, "wamid.old", "audio", null, "m", "audio/ogg", null, true, Now.AddDays(-8));
        old.Begin(Now.AddDays(-8));
        old.WaitFor("job-old", false, Now.AddDays(-8));
        old.MarkReplied(Now.AddDays(-8));
        w.H.Db.WhatsAppMessages.Add(old);
        Settle(w, user, "job-old", Sheet());

        await w.IngestAsync(Payloads.Text("wamid.P1", "play"));
        await w.ProcessAsync();

        Assert.Equal(WhatsAppReplies.PlaybackNoSheet, w.Client.Texts[^1].Body);
        Assert.Empty(w.Worker.Renders);
        Assert.Equal(WhatsAppMessageStatus.Replied, (await Row(w, "wamid.P1")).Status);
    }

    [Fact]
    public async Task Play_slow_and_a_part_play_the_last_sheet()
    {
        using var w = new WhatsAppWorld();
        var user = await ProAsync(w);
        var contact = w.Contact(linkedTo: user.Id);
        Waiting(w, contact, "job-6");
        Settle(w, user, "job-6", Sheet(parts: true));
        await w.FollowAsync();
        Assert.Single(w.Worker.Renders); // the one after the sheet

        await w.IngestAsync(Payloads.Text("wamid.P2", "slow"));
        await w.ProcessAsync();
        Assert.Equal(0.75, w.Worker.Renders[^1].Speed);
        Assert.StartsWith("▶ *Your tune* at 75% speed", w.Client.Texts[^1].Body);

        await w.IngestAsync(Payloads.Text("wamid.P3", "Tenor"));
        await w.ProcessAsync();
        Assert.Equal(1.0, w.Worker.Renders[^1].Gains["tenor"]);
        Assert.Equal(0.3, w.Worker.Renders[^1].Gains["soprano"]);
        Assert.StartsWith("▶ *Your tune* · Tenor loud", w.Client.Texts[^1].Body);

        await w.IngestAsync(Payloads.Text("wamid.P4", "play"));
        await w.ProcessAsync();
        Assert.Equal(["melody"], w.Worker.Renders[^1].Parts.Keys);
        Assert.Equal(4, w.Client.Audios.Count);
        Assert.Equal(WhatsAppMessageStatus.Replied, (await Row(w, "wamid.P4")).Status);
    }

    [Fact]
    public async Task A_reply_to_a_sheet_message_plays_that_sheets_part_not_the_last()
    {
        using var w = new WhatsAppWorld();
        var user = await ProAsync(w);
        var contact = w.Contact(linkedTo: user.Id);
        Waiting(w, contact, "job-20");
        Settle(w, user, "job-20", Sheet(tempo: 60, beats: 3, parts: true));
        Waiting(w, contact, "job-21");
        Settle(w, user, "job-21", Sheet(tempo: 120, beats: 3, parts: true));
        await w.FollowAsync();
        // Two sheets went; the last is job-21 at 120. The reply quotes job-20's sheet message.
        var sheet20 = await w.H.Db.WhatsAppMessages
            .Where(m => m.Direction == WhatsAppDirection.Out && m.Type == WhatsAppPlayback.SheetKind && m.JobId == "job-20")
            .Select(m => m.WaMessageId!)
            .FirstAsync();
        var renders = w.Worker.Renders.Count;

        await w.IngestAsync(Payloads.TextReply("wamid.R20", "alto", sheet20));
        await w.ProcessAsync();

        Assert.Equal(renders + 1, w.Worker.Renders.Count);
        Assert.Equal(60, w.Worker.Renders[^1].Tempo);
        Assert.Equal(1.0, w.Worker.Renders[^1].Gains["alto"]);
        Assert.StartsWith("▶ *Your tune* · Alto loud", w.Client.Texts[^1].Body);

        // A reply to nothing we sent falls back to the last sheet.
        await w.IngestAsync(Payloads.TextReply("wamid.R21", "alto", "wamid.nope"));
        await w.ProcessAsync();
        Assert.Equal(120, w.Worker.Renders[^1].Tempo);
    }

    [Fact]
    public async Task A_part_of_a_sheet_without_parts_and_a_locked_sheet_are_said_in_a_line()
    {
        using var w = new WhatsAppWorld();
        var pro = await ProAsync(w);
        var contact = w.Contact(linkedTo: pro.Id);
        Waiting(w, contact, "job-7");
        Settle(w, pro, "job-7", Sheet());
        await w.FollowAsync();

        await w.IngestAsync(Payloads.Text("wamid.P5", "bass"));
        await w.ProcessAsync();
        Assert.Equal(WhatsAppReplies.PlaybackNoParts, w.Client.Texts[^1].Body);

        // The week's free sheet: "play" is the Pro line, as the app locks it.
        var free = w.Account("free@example.com");
        var other = w.Contact(linkedTo: free.Id, bsuid: "US.3", phone: "15550003333");
        Waiting(w, other, "job-8");
        Settle(w, free, "job-8", Sheet());
        await w.FollowAsync();
        var renders = w.Worker.Renders.Count;
        var row = WhatsAppMessage.Inbound(other.Id, "wamid.P6", "text", "play", null, null, null, false, Now);
        w.H.Db.WhatsAppMessages.Add(row);
        await w.H.Db.SaveChangesAsync();
        await w.ProcessAsync();
        Assert.Equal(renders, w.Worker.Renders.Count);
        Assert.Equal(WhatsAppReplies.PlaybackLocked(Site), w.Client.Texts[^1].Body);
    }

    [Fact]
    public async Task An_unlinked_numbers_preview_plays_as_the_websites_does()
    {
        using var w = new WhatsAppWorld();
        var contact = w.Contact();
        var row = WhatsAppMessage.Inbound(contact.Id, "wamid.prev", "audio", null, "m", "audio/ogg", null, true, Now.AddMinutes(-3));
        row.Begin(Now.AddMinutes(-3));
        row.WaitFor("job-9", true, Now.AddMinutes(-3));
        w.H.Db.WhatsAppMessages.Add(row);
        var preview = PreviewJob.Record("job-9", "upload", "device", null, Now.AddMinutes(-2));
        preview.Complete(true, null, Now.AddMinutes(-1));
        w.H.Db.PreviewJobs.Add(preview);
        await w.H.Db.SaveChangesAsync();
        w.Worker.Jobs["job-9"] = new TranscriptionJobDto("job-9", TranscriptionStatus.Done, 1, Sheet());
        await w.FollowAsync();

        await w.IngestAsync(Payloads.Text("wamid.P7", "slow"));
        await w.ProcessAsync();

        Assert.Equal(2, w.Worker.Renders.Count);
        Assert.Equal(0.75, w.Worker.Renders[^1].Speed);
    }

    [Fact]
    public async Task At_most_the_days_playbacks_a_number_and_an_account_its_numbers_together()
    {
        using var w = new WhatsAppWorld();
        w.Settings = new WhatsAppSettings
        {
            Enabled = true, PhoneNumberId = "100000000000001", AccessToken = "t", AppSecret = "s", VerifyToken = "v",
            PlaybacksPerDay = 2,
        };
        var user = await ProAsync(w);
        var contact = w.Contact(linkedTo: user.Id);
        Waiting(w, contact, "job-10");
        Settle(w, user, "job-10", Sheet());
        await w.FollowAsync(); // the first, after the sheet

        await w.IngestAsync(Payloads.Text("wamid.C1", "play"));
        await w.IngestAsync(Payloads.Text("wamid.C2", "play"));
        await w.ProcessAsync();

        Assert.Equal(2, w.Worker.Renders.Count);
        Assert.Equal(WhatsAppReplies.PlaybacksDayUsed, w.Client.Texts[^1].Body);
        Assert.Equal((WhatsAppMessageStatus.Failed, WhatsAppLimits.PlaybacksContactCode),
            ((await Row(w, "wamid.C2")).Status, (await Row(w, "wamid.C2")).Error));

        // A second number on the same account finds the account's day used; after a ready sheet that says nothing.
        var second = w.Contact(linkedTo: user.Id, bsuid: "US.4", phone: "15550004444");
        Waiting(w, second, "job-11");
        Settle(w, user, "job-11", Sheet());
        var texts = w.Client.Texts.Count;
        await w.FollowAsync();
        Assert.Equal(2, w.Worker.Renders.Count);
        Assert.Equal(texts + 1, w.Client.Texts.Count); // the sheet alone

        var row = WhatsAppMessage.Inbound(second.Id, "wamid.C3", "text", "play", null, null, null, false, Now);
        w.H.Db.WhatsAppMessages.Add(row);
        await w.H.Db.SaveChangesAsync();
        await w.ProcessAsync();
        Assert.Equal(WhatsAppLimits.PlaybacksAccountCode, row.Error);
    }

    [Fact]
    public async Task A_failed_render_to_play_is_said_and_fails_the_row()
    {
        using var w = new WhatsAppWorld();
        var user = await ProAsync(w);
        var contact = w.Contact(linkedTo: user.Id);
        Waiting(w, contact, "job-12");
        Settle(w, user, "job-12", Sheet());
        await w.FollowAsync();
        w.Worker.Rendered = TranscriptionErrors.ServiceUnavailable;

        await w.IngestAsync(Payloads.Text("wamid.F1", "play"));
        await w.ProcessAsync();

        Assert.Equal(WhatsAppReplies.PlaybackFailed, w.Client.Texts[^1].Body);
        Assert.Equal(WhatsAppMessageStatus.Failed, (await Row(w, "wamid.F1")).Status);
    }

    [Fact]
    public async Task The_consoles_page_counts_playbacks()
    {
        using var w = new WhatsAppWorld();
        var pro = await ProAsync(w);
        var contact = w.Contact(linkedTo: pro.Id);
        Waiting(w, contact, "job-13");
        Settle(w, pro, "job-13", Sheet());
        var free = w.Account("free@example.com");
        var other = w.Contact(linkedTo: free.Id, bsuid: "US.5", phone: "15550005555");
        Waiting(w, other, "job-14");
        Settle(w, free, "job-14", Sheet());
        await w.FollowAsync();

        var page = await new GetWhatsAppAnalyticsQueryHandler(w.H.Db, w.H.Clock, w.Settings).Handle(new GetWhatsAppAnalyticsQuery(), default);

        Assert.Equal(new WhatsAppPlaybacksDto(1, 1, 0, 0, 0), page.Value.Playbacks);
    }

    // ---------------------------------------------------------------- fixtures

    private static WhatsAppMessage Text(string text)
        => WhatsAppMessage.Inbound(Guid.NewGuid(), "wamid.x", "text", text, null, null, null, false, Now);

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

    private static void Settle(WhatsAppWorld w, User user, string jobId, TranscriptionResultDto result,
        Action<TranscriptionJob>? shape = null, bool paid = false)
    {
        var job = TranscriptionJob.Record(jobId, user.Id, Now.AddMinutes(-2), "device", paidByCredit: paid);
        shape?.Invoke(job);
        job.Settle(TranscriptionResultCache.Serialize(result), Now.AddMinutes(-1));
        w.H.Db.TranscriptionJobs.Add(job);
        w.H.Db.SaveChanges();
    }

    /// <summary>A sheet in G, 3/4: <paramref name="beats"/> beats of one-beat notes, and the four parts when asked.</summary>
    private static TranscriptionResultDto Sheet(int tempo = 92, int beats = 3, bool parts = false, string meter = "3/4")
    {
        var notes = Enumerable.Range(0, beats).Select(b => new NoteEventDto(67 + b % 5, b, 1, 1, "d", "", 0.9)).ToList();
        var result = new TranscriptionResultDto("G major", 0.9, tempo, meter, "<score/>", "", notes,
            ["Doh is G  3/4", "| d :- :m |"], 0.85);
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
        await new BillingSeeder(services.BuildServiceProvider(), NullLogger<BillingSeeder>.Instance).StartAsync(default);
        var user = w.Account();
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
