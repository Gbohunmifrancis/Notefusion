using NSubstitute;
using NoteFusion.Application.Admin.Attention;
using NoteFusion.Application.Admin.ConsoleAlerts;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Common;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>
/// The console's unread badges (videos ready to post, feedback to answer, mail since the last look) and the alerts that
/// ring for the first two (mail rings from the inbox watch).
/// </summary>
public class AdminAttentionTests
{
    private static readonly DateTime Now = new(2026, 11, 2, 12, 0, 0, DateTimeKind.Utc);
    private static readonly SocialMediaItem Video = new("social/v.mp4", "https://media.example/v.mp4", "video", "video/mp4", 1000);

    private static User Admin(TestHarness h)
    {
        var admin = User.CreateAdmin("Francis Gbohunmi", "francis@notefusion.studio", h.Hasher.Hash("pw"), Now.AddDays(-90));
        h.Db.Users.Add(admin);
        h.Db.WebPushSubscriptions.Add(WebPushSubscription.Create(admin.Id, "https://fcm.googleapis.com/fcm/send/console-1",
            "p", "a", null, Now, WebPushSubscription.ConsoleAudience));
        h.Db.SaveChanges();
        return admin;
    }

    private static User Person(TestHarness h, string name)
    {
        var user = User.Create(name, $"{name.ToLowerInvariant().Replace(' ', '.')}@example.com", h.Hasher.Hash("pw"), Now.AddDays(-30));
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static void Add(TestHarness h, UserFeedback row)
    {
        h.Db.UserFeedback.Add(row);
        h.Db.SaveChanges();
    }

    private static async Task<AdminAttentionDto> Badges(TestHarness h, User admin, IAdminInboxNewest? mail = null)
        => (await new GetAdminAttentionQueryHandler(h.Db, new StubCurrentUser(admin.Id, UserRole.Admin), h.Clock, mail ?? new InMemoryAdminInboxNewest())
            .Handle(new GetAdminAttentionQuery(), default)).Value;

    private static Task Seen(TestHarness h, User admin, string area)
        => new MarkAdminSeenCommandHandler(h.Db, new StubCurrentUser(admin.Id, UserRole.Admin), h.Clock).Handle(new MarkAdminSeenCommand(area), default);

    [Fact]
    public async Task Feedback_that_wants_an_answer_counts_until_the_admin_opens_feedback()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var ada = Person(h, "Ada Obi");
        Add(h, UserFeedback.Feedback(ada.Id, "bug", "Crashed on save", "app", null, null, Now.AddHours(-3)));
        Add(h, UserFeedback.Rate(ada.Id, 2, "Too slow on my phone", "app", null, null, Now.AddHours(-2)));
        // Never asks for an answer: a happy rating, a star with no words, where they heard of us, an admin's own test.
        Add(h, UserFeedback.Rate(ada.Id, 5, "Love it", "app", null, null, Now.AddHours(-2)));
        Add(h, UserFeedback.Rate(Person(h, "Bola").Id, 1, null, "app", null, null, Now.AddHours(-2)));
        Add(h, UserFeedback.HeardAbout(Person(h, "Chidi").Id, "church", null, "web", null, Now.AddHours(-2)));
        Add(h, UserFeedback.Feedback(admin.Id, "other", "Testing", "web", null, null, Now.AddHours(-1)));
        // Older than a first look reaches.
        Add(h, UserFeedback.Feedback(ada.Id, "idea", "Dark staff", "app", null, null, Now.AddDays(-8)));

        Assert.Equal(2, (await Badges(h, admin)).FeedbackNew);

        await Seen(h, admin, AdminSeen.Feedback);
        Assert.Equal(0, (await Badges(h, admin)).FeedbackNew);

        h.Clock.UtcNow = Now.AddMinutes(5);
        Add(h, UserFeedback.Feedback(ada.Id, "payments", "Charged twice", "web", null, null, Now.AddMinutes(4)));
        Assert.Equal(1, (await Badges(h, admin)).FeedbackNew);
    }

    [Fact]
    public async Task Mail_counts_what_arrived_since_the_admin_last_opened_mail()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var mail = new InMemoryAdminInboxNewest();
        mail.Note([(Guid.NewGuid(), Now.AddHours(-2)), (Guid.NewGuid(), Now.AddMinutes(-10)), (Guid.NewGuid(), Now.AddDays(-9))]);

        Assert.Equal(2, (await Badges(h, admin, mail)).MailNew);
        await Seen(h, admin, AdminSeen.Mail);
        Assert.Equal(0, (await Badges(h, admin, mail)).MailNew);

        mail.Note([(Guid.NewGuid(), Now.AddMinutes(1))]);
        Assert.Equal(1, (await Badges(h, admin, mail)).MailNew);
    }

    [Fact]
    public async Task Videos_waiting_for_a_person_count_until_they_are_sent_or_dismissed()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var ready = SocialPost.Ready("Hum a hymn", [Video], admin.Id, Now.AddHours(-1));
        var dismissed = SocialPost.Ready("Old one", [Video], admin.Id, Now.AddHours(-2));
        dismissed.Dismiss(Now.AddHours(-1));
        var draft = SocialPost.Schedule("In the inbox", [Video], [SocialPlatform.TikTok], Now.AddHours(-3), admin.Id, Now.AddHours(-3), automatic: true);
        draft.Targets.Single().SentToInbox(Now.AddHours(-2), Now.AddHours(-1));
        var posted = SocialPost.Schedule("Posted", [Video], [SocialPlatform.TikTok], Now.AddHours(-3), admin.Id, Now.AddHours(-3), automatic: true);
        posted.Targets.Single().Published("1", null, Now.AddHours(-2));
        h.Db.SocialPosts.AddRange(ready, dismissed, draft, posted);
        h.Db.SaveChanges();

        Assert.Equal(2, (await Badges(h, admin)).SocialReady);

        ready.Send([SocialPlatform.Instagram], admin.Id, Now);
        h.Db.SaveChanges();
        Assert.Equal(1, (await Badges(h, admin)).SocialReady);
    }

    [Fact]
    public async Task Only_the_pages_with_news_have_a_seen_mark()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var result = await new MarkAdminSeenCommandHandler(h.Db, new StubCurrentUser(admin.Id, UserRole.Admin), h.Clock)
            .Handle(new MarkAdminSeenCommand("social"), default);
        Assert.True(result.IsFailure);
        await Seen(h, admin, "FEEDBACK");
        await Seen(h, admin, "feedback");   // the same row, moved on
        Assert.Single(h.Db.AdminSeen);
    }

    private static PaymentTransaction Paid(TestHarness h, User who, Plan plan, DateTime at)
    {
        var id = Guid.NewGuid().ToString("N");
        var tx = PaymentTransaction.Create(who.Id, plan.Id, PaymentProvider.Paystack, "idem-" + id, "ref-" + id, plan.AmountMinor, plan.Currency, at);
        tx.AttachCheckout("ps_" + id, "https://checkout.paystack.com/" + id, null, at);
        tx.MarkVerified("ps_" + id, null, at);
        tx.MarkCompleted(at);
        h.Db.PaymentTransactions.Add(tx);
        h.Db.AdminPaymentAlerts.Add(AdminPaymentAlert.Claim(tx.Id, at));
        h.Db.SaveChanges();
        return tx;
    }

    [Fact]
    public async Task Payments_count_until_the_admin_opens_payments_and_the_bell_says_them_as_the_push_does()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_ngn", "NoteFusion Pro (Monthly)", 750_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        h.Db.SaveChanges();
        var ada = Person(h, "Ada Obi");
        Paid(h, Person(h, "Old Payer"), plan, Now.AddDays(-8));   // before a first look reaches
        var first = Paid(h, Person(h, "Bola Ade"), plan, Now.AddHours(-2));
        var newest = Paid(h, ada, plan, Now.AddMinutes(-5));

        var badges = await Badges(h, admin);
        Assert.Equal(2, badges.PaymentsNew);
        Assert.Equal([newest.Id, first.Id], badges.Payments!.Select(p => p.Id));
        Assert.StartsWith("₦7,500 · Pro Monthly", badges.Payments![0].Title);
        Assert.Contains("Ada Obi", badges.Payments![0].Body);

        await Seen(h, admin, AdminSeen.Payments);
        badges = await Badges(h, admin);
        Assert.Equal(0, badges.PaymentsNew);
        Assert.Empty(badges.Payments!);
    }

    [Fact]
    public async Task Payments_that_need_a_look_and_failed_webhooks_count_until_they_are_put_right()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly_usd", "NoteFusion Pro (Monthly)", 999, "USD", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        var ada = Person(h, "Ada Obi");
        var stranded = PaymentTransaction.Create(ada.Id, plan.Id, PaymentProvider.Paystack, "i1", "r1", 999, "USD", Now.AddHours(-3));
        stranded.AttachCheckout("ps_1", "https://checkout.paystack.com/1", null, Now.AddHours(-3));
        stranded.MarkVerified("ps_1", null, Now.AddHours(-3));             // paid, no Pro
        var stuck = PaymentTransaction.Create(ada.Id, plan.Id, PaymentProvider.Paystack, "i2", "r2", 999, "USD", Now.AddHours(-3));
        stuck.AttachCheckout("ps_2", "https://checkout.paystack.com/2", null, Now.AddHours(-3));   // stuck past the grace window
        var open = PaymentTransaction.Create(ada.Id, plan.Id, PaymentProvider.Paystack, "i3", "r3", 999, "USD", Now.AddMinutes(-1));
        open.AttachCheckout("ps_3", "https://checkout.paystack.com/3", null, Now.AddMinutes(-1));   // still being paid
        h.Db.PaymentTransactions.AddRange(stranded, stuck, open);
        var failed = WebhookEvent.Receive(PaymentProvider.Paystack, "evt-1", "charge.success", "r1", "{}", Now.AddHours(-1));
        failed.RecordFailure("boom", 1, Now.AddHours(-1));
        h.Db.WebhookEvents.AddRange(failed, WebhookEvent.Receive(PaymentProvider.Paystack, "evt-2", "charge.success", "r3", "{}", Now));
        h.Db.SaveChanges();

        await Seen(h, admin, AdminSeen.Payments);   // opening the page does not clear work
        var badges = await Badges(h, admin);
        Assert.Equal(2, badges.PaymentsNeedLook);
        Assert.Equal(1, badges.WebhooksFailed);
        Assert.Equal(0, badges.PaymentsNew);
    }

    private static async Task<IReadOnlyList<HealthProblemDto>> Health(TestHarness h, User admin, ITranscriptionApi transcriber,
        IWorkerHeartbeatTracker? heartbeats, AdminHealthMemory memory)
        => (await new GetAdminAttentionQueryHandler(h.Db, new StubCurrentUser(admin.Id, UserRole.Admin), h.Clock, new InMemoryAdminInboxNewest(),
                null, transcriber, heartbeats, memory)
            .Handle(new GetAdminAttentionQuery(), default)).Value.Health!;

    [Fact]
    public async Task All_well_says_nothing_about_health()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var transcriber = Substitute.For<ITranscriptionApi>();
        transcriber.PingAsync(Arg.Any<CancellationToken>()).Returns(Result.Success(12));
        var tracker = new WorkerHeartbeatTracker(h.Clock);
        tracker.RecordHeartbeat("Outreach", 10);

        Assert.Empty(await Health(h, admin, transcriber, tracker, new AdminHealthMemory()));
    }

    [Fact]
    public async Task Rejected_youtube_cookies_are_a_problem_until_fresh_ones_are_in()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var transcriber = Substitute.For<ITranscriptionApi>();
        transcriber.PingAsync(Arg.Any<CancellationToken>()).Returns(Result.Success(12));
        transcriber.GetLinkHealthAsync(Arg.Any<CancellationToken>()).Returns(
            Result.Success(new LinkHealth(true, "rejected", Now.AddHours(-3), "YouTube says the cookies are no longer valid")));

        var problem = Assert.Single(await Health(h, admin, transcriber, null, new AdminHealthMemory()));
        Assert.Equal("youtube-cookies", problem.Key);
        Assert.Equal("YouTube links are failing", problem.Title);
        Assert.Contains("09:00 UTC", problem.Detail);
        Assert.Contains("YTDLP_COOKIES", problem.Detail);

        // Accepted again, not yet tried, none mounted, or the worker not saying: no problem.
        foreach (var fine in new[]
                 {
                     Result.Success(new LinkHealth(true, "ok", Now, null)),
                     Result.Success(new LinkHealth(true, "unknown", null, null)),
                     Result.Success(new LinkHealth(false, "rejected", Now, null)),
                     Result.Failure<LinkHealth>(Error.Network("Api.Links", "The transcription service is unavailable.")),
                 })
        {
            transcriber.GetLinkHealthAsync(Arg.Any<CancellationToken>()).Returns(fine);
            Assert.Empty(await Health(h, admin, transcriber, null, new AdminHealthMemory()));
        }
    }

    [Fact]
    public async Task The_transcriber_is_down_only_after_two_looks_in_a_row_and_is_read_once_a_minute()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var transcriber = Substitute.For<ITranscriptionApi>();
        transcriber.PingAsync(Arg.Any<CancellationToken>()).Returns(Result.Failure<int>(Error.Network("Api.Ping", "Transcription service returned 502.")));
        var memory = new AdminHealthMemory();

        Assert.Empty(await Health(h, admin, transcriber, null, memory));   // one dropped ping is not an outage
        Assert.Empty(await Health(h, admin, transcriber, null, memory));   // and within the minute it is not asked again
        await transcriber.Received(1).PingAsync(Arg.Any<CancellationToken>());

        h.Clock.UtcNow = Now.AddMinutes(2);
        var down = Assert.Single(await Health(h, admin, transcriber, null, memory));
        Assert.Equal("transcriber", down.Key);
        Assert.Contains("Since 12:00 UTC", down.Detail);

        transcriber.PingAsync(Arg.Any<CancellationToken>()).Returns(Result.Success(9));
        h.Clock.UtcNow = Now.AddMinutes(4);
        Assert.Empty(await Health(h, admin, transcriber, null, memory));
    }

    [Fact]
    public async Task Payments_waiting_to_be_applied_and_a_worker_that_failed_are_down()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var transcriber = Substitute.For<ITranscriptionApi>();
        transcriber.PingAsync(Arg.Any<CancellationToken>()).Returns(Result.Success(12));
        h.Db.WebhookEvents.AddRange(
            WebhookEvent.Receive(PaymentProvider.Paystack, "evt-1", "charge.success", "r1", "{}", Now.AddMinutes(-20)),
            WebhookEvent.Receive(PaymentProvider.Paystack, "evt-2", "charge.success", "r2", "{}", Now.AddMinutes(-1)),    // still on its way
            WebhookEvent.Receive(PaymentProvider.Bachs, "evt-3", "checkout.expired", "r3", "{}", Now.AddMinutes(-20))); // no money moved
        h.Db.SaveChanges();
        var tracker = new WorkerHeartbeatTracker(h.Clock);
        tracker.RecordHeartbeat("Outreach", 10, "Failed", "Resend refused the key.");
        tracker.RecordHeartbeat("SocialPosts", 10, "Healthy");

        var problems = await Health(h, admin, transcriber, tracker, new AdminHealthMemory());
        Assert.Equal(["webhook-backlog", "worker-Outreach"], problems.Select(p => p.Key));
        Assert.StartsWith("1 payment notice waiting", problems[0].Detail);
        Assert.Equal("Resend refused the key.", problems[1].Detail);

        h.Clock.UtcNow = Now + AdminHealthProblems.FailedRunFor + TimeSpan.FromMinutes(1);   // an old failure is no news
        Assert.DoesNotContain(await Health(h, admin, transcriber, tracker, new AdminHealthMemory()), p => p.Key == "worker-Outreach");
    }

    private static Task<NoteFusion.Shared.Results.Result<AdminConsoleAlertRun>> Alerts(TestHarness h)
        => new SendAdminConsoleAlertsCommandHandler(h.Db, h.WebPush)
            .Handle(new SendAdminConsoleAlertsCommand(Now.AddMinutes(-1), Now, new Dictionary<string, DateTime>()), default);

    [Fact]
    public async Task New_feedback_and_a_ready_video_ring_the_admins_console()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var ada = Person(h, "Ada Obi");
        var row = UserFeedback.Feedback(ada.Id, "bug", "Crashed on save", "app", null, null, Now.AddSeconds(-30)).From("Android app");
        Add(h, row);
        Add(h, UserFeedback.Rate(ada.Id, 5, "Love it", "app", null, null, Now.AddSeconds(-20)));   // no answer wanted
        var video = SocialPost.Ready("Hum a hymn and get the solfa", [Video], admin.Id, Now.AddSeconds(-10));
        var draft = SocialPost.Schedule("Draft", [Video], [SocialPlatform.TikTok], Now.AddHours(-1), admin.Id, Now.AddHours(-1), automatic: true);
        draft.Targets.Single().SentToInbox(Now.AddSeconds(-5), Now.AddHours(1));
        h.Db.SocialPosts.AddRange(video, draft);
        h.Db.SaveChanges();

        var run = (await Alerts(h)).Value;

        Assert.Equal([$"feedback:{row.Id}", $"social-ready:{video.Id}", $"tiktok-inbox:{draft.Id}"], run.Alerted);
        var pushes = h.WebPush.SentToConsole.Select(p => p.Notification).ToList();
        Assert.Equal(("Feedback · Ada Obi", "Bug, Android app: Crashed on save", "/feedback"), (pushes[0].Title, pushes[0].Body, pushes[0].Url));
        Assert.Equal(("A video is ready to post", "/social"), (pushes[1].Title, pushes[1].Url));
        Assert.Equal(("A TikTok draft is ready", "/social"), (pushes[2].Title, pushes[2].Url));
        Assert.All(h.WebPush.SentToConsole, p => Assert.Equal(admin.Id, p.UserId));
    }

    [Fact]
    public async Task Several_pieces_of_feedback_are_one_notification()
    {
        using var h = new TestHarness(Now);
        Admin(h);
        foreach (var name in new[] { "Ada Obi", "Bola Ade", "Chidi Eze", "Dayo Ola" })
            Add(h, UserFeedback.Feedback(Person(h, name).Id, "idea", "More hymns", "web", null, null, Now.AddSeconds(-30)));

        await Alerts(h);

        var push = Assert.Single(h.WebPush.SentToConsole).Notification;
        Assert.Equal("4 new feedback to answer", push.Title);
        Assert.StartsWith("From ", push.Body);
        Assert.EndsWith("and others.", push.Body);
    }
}
