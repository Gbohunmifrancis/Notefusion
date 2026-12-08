using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Admin.Advisor;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Me.Tips;
using NoteFusion.Application.Outreach;
using NoteFusion.Application.Support;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Email;
using NoteFusion.Infrastructure.Outreach;
using NoteFusion.Tests.Me;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Outreach;

/// <summary>
/// Pay per song's words: while <c>Pricing__PayPerSong</c> is on, the founder's note after a free account's first take, Home's
/// tips and what support and the Advisor are told of an account speak of the month's free take, song credits and Unlock this
/// song, priced in the account's own set; never of the trial or the week's free one. With the switch off, today's words.
/// </summary>
public class PayPerSongWordsTests
{
    /// <summary>Tuesday 8 December 2026, 10:00 UTC: 11:00 in Lagos, inside the founder's sending hours.</summary>
    private static readonly DateTime Now = new(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc);

    private static readonly PricingSettings SwitchOn = new() { PayPerSong = true };

    [Fact]
    public async Task Trial_spent_outreach_and_tips_name_the_month_and_the_song_price()
    {
        using var h = new TestHarness(Now);
        Prices(h);
        var ada = Account(h, "ada@example.com", "Ada Obi", Now.AddHours(-3), "NG");
        FreeTake(h, ada, Now.AddHours(-1));

        // The founder's note: the month's free take and the song's price in naira, never the trial or a week.
        Assert.Equal(1, await Outreach(h, SwitchOn));
        var (to, email) = Assert.Single(h.Email.Outreach);
        Assert.Equal(OutreachSegment.TrialSpent, email.Segment);
        Assert.True(email.PayPerSong);
        Assert.Equal(("₦7,500", "₦1,500", "₦6,000"), (email.ProMonthlyPrice, email.SongPrice, email.PackPrice));
        var note = Template().Outreach(to, email);
        foreach (var said in new[] { note.Subject, note.TextBody })
        {
            Assert.DoesNotContain("trial", said, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("week", said, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains("this month's free take", note.TextBody);
        Assert.Contains("Unlock this song", note.TextBody);
        Assert.Contains("₦1,500", note.TextBody);
        Assert.Contains("five songs for ₦6,000", note.TextBody);
        var push = Assert.Single(h.Push.Sent).Message;
        Assert.DoesNotContain("Pro transcription", push.Title);
        Assert.DoesNotContain("trial", push.Title + push.Body, StringComparison.OrdinalIgnoreCase);

        // Home's tip once the month has turned: the month's free take is back, and the song's price is said.
        h.Clock.UtcNow = new DateTime(2027, 1, 4, 12, 0, 0, DateTimeKind.Utc);
        var tip = (await Tips(h, ada, SwitchOn).Handle(new GetMyTipQuery(), default)).Value.Tip!;
        Assert.Equal(("month:202701", "record"), (tip.Key, tip.Target));
        Assert.Equal("This month's free take is ready", tip.Title);
        Assert.Contains("Unlock this song", tip.Body);
        Assert.Contains("₦1,500", tip.Body);
        Assert.DoesNotContain("week", tip.Title + tip.Body, StringComparison.OrdinalIgnoreCase);
        // Its push is the same moment as the week's was.
        Assert.Equal(TipPush.Week, TipPushRules.KindOf(tip.Key));

        // A new account is asked for its first take without the trial's promise, even with a trial on the books.
        var first = UserTipRules.Pick(new TipFacts(Now, false, false, false, null, null, 0, false, false, false,
            TrialRemaining: 1, FreeRemaining: 1, SentThisWeek: false, LastSentUtc: null, PayPerSong: true, FreeTakeAvailable: true))!;
        Assert.Equal("first", first.Key);
        Assert.DoesNotContain("everything Pro has", first.Body);
        Assert.Contains("30 seconds", first.Body);
    }

    [Fact]
    public async Task With_the_switch_off_the_trial_note_and_the_tips_keep_todays_words()
    {
        using var h = new TestHarness(Now);
        Prices(h);
        var ben = Account(h, "ben@example.com", "Ben Eze", Now.AddHours(-3), "NG");
        var job = TranscriptionJob.Record("job-trial", ben, Now.AddHours(-1), $"device-{ben:N}");
        job.StartTrial(null);
        job.Settle("{}", Now.AddHours(-1));
        job.ConsumeTrial(Now.AddHours(-1));
        h.Db.TranscriptionJobs.Add(job);
        h.Db.SaveChanges();

        Assert.Equal(1, await Outreach(h, pricing: null));
        var (to, email) = Assert.Single(h.Email.Outreach);
        Assert.False(email.PayPerSong);
        var note = Template().Outreach(to, email);
        Assert.Equal("Your Pro transcription is done", note.Subject);
        Assert.Contains("1 free transcription a week", note.TextBody);
        Assert.Equal("Your Pro transcription is done", Assert.Single(h.Push.Sent).Message.Title);

        var first = UserTipRules.Pick(new TipFacts(Now, false, false, false, null, null, 0, false, false, false,
            TrialRemaining: 1, FreeRemaining: 1, SentThisWeek: false, LastSentUtc: null))!;
        Assert.Contains("everything Pro has", first.Body);
    }

    [Fact]
    public async Task Support_is_told_of_the_month_and_song_credits_when_the_switch_is_on()
    {
        using var h = new TestHarness(Now);
        Prices(h);
        var ada = Account(h, "ada@example.com", "Ada Obi", Now.AddDays(-20), "NG");
        FreeTake(h, ada, Now.AddHours(-1));

        var on = await SupportAccountFacts.AccountAsync(h.Db, h.Clock, ada, default, payPerSong: true);
        Assert.Contains("Pay per song", on);
        Assert.Contains("month's free take", on);
        Assert.Contains("Song credits", on);
        Assert.DoesNotContain("Trial", on);
        Assert.DoesNotContain("this week", on);

        var off = await SupportAccountFacts.AccountAsync(h.Db, h.Clock, ada, default);
        Assert.Contains("Trial transcriptions", off);
        Assert.Contains("this week", off);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static async Task<int> Outreach(TestHarness h, PricingSettings? pricing)
    {
        var settings = new OutreachSettings { Enabled = true, FounderName = "Francis", ReplyTo = "hello@notefusion.studio", BatchSize = 50 };
        var service = new OutreachService(h.Db, h.Clock, h.Email, h.Push, settings, new HmacEmailUnsubscribeTokens(h.Keys), pricing: pricing);
        return await new OutreachRunner(h.Db, service, settings, h.Clock, NullLogger<OutreachRunner>.Instance).RunAsync(default);
    }

    private static UserTipHandlers Tips(TestHarness h, Guid userId, PricingSettings? pricing)
        => new(h.Db, new StubCurrentUser(userId, UserRole.User), h.Clock, new StubDeviceFingerprint(StubDeviceFingerprint.OwnPhone(userId)),
            new AdvisorDriversCache(), UserTipsTests.WhatsAppOn, pricing);

    private static BrandedEmailTemplate Template() => new(new EmailSettings());

    /// <summary>The naira set as pay per song sells it: Pro Monthly, one song and five songs.</summary>
    private static void Prices(TestHarness h)
    {
        h.Db.Plans.AddRange(
            Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "NoteFusion Pro (Monthly)", 750_000, "NGN", BillingInterval.Monthly),
            Plan.Create(Guid.NewGuid(), "one_song_ngn_v3", "One song", 150_000, "NGN", BillingInterval.Single),
            Plan.Create(Guid.NewGuid(), "songs_5_ngn", "5 songs", 600_000, "NGN", BillingInterval.Single, songs: 5),
            Plan.Create(Guid.NewGuid(), "one_song_usd", "One song", 199, "USD", BillingInterval.Single));
        h.Db.SaveChanges();
    }

    private static Guid Account(TestHarness h, string email, string name, DateTime createdAt, string country)
    {
        var user = User.Create(name, email, "hash", createdAt);
        h.MarkEmailVerified(user);
        user.RecordCountry(country);
        h.Db.Users.Add(user);
        h.Db.DeviceTokens.Add(DeviceToken.Create(user.Id, $"ExponentPushToken[{user.Id:N}]", "android", 1, createdAt));
        h.Db.SaveChanges();
        return user.Id;
    }

    /// <summary>The month's free take, read and counted (a take above the floor).</summary>
    private static void FreeTake(TestHarness h, Guid userId, DateTime at)
    {
        var job = TranscriptionJob.Record($"job-{Guid.NewGuid():N}", userId, at, $"device-{userId:N}");
        job.StampAccess(SongAccess.FreePart);
        job.Settle("{}", at);
        job.ConsumeTrial(at);
        h.Db.TranscriptionJobs.Add(job);
        h.Db.SaveChanges();
    }
}
