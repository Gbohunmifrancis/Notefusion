using NSubstitute;
using NoteFusion.Application.Admin.ConsoleAlerts;
using NoteFusion.Application.Admin.PaymentAlerts;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Push.Commands;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>
/// The console's alerts: failed payment attempts, a wave of accounts, one inbox making several, and floods of
/// transcriptions, each to the admins' console browsers only and at most once per cooldown; admins' own never counted.
/// </summary>
public class AdminConsoleAlertTests
{
    private static readonly DateTime Now = new(2026, 10, 25, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Dictionary<string, DateTime> NoneYet = new();

    private static readonly AdminConsoleAlertSettings Settings = new()
    {
        SignupBurst = 3, SignupWindowMinutes = 15, InboxBurst = 2, JobBurstPerSender = 4, JobBurstTotal = 8, JobWindowMinutes = 10,
    };

    private static User Admin(TestHarness h, bool consoleSubscribed = true)
    {
        var admin = User.CreateAdmin("Francis", "francis@notefusion.studio", h.Hasher.Hash("pw"), Now.AddDays(-90));
        h.Db.Users.Add(admin);
        if (consoleSubscribed)
            h.Db.WebPushSubscriptions.Add(WebPushSubscription.Create(admin.Id, "https://fcm.googleapis.com/fcm/send/console-1",
                "p", "a", null, Now, WebPushSubscription.ConsoleAudience));
        h.Db.SaveChanges();
        return admin;
    }

    private static User Person(TestHarness h, string email, DateTime at)
    {
        var user = User.Create(email.Split('@')[0], email, h.Hasher.Hash("pw"), at);
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static Task<NoteFusion.Shared.Results.Result<AdminConsoleAlertRun>> Run(TestHarness h, IReadOnlyDictionary<string, DateTime>? last = null)
        => new SendAdminConsoleAlertsCommandHandler(h.Db, h.WebPush, Settings)
            .Handle(new SendAdminConsoleAlertsCommand(Now.AddMinutes(-1), Now, last ?? NoneYet), default);

    [Fact]
    public async Task A_failed_payment_attempt_reaches_the_admins_console_with_who_and_how_much()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var ada = Person(h, "ada@example.com", Now.AddDays(-3));
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly", "Pro Monthly", 750_000, "NGN", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        var payment = PaymentTransaction.Create(ada.Id, plan.Id, PaymentProvider.Paystack, "idem-1", "ref-1", 750_000, "NGN", Now.AddMinutes(-5));
        payment.MarkFailed("Card declined", Now.AddSeconds(-30));
        h.Db.PaymentTransactions.Add(payment);
        await h.Db.SaveChangesAsync();

        var run = (await Run(h)).Value;

        Assert.Equal(1, run.FailedPayments);
        var (to, push) = Assert.Single(h.WebPush.SentToConsole);
        Assert.Equal(admin.Id, to);
        Assert.StartsWith("Payment failed · ₦7,500", push.Title);
        Assert.Contains("ada", push.Body);
        Assert.Equal($"/payments/{payment.Id}", push.Url);
        Assert.Empty(h.WebPush.Sent);   // never the web app's browsers
    }

    [Fact]
    public async Task Rejected_youtube_cookies_ring_the_console_and_the_phones_once_a_day_until_put_right()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        h.Db.DeviceTokens.Add(DeviceToken.Create(admin.Id, "ExponentPushToken[admin]", "android", 42, Now.AddDays(-1)));
        await h.Db.SaveChangesAsync();
        var transcriber = Substitute.For<ITranscriptionApi>();
        transcriber.GetLinkHealthAsync(Arg.Any<CancellationToken>()).Returns(
            Result.Success(new LinkHealth(true, "rejected", Now.AddMinutes(-2), "YouTube says the cookies are no longer valid")));
        Task<Result<AdminConsoleAlertRun>> Cookies(IReadOnlyDictionary<string, DateTime>? last = null)
            => new SendAdminConsoleAlertsCommandHandler(h.Db, h.WebPush, Settings, transcriber, h.Push)
                .Handle(new SendAdminConsoleAlertsCommand(Now.AddMinutes(-1), Now, last ?? NoneYet), default);

        var run = (await Cookies()).Value;

        Assert.Equal([SendAdminConsoleAlertsCommandHandler.CookiesKey], run.Alerted);
        var (to, push) = Assert.Single(h.WebPush.SentToConsole);
        Assert.Equal(admin.Id, to);
        Assert.Equal("YouTube links are failing", push.Title);
        Assert.Contains("YTDLP_COOKIES", push.Body);
        Assert.Equal("/health", push.Url);
        Assert.True(push.Title.Length <= 40 && push.Body.Length <= 90, $"{push.Title.Length}/{push.Body.Length}");
        var phone = Assert.Single(h.Push.DeviceSends);
        Assert.Equal(["ExponentPushToken[admin]"], phone.Tokens);
        Assert.Equal(push.Title, phone.Message.Title);
        Assert.Equal("admin-activity", phone.Message.ChannelId);

        // Rang an hour ago: quiet, and the worker is not even asked. A day on, still rejected: once more.
        var rang = new Dictionary<string, DateTime> { [SendAdminConsoleAlertsCommandHandler.CookiesKey] = Now.AddHours(-1) };
        transcriber.ClearReceivedCalls();
        Assert.Empty((await Cookies(rang)).Value.Alerted);
        await transcriber.DidNotReceive().GetLinkHealthAsync(Arg.Any<CancellationToken>());
        rang[SendAdminConsoleAlertsCommandHandler.CookiesKey] = Now - SendAdminConsoleAlertsCommandHandler.CookiesCooldown;
        Assert.Single((await Cookies(rang)).Value.Alerted);

        // Fresh cookies, or a worker that does not answer: nothing rings.
        h.WebPush.SentToConsole.Clear();
        transcriber.GetLinkHealthAsync(Arg.Any<CancellationToken>()).Returns(Result.Success(new LinkHealth(true, "ok", Now, null)));
        Assert.Empty((await Cookies()).Value.Alerted);
        transcriber.GetLinkHealthAsync(Arg.Any<CancellationToken>())
            .Returns(Result.Failure<LinkHealth>(Error.Network("Api.Links", "The transcription service is unavailable.")));
        Assert.Empty((await Cookies()).Value.Alerted);
        Assert.Empty(h.WebPush.SentToConsole);
    }

    [Fact]
    public async Task A_wave_of_accounts_rings_once_per_cooldown()
    {
        using var h = new TestHarness(Now);
        Admin(h);
        for (var i = 0; i < 3; i++)
            Person(h, $"new{i}@example.com", Now.AddMinutes(-i - 1));

        var first = (await Run(h)).Value;
        Assert.Contains("signups", first.Alerted);
        Assert.Contains(h.WebPush.SentToConsole, s => s.Notification.Title == "3 new accounts in 15 minutes");

        h.WebPush.SentToConsole.Clear();
        var again = (await Run(h, new Dictionary<string, DateTime> { ["signups"] = Now.AddMinutes(-20) })).Value;
        Assert.DoesNotContain("signups", again.Alerted);
        Assert.Empty(h.WebPush.SentToConsole);
    }

    [Fact]
    public async Task Several_accounts_on_one_inbox_ring_with_the_inbox_masked()
    {
        using var h = new TestHarness(Now);
        Admin(h);
        Person(h, "chi.di@gmail.com", Now.AddMinutes(-40));
        Person(h, "chidi+2@gmail.com", Now.AddMinutes(-20));

        var run = (await Run(h)).Value;

        Assert.Contains("inbox:chidi@gmail.com", run.Alerted);
        var push = Assert.Single(h.WebPush.SentToConsole).Notification;
        Assert.Equal("2 accounts on one inbox in an hour", push.Title);
        Assert.Contains("ch•••@gmail.com", push.Body);
    }

    [Fact]
    public async Task One_account_or_one_phone_sending_far_more_than_usual_rings_and_admins_never_count()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var ada = Person(h, "ada@example.com", Now.AddDays(-5));
        var bola = Person(h, "bola@example.com", Now.AddDays(-5));
        var chi = Person(h, "chi@example.com", Now.AddDays(-5));
        for (var i = 0; i < 4; i++)
            h.Db.TranscriptionJobs.Add(TranscriptionJob.Record($"ada-{i}", ada.Id, Now.AddMinutes(-i), "phone-a"));
        // One phone, two accounts, each under the line: the phone is not.
        for (var i = 0; i < 2; i++)
        {
            h.Db.TranscriptionJobs.Add(TranscriptionJob.Record($"bola-{i}", bola.Id, Now.AddMinutes(-i), "phone-b"));
            h.Db.TranscriptionJobs.Add(TranscriptionJob.Record($"chi-{i}", chi.Id, Now.AddMinutes(-i), "phone-b"));
        }
        for (var i = 0; i < 10; i++)
            h.Db.TranscriptionJobs.Add(TranscriptionJob.Record($"admin-{i}", admin.Id, Now.AddMinutes(-i), "phone-x"));
        await h.Db.SaveChangesAsync();

        var run = (await Run(h)).Value;

        Assert.Contains($"jobs:user:{ada.Id}", run.Alerted);
        Assert.Contains("jobs:device:phone-b", run.Alerted);
        Assert.Contains("jobs:all", run.Alerted);   // 8 from real people; the admin's 10 are left out
        Assert.DoesNotContain(run.Alerted, k => k.Contains(admin.Id.ToString()) || k.Contains("phone-x"));
        Assert.Contains(h.WebPush.SentToConsole, s => s.Notification.Url == $"/users/{ada.Id}");
    }

    [Fact]
    public async Task An_account_Notes_paused_rings_the_consoles_and_phones_once_a_day_and_admins_never_count()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        h.Db.DeviceTokens.Add(DeviceToken.Create(admin.Id, "ExponentPushToken[admin]", "android", 42, Now.AddDays(-1)));
        var ada = User.Create("Ada Obi", "ada@example.com", h.Hasher.Hash("pw"), Now.AddDays(-5));
        var bola = User.Create("Bola Ade", "bola@example.com", h.Hasher.Hash("pw"), Now.AddDays(-5));
        h.Db.Users.AddRange(ada, bola);
        await h.Db.SaveChangesAsync();
        void Declined(User user, int count)
        {
            var conversation = AssistantConversation.Start(user.Id, null, Now.AddDays(-1));
            h.Db.AssistantConversations.Add(conversation);
            for (var i = 0; i < count; i++)
            {
                var turn = AssistantTurn.Queue(conversation.Id, user.Id, i, $"Request {i}", AssistantCreditPool.Free, 2, "low", null, Now.AddHours(-i - 1));
                turn.Start(Now.AddHours(-i - 1));
                turn.Fail(AssistantTurn.DeclinedCode, Now.AddHours(-i - 1));
                h.Db.AssistantTurns.Add(turn);
            }
            h.Db.SaveChanges();
        }
        Declined(ada, 3);
        Declined(bola, 2);  // under the line
        Declined(admin, 5); // an admin's own never count
        Task<Result<AdminConsoleAlertRun>> Ring(IReadOnlyDictionary<string, DateTime>? last = null)
            => new SendAdminConsoleAlertsCommandHandler(h.Db, h.WebPush, Settings, phones: h.Push)
                .Handle(new SendAdminConsoleAlertsCommand(Now.AddMinutes(-1), Now, last ?? NoneYet), default);

        var run = (await Ring()).Value;

        Assert.Equal([$"notes-paused:{ada.Id}"], run.Alerted);
        var (to, push) = Assert.Single(h.WebPush.SentToConsole);
        Assert.Equal(admin.Id, to);
        Assert.Equal(("Notes paused for Ada", "3 requests declined today. Open Notes to look.", "/notes"), (push.Title, push.Body, push.Url));
        var phone = Assert.Single(h.Push.DeviceSends);
        Assert.Equal(["ExponentPushToken[admin]"], phone.Tokens);
        Assert.Equal((push.Title, push.Body, "admin-activity"), (phone.Message.Title, phone.Message.Body, phone.Message.ChannelId));

        // Rang an hour ago: quiet. A day on, still paused: once more.
        var rang = new Dictionary<string, DateTime> { [$"notes-paused:{ada.Id}"] = Now.AddHours(-1) };
        Assert.Empty((await Ring(rang)).Value.Alerted);
        rang[$"notes-paused:{ada.Id}"] = Now - SendAdminConsoleAlertsCommandHandler.NotesPausedCooldown;
        Assert.Equal([$"notes-paused:{ada.Id}"], (await Ring(rang)).Value.Alerted);

        // Her pause cleared by an admin: the same declined requests ring nothing.
        var restriction = AssistantRestriction.For(ada.Id);
        restriction.ClearPause(admin.Id, Now);
        h.Db.AssistantRestrictions.Add(restriction);
        await h.Db.SaveChangesAsync();
        Assert.Empty((await Ring()).Value.Alerted);
    }

    [Fact]
    public async Task The_Notes_paused_phone_push_keeps_each_phones_names_quiet_hours_and_mute()
    {
        var night = new DateTime(2026, 10, 25, 22, 30, 0, DateTimeKind.Utc); // 23:30 in Lagos
        using var h = new TestHarness(night);
        void Phone(string email, string token, bool quietAtNight = false, bool hideNames = false, bool muted = false)
        {
            var admin = User.CreateAdmin("Francis", email, h.Hasher.Hash("pw"), night.AddDays(-90));
            h.Db.Users.Add(admin);
            var device = DeviceToken.Create(admin.Id, token, "android", 42, night.AddDays(-1));
            device.SetPaymentAlerts(true, PaymentAlertSounds.Chime, true, quietAtNight, hideNames, problems: true, night.AddDays(-1));
            if (muted)
                device.MutePaymentAlerts(night.AddHours(1), night);
            h.Db.DeviceTokens.Add(device);
            h.Db.SaveChanges();
        }
        Phone("night@notefusion.studio", "ExponentPushToken[night]", quietAtNight: true);
        Phone("muted@notefusion.studio", "ExponentPushToken[muted]", muted: true);
        Phone("hidden@notefusion.studio", "ExponentPushToken[hidden]", hideNames: true);
        Phone("plain@notefusion.studio", "ExponentPushToken[plain]");
        var ada = User.Create("Ada Obi", "ada@example.com", h.Hasher.Hash("pw"), night.AddDays(-5));
        h.Db.Users.Add(ada);
        var conversation = AssistantConversation.Start(ada.Id, null, night.AddDays(-1));
        h.Db.AssistantConversations.Add(conversation);
        for (var i = 0; i < 3; i++)
        {
            var turn = AssistantTurn.Queue(conversation.Id, ada.Id, i, $"Request {i}", AssistantCreditPool.Free, 2, "low", null, night.AddHours(-i - 1));
            turn.Start(night.AddHours(-i - 1));
            turn.Fail(AssistantTurn.DeclinedCode, night.AddHours(-i - 1));
            h.Db.AssistantTurns.Add(turn);
        }
        await h.Db.SaveChangesAsync();

        await new SendAdminConsoleAlertsCommandHandler(h.Db, h.WebPush, Settings, phones: h.Push)
            .Handle(new SendAdminConsoleAlertsCommand(night.AddMinutes(-1), night, NoneYet), default);

        Assert.Equal(3, h.Push.DeviceSends.Count);
        var hushed = h.Push.DeviceSends.Single(s => s.Tokens.Contains("ExponentPushToken[night]"));
        Assert.Equal(["ExponentPushToken[muted]", "ExponentPushToken[night]"], hushed.Tokens.Order(StringComparer.Ordinal));
        Assert.Equal((PaymentAlertChannels.Quiet, (string?)null, "Notes paused for Ada"),
            (hushed.Message.ChannelId, hushed.Message.Sound, hushed.Message.Title));
        var hidden = Assert.Single(h.Push.DeviceSends, s => s.Tokens.Contains("ExponentPushToken[hidden]")).Message;
        Assert.Equal(("Notes paused for an account", "admin-activity", "default"), (hidden.Title, hidden.ChannelId, hidden.Sound));
        Assert.DoesNotContain("Ada", hidden.Body);
        var plain = Assert.Single(h.Push.DeviceSends, s => s.Tokens.Contains("ExponentPushToken[plain]")).Message;
        Assert.Equal(("Notes paused for Ada", "admin-activity", "default"), (plain.Title, plain.ChannelId, plain.Sound));
    }

    [Fact]
    public async Task Nothing_unusual_sends_nothing()
    {
        using var h = new TestHarness(Now);
        Admin(h);
        Person(h, "ada@example.com", Now.AddMinutes(-3));

        var run = (await Run(h)).Value;

        Assert.Empty(run.Alerted);
        Assert.Empty(h.WebPush.SentToConsole);
    }

    [Fact]
    public async Task The_console_subscription_is_kept_apart_from_the_web_apps()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h, consoleSubscribed: false);
        var save = new SaveWebPushSubscriptionCommandHandler(h.Db, h.Clock, new StubCurrentUser(admin.Id, UserRole.Admin), new FixedKeys());
        var keys = new WebPushSubscriptionKeysDto(Convert.ToBase64String(P256()).TrimEnd('='), Convert.ToBase64String(new byte[16]).TrimEnd('='));

        Assert.True((await save.Handle(new SaveWebPushSubscriptionCommand("https://fcm.googleapis.com/fcm/send/c", keys, null, WebPushSubscription.ConsoleAudience), default)).IsSuccess);
        Assert.True((await save.Handle(new SaveWebPushSubscriptionCommand("https://fcm.googleapis.com/fcm/send/a", keys), default)).IsSuccess);

        Assert.Equal(WebPushSubscription.ConsoleAudience, h.Db.WebPushSubscriptions.Single(s => s.Endpoint.EndsWith("/c")).Audience);
        Assert.Equal(WebPushSubscription.AppAudience, h.Db.WebPushSubscriptions.Single(s => s.Endpoint.EndsWith("/a")).Audience);
    }

    private static byte[] P256()
    {
        var key = new byte[65];
        key[0] = 0x04;
        return key;
    }

    private sealed class FixedKeys : NoteFusion.Application.Common.Interfaces.IWebPushKeys
    {
        public string? PublicKey => "key";
    }
}
