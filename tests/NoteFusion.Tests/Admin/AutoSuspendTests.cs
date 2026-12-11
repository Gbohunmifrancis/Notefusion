using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.AutoSuspend;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>
/// The server suspends, by itself, a second account (on a used device or inbox) and an account or device farming
/// transcriptions, tells every admin at once, never touches anyone who has paid, is Pro or sits in a choir, and suspends
/// an account once for a reason, so one an admin lets back in stays in.
/// </summary>
public class AutoSuspendTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

    private static User Admin(TestHarness h, bool hideNames = false)
    {
        var admin = User.CreateAdmin("Francis", "francis@notefusion.studio", h.Hasher.Hash("pw"), Now.AddDays(-200));
        h.Db.Users.Add(admin);
        h.Db.WebPushSubscriptions.Add(WebPushSubscription.Create(admin.Id, "https://fcm.googleapis.com/fcm/send/console-1",
            "p", "a", null, Now, WebPushSubscription.ConsoleAudience));
        var phone = DeviceToken.Create(admin.Id, "ExponentPushToken[admin]", "android", 42, Now.AddDays(-1));
        if (hideNames)
            phone.SetPaymentAlerts(true, "chime", true, false, hideNames: true, problems: true, Now.AddDays(-1));
        h.Db.DeviceTokens.Add(phone);
        h.Db.SaveChanges();
        return admin;
    }

    private static User Person(TestHarness h, string name, string email, DateTime joined)
    {
        var user = User.Create(name, email, h.Hasher.Hash("pw"), joined);
        h.Db.Users.Add(user);
        h.Db.RefreshTokens.Add(RefreshToken.Issue(user.Id, h.Hasher.Hash("secret-" + email), joined, Now.AddDays(7)));
        h.Db.SaveChanges();
        return user;
    }

    private static void Flag(TestHarness h, User newer, User older, bool quiet = false, DateTime? at = null)
    {
        h.Db.SharedDeviceFlags.Add(SharedDeviceFlag.Raise(newer.Id, older.Id, sameName: false, quiet, at ?? Now.AddMinutes(-1)));
        h.Db.SaveChanges();
    }

    private static void Jobs(TestHarness h, User user, int count, string? device = null)
    {
        for (var i = 0; i < count; i++)
            h.Db.TranscriptionJobs.Add(TranscriptionJob.Record($"job-{user.Id:N}-{i}", user.Id, Now.AddMinutes(-5), device));
        h.Db.SaveChanges();
    }

    private static async Task<AutoSuspendRun> Look(TestHarness h, AutoSuspendSettings? settings = null)
        => (await new AutoSuspendCommandHandler(h.Db, h.Clock, settings ?? new AutoSuspendSettings(), h.WebPush, h.Push)
            .Handle(new AutoSuspendCommand(), default)).Value;

    private static bool Active(TestHarness h, User u) => h.Db.Users.AsNoTracking().Single(x => x.Id == u.Id).IsActive;

    [Fact]
    public async Task A_second_account_on_a_used_device_is_suspended_its_sessions_ended_and_every_admin_told_at_once()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var first = Person(h, "Ada Obi", "ada@example.com", Now.AddDays(-30));
        var second = Person(h, "Bola Ade", "bola@example.com", Now.AddMinutes(-3));
        Flag(h, second, first);

        var run = await Look(h);

        Assert.Equal(1, run.Suspended);
        Assert.False(Active(h, second));
        Assert.True(Active(h, first));
        Assert.All(h.Db.RefreshTokens.AsNoTracking().Where(t => t.UserId == second.Id), t => Assert.True(t.IsRevoked));
        Assert.All(h.Db.RefreshTokens.AsNoTracking().Where(t => t.UserId == first.Id), t => Assert.False(t.IsRevoked));

        var record = Assert.Single(h.Db.AutoSuspensions.AsNoTracking());
        Assert.Equal((second.Id, AutoSuspendReasons.SameDevice, first.Id), (record.UserId, record.Reason, record.OtherUserId));
        Assert.Equal("Signed up on a phone or browser that Ada Obi already uses.", record.Evidence);

        var (to, push) = Assert.Single(h.WebPush.SentToConsole);
        Assert.Equal(admin.Id, to);
        Assert.Equal("Account suspended automatically", push.Title);
        Assert.Equal("Bola Ade: a second account on a device Ada Obi uses.", push.Body);
        Assert.Equal($"/users/{second.Id}", push.Url);
        Assert.True(push.Title.Length <= 40 && push.Body.Length <= 90);
        var phone = Assert.Single(h.Push.DeviceSends);
        Assert.Equal(push.Body, phone.Message.Body);
        Assert.Equal("AdminUser", phone.Message.Data!["screen"]);
        Assert.Equal(second.Id.ToString(), phone.Message.Data["userId"]);

        // Once: the next look does nothing.
        h.WebPush.SentToConsole.Clear();
        h.Push.DeviceSends.Clear();
        Assert.Equal(0, (await Look(h)).Suspended);
        Assert.Empty(h.WebPush.SentToConsole);
    }

    [Fact]
    public async Task An_account_an_admin_let_back_in_is_not_suspended_again_for_the_same_reason()
    {
        using var h = new TestHarness(Now);
        Admin(h);
        var first = Person(h, "Ada Obi", "ada@example.com", Now.AddDays(-30));
        var second = Person(h, "Bola Ade", "bola@example.com", Now.AddMinutes(-3));
        Flag(h, second, first);
        await Look(h);

        var back = h.Db.Users.Single(u => u.Id == second.Id);
        back.Reactivate();
        await h.Db.SaveChangesAsync();

        Assert.Equal(0, (await Look(h)).Suspended);
        Assert.True(Active(h, second));
    }

    [Fact]
    public async Task A_quiet_or_old_flag_suspends_nobody()
    {
        using var h = new TestHarness(Now);
        Admin(h);
        var a = Person(h, "Ada Obi", "ada@example.com", Now.AddDays(-60));
        var b = Person(h, "Bola Ade", "bola@example.com", Now.AddDays(-40));
        var c = Person(h, "Chidi Eze", "chidi@example.com", Now.AddDays(-20));
        Flag(h, b, a, quiet: true);
        Flag(h, c, a, at: Now.AddDays(-3));

        Assert.Equal(0, (await Look(h)).Suspended);
        Assert.True(Active(h, b) && Active(h, c));
    }

    [Fact]
    public async Task A_new_account_on_an_inbox_another_account_has_is_suspended()
    {
        using var h = new TestHarness(Now);
        Admin(h);
        var first = Person(h, "Ada Obi", "ada.obi@gmail.com", Now.AddDays(-10));
        var alias = Person(h, "Ada O", "adaobi+2@gmail.com", Now.AddMinutes(-2));

        await Look(h);

        Assert.False(Active(h, alias));
        Assert.True(Active(h, first));
        var record = Assert.Single(h.Db.AutoSuspensions.AsNoTracking());
        Assert.Equal((AutoSuspendReasons.SameInbox, first.Id), (record.Reason, record.OtherUserId));
        Assert.Equal("Ada O: a second account on Ada Obi’s inbox.", Assert.Single(h.WebPush.SentToConsole).Notification.Body);
    }

    [Fact]
    public async Task An_account_farming_transcriptions_is_suspended()
    {
        using var h = new TestHarness(Now);
        Admin(h);
        var busy = Person(h, "Ada Obi", "ada@example.com", Now.AddDays(-10));
        var calm = Person(h, "Bola Ade", "bola@example.com", Now.AddDays(-10));
        Jobs(h, busy, 15);
        Jobs(h, calm, 14);

        await Look(h);

        Assert.False(Active(h, busy));
        Assert.True(Active(h, calm));
        Assert.Equal("Ada Obi: 15 transcriptions in 10 minutes.", Assert.Single(h.WebPush.SentToConsole).Notification.Body);
    }

    [Fact]
    public async Task A_device_farming_from_several_accounts_has_every_account_but_the_oldest_suspended()
    {
        using var h = new TestHarness(Now);
        Admin(h);
        var oldest = Person(h, "Ada Obi", "ada@example.com", Now.AddDays(-50));
        var b = Person(h, "Bola Ade", "bola@example.com", Now.AddDays(-20));
        var c = Person(h, "Chidi Eze", "chidi@example.com", Now.AddDays(-10));
        Jobs(h, oldest, 5, "phone-1");
        Jobs(h, b, 5, "phone-1");
        Jobs(h, c, 5, "phone-1");

        var run = await Look(h);

        Assert.Equal(2, run.Suspended);
        Assert.True(Active(h, oldest));
        Assert.False(Active(h, b));
        Assert.False(Active(h, c));
        Assert.All(h.Db.AutoSuspensions.AsNoTracking(), r => Assert.Equal(AutoSuspendReasons.JobsDevice, r.Reason));
        Assert.Contains(h.WebPush.SentToConsole, s => s.Notification.Body == "Bola Ade: 15 transcriptions from one device, 3 accounts.");
    }

    [Fact]
    public async Task Paying_Pro_and_choir_accounts_are_never_suspended_by_the_rules()
    {
        using var h = new TestHarness(Now);
        Admin(h);
        var first = Person(h, "Ada Obi", "ada@example.com", Now.AddDays(-30));
        var paid = Person(h, "Paid One", "paid@example.com", Now.AddMinutes(-3));
        var pro = Person(h, "Pro One", "pro@example.com", Now.AddMinutes(-3));
        var singer = Person(h, "Singer One", "singer@example.com", Now.AddMinutes(-3));
        Flag(h, paid, first);
        Flag(h, pro, first);
        Flag(h, singer, first);

        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly", "Pro Monthly", 999, "USD", BillingInterval.Monthly);
        h.Db.Plans.Add(plan);
        var tx = PaymentTransaction.Create(paid.Id, plan.Id, PaymentProvider.Paystack, "idem-1", "ref-1", 999, "USD", Now.AddDays(-40));
        tx.AttachCheckout("ps_1", "https://checkout.paystack.com/1", null, Now.AddDays(-40));
        tx.MarkVerified("ps_1", null, Now.AddDays(-40));
        tx.MarkCompleted(Now.AddDays(-40));
        h.Db.PaymentTransactions.Add(tx);
        h.Db.Subscriptions.Add(Subscription.Start(pro.Id, plan.Id, PaymentProvider.Paystack, Now.AddDays(-5), Now.AddDays(25), "sub_1", Now));
        var choir = Choir.Start(first.Id, "St Mary's", "ABCDEFGH", plan.Id, 25, PaymentProvider.Paystack,
            Now.AddDays(-5), Now.AddDays(25), Now.AddDays(-5));
        h.Db.Choirs.Add(choir);
        h.Db.ChoirMembers.Add(ChoirMember.Create(choir.Id, singer.Id, Now.AddMinutes(-1)));
        await h.Db.SaveChangesAsync();

        var run = await Look(h);

        Assert.Equal(0, run.Suspended);
        Assert.Equal(3, run.Spared);
        Assert.True(Active(h, paid) && Active(h, pro) && Active(h, singer));
        Assert.Empty(h.Db.AutoSuspensions);
        Assert.Empty(h.WebPush.SentToConsole);
    }

    [Fact]
    public async Task Switched_off_it_suspends_nobody()
    {
        using var h = new TestHarness(Now);
        Admin(h);
        var first = Person(h, "Ada Obi", "ada@example.com", Now.AddDays(-30));
        var second = Person(h, "Bola Ade", "bola@example.com", Now.AddMinutes(-3));
        Flag(h, second, first);
        Jobs(h, first, 20);

        Assert.Equal(0, (await Look(h, new AutoSuspendSettings { Enabled = false })).Suspended);
        Assert.Equal(0, (await Look(h, new AutoSuspendSettings { SameDevice = false, JobsPerAccount = 0 })).Suspended);
        Assert.True(Active(h, first) && Active(h, second));
    }

    [Fact]
    public async Task A_phone_that_hides_names_is_told_without_them_and_several_come_as_one_summary()
    {
        using var h = new TestHarness(Now);
        Admin(h, hideNames: true);
        var first = Person(h, "Ada Obi", "ada@example.com", Now.AddDays(-30));
        var second = Person(h, "Bola Ade", "bola@example.com", Now.AddMinutes(-3));
        Flag(h, second, first);

        await Look(h);
        Assert.Equal("An account: a second account on a device another account uses.", Assert.Single(h.Push.DeviceSends).Message.Body);

        h.Push.DeviceSends.Clear();
        h.WebPush.SentToConsole.Clear();
        for (var i = 0; i < 4; i++)
            Flag(h, Person(h, $"New {i}", $"new{i}@example.com", Now.AddMinutes(-2)), first);
        Assert.Equal(4, (await Look(h)).Suspended);
        var summary = Assert.Single(h.WebPush.SentToConsole).Notification;
        Assert.Equal("4 accounts suspended automatically", summary.Title);
        Assert.Equal("AdminUsers", Assert.Single(h.Push.DeviceSends).Message.Data!["screen"]);
    }

    [Fact]
    public async Task The_console_reads_why_an_account_was_suspended()
    {
        using var h = new TestHarness(Now);
        Admin(h);
        var first = Person(h, "Ada Obi", "ada@example.com", Now.AddDays(-30));
        var second = Person(h, "Bola Ade", "bola@example.com", Now.AddMinutes(-3));
        Flag(h, second, first);
        await Look(h);

        var list = (await new GetAutoSuspensionsQueryHandler(h.Db).Handle(new GetAutoSuspensionsQuery(second.Id), default)).Value;

        var row = Assert.Single(list);
        Assert.Equal(AutoSuspendReasons.SameDevice, row.Reason);
        Assert.Equal("Ada Obi", row.OtherName);
        Assert.Empty((await new GetAutoSuspensionsQueryHandler(h.Db).Handle(new GetAutoSuspensionsQuery(first.Id), default)).Value);
    }
}
