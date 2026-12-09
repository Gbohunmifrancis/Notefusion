using NoteFusion.Application.Admin.Advisor;
using NoteFusion.Application.Common;
using NoteFusion.Application.Me.Tips;
using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Core.Solfa;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Me;

/// <summary>
/// "Tips for you", Home's one suggestion: the rules in order (what just happened first, then the first take, the week's
/// free one, the habits in the order the Advisor measured), the measured line only when it is sure, and the endpoint on
/// seeded rows with its switch.
/// </summary>
public class UserTipsTests
{
    // Wednesday 25 November 2026, midday UTC.
    private static readonly DateTime Now = new(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc);

    private static TipFacts Facts(
        bool pro = false, bool sent = true, bool finished = true, (string, string?)? failed = null, (Guid, string)? waiting = null,
        int kept = 0, bool parts = false, bool shared = false, bool practised = true, int trial = 0, int free = 0,
        bool thisWeek = true, int lastDaysAgo = 1, string? chat = null, bool linked = false)
        => new(Now, pro, sent, finished, failed, waiting, kept, parts, shared, practised, trial, free, thisWeek,
            sent ? Now.AddDays(-lastDaysAgo) : null, chat, linked);

    private const string Chat = "https://wa.me/2349157581398?text=hi";

    /// <summary>WhatsApp on, every secret it needs present.</summary>
    internal static readonly WhatsAppSettings WhatsAppOn = new()
    {
        Enabled = true, PhoneNumberId = "1", AccessToken = "token", AppSecret = "secret", VerifyToken = "verify",
    };

    [Fact]
    public void What_just_happened_comes_first_a_failed_take_then_a_sheet_waiting()
    {
        var sheet = Guid.NewGuid();
        var all = UserTipRules.Candidates(Facts(failed: ("job-1", JobFailures.LinkRefusedCode), waiting: (sheet, "Abide with Me"), practised: false)).ToList();

        Assert.Equal(["failed:job-1", $"open:{sheet:N}", "practise:2026-11"], all.Select(t => t.Key));
        Assert.Equal(("That song link didn't come through", "record"), (all[0].Title, all[0].Target));
        Assert.Equal(("“Abide with Me” is waiting for you", "sheet", sheet), (all[1].Title, all[1].Target, all[1].SheetId!.Value));

        // A recording that failed is told what helps; a lost job that it was not the recording.
        Assert.Contains("quiet room", UserTipRules.Pick(Facts(failed: ("job-2", null)))!.Body);
        Assert.Equal("Your last one was lost on our side", UserTipRules.Pick(Facts(failed: ("job-3", TranscriptionJob.LostCode)))!.Title);
    }

    [Fact]
    public void A_new_account_is_asked_for_its_first_take_and_told_what_the_trial_holds()
    {
        var trial = UserTipRules.Pick(Facts(sent: false, finished: false, trial: 1, practised: false))!;
        Assert.Equal(("first", "record"), (trial.Key, trial.Target));
        Assert.Contains("everything Pro has", trial.Body);

        // No trial left for this phone or inbox: the same ask, without the promise. Nothing else is offered yet.
        var plain = UserTipRules.Candidates(Facts(sent: false, finished: false, practised: false)).ToList();
        Assert.Single(plain);
        Assert.DoesNotContain("Pro", plain[0].Body);
    }

    [Fact]
    public void The_weeks_free_one_is_offered_once_it_is_back_to_a_free_account_that_used_one_before()
    {
        var tip = UserTipRules.Pick(Facts(free: 1, thisWeek: false, lastDaysAgo: 9))!;
        // The week began on Friday 20 November at 17:00 UTC.
        Assert.Equal(("week:20261120", "This week's free transcription is ready"), (tip.Key, tip.Title));

        Assert.Null(UserTipRules.Pick(Facts(free: 1, thisWeek: true)));                              // sent one this week
        Assert.Null(UserTipRules.Pick(Facts(free: 0, thisWeek: false)));                             // the inbox or phone used it
        Assert.Null(UserTipRules.Pick(Facts(pro: true, free: 1, thisWeek: false)));                  // Pro has no week
        Assert.Null(UserTipRules.Pick(Facts(free: 1, thisWeek: false, lastDaysAgo: 60)));            // long gone: not a nudge
        Assert.Null(UserTipRules.Pick(Facts(free: 1, thisWeek: false, finished: false)));            // nothing ever came out
    }

    [Fact]
    public void Habits_come_in_the_measured_order_and_quote_the_measurement_only_when_it_is_sure()
    {
        var facts = Facts(pro: true, kept: 3, practised: false);

        // Nothing measured: practice, parts, a share, in that order, and no claim.
        var plain = UserTipRules.Candidates(facts).ToList();
        Assert.Equal(["practise:2026-11", "parts:2026-11", "share:2026-11"], plain.Select(t => t.Key));
        Assert.All(plain, t => Assert.DoesNotContain("come back", t.Body));

        // Measured: sharing goes with coming back most, practice a little (under the line that is said).
        var measured = UserTipRules.Candidates(facts, new Dictionary<string, double> { ["shared"] = 3.2, ["practised"] = 1.3 }).ToList();
        Assert.Equal(["share:2026-11", "practise:2026-11", "parts:2026-11"], measured.Select(t => t.Key));
        Assert.EndsWith("People who do come back about 3 times as often.", measured[0].Body);
        Assert.DoesNotContain("come back", measured[1].Body);

        // Four parts are Pro's; a share wants two sheets; someone who does them all is told nothing.
        Assert.Equal(["practise:2026-11", "share:2026-11"], UserTipRules.Candidates(Facts(kept: 2, practised: false)).Select(t => t.Key));
        Assert.Equal(["practise:2026-11"], UserTipRules.Candidates(Facts(kept: 1, practised: false)).Select(t => t.Key));
        Assert.Null(UserTipRules.Pick(Facts(pro: true, kept: 3, parts: true, shared: true)));

        Assert.Equal("about one and a half times", UserTipRules.Times(1.6));
        Assert.Equal("about twice", UserTipRules.Times(2.2));
        Assert.Equal("about 3 times", UserTipRules.Times(2.8));
        Assert.Equal("about 5 times", UserTipRules.Times(11));
    }

    [Fact]
    public void WhatsApp_comes_after_what_just_happened_and_the_week_and_before_the_habits_until_a_chat_is_linked()
    {
        var sheet = Guid.NewGuid();
        var all = UserTipRules.Candidates(Facts(waiting: (sheet, "Abide with Me"), free: 1, thisWeek: false, lastDaysAgo: 9,
            practised: false, chat: Chat)).ToList();
        Assert.Equal([$"open:{sheet:N}", "week:20261120", "whatsapp", "practise:2026-11"], all.Select(t => t.Key));
        var tip = all[2];
        Assert.Equal(("Get your solfa on WhatsApp", "Open WhatsApp", "whatsapp", Chat), (tip.Title, tip.Action, tip.Target, tip.Url));
        Assert.Contains("voice note", tip.Body);

        // Not offered: to a client that cannot open it (no chat), once a chat is linked, before a sheet ever came out.
        Assert.DoesNotContain(UserTipRules.Candidates(Facts(practised: false)), t => t.Key == "whatsapp");
        Assert.DoesNotContain(UserTipRules.Candidates(Facts(practised: false, chat: Chat, linked: true)), t => t.Key == "whatsapp");
        Assert.DoesNotContain(UserTipRules.Candidates(Facts(finished: false, chat: Chat)), t => t.Key == "whatsapp");
        Assert.Equal("first", UserTipRules.Pick(Facts(sent: false, finished: false, chat: Chat))!.Key);

        // Only targets this API knows are kept from the query; the chat only while WhatsApp is set up and asked for.
        Assert.Equal(["whatsapp"], UserTipTargets.Parse(" WhatsApp ,upgrade,whatsapp"));
        Assert.Empty(UserTipTargets.Parse(null));
        Assert.Equal(WhatsAppOn.ChatUrl, UserTipFacts.WhatsAppChatFor(WhatsAppOn, ["whatsapp"]));
        Assert.Null(UserTipFacts.WhatsAppChatFor(WhatsAppOn, []));
        Assert.Null(UserTipFacts.WhatsAppChatFor(new WhatsAppSettings(), ["whatsapp"]));
    }

    [Fact]
    public async Task The_endpoint_offers_WhatsApp_only_to_a_client_that_asks_and_only_until_a_chat_is_linked()
    {
        using var h = new TestHarness(Now);
        var ada = User.Create("Ada Obi", "ada@example.com", "hash", Now.AddDays(-20));
        ada.RecordCountry("NG");
        h.Db.Users.Add(ada);
        var done = TranscriptionJob.Record("job-done", ada.Id, Now.AddDays(-2), "phone-a");
        done.Settle("{}", Now.AddDays(-2));
        h.Db.TranscriptionJobs.Add(done);
        await h.Db.SaveChangesAsync();

        // An older client, which names no targets: the tip it can show, never one it would drop.
        Assert.Equal("practise:2026-11", (await Tips(h, ada).Handle(new GetMyTipQuery(), default)).Value.Tip!.Key);
        var asked = (await Tips(h, ada).Handle(new GetMyTipQuery(["whatsapp"]), default)).Value.Tip!;
        Assert.Equal(("whatsapp", "whatsapp", WhatsAppOn.ChatUrl), (asked.Key, asked.Target, asked.Url));
        // WhatsApp not set up: nothing to offer.
        Assert.Equal("practise:2026-11", (await Tips(h, ada, new WhatsAppSettings()).Handle(new GetMyTipQuery(["whatsapp"]), default)).Value.Tip!.Key);
        // The switch turned on answers with the same tip the GET would.
        Assert.Equal("whatsapp", (await Tips(h, ada).Handle(new SetMyTipsCommand(true, ["whatsapp"]), default)).Value.Tip!.Key);

        // Linked: the chat is theirs already.
        var contact = WhatsAppContact.Create("US.1", Now.AddDays(-1));
        contact.Link(ada.Id, Now.AddDays(-1));
        h.Db.WhatsAppContacts.Add(contact);
        await h.Db.SaveChangesAsync();
        Assert.Equal("practise:2026-11", (await Tips(h, ada).Handle(new GetMyTipQuery(["whatsapp"]), default)).Value.Tip!.Key);
    }

    [Fact]
    public void Only_what_the_measurement_is_sure_goes_with_coming_back_is_quoted()
    {
        var drivers = new AdvisorDriversDto(Now.AddDays(-120), Now.AddDays(-30), 200,
        [
            new AdvisorOutcomeDto(AdvisorDriverMath.Paid, "Paid within 30 days", 200, 10, 0.05,
                [AdvisorDriverMath.Row("shared", "Shared", 9, 11, 1, 179)]),
            new AdvisorOutcomeDto(AdvisorDriverMath.Stayed, "Came back after the first week", 200, 60, 0.3,
            [
                AdvisorDriverMath.Row("practised", "Practised", 30, 10, 30, 130),      // clear, more
                AdvisorDriverMath.Row("first_failed", "First failed", 2, 38, 58, 102), // clear, but less
                AdvisorDriverMath.Row("shared", "Shared", 4, 6, 56, 134),              // not sure
            ]),
        ]);

        var sure = UserTipRules.SureOf(drivers);

        Assert.Equal(["practised"], sure.Keys);
        Assert.Equal(4, sure["practised"], 6);
        Assert.Empty(UserTipRules.SureOf(null));
    }

    [Fact]
    public async Task The_endpoint_reads_the_accounts_own_rows_and_the_switch_turns_it_off_everywhere()
    {
        using var h = new TestHarness(Now);
        var ada = User.Create("Ada Obi", "ada@example.com", "hash", Now.AddDays(-20));
        ada.RecordCountry("NG");
        var ben = User.Create("Ben Eze", "ben@example.com", "hash", Now.AddDays(-20));
        h.Db.Users.AddRange(ada, ben);
        // Ada: one finished a fortnight ago; a sheet filed by itself yesterday and never opened; her last one failed today.
        var done = TranscriptionJob.Record("job-done", ada.Id, Now.AddDays(-14), "phone-a");
        done.Settle("{}", Now.AddDays(-14));
        var failed = TranscriptionJob.Record("job-failed", ada.Id, Now.AddHours(-2), "phone-a");
        failed.Settle(null, Now.AddHours(-2));
        h.Db.TranscriptionJobs.AddRange(done, failed);
        var waiting = new Transcription(ada.Id, "Recording · Tue 17:10", KeyParser.Parse("C major").Value, 100, "4/4", "<x/>", [], 0.9, "job-done");
        waiting.MarkSavedAutomatically();
        h.Db.Transcriptions.Add(waiting);
        // A sheet stamps itself with the machine's clock: put it on the test's, filed yesterday.
        h.Db.Entry(waiting).Property(t => t.CreatedAtUtc).CurrentValue = Now.AddDays(-1);
        // Ben's rows are never read for Ada.
        var bens = TranscriptionJob.Record("job-ben", ben.Id, Now.AddHours(-1), "phone-b");
        bens.Settle(null, Now.AddHours(-1), TranscriptionJob.LostCode);
        h.Db.TranscriptionJobs.Add(bens);
        await h.Db.SaveChangesAsync();

        var first = (await Tips(h, ada).Handle(new GetMyTipQuery(), default)).Value;
        Assert.True(first.Enabled);
        Assert.Equal(("failed:job-failed", "Your last recording didn't come out"), (first.Tip!.Key, first.Tip.Title));
        Assert.Equal("Your last one was lost on our side", (await Tips(h, ben).Handle(new GetMyTipQuery(), default)).Value.Tip!.Title);

        // Four days on the failure is old news: the sheet still waiting is the tip.
        h.Clock.UtcNow = Now.AddDays(4);
        var later = (await Tips(h, ada).Handle(new GetMyTipQuery(), default)).Value.Tip!;
        Assert.Equal(($"open:{waiting.Id:N}", "sheet", waiting.Id), (later.Key, later.Target, later.SheetId!.Value));

        // Off: nothing is offered, here or on any other device; on again brings it back in the same answer.
        var off = (await Tips(h, ada).Handle(new SetMyTipsCommand(false), default)).Value;
        Assert.Equal((false, null), (off.Enabled, off.Tip));
        Assert.Equal((false, null), ((await Tips(h, ada).Handle(new GetMyTipQuery(), default)).Value.Enabled, (UserTipDto?)null));
        Assert.Null((await Tips(h, ada).Handle(new GetMyTipQuery(), default)).Value.Tip);
        var on = (await Tips(h, ada).Handle(new SetMyTipsCommand(true), default)).Value;
        Assert.Equal((true, later.Key), (on.Enabled, on.Tip!.Key));
    }

    [Fact]
    public async Task A_written_songs_failed_reading_is_never_the_failed_take_tip()
    {
        using var h = new TestHarness(Now);
        var ada = User.Create("Ada Obi", "ada@example.com", "hash", Now.AddDays(-20));
        h.Db.Users.Add(ada);
        var take = TranscriptionJob.Record("job-take", ada.Id, Now.AddHours(-3), "phone-a");
        take.Settle("{}", Now.AddHours(-3));
        var reading = TranscriptionJob.Record("job-song", ada.Id, Now.AddHours(-1), "phone-a");
        reading.MarkMusicSong(Guid.NewGuid());
        reading.Settle(null, Now.AddHours(-1), "MUSIC_READ_FAILED");
        h.Db.TranscriptionJobs.AddRange(take, reading);
        await h.Db.SaveChangesAsync();

        var tip = (await Tips(h, ada).Handle(new GetMyTipQuery(), default)).Value.Tip;
        Assert.False(tip?.Key.StartsWith("failed:", StringComparison.Ordinal) ?? false);
    }

    private static UserTipHandlers Tips(TestHarness h, User user, WhatsAppSettings? whatsApp = null)
        => new(h.Db, new StubCurrentUser(user.Id, UserRole.User), h.Clock, new StubDeviceFingerprint(StubDeviceFingerprint.OwnPhone(user.Id)),
            new AdvisorDriversCache(), whatsApp ?? WhatsAppOn);
}
