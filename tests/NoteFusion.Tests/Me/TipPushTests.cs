using NoteFusion.Application.Admin.Advisor;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Me.Tips;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Solfa;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Me;

/// <summary>
/// Tips as notifications: which tip may be pushed and at what pace, the notification itself, and the run on seeded rows
/// (a good hour on the person's own clock, phones that take tips only, one a day and three a week, each tip once, the
/// "Tips for you" switch, nothing while the push service is refusing).
/// </summary>
public class TipPushTests
{
    // Wednesday 25 November 2026, midday UTC: 13:00 in Lagos.
    private static readonly DateTime Now = new(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc);

    private static TipFacts Facts(
        bool pro = false, bool sent = true, bool finished = true, (string, string?)? failed = null, (Guid, string)? waiting = null,
        int kept = 0, bool parts = false, bool shared = false, bool practised = true, int free = 0, bool thisWeek = true, string? chat = null)
        => new(Now, pro, sent, finished, failed, waiting, kept, parts, shared, practised, 0, free, thisWeek, sent ? Now.AddDays(-9) : null, chat);

    private static readonly (string, string, DateTime)[] None = [];

    [Fact]
    public void A_failed_take_is_never_pushed_and_a_first_take_or_a_waiting_sheet_only_to_someone_who_came_up_for_it()
    {
        var sheet = Guid.NewGuid();
        var facts = Facts(failed: ("job-1", null), waiting: (sheet, "Abide with Me"), practised: false);

        // Came up for the sheet: the failed take (it has its own notification) is passed over for it.
        Assert.Equal($"open:{sheet:N}", TipPushRules.Pick(facts, null, TipPush.Open, None, false)!.Key);
        // Came up for a habit: the sheet has not waited its day for them, so the habit it is.
        Assert.Equal("practise:2026-11", TipPushRules.Pick(facts, null, TipPush.Habit, None, false)!.Key);
        // A brand-new account is asked for its first take only when it came up for that (a day after signing up).
        var fresh = Facts(sent: false, finished: false);
        Assert.Equal("first", TipPushRules.Pick(fresh, null, TipPush.First, None, false)!.Key);
        Assert.Null(TipPushRules.Pick(fresh, null, TipPush.Habit, None, false));

        Assert.Null(TipPushRules.KindOf("failed:job-1"));
        Assert.Equal(TipPush.Habit, TipPushRules.KindOf("share:2026-11"));
        Assert.Equal(TipPush.Week, TipPushRules.KindOf("week:20261120"));
    }

    [Fact]
    public void Each_tip_goes_once_and_keeps_its_own_pace()
    {
        var facts = Facts(kept: 3, practised: false, free: 1, thisWeek: false);

        // The week's free one first; once told, the habit; a habit told five days ago, nothing more this fortnight.
        Assert.Equal("week:20261120", TipPushRules.Pick(facts, null, TipPush.Week, None, false)!.Key);
        (string, string, DateTime)[] told = [(TipPush.Week, "week:20261120", Now.AddDays(-1))];
        Assert.Equal("practise:2026-11", TipPushRules.Pick(facts, null, TipPush.Week, told, false)!.Key);
        (string, string, DateTime)[] both = [.. told, (TipPush.Habit, "practise:2026-11", Now.AddDays(-5))];
        Assert.Null(TipPushRules.Pick(facts, null, TipPush.Week, both, false));
        // A fortnight on, the next habit: sharing (practice was told, and never twice in its month).
        (string, string, DateTime)[] later = [.. told, (TipPush.Habit, "practise:2026-11", Now.AddDays(-15))];
        Assert.Equal("share:2026-11", TipPushRules.Pick(facts, null, TipPush.Week, later, false)!.Key);

        // Someone who already gets practice reminders is not also told to practise.
        Assert.Equal("share:2026-11", TipPushRules.Pick(Facts(kept: 3, practised: false), null, TipPush.Habit, None, getsPracticeReminders: true)!.Key);

        // A second sheet waiting within the week is not a second notification.
        var sheet = Guid.NewGuid();
        (string, string, DateTime)[] opened = [(TipPush.Open, "open:another", Now.AddDays(-3))];
        Assert.Null(TipPushRules.Pick(Facts(waiting: (sheet, "Tune")), null, TipPush.Open, opened, false));
    }

    [Fact]
    public void WhatsApp_is_pushed_once_only_to_someone_who_came_up_for_it_and_its_tap_opens_the_chat()
    {
        const string chat = "https://wa.me/2349157581398?text=hi";
        var facts = Facts(kept: 3, practised: false, chat: chat);

        Assert.Equal(TipPush.WhatsApp, TipPushRules.KindOf("whatsapp"));
        Assert.Equal("whatsapp", TipPushRules.Pick(facts, null, TipPush.WhatsApp, None, false)!.Key);
        // Came up for a habit (their phone may not open WhatsApp): the habit, never WhatsApp.
        Assert.Equal("practise:2026-11", TipPushRules.Pick(facts, null, TipPush.Habit, None, false)!.Key);
        // Told once: not again.
        (string, string, DateTime)[] told = [(TipPush.WhatsApp, "whatsapp", Now.AddDays(-60))];
        Assert.NotEqual("whatsapp", TipPushRules.Pick(facts, null, TipPush.WhatsApp, told, false)?.Key);

        var tip = UserTipRules.Candidates(facts).First(t => t.Key == "whatsapp");
        var push = TipPushRules.Message(tip, TipPush.WhatsApp, null, new DateTime(2026, 11, 25, 13, 0, 0));
        Assert.Equal(("Get your solfa on WhatsApp", "WhatsApp", chat), (push.Title, push.Data!["screen"], push.Data["url"]));
        Assert.Equal("tips", push.ChannelId);
    }

    [Fact]
    public async Task A_run_tells_WhatsApp_only_to_phones_that_open_it_and_never_to_a_linked_account()
    {
        using var h = new TestHarness(Now);
        // Seen yesterday, a sheet came out this week, a phone that opens WhatsApp: told.
        var ada = Seed(h, "ada", Now.AddDays(-20), whatsApp: true);
        ada.MarkSeen(Now.AddDays(-1));
        Job(h, ada, "job-ada", Now.AddDays(-2));
        // The same, on a phone whose code cannot open it: only a tip it can act on, never WhatsApp.
        var old = Seed(h, "old", Now.AddDays(-20));
        old.MarkSeen(Now.AddDays(-1));
        Job(h, old, "job-old", Now.AddDays(-2));
        // Linked already: not WhatsApp.
        var cal = Seed(h, "cal", Now.AddDays(-20), whatsApp: true);
        cal.MarkSeen(Now.AddDays(-1));
        Job(h, cal, "job-cal", Now.AddDays(-2));
        var contact = WhatsAppContact.Create("US.cal", Now.AddDays(-2));
        contact.Link(cal.Id, Now.AddDays(-2));
        h.Db.WhatsAppContacts.Add(contact);
        // Not seen for six weeks: not WhatsApp.
        var gone = Seed(h, "gone", Now.AddDays(-90), whatsApp: true);
        gone.MarkSeen(Now.AddDays(-42));
        Job(h, gone, "job-gone", Now.AddDays(-50));
        await h.Db.SaveChangesAsync();

        await Run(h).Handle(new SendTipPushesCommand(), default);

        var byToken = h.Push.DeviceSends.ToDictionary(s => s.Tokens.Single(), s => s.Message);
        Assert.Equal(("Get your solfa on WhatsApp", "WhatsApp"), (byToken["ExponentPushToken[ada]"].Title, byToken["ExponentPushToken[ada]"].Data!["screen"]));
        Assert.Equal(UserTipsTests.WhatsAppOn.ChatUrl, byToken["ExponentPushToken[ada]"].Data!["url"]);
        Assert.All(byToken.Where(kv => kv.Key != "ExponentPushToken[ada]"), kv => Assert.NotEqual("WhatsApp", kv.Value.Data!.GetValueOrDefault("screen")));
        Assert.Single(h.Db.TipPushes.Where(p => p.Kind == TipPush.WhatsApp));

        // WhatsApp not set up: nobody comes up for it.
        using var off = new TestHarness(Now);
        var dee = Seed(off, "dee", Now.AddDays(-20), whatsApp: true);
        dee.MarkSeen(Now.AddDays(-1));
        Job(off, dee, "job-dee", Now.AddDays(-2));
        await off.Db.SaveChangesAsync();
        await Run(off, whatsApp: new WhatsAppSettings()).Handle(new SendTipPushesCommand(), default);
        Assert.DoesNotContain(off.Push.DeviceSends, s => s.Message.Data!.GetValueOrDefault("screen") == "WhatsApp");
    }

    [Fact]
    public void The_notification_carries_the_tips_words_and_opens_where_its_action_goes()
    {
        var local = new DateTime(2026, 11, 25, 13, 0, 0);
        var sheet = Guid.NewGuid();
        var waiting = new UserTipDto($"open:{sheet:N}", "“Abide with Me” is waiting for you", "Open it.", "Open it", "sheet", sheet);

        var push = TipPushRules.Message(waiting, TipPush.Open, "job-7", local);
        Assert.Equal(("“Abide with Me” is waiting for you", "Open it.", "tips"), (push.Title, push.Body, push.ChannelId));
        Assert.Equal("job-7", push.Data!["jobId"]);
        Assert.False(push.Data.ContainsKey("screen"));
        Assert.Equal(4 * 3600, push.TimeToLiveSeconds);

        // A sheet with no job behind it opens the Library; the others their tab.
        Assert.Equal("Library", TipPushRules.Message(waiting, TipPush.Open, null, local).Data!["screen"]);
        UserTipDto To(string target) => new("k", "t", "b", "a", target);
        Assert.Equal("Practice", TipPushRules.Message(To("practice"), TipPush.Habit, null, local).Data!["screen"]);
        Assert.Equal("Library", TipPushRules.Message(To("library"), TipPush.Habit, null, local).Data!["screen"]);
        Assert.Equal("Record", TipPushRules.Message(To("record"), TipPush.Week, null, local).Data!["screen"]);
        // Sent at 19:45, it is not held past nine in the evening.
        Assert.Equal(75 * 60, TipPushRules.Message(To("record"), TipPush.Week, null, new DateTime(2026, 11, 25, 19, 45, 0)).TimeToLiveSeconds);

        Assert.False(TipPushRules.GoodHour(new DateTime(2026, 11, 25, 8, 59, 0)));
        Assert.True(TipPushRules.GoodHour(new DateTime(2026, 11, 25, 9, 0, 0)));
        Assert.True(TipPushRules.GoodHour(new DateTime(2026, 11, 25, 19, 59, 0)));
        Assert.False(TipPushRules.GoodHour(new DateTime(2026, 11, 25, 20, 0, 0)));
    }

    [Fact]
    public async Task A_run_sends_each_persons_tip_once_to_phones_that_take_tips_at_a_good_hour_of_their_own()
    {
        using var h = new TestHarness(Now);
        // Joined 30 hours ago and never sent anything: the first take.
        var ada = Seed(h, "ada", Now.AddHours(-30));
        // The same, but: tips off; a phone on older code; a phone where it is one in the morning.
        var off = Seed(h, "off", Now.AddHours(-30));
        off.SetTips(false);
        Seed(h, "old", Now.AddHours(-30), takesTips: false);
        Seed(h, "nz", Now.AddHours(-30), timeZone: "Pacific/Auckland");
        // Joined an hour ago: not yet.
        Seed(h, "new", Now.AddHours(-1));
        // A sheet filed 30 hours ago and never opened.
        var hal = Seed(h, "hal", Now.AddDays(-20));
        Job(h, hal, "job-hal", Now.AddHours(-30));
        var sheet = new Transcription(hal.Id, "Recording · Tue 06:10", KeyParser.Parse("C major").Value, 100, "4/4", "<x/>", [], 0.9, "job-hal");
        sheet.MarkSavedAutomatically();
        h.Db.Transcriptions.Add(sheet);
        h.Db.Entry(sheet).Property(t => t.CreatedAtUtc).CurrentValue = Now.AddHours(-30);
        // A free account that transcribed ten days ago and not since the week turned.
        var gus = Seed(h, "gus", Now.AddDays(-40));
        Job(h, gus, "job-gus", Now.AddDays(-10));
        await h.Db.SaveChangesAsync();

        var run = (await Run(h).Handle(new SendTipPushesCommand(), default)).Value;

        Assert.Equal(new TipPushRun(3, 3), run);
        var byToken = h.Push.DeviceSends.ToDictionary(s => s.Tokens.Single(), s => s.Message);
        Assert.Equal(["ExponentPushToken[ada]", "ExponentPushToken[gus]", "ExponentPushToken[hal]"], byToken.Keys.Order());
        Assert.Equal(("Hum the first line of a hymn you love", "Record"), (byToken["ExponentPushToken[ada]"].Title, byToken["ExponentPushToken[ada]"].Data!["screen"]));
        Assert.Equal("job-hal", byToken["ExponentPushToken[hal]"].Data!["jobId"]);
        Assert.Equal("This week's free transcription is ready", byToken["ExponentPushToken[gus]"].Title);
        Assert.All(byToken.Values, m => Assert.Equal("tips", m.ChannelId));
        Assert.Equal(3, h.Db.TipPushes.Count(p => p.SentAtUtc != null));

        // Fifteen minutes on: nobody is told twice, and nobody is told a second thing the same day.
        h.Clock.UtcNow = Now.AddMinutes(15);
        Assert.Equal(TipPushRun.Nothing, (await Run(h).Handle(new SendTipPushesCommand(), default)).Value);
        Assert.Equal(3, h.Push.DeviceSends.Count);

        // Off for everyone: a run does nothing at all.
        Assert.Equal(TipPushRun.Nothing, (await Run(h, new TipPushSettings { Enabled = false }).Handle(new SendTipPushesCommand(), default)).Value);
    }

    [Fact]
    public async Task Three_a_week_is_the_most_and_an_account_with_nothing_to_say_is_not_read_again()
    {
        using var h = new TestHarness(Now);
        // Three tips this week already: none today, though a sheet waits.
        var full = Seed(h, "full", Now.AddDays(-20));
        Job(h, full, "job-full", Now.AddHours(-30));
        var sheet = new Transcription(full.Id, "Recording", KeyParser.Parse("C major").Value, 100, "4/4", "<x/>", [], 0.9, "job-full");
        sheet.MarkSavedAutomatically();
        h.Db.Transcriptions.Add(sheet);
        h.Db.Entry(sheet).Property(t => t.CreatedAtUtc).CurrentValue = Now.AddHours(-30);
        foreach (var days in new[] { 2, 4, 6 })
        {
            var told = TipPush.Claim(full.Id, TipPush.Habit, $"told:{days}", Now.AddDays(-days));
            told.MarkSent(1, Now.AddDays(-days));
            h.Db.TipPushes.Add(told);
        }
        // Does everything already (practised, shared two kept sheets): came up for a habit, has none left.
        var busy = Seed(h, "busy", Now.AddDays(-30));
        busy.MarkSeen(Now.AddDays(-1));
        Job(h, busy, "job-busy", Now.AddHours(-2));
        h.Db.PracticeSessions.Add(PracticeSession.Record(busy.Id, NoteFusion.Core.Enums.PracticeKind.Drill, 80, 5, 0, 0, 0, 10, Now.AddDays(-2), DateOnly.FromDateTime(Now.AddDays(-2)), "g1u1-a@C"));
        foreach (var title in new[] { "One", "Two" })
        {
            var kept = new Transcription(busy.Id, title, KeyParser.Parse("C major").Value, 100, "4/4", "<x/>", [], 0.9);
            kept.Share(Guid.NewGuid().ToString("N"), Now.AddDays(-3));
            h.Db.Transcriptions.Add(kept);
        }
        await h.Db.SaveChangesAsync();

        var run = (await Run(h).Handle(new SendTipPushesCommand(), default)).Value;

        Assert.Equal(new TipPushRun(1, 0), run); // only the one with nothing to say was read
        Assert.Empty(h.Push.DeviceSends);
        var marker = Assert.Single(h.Db.TipPushes.Where(p => p.UserId == busy.Id));
        Assert.Equal((TipPush.Habit, null), (marker.Kind, marker.SentAtUtc));
        // So the next run does not read them again.
        h.Clock.UtcNow = Now.AddMinutes(15);
        Assert.Equal(TipPushRun.Nothing, (await Run(h).Handle(new SendTipPushesCommand(), default)).Value);
    }

    [Fact]
    public async Task While_the_push_service_refuses_sends_the_claim_is_handed_back_for_a_later_run()
    {
        using var h = new TestHarness(Now);
        Seed(h, "ada", Now.AddHours(-30));
        Seed(h, "ben", Now.AddHours(-31));
        await h.Db.SaveChangesAsync();
        h.Push.DeviceOutcome = PushDelivery.Unavailable("The push service is not answering.");

        var run = (await Run(h).Handle(new SendTipPushesCommand(), default)).Value;

        Assert.Equal(0, run.Sent);
        Assert.Single(h.Push.DeviceSends); // stopped at the first refusal
        Assert.Empty(h.Db.TipPushes);

        h.Push.DeviceOutcome = null;
        h.Clock.UtcNow = Now.AddMinutes(15);
        Assert.Equal(2, (await Run(h).Handle(new SendTipPushesCommand(), default)).Value.Sent);
    }

    private static SendTipPushesCommandHandler Run(TestHarness h, TipPushSettings? settings = null, WhatsAppSettings? whatsApp = null)
        => new(h.Db, h.Clock, h.Push, settings ?? new TipPushSettings(), new AdvisorDriversCache(), whatsApp ?? UserTipsTests.WhatsAppOn,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SendTipPushesCommandHandler>.Instance);

    private static User Seed(TestHarness h, string name, DateTime joined, bool takesTips = true, string? timeZone = null, bool whatsApp = false)
    {
        var user = User.Create(name, $"{name}@example.com", "hash", joined);
        user.RecordCountry("NG");
        user.RegisterDeviceToken($"ExponentPushToken[{name}]", "android", 42, joined, serverReminders: true, tipPushes: takesTips,
            tipWhatsApp: whatsApp);
        h.Db.Users.Add(user);
        // The zone is written by the API's middleware from X-Time-Zone; here, straight onto the row.
        if (timeZone is not null)
            h.Db.Entry(user).Property(u => u.TimeZone).CurrentValue = timeZone;
        return user;
    }

    private static void Job(TestHarness h, User user, string jobId, DateTime at)
    {
        var job = TranscriptionJob.Record(jobId, user.Id, at, $"phone-{user.Id:N}");
        job.Settle("{}", at.AddMinutes(1));
        h.Db.TranscriptionJobs.Add(job);
    }
}
