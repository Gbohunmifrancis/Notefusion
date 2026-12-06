using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.SharedDevices;
using NoteFusion.Application.Analytics.Queries;
using NoteFusion.Application.Auth.Commands;
using NoteFusion.Application.Auth.Services;
using NoteFusion.Core.Entities;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>
/// A second account on a phone or browser another account used: its device is written at sign-up and every sign-in, the
/// pair is flagged once, and every admin's console and phone are told at once while the newer account is new.
/// </summary>
public class SharedDeviceTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
    private static readonly SharedDeviceSettings Settings = new();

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

    private static User Person(TestHarness h, string name, string email, DateTime joined, string? device = null)
    {
        var user = User.Create(name, email, h.Hasher.Hash("pw"), joined);
        h.Db.Users.Add(user);
        if (device is not null)
            h.Db.AccountDevices.Add(AccountDevice.Record(user.Id, device, joined));
        h.Db.SaveChanges();
        return user;
    }

    private static async Task<SharedDeviceRun> Look(TestHarness h, DateTime? since = null, SharedDeviceSettings? settings = null)
        => (await new CheckSharedDevicesCommandHandler(h.Db, h.Clock, settings ?? Settings, h.WebPush, h.Push)
            .Handle(new CheckSharedDevicesCommand(since ?? Now.AddMinutes(-5)), default)).Value;

    [Fact]
    public async Task A_new_account_on_a_phone_another_account_used_is_flagged_and_every_admin_told_at_once()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var first = Person(h, "Ada Obi", "ada@example.com", Now.AddDays(-30), "phone-1");
        var second = Person(h, "ada obi", "ada.obi2@example.com", Now.AddMinutes(-1), "phone-1");

        var run = await Look(h);

        Assert.Equal(1, run.Flagged);
        Assert.Equal(1, run.Alerted);
        var flag = Assert.Single(h.Db.SharedDeviceFlags.AsNoTracking());
        Assert.Equal(second.Id, flag.UserId);
        Assert.Equal(first.Id, flag.OtherUserId);
        Assert.True(flag.SameName);
        Assert.NotNull(flag.NotifiedAtUtc);

        var (to, push) = Assert.Single(h.WebPush.SentToConsole);
        Assert.Equal(admin.Id, to);
        Assert.Equal("Same name, same device: new account", push.Title);
        Assert.Equal("ada obi signed up on a device Ada Obi already uses.", push.Body);
        Assert.Equal($"/users/{second.Id}", push.Url);
        Assert.True(push.Title.Length <= 40 && push.Body.Length <= 90);
        var phone = Assert.Single(h.Push.DeviceSends);
        Assert.Equal(["ExponentPushToken[admin]"], phone.Tokens);
        Assert.Equal(push.Body, phone.Message.Body);
        Assert.Equal("admin-activity", phone.Message.ChannelId);

        // Told once: the next look finds nothing new.
        h.WebPush.SentToConsole.Clear();
        h.Push.DeviceSends.Clear();
        Assert.Equal(0, (await Look(h)).Flagged);
        Assert.Empty(h.WebPush.SentToConsole);
        Assert.Empty(h.Push.DeviceSends);
    }

    [Fact]
    public async Task The_device_is_matched_across_transcriptions_and_website_events_and_a_different_name_is_still_flagged()
    {
        using var h = new TestHarness(Now);
        Admin(h);
        var old = Person(h, "Chidi Eze", "chidi@example.com", Now.AddDays(-10));
        h.Db.WebEvents.Add(WebEvent.TryCreate("pageview", null, "/app", null, null, "visitor-1", "session-1", old.Id, "mobile",
            Now.AddDays(-9), deviceHash: "browser-1")!);
        await h.Db.SaveChangesAsync();
        var fresh = Person(h, "Grace Bello", "grace@example.com", Now.AddMinutes(-2), "browser-1");

        await Look(h);

        var flag = Assert.Single(h.Db.SharedDeviceFlags);
        Assert.Equal((fresh.Id, old.Id), (flag.UserId, flag.OtherUserId));
        Assert.False(flag.SameName);
        Assert.Equal("New account on a used device", Assert.Single(h.WebPush.SentToConsole).Notification.Title);
    }

    [Fact]
    public async Task A_pair_found_on_an_account_older_than_a_day_is_flagged_quietly()
    {
        using var h = new TestHarness(Now);
        Admin(h);
        Person(h, "Ada Obi", "ada@example.com", Now.AddDays(-40), "phone-1");
        Person(h, "Bola Ade", "bola@example.com", Now.AddDays(-20), "phone-1");

        var run = await Look(h, Now.AddDays(-90));

        Assert.Equal(1, run.Flagged);
        Assert.Equal(0, run.Alerted);
        Assert.True(Assert.Single(h.Db.SharedDeviceFlags).Quiet);
        Assert.Empty(h.WebPush.SentToConsole);
        Assert.Empty(h.Push.DeviceSends);
    }

    [Fact]
    public async Task Admins_and_team_accounts_are_never_flagged()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        h.Db.AccountDevices.Add(AccountDevice.Record(admin.Id, "phone-1", Now.AddDays(-5)));
        var tester = Person(h, "Test One", "test1@example.com", Now.AddDays(-3), "phone-1");
        tester.SetInternal(true);
        await h.Db.SaveChangesAsync();
        Person(h, "Real Person", "real@example.com", Now.AddMinutes(-1), "phone-1");

        await Look(h);

        Assert.Empty(h.Db.SharedDeviceFlags);
        Assert.Empty(h.WebPush.SentToConsole);
    }

    [Fact]
    public async Task A_phone_that_hides_names_is_told_without_them()
    {
        using var h = new TestHarness(Now);
        Admin(h, hideNames: true);
        Person(h, "Ada Obi", "ada@example.com", Now.AddDays(-30), "phone-1");
        Person(h, "Ada Obi", "ada2@example.com", Now.AddMinutes(-1), "phone-1");

        await Look(h);

        var phone = Assert.Single(h.Push.DeviceSends);
        Assert.DoesNotContain("Ada", phone.Message.Body);
        Assert.Equal("A new account signed up on a phone or browser another account uses.", phone.Message.Body);
        Assert.Contains("Ada Obi", Assert.Single(h.WebPush.SentToConsole).Notification.Body);
    }

    [Fact]
    public async Task Many_new_accounts_at_once_are_one_summary()
    {
        using var h = new TestHarness(Now);
        Admin(h);
        Person(h, "First", "first@example.com", Now.AddDays(-30), "phone-1");
        for (var i = 0; i < 4; i++)
            Person(h, $"Farm {i}", $"farm{i}@example.com", Now.AddMinutes(-10 + i), "phone-1");

        var run = await Look(h, Now.AddMinutes(-15));

        Assert.Equal(4, run.Alerted);
        var push = Assert.Single(h.WebPush.SentToConsole).Notification;
        Assert.Equal("4 new accounts on used devices", push.Title);
        Assert.Single(h.Push.DeviceSends);
    }

    [Fact]
    public async Task Sign_up_and_sign_in_write_the_device_once_each()
    {
        using var h = new TestHarness(Now);
        var device = new StubDeviceFingerprint("phone-hash-1");
        var result = await new RegisterCommandHandler(h.Db, h.Hasher, h.Tokens, h.Clock, h.Email, h.Country, device: device)
            .Handle(new RegisterCommand("Ada Obi", "ada@example.com", "Str0ng!Passw0rd"), default);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var user = h.Db.Users.Single(u => u.Email == "ada@example.com");
        Assert.Equal("phone-hash-1", Assert.Single(h.Db.AccountDevices).DeviceHash);

        var issuer = new TokenIssuer(h.Jwt, h.Tokens, h.Db, h.Clock, h.Auth, device: device);
        issuer.IssueForSignIn(user, "password");
        await h.Db.SaveChangesAsync();
        issuer.IssueForSignIn(user, "password");
        await h.Db.SaveChangesAsync();
        Assert.Single(h.Db.AccountDevices);

        device.Current = "browser-hash-2";
        issuer.IssueForSignIn(user, "google");
        await h.Db.SaveChangesAsync();
        Assert.Equal(2, h.Db.AccountDevices.Count(d => d.UserId == user.Id));

        // No device on the request: nothing written.
        device.Current = null;
        issuer.IssueForSignIn(user, "password");
        await h.Db.SaveChangesAsync();
        Assert.Equal(2, h.Db.AccountDevices.Count());
    }

    [Fact]
    public async Task The_console_lists_the_accounts_on_each_side_and_marks_them_in_the_users_list()
    {
        using var h = new TestHarness(Now);
        Admin(h);
        var first = Person(h, "Ada Obi", "ada@example.com", Now.AddDays(-30), "phone-1");
        var second = Person(h, "Ada Obi", "ada2@example.com", Now.AddMinutes(-1), "phone-1");
        var alone = Person(h, "Someone Else", "else@example.com", Now.AddDays(-2), "phone-9");
        await Look(h);

        var forFirst = (await new GetSameDeviceAccountsQueryHandler(h.Db).Handle(new GetSameDeviceAccountsQuery(first.Id), default)).Value;
        var other = Assert.Single(forFirst);
        Assert.Equal(second.Id, other.UserId);
        Assert.True(other.Newer);
        Assert.True(other.SameName);
        Assert.Equal("active", other.Status);
        var forSecond = (await new GetSameDeviceAccountsQueryHandler(h.Db).Handle(new GetSameDeviceAccountsQuery(second.Id), default)).Value;
        Assert.False(Assert.Single(forSecond).Newer);

        // A suspended account says so, so the console offers Suspend only where it would do something.
        second.Suspend();
        await h.Db.SaveChangesAsync();
        var afterSuspend = (await new GetSameDeviceAccountsQueryHandler(h.Db).Handle(new GetSameDeviceAccountsQuery(first.Id), default)).Value;
        Assert.Equal("suspended", Assert.Single(afterSuspend).Status);

        var rows = (await new GetAdminUsersQueryHandler(h.Db, h.Clock)
            .Handle(new GetAdminUsersQuery(Page: 1, PageSize: 20), default)).Value.Items;
        Assert.True(rows.Single(r => r.Id == first.Id).SameDevice);
        Assert.True(rows.Single(r => r.Id == second.Id).SameDevice);
        Assert.False(rows.Single(r => r.Id == alone.Id).SameDevice);
    }

    [Theory]
    [InlineData("Ada Obi", "ada obi", true)]
    [InlineData("Obi Ada", "Ada  Obi", true)]
    [InlineData("Adé Obí", "Ade Obi", true)]
    [InlineData("Ada Obi", "Ada Okafor", false)]
    [InlineData("", "", false)]
    public void Names_match_on_the_same_words_whatever_the_order_case_or_accents(string a, string b, bool same)
        => Assert.Equal(same, SharedDeviceRules.SameName(a, b));
}
