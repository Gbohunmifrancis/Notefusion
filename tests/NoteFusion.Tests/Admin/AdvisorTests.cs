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
            new AdvisorBacktestCache(), new AdvisorSender(h, claude, settings), new InMemoryJobEvents(), h.WebPush);

    private static SendAdvisorFollowUpCommandHandler Send(TestHarness h, User admin)
        => new(h.Db, h.Clock, new StubCurrentUser(admin.Id, UserRole.Admin, admin.Email, admin.FullName), h.Email, h.AuditAs(admin),
            new OutreachSettings { FounderName = "Francis", ReplyTo = "founder@example.com", ApiBaseUrl = "https://api.example.com" },
            new HmacEmailUnsubscribeTokens(h.Keys));

    /// <summary>The Advisor's nested requests, to real handlers on the harness.</summary>
    private sealed class AdvisorSender(TestHarness h, IClaude? claude, AdvisorSettings? settings) : ISender
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
            => request switch
            {
                GetAdvisorQuery q => (Task<TResponse>)(object)Handler(h, claude, settings).Handle(q, cancellationToken),
                GetAdvisorPersonQuery q => (Task<TResponse>)(object)Handler(h, claude, settings).Handle(q, cancellationToken),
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
        h.Db.LedgerEntries.Add(LedgerEntry.Create(user.Id, tx.Id, LedgerDirection.Credit, LedgerEntryReason.SubscriptionCharge, plan.AmountMinor, plan.Currency, plan.Name, at));
    }
}
