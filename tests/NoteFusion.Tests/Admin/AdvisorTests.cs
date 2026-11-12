using System.Text.Json;
using MediatR;
using NoteFusion.Application.Admin.Advisor;
using NoteFusion.Application.Analytics.Queries;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Ai;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Application.Outreach;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Email;
using NoteFusion.Infrastructure.Outreach;
using NoteFusion.Infrastructure.Transcriptions;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Ai;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>
/// The console's Advisor: the scores worked out in code and what moves them, the calibration on what happened a month
/// back, the page's lists, pulse and forecast against seeded rows, Claude's brief and readings (kept, capped, never handed
/// an email address), and the follow-up sent (quota, unsubscribes, a second tap).
/// </summary>
public class AdvisorTests
{
    // Wednesday 25 November 2026, midday UTC.
    private static readonly DateTime Now = new(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc);

    private static PersonFacts Facts(
        int activeDays14 = 0, int activeDaysPrev14 = 0, int? daysSinceCheckout = null, bool limit = false, int payments = 0,
        AdvisorMembership? membership = null, int jobs = 0, int finished = 0, int failed = 0, CheckoutExitReason[]? exits = null,
        int daysSinceSignup = 30)
        => new(Guid.NewGuid(), "Ada", "NG", null, "web", Now.AddDays(-daysSinceSignup), daysSinceSignup, activeDays14, activeDaysPrev14,
            activeDays14 > 0 ? 1 : null, jobs, finished, failed, failed > 0 ? ["LINK_BLOCKED"] : [], limit,
            daysSinceCheckout is null ? 0 : 1, daysSinceCheckout, daysSinceCheckout is null ? null : "Pro Monthly", 250_000, "NGN",
            exits ?? [], payments, null, membership, 0, 0, 0, [], 0, 0, 0, false, null, false);

    private static AdvisorMembership Member(int endsInDays, bool paid = true, bool play = false, bool canceled = false)
        => new("pro", "Pro Monthly", BillingInterval.Monthly, Now.AddDays(endsInDays), paid, play, canceled, 250_000, "NGN");

    [Fact]
    public void A_fresh_checkout_and_the_free_limit_raise_the_chance_to_pay_and_say_why()
    {
        var quiet = AdvisorScoring.Pay(Facts());
        var keen = AdvisorScoring.Pay(Facts(activeDays14: 5, daysSinceCheckout: 1, limit: true, finished: 3));

        Assert.True(AdvisorScoring.Sigmoid(keen.Logit) > 0.5);
        Assert.True(AdvisorScoring.Sigmoid(quiet.Logit) < 0.01);
        Assert.Contains(keen.Drivers, d => d.Label == "Opened a checkout in the last 3 days" && d.Weight > 2);
        Assert.Contains(quiet.Drivers, d => d.Label == "Not seen in the last 14 days" && d.Weight < 0);
    }

    [Fact]
    public void Google_Play_renews_by_itself_a_gift_and_a_quiet_member_are_less_likely_to_buy_again()
    {
        var play = AdvisorScoring.Sigmoid(AdvisorScoring.Renew(Facts(membership: Member(5, play: true)), 0.35).Logit);
        var busy = AdvisorScoring.Sigmoid(AdvisorScoring.Renew(Facts(activeDays14: 8, activeDaysPrev14: 5, payments: 2, membership: Member(5)), 0.35).Logit);
        var quiet = AdvisorScoring.Sigmoid(AdvisorScoring.Renew(Facts(activeDaysPrev14: 6, membership: Member(5)), 0.35).Logit);
        var gift = AdvisorScoring.Sigmoid(AdvisorScoring.Renew(Facts(activeDays14: 3, membership: Member(5, paid: false)), 0.35).Logit);

        Assert.Equal(0.9, play, 2);
        Assert.True(busy > 0.6, $"busy {busy}");
        Assert.True(quiet < 0.15, $"quiet {quiet}");
        Assert.True(gift < 0.25, $"gift {gift}");
    }

    [Fact]
    public void Pain_points_name_what_went_wrong_in_plain_words()
    {
        var pain = AdvisorScoring.PainPoints(Facts(jobs: 3, failed: 2, daysSinceCheckout: 2, exits: [CheckoutExitReason.Currency]), Now);

        Assert.Equal("2 of 3 transcriptions failed this month (LINK_BLOCKED)", pain[0]);
        Assert.Contains("Left a checkout: the price wasn't in their currency", pain);
    }

    [Fact]
    public void The_calibration_follows_what_happened_leans_on_the_raw_chance_where_thin_and_never_falls_as_the_score_rises()
    {
        var scored = Enumerable.Range(0, 100).Select(i => (Raw: 0.01, Paid: i < 1))
            .Concat(Enumerable.Range(0, 20).Select(i => (Raw: 0.25, Paid: i < 10)))
            .Concat([(Raw: 0.5, Paid: false)])
            .ToList();

        var c = AdvisorCalibration.Fit(scored);

        Assert.Equal((1 + 4 * 0.01) / 104, c.Apply(0.01), 6);
        Assert.Equal((10 + 4 * 0.25) / 24, c.Apply(0.3), 6);
        // One person scored 0.5 who did not pay: the band leans on the raw 0.5, and stays above the band under it.
        Assert.True(c.Apply(0.6) >= c.Apply(0.3));
        Assert.Equal(c.Bands.Select(b => b.Rate).Order(), c.Bands.Select(b => b.Rate));
    }

    [Fact]
    public async Task The_page_lists_who_to_follow_up_with_who_may_not_renew_and_says_whats_coming()
    {
        using var h = new TestHarness(Now);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "Pro Monthly", 250_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);

        var left = Seed(h, "left@example.com", "Bola Left", Now.AddDays(-20));
        Active(h, left, 1, 2, 4);
        var tx = Checkout(h, left, plan, Now.AddDays(-2));
        var exit = CheckoutExit.Record(tx.Id, left.Id, 40, Now.AddDays(-2));
        exit.Answer(CheckoutExitReason.Currency, null, Now.AddDays(-2));
        h.Db.CheckoutExits.Add(exit);

        var member = Seed(h, "member@example.com", "Chidi Member", Now.AddDays(-90));
        Pay(h, member, plan, Now.AddDays(-25));
        h.Db.Subscriptions.Add(Subscription.Start(member.Id, plan.Id, PaymentProvider.Paystack, Now.AddDays(-25), Now.AddDays(5), null, Now.AddDays(-25)));
        Active(h, member, 20, 22, 25);

        var unsubscribed = Seed(h, "out@example.com", "Dayo Out", Now.AddDays(-20));
        Active(h, unsubscribed, 1);
        Checkout(h, unsubscribed, plan, Now.AddDays(-1));
        h.Db.EmailOptOuts.Add(EmailOptOut.Create(unsubscribed.Id, Now.AddDays(-5)));

        var staff = Seed(h, "staff@example.com", "Staff", Now.AddDays(-20));
        staff.SetInternal(true);
        Active(h, staff, 1);
        Checkout(h, staff, plan, Now.AddDays(-1));

        var payer = Seed(h, "payer@example.com", "Efe Payer", Now.AddDays(-10));
        Pay(h, payer, plan, Now.AddHours(-2));
        h.Db.SaveChanges();

        var a = await Read(h);

        Assert.Equal(["checkout", "renew"], a.FollowUps.Select(f => f.Reason).Order());
        var bola = Assert.Single(a.FollowUps, f => f.Reason == "checkout");
        Assert.Equal(("Bola Left", "checkout_left"), (bola.Name, bola.Stage));
        Assert.Contains("Left a checkout: the price wasn't in their currency", bola.PainPoints);
        Assert.DoesNotContain(a.FollowUps, f => f.UserId == unsubscribed.Id || f.UserId == staff.Id);
        Assert.Contains(a.LikelyToPay, p => p.UserId == unsubscribed.Id && p.EmailOptedOut);

        var chidi = Assert.Single(a.AtRisk);
        Assert.Equal((member.Id, "member_ending", 5), (chidi.UserId, chidi.Stage, chidi.DaysToEnd));
        Assert.True(chidi.RenewChance < 0.5);

        Assert.Equal((1, "NGN", 250_000L), (a.Pulse.PaymentsToday, a.Pulse.RevenueToday[0].Currency, a.Pulse.RevenueToday[0].AmountMinor));
        Assert.Equal(1, a.Forecast.RenewalsDue30Days);
        Assert.Equal(2, a.Forecast.PaidLast30Days);
        Assert.Contains(a.Forecast.ExpectedRevenue30Days, r => r.Currency == "NGN" && r.AmountMinor > 0);
        Assert.Equal(14, a.Forecast.Days.Count);
        Assert.False(a.Ai.Ready);
        Assert.Null(a.Brief);
    }

    [Fact]
    public async Task The_backtest_scores_the_same_reading_a_month_back_against_who_paid_after()
    {
        using var h = new TestHarness(Now);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "Pro Monthly", 250_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        var asOf = Now.AddDays(-AdvisorModel.BacktestDays);

        var keen = Seed(h, "keen@example.com", "Keen", asOf.AddDays(-20));
        Active(h, keen, AdvisorModel.BacktestDays + 1, AdvisorModel.BacktestDays + 2, AdvisorModel.BacktestDays + 3);
        Checkout(h, keen, plan, asOf.AddDays(-1));
        Pay(h, keen, plan, asOf.AddDays(3));
        var idle = Seed(h, "idle@example.com", "Idle", asOf.AddDays(-50));
        Active(h, idle, AdvisorModel.BacktestDays + 40);
        // Joined after the backtest's moment: not in it.
        Seed(h, "later@example.com", "Later", Now.AddDays(-3));
        h.Db.SaveChanges();

        var past = await AdvisorModel.BacktestAsync(h.Db, Now, default);

        Assert.Equal((2, 1), (past.Dto.Scored, past.Dto.Paid));
        Assert.Equal(1, past.Dto.TopPaid);
        Assert.Equal(asOf, past.Dto.AsOfUtc);
    }

    [Fact]
    public async Task A_notes_pack_bought_in_a_period_is_neither_a_renewal_nor_the_last_payment()
    {
        // A pack buys Notes credits, not another month: a member who bought one and then let Pro run out did not renew.
        using var h = new TestHarness(Now);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "Pro Monthly", 250_000, "NGN", BillingInterval.Monthly);
        var pack = Plan.Create(Guid.NewGuid(), "notes_100_ngn", "100 Notes credits", 450_000, "NGN", BillingInterval.NotesPack);
        h.Db.Plans.AddRange(plan, pack);
        var asOf = Now.AddDays(-AdvisorModel.BacktestDays);
        var member = Seed(h, "member@example.com", "Chidi Member", asOf.AddDays(-60));
        Pay(h, member, plan, asOf.AddDays(-25));
        h.Db.Subscriptions.Add(Subscription.Start(member.Id, plan.Id, PaymentProvider.Paystack, asOf.AddDays(-25), asOf.AddDays(5), null, asOf.AddDays(-25)));
        Pay(h, member, pack, asOf.AddDays(2));
        h.Db.SaveChanges();

        var past = await AdvisorModel.BacktestAsync(h.Db, Now, default);
        var facts = (await AdvisorFactsReader.ReadAsync(h.Db, Now, [member.Id], default))[member.Id];

        Assert.Equal((1, 0), (past.Dto.RenewalsDue, past.Dto.Renewed));
        Assert.Equal((1, AdvisorModel.BacktestDays + 25), (facts.Payments, facts.DaysSinceLastPayment)); // the Pro payment, not the pack
    }

    [Fact]
    public async Task A_notes_pack_never_puts_away_a_member_going_quiet_nor_reads_as_paying_on_the_page()
    {
        // A pack buys Notes credits, not time: a member going quiet who bought one is still going quiet, a follow-up has not
        // been answered with a payment, and the forecast's payers are the Pro payments alone.
        using var h = new TestHarness(Now);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "Pro Monthly", 250_000, "NGN", BillingInterval.Monthly);
        var pack = Plan.Create(Guid.NewGuid(), "notes_100_ngn", "100 Notes credits", 450_000, "NGN", BillingInterval.NotesPack);
        h.Db.Plans.AddRange(plan, pack);
        var admin = User.CreateAdmin("Francis Admin", "admin@example.com", "hash", Now.AddDays(-400));
        h.Db.Users.Add(admin);
        var member = Seed(h, "member@example.com", "Chidi Member", Now.AddDays(-90));
        Pay(h, member, plan, Now.AddDays(-25));
        h.Db.Subscriptions.Add(Subscription.Start(member.Id, plan.Id, PaymentProvider.Paystack, Now.AddDays(-25), Now.AddDays(5), null, Now.AddDays(-25)));
        var alert = AdvisorAlert.Create(AdvisorAlert.GoingQuiet, $"quiet:{member.Id}", member.Id, "Chidi may not renew",
            "Pro ends in 5 days.", "Write to them.", $"/advisor?person={member.Id}", Now.AddHours(-2));
        h.Db.AdvisorAlerts.Add(alert);
        h.Db.SaveChanges();
        Assert.True((await Send(h, admin).Handle(
            new SendAdvisorFollowUpCommand(member.Id, "renew", "About your Pro", ["Line."], "none"), default)).IsSuccess);

        Pay(h, member, pack, Now.AddMinutes(10));
        h.Db.SaveChanges();
        h.Clock.UtcNow = Now.AddMinutes(30);

        Assert.Equal(alert.Id, Assert.Single(await AdvisorWatchHandlers.OpenAsync(h.Db, h.Clock.UtcNow, default)).Id);
        var page = await Read(h);
        Assert.False(Assert.Single(page.Sent).PaidSince);
        Assert.Equal(1, page.Forecast.PaidLast30Days);

        // Pro bought again: that is paying.
        Pay(h, member, plan, Now.AddMinutes(40));
        h.Db.SaveChanges();
        h.Clock.UtcNow = Now.AddHours(1);

        Assert.Empty(await AdvisorWatchHandlers.OpenAsync(h.Db, h.Clock.UtcNow, default));
        page = await Read(h);
        Assert.True(Assert.Single(page.Sent).PaidSince);
        Assert.Equal(2, page.Forecast.PaidLast30Days);
    }

    [Fact]
    public async Task A_reading_names_the_notes_pack_price_only_for_someone_pro_now()
    {
        using var h = new TestHarness(Now);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "Pro Monthly", 250_000, "NGN", BillingInterval.Monthly);
        var pack = Plan.Create(Guid.NewGuid(), "notes_100_ngn", "100 Notes credits", 450_000, "NGN", BillingInterval.NotesPack);
        h.Db.Plans.AddRange(plan, pack);
        var free = Seed(h, "free@example.com", "Ada Free", Now.AddDays(-5));
        var member = Seed(h, "member@example.com", "Chidi Member", Now.AddDays(-40));
        h.Db.Subscriptions.Add(Subscription.Start(member.Id, plan.Id, PaymentProvider.Paystack, Now.AddDays(-10), Now.AddDays(20), null, Now.AddDays(-10)));
        Active(h, free, 1);
        Active(h, member, 1);
        h.Db.SaveChanges();
        var claude = new FakeClaude(ReadingJson);

        Assert.True((await Claude(h, claude).Handle(new DraftAdvisorReadingCommand(free.Id), default)).IsSuccess);
        Assert.True((await Claude(h, claude).Handle(new DraftAdvisorReadingCommand(member.Id), default)).IsSuccess);

        Assert.Contains("Pro Monthly: 2500 NGN a month", claude.Asks[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Notes credits", claude.Asks[0].Text, StringComparison.Ordinal);
        Assert.Contains("100 Notes credits: 4500 NGN", claude.Asks[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_brief_is_written_once_kept_for_minutes_and_never_handed_an_email_address()
    {
        using var h = new TestHarness(Now);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "Pro Monthly", 250_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        var left = Seed(h, "left@example.com", "Bola Left", Now.AddDays(-20));
        Active(h, left, 1);
        Checkout(h, left, plan, Now.AddDays(-2));
        h.Db.SaveChanges();
        var claude = new FakeClaude(BriefJson);

        var first = await Claude(h, claude).Handle(new WriteAdvisorBriefCommand(), default);
        h.Clock.UtcNow = Now.AddMinutes(3);
        var again = await Claude(h, claude).Handle(new WriteAdvisorBriefCommand(), default);

        Assert.True(first.IsSuccess, first.IsFailure ? first.Error.Message : null);
        Assert.Equal("Two checkouts left in a day", again.Value.Headline);
        var ask = Assert.Single(claude.Asks);
        Assert.Equal("medium", ask.Effort);
        Assert.DoesNotContain("@example.com", ask.Text, StringComparison.Ordinal);
        Assert.Contains("\"firstName\":\"Bola\"", ask.Text, StringComparison.Ordinal);
        Assert.Single(h.Db.AdvisorNotes.Where(n => n.Kind == AdvisorNoteKind.Brief));

        // The morning worker's run writes nothing more that day.
        var automatic = await Claude(h, claude).Handle(new WriteAdvisorBriefCommand(Automatic: true), default);
        Assert.Equal("ADVISOR_BRIEF_SKIPPED", automatic.Error.Code);

        var page = await Read(h, claude);
        Assert.Equal("Two checkouts left in a day", page.Brief!.Headline);
        Assert.Equal((true, 1), (page.Ai.Ready, page.Ai.AsksToday));
    }

    [Fact]
    public async Task The_morning_brief_reaches_closed_consoles_and_waits_on_the_entry_card_until_the_advisor_is_opened()
    {
        using var h = new TestHarness(Now);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "Pro Monthly", 250_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        var admin = User.CreateAdmin("Francis Admin", "admin@example.com", "hash", Now.AddDays(-400));
        h.Db.Users.Add(admin);
        h.Db.WebPushSubscriptions.Add(WebPushSubscription.Create(admin.Id, "https://fcm.googleapis.com/fcm/send/console-1",
            "p", "a", null, Now, WebPushSubscription.ConsoleAudience));
        var left = Seed(h, "left@example.com", "Bola Left", Now.AddDays(-20));
        Active(h, left, 1);
        Checkout(h, left, plan, Now.AddDays(-2));
        h.Db.SaveChanges();
        var claude = new FakeClaude(BriefJson);

        var morning = await Claude(h, claude).Handle(new WriteAdvisorBriefCommand(Automatic: true), default);

        Assert.Equal(1, morning.Value.FollowUpCount);
        Assert.Equal(["Bola"], morning.Value.FollowUpNames!);
        var push = Assert.Single(h.WebPush.SentToConsole);
        Assert.Equal(admin.Id, push.UserId);
        Assert.Equal(("Today's brief: Two checkouts left in a day", "Write to Bola · 1 to follow up: Bola", "/advisor", "advisor"),
            (push.Notification.Title, push.Notification.Body, push.Notification.Url, push.Notification.Kind));

        var card = await Attention(h, admin);
        Assert.Equal(1, card.AdvisorNew);
        Assert.Equal(("Two checkouts left in a day", 1, "Write to Bola"), (card.Advisor!.Headline, card.Advisor.FollowUpCount, card.Advisor.Actions[0].Title));

        await new NoteFusion.Application.Admin.Attention.MarkAdminSeenCommandHandler(h.Db, new StubCurrentUser(admin.Id, UserRole.Admin), h.Clock)
            .Handle(new NoteFusion.Application.Admin.Attention.MarkAdminSeenCommand(AdminSeen.Advisor), default);
        var opened = await Attention(h, admin);
        Assert.Equal((0, null), (opened.AdvisorNew, opened.Advisor));

        // A brief asked for on the page is news to the other consoles' cards, but rings no one's phone or browser.
        h.Clock.UtcNow = Now.AddMinutes(30);
        await Claude(h, claude).Handle(new WriteAdvisorBriefCommand(), default);
        Assert.Single(h.WebPush.SentToConsole);
        Assert.NotNull((await Attention(h, admin)).Advisor);

        // Two days on it is no longer news.
        h.Clock.UtcNow = Now.AddDays(2).AddHours(1);
        Assert.Null((await Attention(h, admin)).Advisor);
    }

    private static async Task<NoteFusion.Application.Admin.Attention.AdminAttentionDto> Attention(TestHarness h, User admin)
        => (await new NoteFusion.Application.Admin.Attention.GetAdminAttentionQueryHandler(h.Db, new StubCurrentUser(admin.Id, UserRole.Admin),
            h.Clock, new NoteFusion.Application.Admin.Attention.InMemoryAdminInboxNewest()).Handle(new NoteFusion.Application.Admin.Attention.GetAdminAttentionQuery(), default)).Value;

    [Fact]
    public async Task A_reading_is_kept_for_the_day_asked_again_when_fresh_and_capped()
    {
        using var h = new TestHarness(Now);
        var user = Seed(h, "ada@example.com", "Ada Obi", Now.AddDays(-5));
        Active(h, user, 1);
        h.Db.SaveChanges();
        var claude = new FakeClaude(ReadingJson);
        var settings = new AdvisorSettings { AsksPerDay = 2 };

        var first = await Claude(h, claude, settings).Handle(new DraftAdvisorReadingCommand(user.Id), default);
        var kept = await Claude(h, claude, settings).Handle(new DraftAdvisorReadingCommand(user.Id), default);
        var fresh = await Claude(h, claude, settings).Handle(new DraftAdvisorReadingCommand(user.Id, Fresh: true), default);
        var spent = await Claude(h, claude, settings).Handle(new DraftAdvisorReadingCommand(user.Id, Fresh: true), default);

        Assert.True(first.IsSuccess, first.IsFailure ? first.Error.Message : null);
        Assert.Equal(["Hasn't had a transcription come out yet"], first.Value.PainPoints);
        Assert.Equal(("upgrade", 2), (first.Value.Email.Cta, first.Value.Email.Paragraphs.Count));
        Assert.Equal(first.Value.Summary, kept.Value.Summary);
        Assert.True(fresh.IsSuccess);
        Assert.Equal("ADVISOR_ASKS_SPENT", spent.Error.Code);
        Assert.Equal(2, claude.Asks.Count);
        Assert.DoesNotContain("ada@example.com", claude.Asks[0].Text, StringComparison.Ordinal);
        Assert.Contains("Their first name is Ada.", claude.Asks[0].Text, StringComparison.Ordinal);

        var person = await Person(h, user.Id);
        Assert.Equal("New, and hasn't transcribed anything yet", person.Row.Why);
        Assert.NotNull(person.Reading);
    }

    [Fact]
    public async Task Claude_off_says_so_and_asks_nothing()
    {
        using var h = new TestHarness(Now);
        var claude = new FakeClaude(BriefJson, ready: false);

        var brief = await Claude(h, claude).Handle(new WriteAdvisorBriefCommand(), default);

        Assert.Equal("AI_OFF", brief.Error.Code);
        Assert.Empty(claude.Asks);
    }

    [Fact]
    public async Task A_follow_up_goes_once_as_the_founders_note_and_is_kept_with_why()
    {
        using var h = new TestHarness(Now);
        var admin = User.CreateAdmin("Francis Admin", "admin@example.com", "hash", Now.AddDays(-400));
        var user = Seed(h, "ada@example.com", "Ada Obi", Now.AddDays(-5));
        h.Db.Users.Add(admin);
        h.Db.SaveChanges();
        var command = new SendAdvisorFollowUpCommand(user.Id, "checkout", "About your checkout", ["First line.", "Second line."], "upgrade");

        var sent = await Send(h, admin).Handle(command, default);
        var twice = await Send(h, admin).Handle(command, default);

        Assert.True(sent.IsSuccess, sent.IsFailure ? sent.Error.Message : null);
        Assert.Equal("ADVISOR_JUST_SENT", twice.Error.Code);
        var (to, email) = Assert.Single(h.Email.AdvisorFollowUps);
        Assert.Equal("ada@example.com", to.Email);
        Assert.Equal(("Francis", "founder@example.com", "upgrade"), (email.FromName, email.ReplyTo, email.Cta));
        Assert.StartsWith("https://api.example.com/api/email/unsubscribe?token=", email.UnsubscribeUrl, StringComparison.Ordinal);
        var note = Assert.Single(h.Db.AdvisorNotes.Where(n => n.Kind == AdvisorNoteKind.FollowUp));
        Assert.Equal((user.Id, admin.Id), (note.UserId, note.AdminId));
        Assert.Contains("\"reason\":\"checkout\"", note.Json, StringComparison.Ordinal);
        Assert.Single(h.Db.AdminAuditLogs.Where(l => l.Action == AdminAuditAction.SendEmail));

        // Off the follow-up list for a fortnight, and the page says what came of it.
        var page = await Read(h);
        var row = Assert.Single(page.Sent);
        Assert.Equal(("About your checkout", false, false), (row.Subject, row.CameBack, row.PaidSince));
    }

    [Fact]
    public async Task A_follow_up_never_goes_to_someone_who_unsubscribed_or_past_the_email_limit()
    {
        using var h = new TestHarness(Now);
        var admin = User.CreateAdmin("Francis Admin", "admin@example.com", "hash", Now.AddDays(-400));
        var opted = Seed(h, "out@example.com", "Out", Now.AddDays(-5));
        var held = Seed(h, "held@example.com", "Held", Now.AddDays(-5));
        h.Db.Users.Add(admin);
        h.Db.EmailOptOuts.Add(EmailOptOut.Create(opted.Id, Now.AddDays(-1)));
        h.Db.SaveChanges();

        var refused = await Send(h, admin).Handle(new SendAdvisorFollowUpCommand(opted.Id, "limit", "Hi", ["Line."], "none"), default);
        h.Email.AdvisorFollowUpResult = Result.Failure(EmailBudget.Held);
        var waiting = await Send(h, admin).Handle(new SendAdvisorFollowUpCommand(held.Id, "limit", "Hi", ["Line."], "none"), default);

        Assert.Equal("ADVISOR_OPTED_OUT", refused.Error.Code);
        Assert.Equal("ADVISOR_EMAIL_HELD", waiting.Error.Code);
        Assert.Empty(h.Email.AdvisorFollowUps);
        Assert.Empty(h.Db.AdvisorNotes);
    }

    [Fact]
    public void The_email_greets_by_first_name_signs_off_as_the_founder_and_carries_the_unsubscribe()
    {
        var template = new BrandedEmailTemplate(new EmailSettings { AppUrl = "https://notefusion.studio" });

        var m = template.AdvisorFollowUp(new EmailRecipient("ada@example.com", "Ada Obi"),
            new AdvisorFollowUpEmail("About your checkout", ["I saw the price was in dollars <sorry>.", "Reply and I'll help."], "upgrade",
                "Francis", "founder@example.com", "https://api.example.com/api/email/unsubscribe?token=t"));

        Assert.Equal(("About your checkout", "founder@example.com", "Francis from NoteFusion"), (m.Subject, m.ReplyTo, m.FromName));
        Assert.Contains("Hi Ada,", m.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("&lt;sorry&gt;", m.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("https://notefusion.studio/app?upgrade=1", m.HtmlBody, StringComparison.Ordinal);
        Assert.Contains("Francis", m.TextBody, StringComparison.Ordinal);
        Assert.Equal("<https://api.example.com/api/email/unsubscribe?token=t>", m.Headers!["List-Unsubscribe"]);
    }

    private const string BriefJson = """
        {"headline":"Two checkouts left in a day","summary":"S.","insights":[{"title":"T","detail":"D","tone":"watch"}],
         "actions":[{"title":"Write to Bola","why":"W","impact":"high","area":"conversion"}],"sources":[],"predictions":[]}
        """;

    private const string ReadingJson = """
        {"summary":"New and stuck.","painPoints":["Hasn't had a transcription come out yet"],"churnRead":"","payRead":"Low.",
         "nextStep":"Write","when":"this evening, their time",
         "email":{"send":true,"subject":"Your first song","paragraphs":["One."," Two. ",""],"cta":"upgrade"},"notes":""}
        """;

    private static async Task<AdvisorDto> Read(TestHarness h, IClaude? claude = null)
    {
        var result = await Handler(h, claude).Handle(new GetAdvisorQuery(), default);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    // ---------------------------------------------------------------- the watch: alerts

    private static ScoredPerson Scored(PersonFacts facts, double? pay = null, double? renew = null)
        => new(facts, pay is null ? "member" : "free", pay, renew, [], [], null, null, null);

    [Fact]
    public void A_checkout_left_twenty_minutes_ago_is_someone_who_may_pay_now()
    {
        var facts = Facts(activeDays14: 3, daysSinceCheckout: 0, exits: [CheckoutExitReason.CardDeclined]);
        var person = Scored(facts, pay: 0.34);
        AdvisorMoment Left(int minutesAgo) => new(facts.UserId, AdvisorSignals.Checkout, Now.AddMinutes(-minutesAgo), "Pro Monthly");

        var alert = AdvisorSignals.ReadyToPay(person, [Left(30)], Now)!;

        Assert.Equal(AdvisorAlert.ReadyToPay, alert.Kind);
        Assert.Equal("Ada may pay now", alert.Title);
        Assert.Equal("Opened a checkout for Pro Monthly 30 minutes ago and left without paying (their card was declined). 34% chance of paying this month.", alert.Detail);
        Assert.Equal($"/advisor?person={facts.UserId}", alert.Url);
        // Still on the page (ten minutes), long gone (seven hours), a member, or someone who asked for no email: nothing.
        Assert.Null(AdvisorSignals.ReadyToPay(person, [Left(10)], Now));
        Assert.Null(AdvisorSignals.ReadyToPay(person, [Left(7 * 60)], Now));
        Assert.Null(AdvisorSignals.ReadyToPay(Scored(facts, renew: 0.5), [Left(30)], Now));
        Assert.Null(AdvisorSignals.ReadyToPay(Scored(facts with { EmailOptedOut = true }, pay: 0.34), [Left(30)], Now));
        // The same person an hour on is the same alert; three days on it may be told again.
        Assert.Equal(alert.Key, AdvisorSignals.ReadyToPay(person, [Left(30)], Now.AddHours(1))!.Key);
        Assert.NotEqual(alert.Key, AdvisorSignals.ReadyToPay(person, [new(facts.UserId, AdvisorSignals.Checkout, Now.AddDays(3).AddMinutes(-30))], Now.AddDays(3))!.Key);
    }

    [Fact]
    public void Meeting_the_paywall_counts_only_with_a_real_chance_of_paying()
    {
        var facts = Facts(activeDays14: 4, limit: true, finished: 3);
        var limit = new AdvisorMoment(facts.UserId, AdvisorSignals.Limit, Now.AddHours(-2));
        var taps = new AdvisorMoment(facts.UserId, AdvisorSignals.Locked, Now.AddMinutes(-40), Count: 3);

        Assert.Equal("Ada hit the free limit", AdvisorSignals.ReadyToPay(Scored(facts, pay: 0.2), [limit], Now)!.Title);
        Assert.Contains("2 hours ago", AdvisorSignals.ReadyToPay(Scored(facts, pay: 0.2), [limit], Now)!.Detail);
        Assert.Equal("Ada wants playback", AdvisorSignals.ReadyToPay(Scored(facts, pay: 0.2), [taps], Now)!.Title);
        Assert.Null(AdvisorSignals.ReadyToPay(Scored(facts, pay: 0.04), [limit, taps], Now));   // unlikely to pay: not worth a ring
        Assert.Null(AdvisorSignals.ReadyToPay(Scored(facts, pay: 0.2), [taps with { Count = 1 }], Now));   // one tap is a look
        Assert.Null(AdvisorSignals.ReadyToPay(Scored(facts, pay: 0.2), [], Now));
    }

    [Fact]
    public void A_paying_member_ending_soon_who_stopped_coming_is_going_quiet()
    {
        var quiet = Facts(activeDaysPrev14: 6, membership: Member(5)) with { DaysSinceActive = 16 };

        var alert = AdvisorSignals.GoingQuiet(Scored(quiet, renew: 0.12), Now)!;

        Assert.Equal("Ada’s Pro Monthly ends in 5 days", alert.Title);
        Assert.Equal("Not seen for 16 days; 12% chance they buy again.", alert.Detail);
        Assert.Equal(alert.Key, AdvisorSignals.GoingQuiet(Scored(quiet, renew: 0.12), Now.AddDays(2))!.Key);   // once per period
        Assert.Null(AdvisorSignals.GoingQuiet(Scored(quiet with { DaysSinceActive = 2 }, renew: 0.12), Now));   // still coming
        Assert.Null(AdvisorSignals.GoingQuiet(Scored(quiet, renew: 0.8), Now));   // likely to buy again
        Assert.Null(AdvisorSignals.GoingQuiet(Scored(Facts(membership: Member(30)), renew: 0.1), Now));   // a month off
        Assert.Null(AdvisorSignals.GoingQuiet(Scored(Facts(membership: Member(5, play: true)), renew: 0.1), Now));   // Google Play renews it
        Assert.Null(AdvisorSignals.GoingQuiet(Scored(Facts(membership: Member(5, paid: false)), renew: 0.1), Now));   // a gift
    }

    [Fact]
    public void Failures_ring_when_the_hour_is_far_worse_than_the_week()
    {
        IReadOnlyList<(string, int)> codes = [("TRANS_LINK_REFUSED", 4), ("JOB_LOST", 1)];

        var alert = AdvisorSignals.FailureSpike(5, 8, 10, 100, codes, Now)!;

        Assert.Equal("Transcriptions are failing", alert.Title);
        Assert.Equal("5 of 8 in the last hour failed (62%), against 10% this week. Most: YouTube refused the song (4).", alert.Detail);
        Assert.Contains("cookies", alert.NextStep);
        Assert.Equal("/transcriptions", alert.Url);
        Assert.Null(AdvisorSignals.FailureSpike(3, 4, 10, 100, codes, Now));     // three failures are not a spike
        Assert.Null(AdvisorSignals.FailureSpike(5, 20, 10, 100, codes, Now));    // a quarter failing is an ordinary hour
        Assert.Null(AdvisorSignals.FailureSpike(6, 10, 40, 100, codes, Now));    // a bad week already: not twice it
        Assert.NotNull(AdvisorSignals.FailureSpike(9, 10, 40, 100, codes, Now));
        Assert.Equal(alert.Key, AdvisorSignals.FailureSpike(5, 8, 10, 100, codes, Now.AddHours(1))!.Key);   // once in three hours
        Assert.NotEqual(alert.Key, AdvisorSignals.FailureSpike(5, 8, 10, 100, codes, Now.AddHours(3))!.Key);
    }

    [Fact]
    public void A_source_whose_sign_ups_pay_twice_as_often_is_worth_more_of_the_same()
    {
        AdvisorSourceDto Source(string name, int signups, int paid) => new(name, signups * 10, signups, signups, paid, 0.1, (double)paid / signups);

        var alerts = AdvisorSignals.SourcesThatConvert([Source("tiktok.com", 20, 6), Source("Google", 40, 1), Source("Unknown", 50, 20)], Now);

        var alert = Assert.Single(alerts);
        Assert.Equal("tiktok.com brings paying customers", alert.Title);
        Assert.Equal("6 of 20 sign-ups from tiktok.com paid (30%), against 12% overall in the last 60 days.", alert.Detail);
        Assert.Equal("/traffic", alert.Url);
        // Too few sign-ups overall, too few from the source, or one lucky payer: nothing to read.
        Assert.Empty(AdvisorSignals.SourcesThatConvert([Source("tiktok.com", 12, 6), Source("Google", 10, 1)], Now));
        Assert.Empty(AdvisorSignals.SourcesThatConvert([Source("tiktok.com", 8, 6), Source("Google", 40, 1)], Now));
        Assert.Empty(AdvisorSignals.SourcesThatConvert([Source("tiktok.com", 20, 1), Source("Google", 40, 0)], Now));
    }

    private static User AlertAdmin(TestHarness h)
    {
        var admin = User.CreateAdmin("Francis", "francis@notefusion.studio", "hash", Now.AddDays(-90));
        h.Db.Users.Add(admin);
        h.Db.WebPushSubscriptions.Add(WebPushSubscription.Create(admin.Id, "https://fcm.googleapis.com/fcm/send/console-1",
            "p", "a", null, Now, WebPushSubscription.ConsoleAudience));
        h.Db.DeviceTokens.Add(DeviceToken.Create(admin.Id, "ExponentPushToken[admin]", "android", 42, Now.AddDays(-1)));
        h.Db.SaveChanges();
        return admin;
    }

    private static AdvisorWatchHandlers Watch(TestHarness h, FakeClaude? claude = null, AdvisorSettings? settings = null)
        => new(h.Db, h.Clock, claude ?? new FakeClaude("{}", ready: false), settings ?? new AdvisorSettings(), new AdvisorBacktestCache(),
            new AdvisorSender(h, claude, settings), new InMemoryJobEvents(), h.WebPush, h.Push,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AdvisorWatchHandlers>.Instance);

    [Fact]
    public async Task The_pages_scored_half_is_read_once_a_minute_and_its_live_half_every_time()
    {
        using var h = new TestHarness(Now);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "Pro Monthly", 250_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        var ada = Seed(h, "ada@example.com", "Ada Obi", Now.AddDays(-9));
        Active(h, ada, 0, 1, 3);
        Checkout(h, ada, plan, Now.AddDays(-1));
        h.Db.SaveChanges();
        var page = new AdvisorPageCache();
        GetAdvisorQueryHandler Read() => new(h.Db, h.Clock, new FakeClaude("{}", ready: false), new AdvisorSettings(),
            new AdvisorBacktestCache(), new AdvisorSender(h, null, null), page);

        var first = (await Read().Handle(new GetAdvisorQuery(), default)).Value;
        Assert.Single(first.FollowUps);

        // Someone signs up and leaves a checkout a moment later: the live numbers say so at once, the lists within the minute.
        var ben = Seed(h, "ben@example.com", "Ben Eze", Now.AddMinutes(-30));
        Active(h, ben, 0);
        Checkout(h, ben, plan, Now.AddMinutes(-25));
        h.Db.SaveChanges();
        h.Clock.UtcNow = Now.AddSeconds(20);
        var soon = (await Read().Handle(new GetAdvisorQuery(), default)).Value;
        Assert.Equal(first.Pulse.SignupsToday + 1, soon.Pulse.SignupsToday);
        Assert.Single(soon.FollowUps);

        h.Clock.UtcNow = Now.AddSeconds(61);
        Assert.Equal(2, (await Read().Handle(new GetAdvisorQuery(), default)).Value.FollowUps.Count);

        // An admin's own tap (a follow-up sent, a note drafted) clears it: their page is never behind what they did.
        var cy = Seed(h, "cy@example.com", "Cy Bello", Now.AddMinutes(-30));
        Active(h, cy, 0);
        Checkout(h, cy, plan, Now.AddMinutes(-25));
        h.Db.SaveChanges();
        Assert.Equal(2, (await Read().Handle(new GetAdvisorQuery(), default)).Value.FollowUps.Count);
        page.Clear();
        Assert.Equal(3, (await Read().Handle(new GetAdvisorQuery(), default)).Value.FollowUps.Count);
    }

    [Fact]
    public async Task The_watch_counts_every_failed_transcription_whatever_the_reason()
    {
        using var h = new TestHarness(Now);
        AlertAdmin(h);
        var ada = Seed(h, "ada@example.com", "Ada Obi", Now.AddDays(-9));
        void Log(DateTime at, string? stage = null, string? code = null, bool failed = true)
        {
            var log = TranscriptionLog.Accept($"job-{Guid.NewGuid():N}",
                new TranscriptionLog.Request(TranscriptionLog.AccountOrigin, ada.Id, null, "app", "upload", "melody"), at);
            if (failed)
                log.Fail(at.AddMinutes(2), "It did not come out.", stage, code);
            else
                log.Finish(at.AddMinutes(2), 30, "C major", 90, 20, 0.9, null, null, false);
            h.Db.TranscriptionLogs.Add(log);
        }
        // A calm week: forty came out. Then, in the last hour, a link refused twice and three recordings that failed
        // with no code on their job rows at all; one came out. One was sent 61 minutes ago and failed inside the hour.
        for (var i = 0; i < 40; i++)
            Log(Now.AddDays(-2).AddMinutes(i), failed: false);
        Log(Now.AddMinutes(-61), "decode");
        Log(Now.AddMinutes(-40), "decode");
        Log(Now.AddMinutes(-30), "decode");
        Log(Now.AddMinutes(-20), "download", "refused");
        Log(Now.AddMinutes(-10), "download", "refused");
        Log(Now.AddMinutes(-15), failed: false);
        h.Db.SaveChanges();

        var run = (await Watch(h).Handle(new WatchAdvisorCommand(), default)).Value;

        Assert.Equal(1, run.Raised);
        var alert = Assert.Single(h.Db.AdvisorAlerts);
        Assert.Equal((AdvisorAlert.FailureSpike, "Transcriptions are failing"), (alert.Kind, alert.Title));
        Assert.StartsWith("5 of 6 in the last hour failed (83%), against 11% this week. Most: decode (3).", alert.Detail);
    }

    [Fact]
    public async Task The_watch_tells_the_admins_once_of_a_checkout_left_and_has_the_note_drafted()
    {
        using var h = new TestHarness(Now);
        AlertAdmin(h);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "Pro Monthly", 250_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        var ada = Seed(h, "ada@example.com", "Ada Obi", Now.AddDays(-9));
        Active(h, ada, 0, 1, 3);
        Checkout(h, ada, plan, Now.AddMinutes(-30));
        var ben = Seed(h, "ben@example.com", "Ben Eze", Now.AddDays(-9));
        Checkout(h, ben, plan, Now.AddMinutes(-5));   // still on the page
        h.Db.SaveChanges();
        var claude = new FakeClaude(ReadingJson);

        var run = (await Watch(h, claude).Handle(new WatchAdvisorCommand(), default)).Value;

        Assert.Equal(new AdvisorWatchRun(1, 1, 1), run);
        var alert = Assert.Single(h.Db.AdvisorAlerts);
        Assert.Equal((AdvisorAlert.ReadyToPay, ada.Id, "Ada may pay now"), (alert.Kind, alert.UserId, alert.Title));
        Assert.NotNull(alert.DraftedAtUtc);
        var (_, console) = Assert.Single(h.WebPush.SentToConsole);
        Assert.Equal(("Ada may pay now", $"/advisor?person={ada.Id}", "advisor"), (console.Title, console.Url, console.Kind));
        var phone = Assert.Single(h.Push.DeviceSends);
        Assert.Equal((console.Title, "admin-activity"), (phone.Message.Title, phone.Message.ChannelId));
        Assert.DoesNotContain("ada@example.com", claude.Asks[0].Text, StringComparison.Ordinal);

        // The page shows it, drafted; the badge counts it; a second look tells nothing twice.
        var shown = Assert.Single(await AdvisorWatchHandlers.OpenAsync(h.Db, Now, default));
        Assert.True(shown.Drafted);
        Assert.Equal(new AdvisorWatchRun(0, 0, 0), (await Watch(h, claude).Handle(new WatchAdvisorCommand(), default)).Value);
        Assert.Single(h.WebPush.SentToConsole);

        // Ben's checkout is twenty minutes old by the next look: his turn.
        h.Clock.UtcNow = Now.AddMinutes(15);
        Assert.Equal(1, (await Watch(h, claude).Handle(new WatchAdvisorCommand(), default)).Value.Raised);

        // Put away, it leaves the page; and one who has paid since needs no alert.
        Assert.True((await Watch(h).Handle(new DismissAdvisorAlertCommand(alert.Id), default)).IsSuccess);
        Pay(h, ben, plan, Now.AddMinutes(20));
        h.Db.SaveChanges();
        Assert.Empty(await AdvisorWatchHandlers.OpenAsync(h.Db, Now.AddMinutes(30), default));
    }

    [Fact]
    public async Task At_night_an_alert_waits_and_the_morning_tells_what_gathered()
    {
        using var h = new TestHarness(Now);
        AlertAdmin(h);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "Pro Monthly", 250_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        // 23:30 in Lagos: three people leave a checkout.
        h.Clock.UtcNow = new DateTime(2026, 11, 25, 22, 30, 0, DateTimeKind.Utc);
        foreach (var name in new[] { "Ada", "Ben", "Chi" })
        {
            var user = Seed(h, $"{name.ToLowerInvariant()}@example.com", $"{name} Obi", Now.AddDays(-9));
            Checkout(h, user, plan, h.Clock.UtcNow.AddMinutes(-30));
        }
        h.Db.SaveChanges();

        var night = (await Watch(h).Handle(new WatchAdvisorCommand(), default)).Value;

        Assert.Equal(new AdvisorWatchRun(3, 0, 0), night);   // raised, nobody woken, and no Claude to draft
        Assert.Empty(h.WebPush.SentToConsole);

        // 07:15 in Lagos: one notification for the three.
        h.Clock.UtcNow = new DateTime(2026, 11, 26, 6, 15, 0, DateTimeKind.Utc);
        var morning = (await Watch(h).Handle(new WatchAdvisorCommand(), default)).Value;

        Assert.Equal(3, morning.Pushed);
        var (_, summary) = Assert.Single(h.WebPush.SentToConsole);
        Assert.Equal("3 things need you", summary.Title);
        Assert.Contains("Ada may pay now", summary.Body);
        Assert.Equal("/advisor", summary.Url);
        Assert.All(h.Db.AdvisorAlerts, a => Assert.NotNull(a.PushedAtUtc));
    }

    [Fact]
    public async Task The_days_notifications_are_capped_and_the_rest_wait_on_the_page()
    {
        using var h = new TestHarness(Now);
        AlertAdmin(h);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "Pro Monthly", 250_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        var settings = new AdvisorSettings { AlertPushesPerDay = 1 };
        Checkout(h, Seed(h, "ada@example.com", "Ada Obi", Now.AddDays(-9)), plan, Now.AddMinutes(-30));
        h.Db.SaveChanges();
        Assert.Equal(1, (await Watch(h, settings: settings).Handle(new WatchAdvisorCommand(), default)).Value.Pushed);

        h.Clock.UtcNow = Now.AddHours(1);
        Checkout(h, Seed(h, "ben@example.com", "Ben Eze", Now.AddDays(-9)), plan, Now.AddMinutes(20));
        h.Db.SaveChanges();
        var second = (await Watch(h, settings: settings).Handle(new WatchAdvisorCommand(), default)).Value;

        Assert.Equal((1, 0), (second.Raised, second.Pushed));
        Assert.Single(h.WebPush.SentToConsole);
        Assert.Equal(2, (await AdvisorWatchHandlers.OpenAsync(h.Db, h.Clock.UtcNow, default)).Count);
    }

    private static async Task<AdvisorPersonDto> Person(TestHarness h, Guid id)
    {
        var result = await Handler(h).Handle(new GetAdvisorPersonQuery(id), default);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    private static GetAdvisorQueryHandler Handler(TestHarness h, IClaude? claude = null, AdvisorSettings? settings = null)
        => new(h.Db, h.Clock, claude ?? new FakeClaude("{}", ready: false), settings ?? new AdvisorSettings(),
            new AdvisorBacktestCache(), new AdvisorSender(h, claude, settings));

    private static AdvisorClaudeHandlers Claude(TestHarness h, FakeClaude claude, AdvisorSettings? settings = null)
        => new(h.Db, h.Clock, claude, new StubCurrentUser(Guid.NewGuid(), UserRole.Admin), settings ?? new AdvisorSettings(),
            new AdvisorBacktestCache(), new AdvisorSender(h, claude, settings), new InMemoryJobEvents(), h.WebPush, new AdvisorDriversCache());

    private static SendAdvisorFollowUpCommandHandler Send(TestHarness h, User admin)
        => new(h.Db, h.Clock, new StubCurrentUser(admin.Id, UserRole.Admin, admin.Email, admin.FullName), h.Email, h.AuditAs(admin),
            new OutreachSettings { FounderName = "Francis", ReplyTo = "founder@example.com", ApiBaseUrl = "https://api.example.com" },
            new HmacEmailUnsubscribeTokens(h.Keys));

    /// <summary>The Advisor's nested requests, to real handlers on the harness.</summary>
    internal sealed class AdvisorSender(TestHarness h, IClaude? claude, AdvisorSettings? settings) : ISender
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
            => request switch
            {
                GetAdvisorQuery q => (Task<TResponse>)(object)Handler(h, claude, settings).Handle(q, cancellationToken),
                GetAdvisorPersonQuery q => (Task<TResponse>)(object)Handler(h, claude, settings).Handle(q, cancellationToken),
                DraftAdvisorReadingCommand q => (Task<TResponse>)(object)Claude(h, (FakeClaude)claude!, settings).Handle(q, cancellationToken),
                WriteAdvisorDecisionsCommand q => (Task<TResponse>)(object)new AdvisorDecisionsHandlers(h.Db, h.Clock, claude!,
                    new StubCurrentUser(Guid.NewGuid(), UserRole.Admin), settings ?? new AdvisorSettings(), new AdvisorDriversCache(), h.WebPush)
                    .Handle(q, cancellationToken),
                GetTrafficQuery q => (Task<TResponse>)(object)new GetTrafficQueryHandler(h.Db, h.Clock).Handle(q, cancellationToken),
                GetTrafficLiveQuery q => (Task<TResponse>)(object)new GetTrafficQueryHandler(h.Db, h.Clock).Handle(q, cancellationToken),
                GetGrowthQuery q => (Task<TResponse>)(object)new GetGrowthQueryHandler(h.Db, h.Clock, new AppReleaseSettings()).Handle(q, cancellationToken),
                _ => throw new NotSupportedException($"{request.GetType().Name} is not wired into the Advisor's test sender."),
            };

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest
            => throw new NotSupportedException();

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    private static User Seed(TestHarness h, string email, string name, DateTime at)
    {
        var user = User.Create(name, email, "hash", at);
        user.RecordCountry("NG");
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    /// <summary>Something done on each of these days ago.</summary>
    private static void Active(TestHarness h, User user, params int[] daysAgo)
    {
        foreach (var d in daysAgo)
            h.Db.UserActivities.Add(UserActivity.Record(user.Id, "library.opened", null, "web", Now.AddDays(-d)));
    }

    private static PaymentTransaction Checkout(TestHarness h, User user, Plan plan, DateTime at)
    {
        var reference = $"NF_{Guid.NewGuid():N}";
        var tx = PaymentTransaction.Create(user.Id, plan.Id, PaymentProvider.Paystack, $"checkout:{reference}", reference, plan.AmountMinor, plan.Currency, at);
        h.Db.PaymentTransactions.Add(tx);
        return tx;
    }

    private static void Pay(TestHarness h, User user, Plan plan, DateTime at)
    {
        var tx = Checkout(h, user, plan, at.AddMinutes(-5));
        tx.AttachCheckout("ps_" + tx.Reference, "https://checkout.example/" + tx.Reference, null, at.AddMinutes(-4));
        tx.MarkVerified("ps_" + tx.Reference, null, at);
        tx.MarkCompleted(at);
        var reason = plan.Interval == BillingInterval.NotesPack ? LedgerEntryReason.AssistantCredits : LedgerEntryReason.SubscriptionCharge;
        h.Db.LedgerEntries.Add(LedgerEntry.Create(user.Id, tx.Id, LedgerDirection.Credit, reason, plan.AmountMinor, plan.Currency, plan.Name, at));
    }
}
