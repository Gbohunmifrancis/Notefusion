using System.IdentityModel.Tokens.Jwt;
using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Auth;
using NoteFusion.Api.Controllers;
using NoteFusion.Application.Admin.PhoneLock;
using NoteFusion.Application.Auth.Commands;
using NoteFusion.Application.Auth.Services;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Security;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>
/// The phone's Admin lock, server side (board f-admin/10 revised): a phone's token reaches no admin route without an
/// open pass, a pass comes only from the phone's fingerprint-locked key or the password plus an emailed code, and the
/// destructive actions want a fresh one.
/// </summary>
public class AdminPhoneLockTests
{
    private static readonly DateTime Now = new(2026, 10, 19, 9, 0, 0, DateTimeKind.Utc);
    private const string Password = "correct horse battery";

    // ── Setting a phone up ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Setting_up_takes_the_password_then_the_emailed_code_and_keeps_only_the_keys_hash()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var phoneLock = new InMemoryAdminPhoneLock();

        var sent = await RequestCode(h, admin, phoneLock, Password, AdminPhoneLockRules.PurposeSetup);
        Assert.True(sent.IsSuccess);
        Assert.Equal("fr•••@notefusion.studio", sent.Value.SentTo);
        var code = Assert.Single(h.Email.AdminCodes);

        var setUp = await SetUp(h, admin, phoneLock, sent.Value.CodeId, code);
        Assert.True(setUp.IsSuccess);

        var key = Assert.Single(h.Db.AdminPhoneKeys);
        Assert.Equal("Pixel 7", key.Label);
        Assert.NotEqual(setUp.Value.Secret, key.SecretHash);
        Assert.True(AdminPhoneLockRules.Matches(key, setUp.Value.Secret));
        Assert.NotNull(phoneLock.Touch(setUp.Value.Session, admin.Id, Now));
        Assert.Contains(h.Email.Sent, s => s.Kind == "admin-phone-added");
        Assert.Contains(h.Db.AdminAuditLogs, l => l.Action == AdminAuditAction.SetUpAdminPhone);

        // The code opened one thing once.
        var again = await SetUp(h, admin, phoneLock, sent.Value.CodeId, code);
        Assert.Equal("ADMIN_CODE_WRONG", again.Error.Code);
    }

    [Fact]
    public async Task With_a_passkey_the_code_is_never_emailed_it_is_shown_in_the_console_to_the_admin_alone()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var other = User.CreateAdmin("Ada", "ada@notefusion.studio", h.Hasher.Hash(Password), Now.AddDays(-9));
        h.Db.Users.Add(other);
        h.Db.Passkeys.Add(Passkey.Register(admin.Id, [1, 2, 3], [4, 5, 6], 0, Guid.Empty, [], "Laptop", Now));
        h.Db.SaveChanges();
        var phoneLock = new InMemoryAdminPhoneLock();
        Task<NoteFusion.Shared.Results.Result<List<AdminPhoneCodeDto>>> Shown(User who)
            => new GetAdminPhoneCodesQueryHandler(new StubCurrentUser(who.Id, UserRole.Admin), phoneLock, h.Clock)
                .Handle(new GetAdminPhoneCodesQuery(), default);

        // The password and the inbox together are not the admin: whoever reset the one holds the other.
        var sent = await RequestCode(h, admin, phoneLock, Password, AdminPhoneLockRules.PurposeSetup);
        Assert.True(sent.Value.InConsole);
        Assert.Equal(AdminPhoneLockRules.ShownInConsole, sent.Value.SentTo);
        Assert.Empty(h.Email.AdminCodes);

        // The console shows it to this admin, and nothing of it to another.
        var code = Assert.Single((await Shown(admin)).Value);
        Assert.Equal((AdminPhoneLockRules.PurposeSetup, sent.Value.ExpiresAtUtc), (code.Purpose, code.ExpiresAtUtc));
        Assert.Empty((await Shown(other)).Value);

        // Typed on the phone it sets the phone up, once; then nothing is waiting.
        Assert.True((await SetUp(h, admin, phoneLock, sent.Value.CodeId, code.Code)).IsSuccess);
        Assert.Empty((await Shown(admin)).Value);

        // An expired code is not shown, and an admin without a passkey is still emailed theirs.
        await RequestCode(h, admin, phoneLock, Password, AdminPhoneLockRules.PurposeUnlock);
        h.Clock.UtcNow = Now + AdminPhoneLockRules.CodeLifetime;
        Assert.Empty((await Shown(admin)).Value);
        Assert.False((await RequestCode(h, other, phoneLock, Password, AdminPhoneLockRules.PurposeSetup)).Value.InConsole);
        Assert.Single(h.Email.AdminCodes);
    }

    [Fact]
    public async Task A_wrong_password_sends_no_code()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);

        var sent = await RequestCode(h, admin, new InMemoryAdminPhoneLock(), "guess", AdminPhoneLockRules.PurposeSetup);

        Assert.Equal("ADMIN_PASSWORD_INCORRECT", sent.Error.Code);
        Assert.Empty(h.Email.AdminCodes);
    }

    [Fact]
    public async Task A_new_setup_retires_the_key_a_new_fingerprint_wiped()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var phoneLock = new InMemoryAdminPhoneLock();
        var first = await SetUpFully(h, admin, phoneLock);

        var second = await SetUpFully(h, admin, phoneLock, replaces: first.KeyId);

        Assert.False(h.Db.AdminPhoneKeys.Single(k => k.Id == first.KeyId).IsActive);
        var unlock = await Unlock(h, admin, phoneLock, first.KeyId, first.Secret);
        Assert.Equal("ADMIN_PHONE_KEY_INVALID", unlock.Error.Code);
        Assert.True((await Unlock(h, admin, phoneLock, second.KeyId, second.Secret)).IsSuccess);
    }

    // ── Unlocking ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_phones_key_opens_a_pass_and_a_wrong_one_counts_towards_a_lockout()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var phoneLock = new InMemoryAdminPhoneLock();
        var phone = await SetUpFully(h, admin, phoneLock);

        var opened = await Unlock(h, admin, phoneLock, phone.KeyId, phone.Secret);
        Assert.True(opened.IsSuccess);
        Assert.NotNull(phoneLock.Touch(opened.Value.Session, admin.Id, Now));

        for (var i = 0; i < AdminPhoneLockRules.FailureLimit - 1; i++)
            Assert.Equal("ADMIN_PHONE_KEY_INVALID", (await Unlock(h, admin, phoneLock, phone.KeyId, "not-it")).Error.Code);
        Assert.Equal("ADMIN_PHONE_KEY_INVALID", (await Unlock(h, admin, phoneLock, phone.KeyId, "not-it")).Error.Code);

        // Locked out: even the right key waits, and the passes it held are ended.
        Assert.Equal("ADMIN_LOCK_TOO_MANY", (await Unlock(h, admin, phoneLock, phone.KeyId, phone.Secret)).Error.Code);
        Assert.Null(phoneLock.Touch(opened.Value.Session, admin.Id, Now));
        Assert.False(phoneLock.IsLockedOut(admin.Id, Now + AdminPhoneLockRules.LockoutFor));
    }

    [Fact]
    public async Task Another_admins_key_opens_nothing()
    {
        using var h = new TestHarness(Now);
        var mine = Admin(h);
        var theirs = Admin(h, "other@notefusion.studio");
        var phoneLock = new InMemoryAdminPhoneLock();
        var phone = await SetUpFully(h, theirs, phoneLock);

        Assert.Equal("ADMIN_PHONE_KEY_INVALID", (await Unlock(h, mine, phoneLock, phone.KeyId, phone.Secret)).Error.Code);
    }

    [Fact]
    public async Task A_phone_with_no_sensor_opens_with_the_password_and_an_emailed_code()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var phoneLock = new InMemoryAdminPhoneLock();
        var sent = await RequestCode(h, admin, phoneLock, Password, AdminPhoneLockRules.PurposeUnlock);
        var verify = new VerifyAdminCodeCommandHandler(new StubCurrentUser(admin.Id, UserRole.Admin), phoneLock, h.Clock);

        // A setup code is not an unlock code, and a wrong code is wrong.
        Assert.Equal("ADMIN_CODE_WRONG", (await verify.Handle(new VerifyAdminCodeCommand(sent.Value.CodeId, "000000x"), default)).Error.Code);

        var opened = await verify.Handle(new VerifyAdminCodeCommand(sent.Value.CodeId, h.Email.AdminCodes[^1]), default);
        Assert.True(opened.IsSuccess);
        Assert.NotNull(phoneLock.Touch(opened.Value.Session, admin.Id, Now));
    }

    [Fact]
    public void Codes_expire_and_an_account_gets_five_an_hour()
    {
        var phoneLock = new InMemoryAdminPhoneLock();
        var user = Guid.NewGuid();
        var code = phoneLock.IssueCode(user, AdminPhoneLockRules.PurposeUnlock, Now)!;

        Assert.Equal(AdminCodeCheck.Expired,
            phoneLock.CheckCode(user, code.CodeId, code.Code, AdminPhoneLockRules.PurposeUnlock, Now + AdminPhoneLockRules.CodeLifetime));

        for (var i = 1; i < AdminPhoneLockRules.CodesPerHour; i++)
            Assert.NotNull(phoneLock.IssueCode(user, AdminPhoneLockRules.PurposeUnlock, Now.AddMinutes(i)));
        Assert.Null(phoneLock.IssueCode(user, AdminPhoneLockRules.PurposeUnlock, Now.AddMinutes(10)));
        Assert.NotNull(phoneLock.IssueCode(user, AdminPhoneLockRules.PurposeUnlock, Now.AddMinutes(61)));
    }

    [Fact]
    public void A_pass_ends_an_hour_after_its_last_request_and_an_hour_after_it_opened()
    {
        var phoneLock = new InMemoryAdminPhoneLock();
        var user = Guid.NewGuid();
        var pass = phoneLock.Open(user, null, Now);

        Assert.Null(phoneLock.Touch(pass.Token, Guid.NewGuid(), Now)); // never another account's
        Assert.NotNull(phoneLock.Touch(pass.Token, user, Now.AddMinutes(4)));
        Assert.NotNull(phoneLock.Touch(pass.Token, user, Now.AddMinutes(45))); // left alone for most of an hour
        Assert.Null(phoneLock.Touch(pass.Token, user, Now.AddMinutes(60)));

        var quiet = phoneLock.Open(user, null, Now);
        Assert.NotNull(phoneLock.Touch(quiet.Token, user, Now.AddMinutes(59)));
        Assert.Null(phoneLock.Touch(quiet.Token, user, Now.AddMinutes(61)));

        var busy = phoneLock.Open(user, null, Now);
        for (var minute = 4; minute < 60; minute += 4)
            Assert.NotNull(phoneLock.Touch(busy.Token, user, Now.AddMinutes(minute)));
        Assert.Null(phoneLock.Touch(busy.Token, user, Now.AddMinutes(60)));

        var closed = phoneLock.Open(user, null, Now);
        phoneLock.Close(closed.Token);
        Assert.Null(phoneLock.Touch(closed.Token, user, Now));
    }

    [Fact]
    public void Requests_on_one_pass_at_the_same_moment_are_never_turned_away_and_an_unlock_is_never_lost()
    {
        // Every admin request moves its pass on. Giving up when another request had just moved the same pass turned
        // a console's parallel calls away as locked; writing back blindly could undo an unlock made in between.
        var phoneLock = new InMemoryAdminPhoneLock();
        var user = Guid.NewGuid();
        var pass = phoneLock.Open(user, null, Now, fresh: false);
        var refused = 0;

        Parallel.For(0, 20_000, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            if (phoneLock.Touch(pass.Token, user, Now.AddTicks(i)) is null)
                Interlocked.Increment(ref refused);
        });
        Assert.Equal(0, refused);

        var unlockedAt = Now.AddSeconds(1);
        Parallel.For(0, 2_000, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            if (i == 1_000)
                Assert.True(phoneLock.MarkFresh(pass.Token, user, unlockedAt));
            else
                Assert.NotNull(phoneLock.Touch(pass.Token, user, unlockedAt.AddTicks(i)));
        });
        Assert.Equal(unlockedAt, phoneLock.Touch(pass.Token, user, Now.AddSeconds(2))!.UnlockedAtUtc);
    }

    [Fact]
    public void A_pass_closed_while_requests_run_stays_closed()
    {
        var phoneLock = new InMemoryAdminPhoneLock();
        var user = Guid.NewGuid();
        var pass = phoneLock.Open(user, null, Now);

        Parallel.For(0, 4_000, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            if (i == 2_000)
                phoneLock.Close(pass.Token);
            else
                phoneLock.Touch(pass.Token, user, Now.AddTicks(i));
        });

        Assert.Null(phoneLock.Touch(pass.Token, user, Now.AddSeconds(1)));
    }

    // ── The policy ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Every_admin_token_needs_an_open_pass_the_phones_and_the_consoles()
    {
        var phoneLock = new InMemoryAdminPhoneLock();
        var admin = Guid.NewGuid();

        // The console's (board i-console-lock), and a token naming no client, which only a script could have.
        Assert.Equal(AdminPhoneLockErrors.Locked.Code, await Refusal(phoneLock, admin, ClientKinds.Web, header: null));
        Assert.Equal(AdminPhoneLockErrors.Locked.Code, await Refusal(phoneLock, admin, client: null, header: null));
        Assert.Equal(AdminPhoneLockErrors.Locked.Code, await Refusal(phoneLock, admin, ClientKinds.App, header: null));
        Assert.Equal(AdminPhoneLockErrors.Locked.Code, await Refusal(phoneLock, admin, ClientKinds.App, header: "made-up"));

        var pass = phoneLock.Open(admin, null, Now);
        Assert.True(await Allowed(phoneLock, admin, ClientKinds.App, pass.Token));
        Assert.True(await Allowed(phoneLock, admin, ClientKinds.Web, pass.Token));
        // Someone else's pass is no pass.
        Assert.Equal(AdminPhoneLockErrors.Locked.Code, await Refusal(phoneLock, Guid.NewGuid(), ClientKinds.App, pass.Token));
        // The lock's own routes and "Mute 1 hour" answer while locked.
        Assert.True(await Allowed(phoneLock, admin, ClientKinds.App, header: null, new AllowLockedPhoneAttribute()));
    }

    [Fact]
    public async Task Each_lock_has_its_own_switch()
    {
        var consoleOff = new AdminPhoneLockSettings { Enforce = true, EnforceConsole = false };
        Assert.Null(await Refusal(new InMemoryAdminPhoneLock(), Guid.NewGuid(), ClientKinds.Web, header: null, consoleOff));
        Assert.Equal(AdminPhoneLockErrors.Locked.Code,
            await Refusal(new InMemoryAdminPhoneLock(), Guid.NewGuid(), ClientKinds.App, header: null, consoleOff));
    }

    [Fact]
    public async Task Switched_off_the_server_asks_no_phone_for_a_pass()
    {
        var off = new AdminPhoneLockSettings { Enforce = false };
        Assert.Null(await Refusal(new InMemoryAdminPhoneLock(), Guid.NewGuid(), ClientKinds.App, header: null, off,
            new FreshPhoneUnlockAttribute()));
    }

    [Fact]
    public async Task A_destructive_action_from_the_phone_wants_a_fingerprint_in_the_last_minute()
    {
        var phoneLock = new InMemoryAdminPhoneLock();
        var admin = Guid.NewGuid();
        var pass = phoneLock.Open(admin, null, Now.AddMinutes(-3));
        phoneLock.Touch(pass.Token, admin, Now.AddMinutes(-1));

        Assert.Equal(AdminPhoneLockErrors.ConfirmRequired.Code,
            await Refusal(phoneLock, admin, ClientKinds.App, pass.Token, new FreshPhoneUnlockAttribute()));

        Assert.True(phoneLock.MarkFresh(pass.Token, admin, Now));
        Assert.True(await Allowed(phoneLock, admin, ClientKinds.App, pass.Token, new FreshPhoneUnlockAttribute()));
    }

    [Fact]
    public void The_destructive_routes_want_a_fresh_unlock_and_only_the_lock_and_mute_answer_while_locked()
    {
        var actions = typeof(AdminController).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t)
                        && t.GetCustomAttribute<AuthorizeAttribute>()?.Policy == AuthorizationPolicies.Admin)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Select(m => (Type: t, Method: m)))
            .ToList();

        var fresh = actions.Where(a => a.Method.GetCustomAttribute<FreshPhoneUnlockAttribute>() is not null)
            .Select(a => $"{a.Type.Name}.{a.Method.Name}").OrderBy(n => n).ToList();
        Assert.Equal(
            ["AdminAssistantController.Block", "AdminAssistantController.ClearPause", "AdminAssistantController.Declined",
             "AdminAssistantController.Unblock",
             "AdminController.ClearStalePayments", "AdminController.Compose", "AdminController.DismissWebhook", "AdminController.EndSubscription", "AdminController.ExtendSubscription",
             "AdminController.FreezeReferrals",
             "AdminController.GiftPro", "AdminController.LegalHold", "AdminController.MarkPaymentIncomplete", "AdminController.ReconcilePayment", "AdminController.ResetTrialQuota",
             "AdminController.Restore", "AdminController.RetryWebhook", "AdminController.RevokePro", "AdminController.Role", "AdminController.Suspend", "AdminFeaturesController.Set", "AdminMailController.Send", "AdminMailController.Stop", "AdminOffersController.LastCall", "AdminOffersController.Push", "AdminOffersController.Send",
             "AdminOffersController.SetEnabled", "AdminPhonesController.Codes",
             "AdminSecurityController.Block", "AdminSecurityController.ChangePassword", "AdminSecurityController.End", "AdminSecurityController.Lockdown", "AdminSecurityController.SetConsoleOwner",
             "AdminSecurityController.SignOutEverywhere", "AdminSocialController.Connect", "AdminSocialController.Disconnect",
             "AdminSocialController.Retry", "AdminSocialController.Schedule", "AdminSocialController.Send",
             "AdminWhatsAppController.Block", "AdminWhatsAppController.Controls", "AdminWhatsAppController.Send",
             "AdminWhatsAppController.Thread", "AdminWhatsAppController.Unblock"],
            fresh);

        var open = actions.Where(a => a.Method.GetCustomAttribute<AllowLockedPhoneAttribute>() is not null
                                      || a.Type.GetCustomAttribute<AllowLockedPhoneAttribute>() is not null)
            .Select(a => a.Type == typeof(AdminPhoneLockController) ? "phone-lock"
                : a.Type == typeof(AdminConsoleLockController) ? "console-lock"
                : $"{a.Type.Name}.{a.Method.Name}")
            .Distinct().OrderBy(n => n).ToList();
        Assert.Equal(["AdminAlertsController.Mute", "console-lock", "phone-lock"], open);

        // Passkeys (their routes carry the admin policy one by one): adding or removing one wants a fresh unlock, and
        // the list answers while locked so the lock can offer a passkey or the password.
        var passkeys = typeof(PasskeysController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        Assert.Equal(["Delete", "Register", "RegisterOptions"],
            passkeys.Where(m => m.GetCustomAttribute<FreshPhoneUnlockAttribute>() is not null).Select(m => m.Name).Order().ToList());
        Assert.Equal(["List"],
            passkeys.Where(m => m.GetCustomAttribute<AllowLockedPhoneAttribute>() is not null).Select(m => m.Name).ToList());
    }

    // ── Tokens keep their client ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_token_issued_to_the_phone_stays_a_phone_token_whatever_refreshes_it()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        var client = new StubClientApp(ClientKinds.App);
        var issuer = new TokenIssuer(h.Jwt, h.Tokens, h.Db, h.Clock, h.Auth, client);

        var first = issuer.Issue(admin);
        await h.Db.SaveChangesAsync();
        Assert.Equal(ClientKinds.App, ClaimOf(first.AccessToken));
        Assert.Equal(ClientKinds.App, Assert.Single(h.Db.RefreshTokens).Client);

        // A thief's request says it is a browser; the chain began on the phone.
        client.Current = ClientKinds.Web;
        var refreshed = await new RefreshTokenCommandHandler(h.Db, h.Hasher, issuer, h.Clock, h.Country)
            .Handle(new RefreshTokenCommand(first.RefreshToken), default);
        Assert.Equal(ClientKinds.App, ClaimOf(refreshed.Value.AccessToken));
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────────────────────

    private static string? ClaimOf(string jwt)
        => new JwtSecurityTokenHandler().ReadJwtToken(jwt).Claims.FirstOrDefault(c => c.Type == ClientKinds.Claim)?.Value;

    private static async Task<bool> Allowed(
        IAdminPhoneLock phoneLock, Guid userId, string? client, string? header, params object[] metadata)
        => await Refusal(phoneLock, userId, client, header, metadata) is null;

    private static Task<string?> Refusal(
        IAdminPhoneLock phoneLock, Guid userId, string? client, string? header, params object[] metadata)
        => Refusal(phoneLock, userId, client, header, new AdminPhoneLockSettings(), metadata);

    private static async Task<string?> Refusal(
        IAdminPhoneLock phoneLock, Guid userId, string? client, string? header, AdminPhoneLockSettings settings,
        params object[] metadata)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId.ToString()) };
        if (client is not null)
            claims.Add(new Claim(ClientKinds.Claim, client));
        var user = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));

        var http = new DefaultHttpContext();
        http.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(metadata), "admin"));
        if (header is not null)
            http.Request.Headers[AdminPhoneLockRules.Header] = header;

        var requirement = new UnlockedPhoneRequirement();
        var context = new AuthorizationHandlerContext([requirement], user, http);
        await new UnlockedPhoneHandler(phoneLock, new HttpContextAccessor { HttpContext = http }, new FixedClock(Now), settings)
            .HandleAsync(context);

        return context.HasSucceeded ? null : context.FailureReasons.Single().Message;
    }

    private sealed record Phone(Guid KeyId, string Secret);

    private static async Task<Phone> SetUpFully(TestHarness h, User admin, IAdminPhoneLock phoneLock, Guid? replaces = null)
    {
        var sent = await RequestCode(h, admin, phoneLock, Password, AdminPhoneLockRules.PurposeSetup);
        var setUp = await SetUp(h, admin, phoneLock, sent.Value.CodeId, h.Email.AdminCodes[^1], replaces);
        return new Phone(setUp.Value.KeyId, setUp.Value.Secret);
    }

    private static Task<NoteFusion.Shared.Results.Result<AdminCodeSentDto>> RequestCode(
        TestHarness h, User admin, IAdminPhoneLock phoneLock, string password, string purpose)
        => new RequestAdminCodeCommandHandler(
                h.Db, new StubCurrentUser(admin.Id, UserRole.Admin), h.Hasher, phoneLock, h.Email, h.Clock)
            .Handle(new RequestAdminCodeCommand(password, purpose), default);

    private static Task<NoteFusion.Shared.Results.Result<AdminPhoneSetUpDto>> SetUp(
        TestHarness h, User admin, IAdminPhoneLock phoneLock, string codeId, string code, Guid? replaces = null)
        => new SetUpAdminPhoneCommandHandler(
                h.Db, new StubCurrentUser(admin.Id, UserRole.Admin), phoneLock, h.Tokens, h.AuditAs(admin), h.Email, h.Clock)
            .Handle(new SetUpAdminPhoneCommand(codeId, code, "Pixel 7", replaces), default);

    private static Task<NoteFusion.Shared.Results.Result<AdminPhoneSessionDto>> Unlock(
        TestHarness h, User admin, IAdminPhoneLock phoneLock, Guid keyId, string secret)
        => new UnlockAdminPhoneCommandHandler(h.Db, new StubCurrentUser(admin.Id, UserRole.Admin), phoneLock, h.Clock)
            .Handle(new UnlockAdminPhoneCommand(keyId, secret), default);

    private static User Admin(TestHarness h, string email = "francis@notefusion.studio")
    {
        var user = User.CreateAdmin("Francis", email, h.Hasher.Hash(Password), Now.AddDays(-90));
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }
}
