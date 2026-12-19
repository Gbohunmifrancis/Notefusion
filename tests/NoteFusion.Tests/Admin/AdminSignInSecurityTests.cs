using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Api.Auth;
using NoteFusion.Application.Admin.Security;
using NoteFusion.Application.Auth.Services;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Outreach;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>
/// An admin's own sign-ins told apart from an intruder's: a new device or network is asked about by email, "it was me"
/// makes it known, "it was not me" secures the account at once; an address probing the admin routes can be blocked from
/// the email.
/// </summary>
public class AdminSignInSecurityTests
{
    private static readonly DateTime Now = new(2026, 11, 18, 10, 0, 0, DateTimeKind.Utc);
    private const string Office = "102.89.34.17";
    private const string OfficeNext = "102.89.77.201";   // the same /16: the carrier's next address
    private const string Elsewhere = "185.220.101.4";

    private sealed class World : IDisposable
    {
        public TestHarness H { get; } = new(Now);
        public User Admin { get; }
        public User Other { get; }
        public BlockedAddresses Blocked { get; } = new();
        public AdminProbeLog Probes { get; } = new();

        public World()
        {
            Admin = User.CreateAdmin("Francis Gbohunmi", "francis@notefusion.studio", H.Hasher.Hash("old-password"), Now.AddDays(-90));
            Other = User.CreateAdmin("Rhoda Folarin", "rhoda@notefusion.studio", H.Hasher.Hash("pw"), Now.AddDays(-90));
            H.Db.Users.AddRange(Admin, Other);
            H.Db.WebPushSubscriptions.Add(WebPushSubscription.Create(
                Other.Id, "https://fcm.googleapis.com/fcm/send/other", "p256dh", "auth", null, Now.AddDays(-1), WebPushSubscription.ConsoleAudience));
            Geo.Places[Office] = new GeoPlace("Ikeja", "Lagos", "Nigeria", "MTN NIGERIA");
            H.Db.SaveChanges();
        }

        public FixedGeoPlaceLookup Geo { get; } = new();
        public AdminAlertPlaces Places => new(Geo, new AdminPlaceCache(), H.Clock);
        public AdminSecurityNotices Notices => new(H.Db, H.Email, H.WebPush, H.Push, new OutreachSettings(), Places);

        public void SignIn(string address, string device = "Web · Chrome on Windows", User? who = null, DateTime? at = null)
        {
            H.Clock.UtcNow = at ?? H.Clock.UtcNow;
            var user = who ?? Admin;
            var signIn = AdminSignInRecorder.Record(H.Db, user, "passkey", "web", new StubClientApp("web", device), new StubClientIpAddress(address), H.Clock.UtcNow);
            if (signIn is not null)
                H.Db.AdminSessions.Add(AdminSession.Start(Guid.NewGuid(), user.Id, signIn.Id, "passkey", "web", device, address, "k" + address, H.Clock.UtcNow,
                    "Chrome <b>131</b> on Windows 11"));
            H.Db.SaveChanges();
        }

        public Task<AdminSecurityRun> Alert()
            => new SendAdminSecurityAlertsCommandHandler(H.Db, H.WebPush, H.Push, Probes, H.Clock,
                    NullLogger<SendAdminSecurityAlertsCommandHandler>.Instance, Notices, H.Tokens, Places)
                .Handle(new SendAdminSecurityAlertsCommand(H.Clock.UtcNow.AddSeconds(-30), H.Clock.UtcNow), default)
                .ContinueWith(t => t.Result.Value);

        /// <summary>The token in the newest "Review this sign-in" link.</summary>
        public string LinkToken(string part)
        {
            var url = H.Email.CustomEmails.Last(e => e.CtaUrl?.Contains(part) == true).CtaUrl!;
            return Uri.UnescapeDataString(url[(url.LastIndexOf('/') + 1)..]);
        }

        public AdminLockdown Lockdown => new(H.Db, H.Clock, H.Hasher, H.Tokens, H.Email, H.Auth, Blocked, Notices);

        public Task<NoteFusion.Shared.Results.Result<AdminSignInStatus>> Answer(string token, bool mine)
            => new AnswerAdminSignInCommandHandler(H.Db, H.Clock, Lockdown).Handle(new AnswerAdminSignInCommand(token, mine), default);

        public void Dispose() => H.Dispose();
    }

    [Fact]
    public void A_phone_handed_a_new_address_by_its_carrier_is_the_same_network_and_another_country_is_not()
    {
        Assert.Equal(AdminNetworkKeys.NetworkKey(Office), AdminNetworkKeys.NetworkKey(OfficeNext));
        Assert.NotEqual(AdminNetworkKeys.AddressKey(Office), AdminNetworkKeys.AddressKey(OfficeNext));
        Assert.NotEqual(AdminNetworkKeys.NetworkKey(Office), AdminNetworkKeys.NetworkKey(Elsewhere));
        Assert.Equal(AdminNetworkKeys.NetworkKey("2a02:c7c:1111:2222::1"), AdminNetworkKeys.NetworkKey("2a02:c7c:1111:9999::5"));
        Assert.Null(AdminNetworkKeys.AddressKey(null));
        Assert.DoesNotContain("102.89", AdminNetworkKeys.AddressKey(Office)!);
    }

    [Fact]
    public async Task Only_an_admin_s_sign_in_is_kept()
    {
        using var w = new World();
        var customer = User.Create("Ada Obi", "ada@example.com", "hash", Now.AddDays(-2));
        w.H.Db.Users.Add(customer);
        w.SignIn(Office, who: customer);
        w.SignIn(Office);
        Assert.Equal([w.Admin.Id], await w.H.Db.AdminSignIns.Select(s => s.UserId).ToListAsync());
    }

    [Fact]
    public async Task A_new_device_is_asked_about_by_email_the_owner_with_the_link_and_once_confirmed_it_is_known()
    {
        using var w = new World();
        w.SignIn(Office);
        var run = await w.Alert();

        Assert.Equal(1, run.Asked);
        var mine = Assert.Single(w.H.Email.CustomEmails, e => e.To.Email == w.Admin.Email);
        Assert.Equal("Was this you? A new sign-in to your NoteFusion admin account", mine.Subject);
        Assert.StartsWith("https://api.notefusion.studio/api/security/sign-ins/", mine.CtaUrl);
        var theirs = Assert.Single(w.H.Email.CustomEmails, e => e.To.Email == w.Other.Email);
        Assert.Null(theirs.CtaUrl);   // only the account's admin can answer
        Assert.Contains(Office, mine.BodyHtml);
        Assert.Contains("Ikeja, Lagos, Nigeria", mine.BodyHtml);
        Assert.Contains("MTN NIGERIA", mine.BodyHtml);
        Assert.Contains("Chrome &lt;b&gt;131&lt;/b&gt; on Windows 11", mine.BodyHtml);

        Assert.Equal(AdminSignInStatus.Confirmed, (await w.Answer(w.LinkToken("/sign-ins/"), mine: true)).Value);
        Assert.False((await w.Answer(w.LinkToken("/sign-ins/"), mine: true)).IsSuccess);   // single use

        // The same device on the carrier's next address: known, not asked.
        w.H.Email.CustomEmails.Clear();
        w.SignIn(OfficeNext, at: Now.AddDays(3));
        Assert.Equal(0, (await w.Alert()).Asked);
        Assert.Empty(w.H.Email.CustomEmails);
        Assert.Equal(AdminSignInStatus.Known, (await w.H.Db.AdminSignIns.OrderBy(s => s.AtUtc).LastAsync()).Status);

        // Another browser, or another country, is asked about again.
        w.SignIn(Elsewhere, at: Now.AddDays(4));
        Assert.Equal(1, (await w.Alert()).Asked);
    }

    [Fact]
    public async Task A_sign_in_on_a_known_device_and_network_rings_no_one_and_an_unknown_one_does()
    {
        using var w = new World();
        w.SignIn(Office);
        await w.Alert();
        Assert.Contains(w.H.WebPush.SentToConsole, p => p.Item2.Title == "Admin sign-in");
        await w.Answer(w.LinkToken("/sign-ins/"), mine: true);

        // The same browser on the carrier's next address: known, so no push to anyone.
        w.H.WebPush.SentToConsole.Clear();
        w.H.Push.Sent.Clear();
        w.SignIn(OfficeNext, at: Now.AddDays(3));
        var run = await w.Alert();
        Assert.Equal(0, run.SignIns);
        Assert.DoesNotContain(w.H.WebPush.SentToConsole, p => p.Item2.Title == "Admin sign-in");
        Assert.DoesNotContain(w.H.Push.Sent, p => p.Message.Title == "Admin sign-in");

        // Another country: rung as before.
        w.SignIn(Elsewhere, at: Now.AddDays(4));
        Assert.Equal(1, (await w.Alert()).SignIns);
        Assert.Contains(w.H.WebPush.SentToConsole, p => p.Item2.Title == "Admin sign-in");
    }

    [Fact]
    public async Task Not_me_ends_every_session_resets_the_password_removes_new_passkeys_and_blocks_the_address()
    {
        using var w = new World();
        var old = Passkey.Register(w.Admin.Id, [1], [2], 0, Guid.Empty, [], "My laptop", Now.AddDays(-30));
        w.H.Db.Passkeys.Add(old);
        var session = w.H.TokenIssuer.Issue(w.Admin);
        w.H.Db.AdminTrustedBrowsers.Add(AdminTrustedBrowser.Create(w.Admin.Id, "trusted-hash", "Chrome on Windows", Now.AddDays(-1)));
        await w.H.Db.SaveChangesAsync();

        w.SignIn(Elsewhere, device: "Web · Firefox on Linux", at: Now);
        // The intruder adds a passkey of their own straight after.
        w.H.Db.Passkeys.Add(Passkey.Register(w.Admin.Id, [3], [4], 0, Guid.Empty, [], "Intruder", Now.AddMinutes(2)));
        await w.H.Db.SaveChangesAsync();
        w.H.Clock.UtcNow = Now.AddMinutes(3);
        await w.Alert();

        w.H.Clock.UtcNow = Now.AddMinutes(10);
        Assert.Equal(AdminSignInStatus.Denied, (await w.Answer(w.LinkToken("/sign-ins/"), mine: false)).Value);

        var admin = await w.H.Db.Users.AsNoTracking().SingleAsync(u => u.Id == w.Admin.Id);
        Assert.Equal(Now.AddMinutes(10), admin.SessionsEndedAtUtc);
        Assert.False(w.H.Hasher.Verify("old-password", admin.PasswordHash!));
        Assert.Single(w.H.Email.ResetUrls);
        Assert.All(await w.H.Db.RefreshTokens.AsNoTracking().Where(t => t.UserId == w.Admin.Id).ToListAsync(), t => Assert.True(t.IsRevoked));
        Assert.All(await w.H.Db.AdminTrustedBrowsers.AsNoTracking().ToListAsync(), b => Assert.NotNull(b.RevokedAtUtc));
        Assert.Equal(["My laptop"], await w.H.Db.Passkeys.Where(p => p.UserId == w.Admin.Id).Select(p => p.Name).ToListAsync());
        Assert.True(await w.Blocked.IsBlockedAsync(w.H.Db, AdminNetworkKeys.AddressKey(Elsewhere), w.H.Clock.UtcNow, default));
        Assert.False(await w.Blocked.IsBlockedAsync(w.H.Db, AdminNetworkKeys.AddressKey(Office), w.H.Clock.UtcNow, default));
        Assert.Single(await w.H.Db.AdminAuditLogs.Where(a => a.Action == AdminAuditAction.SecureAdminAccount).ToListAsync());
        Assert.Contains(w.H.Email.CustomEmails, e => e.To.Email == w.Admin.Email && e.Subject == "Your NoteFusion admin account is secured");
        Assert.Contains(w.H.Email.CustomEmails, e => e.To.Email == w.Other.Email && e.Subject == "Francis's admin account was secured");
        Assert.Contains(w.H.WebPush.SentToConsole, s => s.Notification.Title == "Admin account secured");
        Assert.NotNull(session);
    }

    [Fact]
    public void A_token_issued_before_the_sessions_were_ended_is_refused_even_within_the_same_second()
    {
        var ended = new DateTime(2026, 11, 18, 10, 0, 5, 400, DateTimeKind.Utc);
        var access = new UserAccess(true, true, UserRole.Admin, ended);
        Assert.False(access.IssuedAfterSessionsEnded(ended.AddMinutes(-5)));
        Assert.False(access.IssuedAfterSessionsEnded(new DateTime(2026, 11, 18, 10, 0, 5, DateTimeKind.Utc)));
        Assert.True(access.IssuedAfterSessionsEnded(new DateTime(2026, 11, 18, 10, 0, 6, DateTimeKind.Utc)));
        Assert.True(new UserAccess(true, true, UserRole.Admin).IssuedAfterSessionsEnded(DateTime.MinValue));
    }

    [Fact]
    public async Task The_probe_email_encodes_the_paths_and_device()
    {
        using var w = new World();
        for (var i = 0; i < 12; i++)
            w.Probes.Record(Elsewhere, Now.AddSeconds(-20), "curl/8.4.0", "/api/admin/<script>");
        await w.Alert();

        var mail = w.H.Email.CustomEmails.Where(e => e.Subject == "Someone is trying the NoteFusion admin routes").ToList();
        Assert.Equal(2, mail.Count);
        Assert.All(mail, e =>
        {
            Assert.Contains(Elsewhere, e.BodyHtml);
            Assert.Contains("On a device that says it is <strong>curl/8.4.0</strong>", e.BodyHtml);
            Assert.Contains("/api/admin/&lt;script&gt;", e.BodyHtml);
            Assert.DoesNotContain("<script>", e.BodyHtml);
        });
    }

    [Fact]
    public async Task The_probe_email_shows_the_last_exact_ipv6_address_and_looks_up_its_place()
    {
        using var w = new World();
        const string first = "2001:db8:abcd:12::1", last = "2001:db8:abcd:12::7";
        w.Geo.Places[last] = new GeoPlace("Abuja", "FCT", "Nigeria", "SPECTRANET");
        for (var i = 0; i < 6; i++)
            w.Probes.Record(first, Now.AddSeconds(-20));
        for (var i = 0; i < 6; i++)
            w.Probes.Record(last, Now.AddSeconds(-10));
        await w.Alert();

        var mail = w.H.Email.CustomEmails.Where(e => e.Subject == "Someone is trying the NoteFusion admin routes").ToList();
        Assert.Equal(2, mail.Count);
        Assert.All(mail, e =>
        {
            Assert.Contains(last, e.BodyHtml);
            Assert.DoesNotContain("/64", e.BodyHtml);
            Assert.Contains("Abuja", e.BodyHtml);
        });
        Assert.DoesNotContain(w.Geo.Asked, a => a.Contains("/64"));
        Assert.Contains(last, w.Geo.Asked);
        Assert.True(await w.Blocked.IsBlockedAsync(w.H.Db, AdminNetworkKeys.AddressKey(last), Now, default) == false);   // proposed on the subscriber key
    }

    [Fact]
    public async Task An_address_probing_the_admin_routes_is_emailed_with_a_block_the_admins_can_start()
    {
        using var w = new World();
        for (var i = 0; i < 12; i++)
            w.Probes.Record(Elsewhere, Now.AddSeconds(-20));
        await w.Alert();

        var mail = w.H.Email.CustomEmails.Where(e => e.Subject == "Someone is trying the NoteFusion admin routes").ToList();
        Assert.Equal(2, mail.Count);   // every admin
        Assert.All(mail, e => Assert.Contains(Elsewhere, e.BodyHtml));
        var key = AdminNetworkKeys.AddressKey(Elsewhere);
        Assert.False(await w.Blocked.IsBlockedAsync(w.H.Db, key, Now, default));   // proposed, not yet blocked

        var start = new StartBlockCommandHandler(w.H.Db, w.H.Clock, w.Blocked);
        var token = w.LinkToken("/blocks/");
        Assert.True((await start.Handle(new StartBlockCommand(token), default)).IsSuccess);
        Assert.True(await w.Blocked.IsBlockedAsync(w.H.Db, key, Now, default));
        Assert.False((await start.Handle(new StartBlockCommand(token), default)).IsSuccess);
        Assert.False(await w.Blocked.IsBlockedAsync(w.H.Db, key, Now.AddDays(31), default));   // 30 days
    }

    [Fact]
    public async Task An_account_locked_by_wrong_passwords_is_emailed_to_every_admin()
    {
        using var w = new World();
        for (var i = 0; i < User.MaxFailedLoginAttempts; i++)
            w.Admin.RecordFailedLogin(Now.AddSeconds(-10));
        await w.H.Db.SaveChangesAsync();
        await w.Alert();
        Assert.Equal(2, w.H.Email.CustomEmails.Count(e => e.Subject == "Wrong passwords on Francis's admin account"));
    }
}
