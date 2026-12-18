using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NoteFusion.Api.Auth;
using NoteFusion.Application.Admin.PhoneLock;
using NoteFusion.Application.Admin.Security;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Security;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>
/// The admin routes against an outsider: the password stops opening the console once the admin has a passkey, a caller
/// who is not an admin is answered as a route that is not there, and the admins are told of sign-ins, new browsers, new
/// passkeys and probing.
/// </summary>
public class AdminRouteHardeningTests
{
    private static readonly DateTime Now = new(2026, 11, 10, 12, 0, 0, DateTimeKind.Utc);

    // ── The passkey is the console's key ──────────────────────────────────────

    [Fact]
    public async Task The_password_opens_the_console_only_until_the_admin_has_a_passkey()
    {
        using var h = new TestHarness(Now);
        const string password = "correct horse battery";
        var admin = User.CreateAdmin("Francis", "admin@example.com", h.Hasher.Hash(password), Now.AddDays(-9));
        h.Db.Users.Add(admin);
        await h.Db.SaveChangesAsync();
        var passes = new InMemoryAdminPhoneLock();
        var rule = new ConsolePasskeyRule(h.Db);
        UnlockConsoleWithPasswordCommandHandler Unlock(ConsolePasskeyRule r)
            => new(h.Db, new StubCurrentUser(admin.Id, admin.Role, admin.Email), h.Hasher, passes, h.Clock, h.QuotaGate, r);

        // No passkey yet: the password is the way in, so the first passkey can be added.
        Assert.True(await rule.PasswordOpensConsoleAsync(admin.Id, default));
        Assert.True((await Unlock(rule).Handle(new UnlockConsoleWithPasswordCommand(password), default)).IsSuccess);

        h.Db.Passkeys.Add(Passkey.Register(admin.Id, [1, 2, 3], [4, 5, 6], 0, Guid.Empty, [], "Laptop", Now));
        await h.Db.SaveChangesAsync();

        // With one, the right password is refused, and the refusal is no guess at it (no lockout count).
        Assert.False(await rule.PasswordOpensConsoleAsync(admin.Id, default));
        Assert.Equal(AdminPhoneLockErrors.PasskeyRequired,
            (await Unlock(rule).Handle(new UnlockConsoleWithPasswordCommand(password), default)).Error);
        Assert.Equal(AdminPhoneLockErrors.PasskeyRequired,
            (await Unlock(rule).Handle(new UnlockConsoleWithPasswordCommand("guess"), default)).Error);
        Assert.Equal(0, (await h.Db.Users.FindAsync(admin.Id))!.FailedLoginAttempts);

        // The switch for an admin who lost every passkey.
        var off = new ConsolePasskeyRule(h.Db, new ConsolePasskeySettings { RequirePasskey = false });
        Assert.True(await off.PasswordOpensConsoleAsync(admin.Id, default));
        Assert.True((await Unlock(off).Handle(new UnlockConsoleWithPasswordCommand(password), default)).IsSuccess);
    }

    // ── An admin route does not exist for anyone else ─────────────────────────

    [Fact]
    public async Task A_caller_who_is_not_an_admin_gets_the_404_of_a_route_that_is_not_there()
    {
        using var h = new TestHarness(Now);
        var admin = User.CreateAdmin("Francis", "admin@example.com", "hash", Now.AddDays(-9));
        var customer = User.Create("Ada Obi", "ada@example.com", "hash", Now.AddDays(-9));
        h.Db.Users.AddRange(admin, customer);
        await h.Db.SaveChangesAsync();

        // No token, or one that did not verify.
        Assert.Equal(404, await Answer(h, user: null, PolicyAuthorizationResult.Challenge()));
        // A signed-in customer.
        Assert.Equal(404, await Answer(h, Principal(customer.Id, "User"), PolicyAuthorizationResult.Forbid()));
        // A token that says Admin for an account the database does not call one (demoted since it was issued).
        Assert.Equal(404, await Answer(h, Principal(customer.Id, "Admin"), PolicyAuthorizationResult.Forbid()));

        // An admin is told the truth: locked, and why.
        var locked = AuthorizationFailure.Failed([new AuthorizationFailureReason(
            new UnlockedPhoneHandler(new InMemoryAdminPhoneLock(), new HttpContextAccessor(), h.Clock), AdminPhoneLockErrors.Locked.Code)]);
        Assert.Equal(403, await Answer(h, Principal(admin.Id, "Admin"), PolicyAuthorizationResult.Forbid(locked)));
    }

    [Fact]
    public async Task Only_an_admins_own_token_that_has_run_out_keeps_its_401()
    {
        using var ours = RSA.Create(2048);
        using var theirs = RSA.Create(2048);
        var validation = new TokenValidationParameters
        {
            ValidateIssuer = false,
            ValidateAudience = false,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,
            IssuerSigningKey = new RsaSecurityKey(ours),
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
        };

        // Ours and an admin's, expired: marked, so the console refreshes it.
        Assert.True(await Marked(Token(ours, "Admin", expired: true), validation));
        // Ours and a customer's, expired: not an admin's, so it sees no admin route.
        Assert.False(await Marked(Token(ours, "User", expired: true), validation));
        // Forged (another key) saying Admin and expired: it fails on the signature, never on the date.
        Assert.False(await Marked(Token(theirs, "Admin", expired: true), validation));
        Assert.False(await Marked("not.a.token", validation));
    }

    [Fact]
    public async Task Refused_admin_requests_are_counted_but_an_admins_own_404_is_not()
    {
        var probes = new AdminProbeLog();
        var clock = new FixedClock(Now);

        async Task Request(string path, int status, ClaimsPrincipal? user)
        {
            var http = new DefaultHttpContext();
            http.Request.Path = path;
            await new AdminProbeMiddleware(c =>
            {
                c.Response.StatusCode = status;
                if (user is not null) c.User = user;
                return Task.CompletedTask;
            }).InvokeAsync(http, probes, new StubClientIpAddress { Current = "203.0.113.9" }, clock);
        }

        for (var i = 0; i < AdminProbeLog.Threshold - 1; i++)
            await Request("/api/admin/users", 404, null);
        await Request("/api/admin/users/123", 404, Principal(Guid.NewGuid(), "Admin")); // an admin, a user who is gone
        await Request("/api/library", 404, null);                                       // not an admin route
        await Request("/api/admin/analytics/overview", 200, Principal(Guid.NewGuid(), "Admin"));
        Assert.Empty(probes.Drain(Now));

        await Request("/API/ADMIN/anything", 404, Principal(Guid.NewGuid(), "User"));
        var probe = Assert.Single(probes.Drain(Now));
        Assert.Equal(("203.0.113.9", AdminProbeLog.Threshold), (probe.Address, probe.Requests));
    }

    [Fact]
    public void An_address_is_reported_once_an_hour_and_forgotten_when_it_stops()
    {
        var probes = new AdminProbeLog();
        for (var i = 0; i < AdminProbeLog.Threshold; i++)
            probes.Record("203.0.113.9", Now.AddSeconds(i));
        probes.Record("198.51.100.4", Now); // one stray request is not a probe

        Assert.Single(probes.Drain(Now.AddMinutes(1)));
        probes.Record("203.0.113.9", Now.AddMinutes(2));
        Assert.Empty(probes.Drain(Now.AddMinutes(3)));           // told already
        Assert.Empty(probes.Drain(Now.AddMinutes(30)));          // and the old requests have left the window

        for (var i = 0; i < AdminProbeLog.Threshold; i++)
            probes.Record("203.0.113.9", Now.AddMinutes(61).AddSeconds(i));
        Assert.Single(probes.Drain(Now.AddMinutes(62)));         // an hour on, it is news again
    }

    // ── The admins are told ───────────────────────────────────────────────────

    [Fact]
    public async Task Admins_are_told_of_sign_ins_new_browsers_new_passkeys_and_probing_once_each()
    {
        using var h = new TestHarness(Now);
        var admin = User.CreateAdmin("Francis Admin", "admin@example.com", "hash", Now.AddDays(-9));
        var customer = User.Create("Ada Obi", "ada@example.com", "hash", Now.AddDays(-9));
        h.Db.Users.AddRange(admin, customer);
        h.Db.DeviceTokens.Add(DeviceToken.Create(admin.Id, "ExponentPushToken[admin]", "android", 42, Now.AddDays(-1)));
        h.Db.WebPushSubscriptions.Add(WebPushSubscription.Create(
            admin.Id, "https://fcm.googleapis.com/fcm/send/abc", "p256dh", "auth", null, Now.AddDays(-1), WebPushSubscription.ConsoleAudience));
        var session = AdminSession.Start(Guid.NewGuid(), admin.Id, null, "password", "web", "Web · Chrome on Windows", "102.89.34.17", "key", Now.AddSeconds(-20),
            "Chrome 131 on Windows 11");
        session.SetPlace("Ikeja", "Lagos", "Nigeria", "MTN NIGERIA", Now.AddSeconds(-19));
        h.Db.AdminSessions.Add(session);
        h.Db.AdminTrustedBrowsers.Add(AdminTrustedBrowser.Create(admin.Id, "hash", "Chrome on Windows", Now.AddSeconds(-15)));
        h.Db.Passkeys.Add(Passkey.Register(admin.Id, [1, 2, 3], [4, 5, 6], 0, Guid.Empty, [], "Laptop", Now.AddSeconds(-10)));
        await h.Db.SaveChangesAsync();
        var probes = new AdminProbeLog();
        for (var i = 0; i < 12; i++)
            probes.Record("203.0.113.9", Now.AddSeconds(-30));
        var handler = new SendAdminSecurityAlertsCommandHandler(
            h.Db, h.WebPush, h.Push, probes, h.Clock, NullLogger<SendAdminSecurityAlertsCommandHandler>.Instance,
            places: new AdminAlertPlaces(new NoteFusion.Tests.Support.FixedGeoPlaceLookup(), new AdminPlaceCache(), h.Clock));

        var run = (await handler.Handle(new SendAdminSecurityAlertsCommand(Now.AddSeconds(-30), Now), default)).Value;

        Assert.Equal(new AdminSecurityRun(1, 1, 1, 1), run);
        var titles = h.WebPush.SentToConsole.Select(s => s.Notification.Title).ToList();
        Assert.Equal(["Admin sign-in", "New browser remembered", "Passkey added", "Admin routes are being probed"], titles);
        Assert.Equal("Francis signed in with the password from Ikeja, Nigeria, on a device that says it is Chro…",
            h.WebPush.SentToConsole[0].Notification.Body);
        Assert.DoesNotContain(h.WebPush.SentToConsole, s => s.Notification.Body.Contains("102.89.34.17"));
        Assert.Equal(4, h.Push.DeviceSends.Count);
        Assert.All(h.Push.DeviceSends, s => Assert.Equal(["ExponentPushToken[admin]"], s.Tokens));
        // The address is for the log, never a lock screen.
        Assert.DoesNotContain(h.WebPush.SentToConsole, s => s.Notification.Body.Contains("203.0.113.9"));

        // The window has moved on: nothing is told twice.
        var again = (await handler.Handle(new SendAdminSecurityAlertsCommand(Now, Now.AddSeconds(30)), default)).Value;
        Assert.Equal(AdminSecurityRun.Nothing, again);
        Assert.Equal(4, h.WebPush.SentToConsole.Count);
    }

    [Fact]
    public void The_probe_log_keeps_the_last_device_and_five_paths()
    {
        var log = new AdminProbeLog();
        foreach (var path in new[] { "/api/admin/users", "/api/admin/users", "/api/admin/users", "/api/admin/users", "/api/admin/a",
                     "/api/admin/b", "/api/admin/c", "/api/admin/d", "/api/admin/e", "/api/admin/users?x=1" })
            log.Record("185.220.101.4", Now, "curl/8.4.0", path);
        log.Record("185.220.101.4", Now, "curl/8.4.0", null);
        var probe = Assert.Single(log.Drain(Now));
        Assert.Equal(11, probe.Requests);
        Assert.Equal("curl/8.4.0", probe.LastDevice);
        Assert.Equal(new[] { "/api/admin/users", "/api/admin/a", "/api/admin/b", "/api/admin/c", "/api/admin/d" }, probe.Paths);
    }

    [Fact]
    public async Task The_probe_middleware_records_the_device_from_the_user_agent()
    {
        var probes = new AdminProbeLog();
        var http = new DefaultHttpContext();
        http.Request.Path = "/api/admin/users";
        http.Request.Headers.UserAgent = "curl/8.4.0";
        await new AdminProbeMiddleware(c => { c.Response.StatusCode = 404; return Task.CompletedTask; })
            .InvokeAsync(http, probes, new StubClientIpAddress { Current = "203.0.113.9" }, new FixedClock(Now));
        for (var i = 0; i < AdminProbeLog.Threshold - 1; i++)
            probes.Record("203.0.113.9", Now);
        Assert.Equal("curl/8.4.0", Assert.Single(probes.Drain(Now)).LastDevice);
    }

    [Fact]
    public void The_probe_push_names_the_place_only_for_one_address()
    {
        Assert.Equal("12 refused requests in 10 minutes from Ikeja, Nigeria. Nothing got in.", AdminSecurityAlertCopy.Probed(12, 1, "Ikeja, Nigeria").Body);
        Assert.Equal("12 refused requests in 10 minutes from 3 addresses. Nothing got in.", AdminSecurityAlertCopy.Probed(12, 3, null).Body);
    }

    [Fact]
    public void Every_security_alert_fits_a_lock_screen()
    {
        var all = new[]
        {
            AdminSecurityAlertCopy.SignIn("Oluwagbohunmi Francis", "method=email_code", "app"),
            AdminSecurityAlertCopy.SignIn(null, "method=passkey", "web"),
            AdminSecurityAlertCopy.BrowserRemembered("Oluwagbohunmi Francis", "Samsung Internet on Android"),
            AdminSecurityAlertCopy.PasskeyAdded("Francis", "A passkey with quite a long name on it"),
            AdminSecurityAlertCopy.Probed(1234, 12),
            AdminSecurityAlertCopy.LockedOut("Oluwagbohunmi Francis"),
        };
        Assert.All(all, a =>
        {
            Assert.InRange(a.Title.Length, 1, AdminSecurityAlertCopy.TitleMax);
            Assert.InRange(a.Body.Length, 1, AdminSecurityAlertCopy.BodyMax);
            Assert.Equal("security", a.Kind);
        });
        Assert.Equal("An admin signed in on the web with a passkey. Not you? Change the password.", all[1].Body);
        Assert.Equal("1234 refused requests in 10 minutes from 12 addresses. Nothing got in.", all[4].Body);
    }

    // ── No way round the lock ─────────────────────────────────────────────────

    [Fact]
    public async Task With_a_passkey_the_password_confirms_nothing_and_a_wrong_one_is_no_guess()
    {
        using var h = new TestHarness(Now);
        const string password = "correct horse battery";
        var admin = User.CreateAdmin("Francis", "admin@example.com", h.Hasher.Hash(password), Now.AddDays(-9));
        h.Db.Users.Add(admin);
        await h.Db.SaveChangesAsync();
        var passes = new InMemoryAdminPhoneLock();
        // A pass a remembered browser's token opened: open, never fresh.
        var pass = passes.Open(admin.Id, null, Now, fresh: false);
        var confirm = new NoteFusion.Application.Admin.Commands.ConfirmAdminPasswordCommandHandler(
            h.Db, new StubCurrentUser(admin.Id, UserRole.Admin), h.Hasher, h.Clock, passes, h.QuotaGate);
        Task<NoteFusion.Shared.Results.Result> Confirm(string typed)
            => confirm.Handle(new NoteFusion.Application.Admin.Commands.ConfirmAdminPasswordCommand(typed, pass.Token), default);

        // Before the first passkey the password is the admin's proof, as it is at the console's own unlock.
        Assert.True((await Confirm(password)).IsSuccess);

        h.Db.Passkeys.Add(Passkey.Register(admin.Id, [1, 2, 3], [4, 5, 6], 0, Guid.Empty, [], "Laptop", Now));
        await h.Db.SaveChangesAsync();
        h.Clock.UtcNow = Now.AddMinutes(5);

        Assert.Equal("ADMIN_PASSKEY_REQUIRED", (await Confirm(password)).Error.Code);
        Assert.Equal("ADMIN_PASSKEY_REQUIRED", (await Confirm("guess")).Error.Code);
        Assert.Equal(0, admin.FailedLoginAttempts);
        Assert.True(h.Clock.UtcNow - passes.Touch(pass.Token, admin.Id, h.Clock.UtcNow)!.UnlockedAtUtc > AdminPhoneLockRules.FreshFor);
    }

    [Fact]
    public async Task A_password_reset_takes_an_admins_remembered_browsers_and_phone_keys_with_it()
    {
        using var h = new TestHarness(Now);
        var admin = User.CreateAdmin("Francis", "admin@example.com", h.Hasher.Hash("old password 1"), Now.AddDays(-9));
        var other = User.CreateAdmin("Ada", "ada@example.com", "hash", Now.AddDays(-9));
        h.Db.Users.AddRange(admin, other);
        h.Db.AdminTrustedBrowsers.AddRange(
            AdminTrustedBrowser.Create(admin.Id, "browser", "Chrome on Windows", Now.AddDays(-1)),
            AdminTrustedBrowser.Create(other.Id, "theirs", "Safari on macOS", Now.AddDays(-1)));
        h.Db.AdminPhoneKeys.AddRange(
            AdminPhoneKey.Create(admin.Id, "phone", "Pixel 8", Now.AddDays(-1)),
            AdminPhoneKey.Create(other.Id, "their phone", "Galaxy", Now.AddDays(-1)));
        h.Db.Passkeys.Add(Passkey.Register(admin.Id, [1, 2, 3], [4, 5, 6], 0, Guid.Empty, [], "Laptop", Now.AddDays(-1)));
        admin.SetPasswordResetToken(
            Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("reset-me"))).ToLowerInvariant(), Now);
        await h.Db.SaveChangesAsync();

        var reset = await new NoteFusion.Application.Auth.Commands.ResetPasswordCommandHandler(h.Db, h.Hasher, h.Clock, h.Email)
            .Handle(new NoteFusion.Application.Auth.Commands.ResetPasswordCommand(admin.Email, "reset-me", "brand-new-pw1"), default);
        Assert.True(reset.IsSuccess);
        h.Db.ChangeTracker.Clear();

        // Whoever had the old password may have set these up. The passkey is the admin's own proof, and stays.
        Assert.All(h.Db.AdminTrustedBrowsers.Where(b => b.UserId == admin.Id), b => Assert.False(b.IsActiveAt(Now)));
        Assert.All(h.Db.AdminPhoneKeys.Where(k => k.UserId == admin.Id), k => Assert.False(k.IsActive));
        Assert.Single(h.Db.Passkeys.Where(p => p.UserId == admin.Id));
        Assert.True(h.Db.AdminTrustedBrowsers.Single(b => b.UserId == other.Id).IsActiveAt(Now));
        Assert.True(h.Db.AdminPhoneKeys.Single(k => k.UserId == other.Id).IsActive);
    }

    [Fact]
    public async Task An_account_that_stops_being_an_admin_keeps_no_passkey_browser_or_phone_key()
    {
        using var h = new TestHarness(Now);
        var owner = User.CreateAdmin("Francis", "admin@example.com", "hash", Now.AddDays(-9));
        var demoted = User.CreateAdmin("Ada", "ada@example.com", "hash", Now.AddDays(-9));
        h.Db.Users.AddRange(owner, demoted);
        h.Db.AdminTrustedBrowsers.Add(AdminTrustedBrowser.Create(demoted.Id, "browser", "Chrome on Windows", Now.AddDays(-1)));
        h.Db.AdminPhoneKeys.Add(AdminPhoneKey.Create(demoted.Id, "phone", "Pixel 8", Now.AddDays(-1)));
        h.Db.Passkeys.AddRange(
            Passkey.Register(demoted.Id, [1, 2, 3], [4, 5, 6], 0, Guid.Empty, [], "Laptop", Now.AddDays(-1)),
            Passkey.Register(owner.Id, [7, 8, 9], [4, 5, 6], 0, Guid.Empty, [], "Owner's", Now.AddDays(-1)));
        await h.Db.SaveChangesAsync();

        var result = await new NoteFusion.Application.Admin.Commands.SetUserRoleCommandHandler(
                h.Db, new StubCurrentUser(owner.Id, UserRole.Admin), h.AuditAs(owner), h.Clock)
            .Handle(new NoteFusion.Application.Admin.Commands.SetUserRoleCommand(demoted.Id, UserRole.User), default);
        Assert.True(result.IsSuccess);
        h.Db.ChangeTracker.Clear();

        Assert.Empty(h.Db.Passkeys.Where(p => p.UserId == demoted.Id));
        Assert.False(h.Db.AdminTrustedBrowsers.Single().IsActiveAt(Now));
        Assert.False(h.Db.AdminPhoneKeys.Single().IsActive);
        Assert.Single(h.Db.Passkeys.Where(p => p.UserId == owner.Id));
    }

    [Fact]
    public async Task Admins_are_told_when_wrong_passwords_lock_an_admin_account_and_never_a_customers()
    {
        using var h = new TestHarness(Now);
        var admin = User.CreateAdmin("Francis Admin", "admin@example.com", "hash", Now.AddDays(-9));
        var customer = User.Create("Ada Obi", "ada@example.com", "hash", Now.AddDays(-9));
        h.Db.Users.AddRange(admin, customer);
        h.Db.WebPushSubscriptions.Add(WebPushSubscription.Create(
            admin.Id, "https://fcm.googleapis.com/fcm/send/abc", "p256dh", "auth", null, Now.AddDays(-1), WebPushSubscription.ConsoleAudience));
        for (var i = 0; i < User.MaxFailedLoginAttempts; i++)
        {
            admin.RecordFailedLogin(Now.AddSeconds(-10));
            customer.RecordFailedLogin(Now.AddSeconds(-10));
        }
        await h.Db.SaveChangesAsync();
        var handler = new SendAdminSecurityAlertsCommandHandler(
            h.Db, h.WebPush, h.Push, new AdminProbeLog(), h.Clock, NullLogger<SendAdminSecurityAlertsCommandHandler>.Instance);

        var run = (await handler.Handle(new SendAdminSecurityAlertsCommand(Now.AddSeconds(-30), Now), default)).Value;

        Assert.Equal(1, run.Lockouts);
        var told = Assert.Single(h.WebPush.SentToConsole).Notification;
        Assert.Equal("Wrong passwords on an admin account", told.Title);
        Assert.Equal("5 wrong passwords: Francis’s sign-in is locked for 30 minutes. Was it you?", told.Body);
        // Still locked a moment later, and told once.
        Assert.Equal(AdminSecurityRun.Nothing,
            (await handler.Handle(new SendAdminSecurityAlertsCommand(Now, Now.AddSeconds(30)), default)).Value);
    }

    [Fact]
    public void A_prober_is_counted_by_subscriber_so_a_whole_ipv6_block_is_one()
    {
        var probes = new AdminProbeLog();
        for (var i = 0; i < AdminProbeLog.Threshold; i++)
            probes.Record($"2001:db8:1:2::{i + 1:x}", Now.AddSeconds(i));

        var probe = Assert.Single(probes.Drain(Now.AddMinutes(1)));
        Assert.Equal("2001:db8:1:2::/64", probe.Address);
        Assert.Equal("203.0.113.9", AdminProbeLog.Subscriber("::ffff:203.0.113.9"));
        Assert.Equal("unknown", AdminProbeLog.Subscriber(" "));
    }

    [Fact]
    public async Task The_wrong_verb_on_an_admin_route_is_the_same_bare_404_and_counted()
    {
        var probes = new AdminProbeLog();
        var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(probes);
        builder.Services.AddSingleton<IClientIpAddress>(new StubClientIpAddress("203.0.113.9"));
        builder.Services.AddSingleton<IDateTimeProvider>(new FixedClock(Now));
        await using var app = builder.Build();
        app.UseRouting();
        app.UseMiddleware<AdminProbeMiddleware>();
        app.MapPost("/api/admin/users/{id}/suspend", () => "done");
        app.MapPost("/api/library/{id}/opened", () => "done");
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        var admin = await client.GetAsync("/api/admin/users/7/suspend");
        var madeUp = await client.GetAsync("/api/admin/nothing-here");
        var elsewhere = await client.GetAsync("/api/library/7/opened");

        Assert.Equal(System.Net.HttpStatusCode.NotFound, admin.StatusCode);
        Assert.False(admin.Content.Headers.Contains("Allow"));
        Assert.Equal(madeUp.StatusCode, admin.StatusCode);
        Assert.Equal("", await admin.Content.ReadAsStringAsync());
        // Only the admin routes hide: any other route keeps routing's own answer.
        Assert.Equal(System.Net.HttpStatusCode.MethodNotAllowed, elsewhere.StatusCode);
        for (var i = 0; i < AdminProbeLog.Threshold; i++)
            await client.GetAsync("/api/admin/users/7/suspend");
        Assert.Equal(AdminProbeLog.Threshold + 2, Assert.Single(probes.Drain(Now)).Requests);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static ClaimsPrincipal Principal(Guid userId, string role)
        => new(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId.ToString()), new Claim(ClaimTypes.Role, role)], "test"));

    /// <summary>The status an admin route's refusal is answered with.</summary>
    private static async Task<int> Answer(TestHarness h, ClaimsPrincipal? user, PolicyAuthorizationResult result)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new UserAccessCache(new MemoryCache(new MemoryCacheOptions())));
        services.AddSingleton<IApplicationDbContext>(h.Db);
        services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, RefusingScheme>("test", null);
        var http = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        http.Response.StatusCode = 200;
        if (user is not null)
            http.User = user;
        var policy = new AuthorizationPolicyBuilder("test")
            .RequireAuthenticatedUser().AddRequirements(new CurrentAdminRequirement(), new UnlockedPhoneRequirement()).Build();

        await new UnlockedPhoneResultHandler().HandleAsync(_ => Task.CompletedTask, http, policy, result);
        return http.Response.StatusCode;
    }

    /// <summary>Whether a request carrying <paramref name="token"/> is marked as an admin's expired token.</summary>
    private static async Task<bool> Marked(string token, TokenValidationParameters validation)
    {
        var outcome = await new JsonWebTokenHandler().ValidateTokenAsync(token, validation);
        if (outcome.IsValid)
            return false;
        var http = new DefaultHttpContext();
        http.Request.Headers.Authorization = $"Bearer {token}";
        var scheme = new AuthenticationScheme(JwtBearerDefaults.AuthenticationScheme, null, typeof(JwtBearerHandler));
        await AdminRouteGuard.NoteExpiredAdminTokenAsync(
            new AuthenticationFailedContext(http, scheme, new JwtBearerOptions()) { Exception = outcome.Exception });
        return await AdminRouteGuard.IsKnownAdminAsync(http, PolicyAuthorizationResult.Challenge());
    }

    private static string Token(RSA key, string role, bool expired)
        => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity([new Claim("sub", Guid.NewGuid().ToString()), new Claim(ClaimTypes.Role, role)]),
            NotBefore = Now.AddHours(-2),
            Expires = expired ? DateTime.UtcNow.AddMinutes(-5) : DateTime.UtcNow.AddMinutes(5),
            IssuedAt = DateTime.UtcNow.AddHours(-2),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(key), SecurityAlgorithms.RsaSha256),
        });

    /// <summary>A scheme that answers a challenge 401 and a forbid 403, as the bearer scheme does.</summary>
    private sealed class RefusingScheme(
        Microsoft.Extensions.Options.IOptionsMonitor<AuthenticationSchemeOptions> options,
        Microsoft.Extensions.Logging.ILoggerFactory logger, System.Text.Encodings.Web.UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }
}
