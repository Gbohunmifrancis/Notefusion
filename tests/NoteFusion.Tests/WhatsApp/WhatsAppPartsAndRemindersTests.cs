using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Carols;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Practice;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Infrastructure.Billing;
using NoteFusion.Shared.Results;

namespace NoteFusion.Tests.WhatsApp;

/// <summary>
/// Stages 4 and 5 of WhatsApp: a carol's part track asked for by voice and name (rendered by the worker, sent as a voice
/// note, by the carol pack's own access rule and a day's cap), the ready template once the window has closed, and the
/// practice reminders a linked contact asks for (the hour, once a local day, never in the quiet hours, never after STOP).
/// </summary>
public class WhatsAppPartsAndRemindersTests
{
    private static readonly DateTime Now = WhatsAppWorld.Now;

    // ---------------------------------------------------------------- the router

    [Theory]
    [InlineData("alto silent night", "alto", "silent night")]
    [InlineData("Soprano part for O Holy Night", "soprano", "o holy night")]
    [InlineData("bass, joy to the world", "bass", "joy to the world")]
    [InlineData("all parts silent night", "all", "silent night")]
    [InlineData("All four parts: Silent Night", "all", "silent night")]
    [InlineData("tenor track hark the herald", "tenor", "hark the herald")]
    [InlineData("silent night tenor", "tenor", "silent night")]
    [InlineData("Altos - away in a manger please", "alto", "away in a manger")]
    public void A_voice_and_a_carols_name_ask_for_a_part_track(string text, string voice, string query)
    {
        var intent = WhatsAppRouter.Route(Message(text), optedOut: false);
        Assert.Equal((WhatsAppIntentKind.PartTrack, voice, query), (intent.Kind, intent.Voice, intent.Query));
    }

    [Theory]
    [InlineData("All hail the power of Jesus' name")]
    [InlineData("Amazing Grace")]
    [InlineData("tenor")]
    [InlineData("all parts")]
    public void Words_without_a_voice_and_a_name_stay_what_they_were(string text)
        => Assert.NotEqual(WhatsAppIntentKind.PartTrack, WhatsAppRouter.Route(Message(text), optedOut: false).Kind);

    [Theory]
    [InlineData("remind me", WhatsAppIntentKind.RemindersOn)]
    [InlineData("Reminders on!", WhatsAppIntentKind.RemindersOn)]
    [InlineData("reminders off", WhatsAppIntentKind.RemindersOff)]
    [InlineData("stop reminders", WhatsAppIntentKind.RemindersOff)]
    [InlineData("stop", WhatsAppIntentKind.Stop)]
    public void Reminders_are_asked_for_and_stopped_in_words(string text, WhatsAppIntentKind kind)
        => Assert.Equal(kind, WhatsAppRouter.Route(Message(text), optedOut: false).Kind);

    [Theory]
    [InlineData("silent night", "silent-night")]
    [InlineData("o holy night", "o-holy-night")]
    [InlineData("hark the herald", "hark-the-herald-angels-sing")]
    [InlineData("joy to the world", "joy-to-the-world")]
    [InlineData("o come all ye faithful", "o-come-all-ye-faithful")]
    [InlineData("away in a manger", "away-in-a-manger")]
    public void A_carol_is_found_by_its_titles_words(string query, string slug)
        => Assert.Equal(slug, WhatsAppCarols.Find(query)?.Slug);

    [Fact]
    public void A_name_that_is_no_carol_finds_none()
        => Assert.Null(WhatsAppCarols.Find("bicycle tuesday elephant"));

    [Fact]
    public void The_tracks_levels_are_the_webs()
    {
        Assert.Equal(new Dictionary<string, double> { ["soprano"] = 0.3, ["alto"] = 1.0, ["tenor"] = 0.3, ["bass"] = 0.3 }, WhatsAppCarols.Gains("alto"));
        Assert.All(WhatsAppCarols.Gains(WhatsAppRouter.AllVoices).Values, g => Assert.Equal(0.8, g));
    }

    // ---------------------------------------------------------------- part tracks

    [Fact]
    public async Task Silent_night_goes_to_an_unlinked_contact_as_a_voice_note_and_a_line()
    {
        using var w = new WhatsAppWorld();
        w.Contact();
        await w.IngestAsync(Payloads.Text("wamid.T1", "alto silent night"));

        await w.ProcessAsync();

        var render = Assert.Single(w.Worker.Renders);
        var carol = CarolCatalogue.Load().Find("silent-night")!;
        Assert.Equal((carol.Tempo, carol.Time, true, 1.0), (render.Tempo, render.TimeSignature, render.CountIn, render.Speed));
        Assert.Equal(1.0, render.Gains["alto"]);
        Assert.Equal(0.3, render.Gains["bass"]);
        Assert.Equal(4, render.Parts.Count);

        var audio = Assert.Single(w.Client.Audios);
        Assert.Equal(("audio/ogg", true), (audio.MimeType, audio.Voice));
        var note = Assert.Single(w.Client.Texts).Body;
        Assert.StartsWith("*Alto loud · Silent Night* · Doh is ", note);
        Assert.Contains("Your part is loud with the others soft beside it, after a bar of clicks.", note);
        Assert.Contains(("wamid.T1", true), w.Client.Read);
        Assert.Equal(WhatsAppMessageStatus.Replied, (await Row(w, "wamid.T1")).Status);
        Assert.True(await w.H.Db.WhatsAppMessages.AnyAsync(m => m.Type == ProcessWhatsAppInboxCommandHandler.PartTrackKind));
    }

    [Fact]
    public async Task A_paid_carol_is_refused_to_an_unlinked_contact_with_the_pack_and_a_link()
    {
        using var w = new WhatsAppWorld();
        w.Contact();
        await w.IngestAsync(Payloads.Text("wamid.T2", "soprano o holy night"));

        await w.ProcessAsync();

        Assert.Empty(w.Worker.Renders);
        Assert.Empty(w.Client.Audios);
        var text = Assert.Single(w.Client.Texts).Body;
        Assert.Contains("https://notefusion.studio/app?view=carols", text);
        Assert.Contains("https://notefusion.studio/app?wa=", text);
        Assert.Equal((WhatsAppMessageStatus.Failed, "CAROL_PACK_REQUIRED"), ((await Row(w, "wamid.T2")).Status, (await Row(w, "wamid.T2")).Error));
    }

    [Fact]
    public async Task A_linked_free_account_without_the_pack_is_offered_it_without_a_link()
    {
        using var w = new WhatsAppWorld();
        var user = w.Account();
        w.Contact(linkedTo: user.Id);
        await w.IngestAsync(Payloads.Text("wamid.T3", "bass o holy night"));

        await w.ProcessAsync();

        Assert.Empty(w.Worker.Renders);
        var text = Assert.Single(w.Client.Texts).Body;
        Assert.Contains("app?view=carols", text);
        Assert.DoesNotContain("app?wa=", text);
    }

    [Fact]
    public async Task A_linked_pro_contact_gets_any_carols_track()
    {
        using var w = new WhatsAppWorld();
        var user = await ProAsync(w);
        w.Contact(linkedTo: user.Id);
        await w.IngestAsync(Payloads.Text("wamid.T4", "all parts o holy night"));

        await w.ProcessAsync();

        var render = Assert.Single(w.Worker.Renders);
        Assert.All(render.Gains.Values, g => Assert.Equal(0.8, g));
        Assert.Single(w.Client.Audios);
        Assert.StartsWith("*All four parts · O Holy Night*", Assert.Single(w.Client.Texts).Body);
    }

    [Fact]
    public async Task An_mp3_track_goes_as_an_audio_file_and_a_failed_render_is_said()
    {
        using var w = new WhatsAppWorld();
        w.Contact();
        w.Worker.Rendered = new RenderedAudio([0xFF, 0xFB], "audio/mpeg");
        await w.IngestAsync(Payloads.Text("wamid.T5", "tenor silent night"));
        await w.ProcessAsync();
        Assert.False(Assert.Single(w.Client.Audios).Voice);

        w.Worker.Rendered = TranscriptionErrors.ServiceUnavailable;
        await w.IngestAsync(Payloads.Text("wamid.T6", "tenor silent night"));
        await w.ProcessAsync();
        Assert.Equal(WhatsAppReplies.PartTrackFailed, w.Client.Texts[^1].Body);
        Assert.Equal(WhatsAppMessageStatus.Failed, (await Row(w, "wamid.T6")).Status);
    }

    [Fact]
    public async Task An_unknown_carol_names_some_and_the_whole_list()
    {
        using var w = new WhatsAppWorld();
        w.Contact();
        await w.IngestAsync(Payloads.Text("wamid.T7", "alto bicycle tuesday"));

        await w.ProcessAsync();

        var text = Assert.Single(w.Client.Texts).Body;
        Assert.Contains("*Silent Night*", text);
        Assert.Contains("https://notefusion.studio/app?view=carols", text);
        Assert.Empty(w.Worker.Renders);
    }

    [Fact]
    public async Task At_most_the_days_tracks_go_to_one_contact()
    {
        using var w = new WhatsAppWorld();
        w.Settings = new WhatsAppSettings
        {
            Enabled = true, PhoneNumberId = "100000000000001", AccessToken = "t", AppSecret = "s", VerifyToken = "v",
            PartTracksPerContactPerDay = 2,
        };
        w.Contact();
        for (var i = 0; i < 3; i++)
            await w.IngestAsync(Payloads.Text($"wamid.D{i}", "alto silent night"));

        await w.ProcessAsync();

        Assert.Equal(2, w.Worker.Renders.Count);
        Assert.Equal(WhatsAppReplies.PartTracksDayUsed, w.Client.Texts[^1].Body);
        Assert.Equal("PART_TRACKS_DAY_USED", (await Row(w, "wamid.D2")).Error);
    }

    // ---------------------------------------------------------------- the ready template

    [Fact]
    public async Task A_sheet_ready_after_the_window_closed_goes_once_as_the_template()
    {
        using var w = new WhatsAppWorld();
        w.Settings = Templates();
        var user = w.Account();
        var contact = w.Contact(linkedTo: user.Id, lastSeen: Now.AddHours(-25));
        var row = Waiting(w, contact, "job-11");
        var job = TranscriptionJob.Record("job-11", user.Id, Now.AddMinutes(-2), "device");
        job.Settle(TranscriptionResultCache.Serialize(Result()), Now.AddMinutes(-1));
        w.H.Db.TranscriptionJobs.Add(job);
        await w.H.Db.SaveChangesAsync();

        await w.FollowAsync();
        await w.FollowAsync();

        var sent = Assert.Single(w.Client.Templates);
        Assert.Equal(("transcription_ready", "en", "app?job=job-11"), (sent.Name, sent.Language, sent.UrlSuffix));
        Assert.Equal(["Way Maker — Sinach"], sent.Params);
        Assert.Empty(w.Client.Texts);
        Assert.Equal(WhatsAppMessageStatus.Replied, row.Status);
        Assert.True(await w.H.Db.WhatsAppMessages.AnyAsync(m => m.Type == FollowWhatsAppJobsCommandHandler.ReadyTemplateKind));
    }

    [Fact]
    public async Task No_template_is_sent_without_one_set_or_after_stop()
    {
        using var w = new WhatsAppWorld();
        var user = w.Account();
        var contact = w.Contact(linkedTo: user.Id, lastSeen: Now.AddHours(-25));
        var row = Waiting(w, contact, "job-12");
        var job = TranscriptionJob.Record("job-12", user.Id, Now.AddMinutes(-2), "device");
        job.Settle(TranscriptionResultCache.Serialize(Result()), Now.AddMinutes(-1));
        w.H.Db.TranscriptionJobs.Add(job);
        await w.H.Db.SaveChangesAsync();

        await w.FollowAsync();
        Assert.Equal((WhatsAppMessageStatus.Skipped, "window closed"), (row.Status, row.Error));

        using var w2 = new WhatsAppWorld();
        w2.Settings = Templates();
        var user2 = w2.Account();
        var stopped = w2.Contact(linkedTo: user2.Id, lastSeen: Now.AddHours(-25));
        stopped.OptOut(Now.AddHours(-24));
        var row2 = Waiting(w2, stopped, "job-13");
        var job2 = TranscriptionJob.Record("job-13", user2.Id, Now.AddMinutes(-2), "device");
        job2.Settle(TranscriptionResultCache.Serialize(Result()), Now.AddMinutes(-1));
        w2.H.Db.TranscriptionJobs.Add(job2);
        await w2.H.Db.SaveChangesAsync();
        await w2.FollowAsync();
        Assert.Empty(w2.Client.Templates);
        Assert.Equal((WhatsAppMessageStatus.Skipped, "opted out"), (row2.Status, row2.Error));
    }

    // ---------------------------------------------------------------- reminders

    [Fact]
    public async Task Remind_me_is_for_a_linked_contact_and_off_stops_them()
    {
        using var w = new WhatsAppWorld();
        await w.IngestAsync(Payloads.Text("wamid.R1", "remind me"));
        await w.ProcessAsync();
        Assert.False((await w.H.Db.WhatsAppContacts.SingleAsync()).WantsReminders);
        Assert.Contains(w.Client.Texts, t => t.Body.StartsWith(WhatsAppReplies.RemindersNeedAccount, StringComparison.Ordinal));

        var user = w.Account();
        var contact = await w.H.Db.WhatsAppContacts.SingleAsync();
        contact.Link(user.Id, Now);
        await w.H.Db.SaveChangesAsync();
        await w.IngestAsync(Payloads.Text("wamid.R2", "remind me"));
        await w.ProcessAsync();
        Assert.True(contact.WantsReminders);
        Assert.Equal(WhatsAppReplies.RemindersOn(19), w.Client.Texts[^1].Body);

        await w.IngestAsync(Payloads.Text("wamid.R3", "reminders off"));
        await w.ProcessAsync();
        Assert.False(contact.WantsReminders);
        Assert.Equal(WhatsAppReplies.RemindersOff, w.Client.Texts[^1].Body);
    }

    [Theory]
    // Lagos (UTC+1): 18:05 UTC is 19:05 there, the default hour.
    [InlineData(18, 5, false, false, true)]
    [InlineData(17, 5, false, false, false)]   // 18:05: before the hour
    [InlineData(19, 5, false, false, false)]   // 20:05: past it
    [InlineData(18, 5, true, false, false)]    // practised today
    [InlineData(18, 5, false, true, false)]    // reminded today already
    public void The_reminder_is_due_at_the_hour_on_an_unpractised_day_once(int utcHour, int minute, bool practised, bool sent, bool due)
    {
        var localNow = new DateTime(2026, 11, 20, utcHour + 1, minute, 0);
        Assert.Equal(due, WhatsAppReminderRules.Due(localNow, null, practised, sent));
    }

    [Fact]
    public void Never_in_the_quiet_hours_whatever_the_hour_says()
    {
        // An hour stored out of range is held to 8–21, so 22:00 or 07:00 can never be due.
        Assert.False(WhatsAppReminderRules.Due(new DateTime(2026, 11, 20, 22, 10, 0), 23, false, false));
        Assert.False(WhatsAppReminderRules.Due(new DateTime(2026, 11, 20, 7, 10, 0), 5, false, false));
        Assert.True(WhatsAppReminderRules.Due(new DateTime(2026, 11, 20, 8, 10, 0), 5, false, false));
    }

    [Fact]
    public void Only_a_linked_contact_that_asked_and_did_not_stop_is_reminded()
    {
        var contact = WhatsAppContact.Create("US.2", Now);
        Assert.False(WhatsAppReminderRules.Wanted(contact));
        contact.RemindersOn(Now);
        Assert.False(WhatsAppReminderRules.Wanted(contact)); // not linked
        contact.Link(Guid.NewGuid(), Now);
        Assert.True(WhatsAppReminderRules.Wanted(contact));
        contact.OptOut(Now);
        Assert.False(WhatsAppReminderRules.Wanted(contact));
        contact.OptIn();
        contact.Unlink();
        Assert.False(contact.WantsReminders); // unlinking stops them
    }

    [Fact]
    public async Task A_due_reminder_goes_once_a_day_in_dohs_words_inside_the_window()
    {
        using var w = new WhatsAppWorld();
        var user = w.Account();
        var contact = w.Contact(linkedTo: user.Id, lastSeen: Now);
        contact.RemindersOn(Now);
        await w.H.Db.SaveChangesAsync();
        w.H.Clock.UtcNow = new DateTime(2026, 11, 20, 18, 5, 0, DateTimeKind.Utc);

        Assert.Equal(1, await w.RemindAsync());
        w.H.Clock.UtcNow = w.H.Clock.UtcNow.AddMinutes(10);
        Assert.Equal(0, await w.RemindAsync());

        var text = Assert.Single(w.Client.Texts).Body;
        Assert.Contains("https://notefusion.studio/app?view=practice", text);
        Assert.Empty(w.Client.Templates);
    }

    [Fact]
    public async Task A_due_reminder_names_the_singers_part_and_its_piece()
    {
        using var w = new WhatsAppWorld();
        var user = w.Account();
        var sheet = new Transcription(user.Id, "Amazing Grace", new MusicalKey(0, KeyMode.Major), 92, "3/4", "<score/>", [], 0.9);
        w.H.Db.Transcriptions.Add(sheet);
        await w.H.Db.SaveChangesAsync();
        // The part line is the last of the four Ordinary variants, so the day is picked so the rotation lands on it.
        var day = new DateOnly(2026, 11, 20);
        while ((day.DayNumber + user.Id.ToByteArray()[0]) % 4 != 3)
            day = day.AddDays(1);
        var yesterday = day.AddDays(-1);
        w.H.Db.PracticeSessions.Add(PracticeSession.Record(user.Id, PracticeKind.Part, 85, 4, 0, 0, 0, 10,
            new DateTime(yesterday.Year, yesterday.Month, yesterday.Day, 18, 0, 0, DateTimeKind.Utc), yesterday,
            transcriptionId: sheet.Id, part: "A"));
        await w.H.Db.SaveChangesAsync();
        var at = new DateTime(day.Year, day.Month, day.Day, 18, 5, 0, DateTimeKind.Utc);
        var contact = w.Contact(linkedTo: user.Id, lastSeen: at);
        contact.RemindersOn(at);
        await w.H.Db.SaveChangesAsync();
        w.H.Clock.UtcNow = at;

        Assert.Equal(1, await w.RemindAsync());

        var text = Assert.Single(w.Client.Texts).Body;
        Assert.Contains("alto", text);
        Assert.Contains("Amazing Grace", text);
        Assert.Contains("https://notefusion.studio/app?view=practice", text);
    }

    [Fact]
    public async Task Outside_the_window_the_reminder_is_the_template_with_the_name_and_streak_or_nothing()
    {
        using var w = new WhatsAppWorld();
        var user = w.Account();
        var contact = w.Contact(linkedTo: user.Id, lastSeen: Now.AddDays(-3));
        contact.RemindersOn(Now.AddDays(-3));
        // Practised the two days before: a streak of 2.
        w.H.Db.PracticeSessions.Add(PracticeSession.Record(user.Id, PracticeKind.Drill, 85, 4, 0, 0, 0, 10, Now.AddDays(-1), new DateOnly(2026, 11, 19)));
        w.H.Db.PracticeSessions.Add(PracticeSession.Record(user.Id, PracticeKind.Drill, 85, 4, 0, 0, 0, 10, Now.AddDays(-2), new DateOnly(2026, 11, 18)));
        await w.H.Db.SaveChangesAsync();
        w.H.Clock.UtcNow = new DateTime(2026, 11, 20, 18, 5, 0, DateTimeKind.Utc);

        Assert.Equal(0, await w.RemindAsync()); // no template set: nothing may go
        Assert.Empty(w.Client.Templates);

        w.Settings = Templates();
        Assert.Equal(1, await w.RemindAsync());
        var sent = Assert.Single(w.Client.Templates);
        Assert.Equal(("practice_reminder", null), (sent.Name, sent.UrlSuffix));
        Assert.Equal(["Ada", "2"], sent.Params);
        Assert.Empty(w.Client.Texts);
    }

    [Fact]
    public async Task No_reminder_after_stop_or_on_a_practised_day()
    {
        using var w = new WhatsAppWorld();
        var user = w.Account();
        var contact = w.Contact(linkedTo: user.Id, lastSeen: Now);
        contact.RemindersOn(Now);
        contact.OptOut(Now);
        await w.H.Db.SaveChangesAsync();
        w.H.Clock.UtcNow = new DateTime(2026, 11, 20, 18, 5, 0, DateTimeKind.Utc);
        Assert.Equal(0, await w.RemindAsync());

        contact.OptIn();
        w.H.Db.PracticeSessions.Add(PracticeSession.Record(user.Id, PracticeKind.Drill, 85, 4, 0, 0, 0, 10, Now, new DateOnly(2026, 11, 20)));
        await w.H.Db.SaveChangesAsync();
        Assert.Equal(0, await w.RemindAsync());
        Assert.Empty(w.Client.Texts);
    }

    // ---------------------------------------------------------------- the console's page

    [Fact]
    public async Task The_consoles_page_counts_kinds_and_masks_numbers_and_never_holds_words()
    {
        using var w = new WhatsAppWorld();
        await w.IngestAsync(Payloads.Text("wamid.A1", "alto silent night"));
        await w.IngestAsync(Payloads.Text("wamid.A2", "Amazing Grace"));
        await w.IngestAsync(Payloads.Voice("wamid.A3"));
        await w.ProcessAsync();

        var page = (await new GetWhatsAppAnalyticsQueryHandler(w.H.Db, w.H.Clock, w.Settings)
            .Handle(new GetWhatsAppAnalyticsQuery(), default)).Value;

        Assert.True(page.Ready);
        Assert.Equal((1, 0, 0, 0), (page.Totals.Contacts, page.Totals.Linked, page.Totals.OptedOut, page.Totals.RemindersOn));
        Assert.Equal(GetWhatsAppAnalyticsQueryHandler.Days, page.Days.Count);
        Assert.Equal(3, page.Days[^1].In);
        Assert.Equal((1, 1, 1), (page.PartTracksSent, page.HymnLookups, page.Jobs.Started));
        var conversation = Assert.Single(page.Recent);
        Assert.Equal(("+155 •••• 1111", false), (conversation.Number, conversation.Linked));
        var json = System.Text.Json.JsonSerializer.Serialize(page);
        Assert.DoesNotContain("silent night", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Amazing", json);
        Assert.DoesNotContain(WhatsAppWorld.Phone, json);
        Assert.DoesNotContain("test-access-token", json);
    }

    // ---------------------------------------------------------------- fixtures

    private static WhatsAppSettings Templates() => new()
    {
        Enabled = true, PhoneNumberId = "100000000000001", AccessToken = "t", AppSecret = "s", VerifyToken = "v",
        ReadyTemplate = "transcription_ready", ReminderTemplate = "practice_reminder",
    };

    private static WhatsAppMessage Message(string text)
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

    private static TranscriptionResultDto Result()
        => new("G major", 0.9, 92, "3/4", "<score/>", "",
            [new NoteEventDto(67, 0, 2, 1, "d", "", 0.9)],
            ["Doh is G  3/4", "| d :- :m |"], 0.85,
            Source: new SourceDto("youtube", "https://youtu.be/x", "Way Maker", "Sinach", null));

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
}
