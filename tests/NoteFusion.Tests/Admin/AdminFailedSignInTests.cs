using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Admin.Security;
using NoteFusion.Application.Auth.Commands;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Outreach;
using NoteFusion.Core.Entities;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>The lockout alert lists the wrong passwords: where from, on what device, and into which form.</summary>
public class AdminFailedSignInTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Only_an_admin_s_wrong_passwords_are_kept_newest_first_five_at_most()
    {
        var log = new AdminFailedSignIns();
        var admin = User.CreateAdmin("Francis Gbohunmi", "a@example.com", "hash", Now.AddDays(-9));
        var member = User.Create("Ada Obi", "ada@example.com", "hash", Now.AddDays(-9));
        for (var i = 0; i < 7; i++)
            log.Record(admin, i == 6 ? "sign-in" : "console unlock", "185.220.101.4", "curl/8.4.0", Now.AddSeconds(i));
        log.Record(member, "sign-in", "185.220.101.4", "curl/8.4.0", Now);

        var recent = log.Recent(admin.Id);
        Assert.Equal(5, recent.Count);
        Assert.Equal("sign-in", recent[0].Where);
        Assert.Equal(Now.AddSeconds(6), recent[0].AtUtc);
        Assert.Empty(log.Recent(member.Id));
    }

    [Fact]
    public void The_log_holds_at_most_two_hundred_accounts()
    {
        var log = new AdminFailedSignIns();
        User? oldest = null, newest = null;
        for (var i = 0; i < AdminFailedSignIns.MaxUsers + 20; i++)
        {
            newest = User.CreateAdmin("A B", $"a{i}@example.com", "hash", Now);
            oldest ??= newest;
            log.Record(newest, "sign-in", "203.0.113.9", null, Now.AddSeconds(i));
        }
        // The newest account is held and the oldest was dropped to make room.
        Assert.Single(log.Recent(newest!.Id));
        Assert.Empty(log.Recent(oldest!.Id));
    }

    [Fact]
    public async Task A_wrong_login_password_notes_the_address_and_device()
    {
        using var h = new TestHarness(Now);
        var admin = User.CreateAdmin("Francis Gbohunmi", "francis@notefusion.studio", h.Hasher.Hash("right-password"), Now.AddDays(-9));
        h.Db.Users.Add(admin);
        await h.Db.SaveChangesAsync();
        h.ClientIp.Current = "185.220.101.4";
        h.ClientApp.DeviceDetail = "curl/8.4.0";
        var log = new AdminFailedSignIns();

        var result = await new LoginCommandHandler(h.Db, h.Hasher, h.TokenIssuer, h.Tokens, h.Clock, h.Country, h.Email, h.QuotaGate,
                new AdminFailedSignInRecorder(log, h.ClientIp, h.ClientApp))
            .Handle(new LoginCommand(admin.Email, "wrong"), default);

        Assert.True(result.IsFailure);
        var attempt = Assert.Single(log.Recent(admin.Id));
        Assert.Equal(("185.220.101.4", "curl/8.4.0", "sign-in"), (attempt.Address, attempt.Device, attempt.Where));
    }

    [Fact]
    public void A_member_s_wrong_password_reads_neither_the_device_nor_the_address()
    {
        var log = new AdminFailedSignIns();
        var app = new CountingClientApp();
        var ip = new CountingClientIp();
        var member = User.Create("Ada Obi", "ada@example.com", "hash", Now.AddDays(-9));

        new AdminFailedSignInRecorder(log, ip, app).Note(member, "sign-in", Now);

        Assert.Equal((0, 0), (app.DeviceReads, ip.Reads));
        Assert.Empty(log.Recent(member.Id));

        var admin = User.CreateAdmin("Francis Gbohunmi", "f@example.com", "hash", Now.AddDays(-9));
        new AdminFailedSignInRecorder(log, ip, app).Note(admin, "sign-in", Now);
        Assert.Equal((1, 1), (app.DeviceReads, ip.Reads));
        Assert.Single(log.Recent(admin.Id));
    }

    private sealed class CountingClientApp : IClientApp
    {
        public int DeviceReads { get; private set; }
        public string? Current => "web";
        public string? Platform => null;
        public string? DeviceDetail
        {
            get
            {
                DeviceReads++;
                return "curl/8.4.0";
            }
        }
    }

    private sealed class CountingClientIp : IClientIpAddress
    {
        public int Reads { get; private set; }
        public string? Current
        {
            get
            {
                Reads++;
                return "185.220.101.4";
            }
        }
    }

    [Fact]
    public void The_lockout_push_ends_with_the_last_place_and_device_clipped_to_a_lock_screen()
    {
        Assert.Equal("5 wrong passwords: Francis’s sign-in is locked for 30 minutes. Last: Ikeja, Nigeria.",
            AdminSecurityAlertCopy.LockedOut("Francis Gbohunmi", "Ikeja, Nigeria").Body);
        // Longer than a lock screen holds: clipped with an ellipsis, never wrapped past it.
        Assert.Equal("5 wrong passwords: Francis’s sign-in is locked for 30 minutes. Last: Ikeja, Nigeria, on a…",
            AdminSecurityAlertCopy.LockedOut("Francis Gbohunmi", "Ikeja, Nigeria, on a device that says it is curl/8.4.0").Body);
        Assert.Equal("5 wrong passwords: Francis’s sign-in is locked for 30 minutes. Was it you?",
            AdminSecurityAlertCopy.LockedOut("Francis Gbohunmi").Body);
        var long_ = AdminSecurityAlertCopy.LockedOut("Francis Gbohunmi", new string('x', 200)).Body;
        Assert.Equal(AdminSecurityAlertCopy.BodyMax, long_.Length);
        Assert.EndsWith("…", long_);
    }

    [Fact]
    public async Task The_lockout_alert_and_email_list_the_attempts_but_the_push_never_carries_an_address()
    {
        using var h = new TestHarness(Now);
        var admin = User.CreateAdmin("Francis Gbohunmi", "francis@notefusion.studio", "hash", Now.AddDays(-9));
        var other = User.CreateAdmin("Rhoda Folarin", "rhoda@notefusion.studio", "hash", Now.AddDays(-9));
        h.Db.Users.AddRange(admin, other);
        h.Db.WebPushSubscriptions.Add(WebPushSubscription.Create(
            other.Id, "https://fcm.googleapis.com/fcm/send/other", "p256dh", "auth", null, Now.AddDays(-1), WebPushSubscription.ConsoleAudience));
        var log = new AdminFailedSignIns();
        for (var i = 0; i < User.MaxFailedLoginAttempts; i++)
        {
            admin.RecordFailedLogin(Now.AddSeconds(-10));
            log.Record(admin, "console unlock", "185.220.101.4", i == 4 ? "curl/8.4.0 <script>" : "Firefox", Now.AddSeconds(-10 + i));
        }
        await h.Db.SaveChangesAsync();
        var geo = new FixedGeoPlaceLookup();
        geo.Places["185.220.101.4"] = new GeoPlace("Ikeja", "Lagos", "Nigeria", "MTN NIGERIA");
        var places = new AdminAlertPlaces(geo, new AdminPlaceCache(), h.Clock);
        var notices = new AdminSecurityNotices(h.Db, h.Email, h.WebPush, h.Push, new OutreachSettings(), places);
        var handler = new SendAdminSecurityAlertsCommandHandler(h.Db, h.WebPush, h.Push, new AdminProbeLog(), h.Clock,
            NullLogger<SendAdminSecurityAlertsCommandHandler>.Instance, notices, h.Tokens, places, log);

        var run = (await handler.Handle(new SendAdminSecurityAlertsCommand(Now.AddSeconds(-30), Now), default)).Value;

        Assert.Equal(1, run.Lockouts);
        var push = Assert.Single(h.WebPush.SentToConsole).Notification.Body;
        Assert.Contains("Last: Ikeja, Nigeria", push);
        Assert.DoesNotContain("185.220.101.4", push);
        var mail = h.Email.CustomEmails.Where(e => e.Subject.StartsWith("Wrong passwords on")).ToList();
        Assert.Equal(2, mail.Count);
        Assert.All(mail, e =>
        {
            Assert.Contains("185.220.101.4", e.BodyHtml);
            Assert.Contains("console unlock", e.BodyHtml);
            Assert.Contains("on a device that says it is curl/8.4.0 &lt;script&gt;", e.BodyHtml);
            Assert.DoesNotContain("<script>", e.BodyHtml);
            Assert.Contains("Ikeja", e.BodyHtml);
        });
    }
}
