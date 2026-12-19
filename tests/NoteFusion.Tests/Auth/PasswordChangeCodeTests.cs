using NoteFusion.Application.Auth.Commands;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Auth;

/// <summary>
/// A password change needs the code emailed to the account's own inbox as well as the current password, so whoever has
/// the password alone cannot lock the owner out; an admin with a passkey changes it in the console with the passkey.
/// </summary>
public class PasswordChangeCodeTests
{
    private const string Current = "s3cretpw!";
    private const string Next = "brand-new-pw1";

    private static async Task<User> Seed(TestHarness h, bool admin = false, bool passkey = false)
    {
        var user = admin
            ? User.CreateAdmin("Francis Gbohunmi", "francis@notefusion.studio", h.Hasher.Hash(Current), h.Clock.UtcNow)
            : User.Create("Grace Ade", "grace@example.com", h.Hasher.Hash(Current), h.Clock.UtcNow);
        if (!admin)
            h.MarkEmailVerified(user);
        h.Db.Users.Add(user);
        if (passkey)
            h.Db.Passkeys.Add(Passkey.Register(user.Id, [1, 2, 3], [4, 5, 6], 0, Guid.Empty, [], "Laptop", h.Clock.UtcNow));
        await h.Db.SaveChangesAsync();
        return user;
    }

    private static Task<NoteFusion.Shared.Results.Result> SendCode(TestHarness h, User user)
        => new SendPasswordChangeCodeCommandHandler(h.Db, new StubCurrentUser(user.Id, user.Role), h.Tokens, h.Email, h.Clock)
            .Handle(new SendPasswordChangeCodeCommand(), default);

    private static ChangePasswordCommandHandler Changer(TestHarness h, User user)
        => new(h.Db, h.Hasher, h.TokenIssuer, h.Clock, new StubCurrentUser(user.Id, user.Role), h.Email, h.QuotaGate);

    private static bool HasPassword(TestHarness h, User user, string password)
    {
        h.Db.ChangeTracker.Clear();
        return h.Hasher.Verify(password, h.Db.Users.Single(u => u.Id == user.Id).PasswordHash!);
    }

    [Fact]
    public async Task The_current_password_alone_no_longer_changes_it()
    {
        using var h = new TestHarness();
        var user = await Seed(h);

        var changed = await Changer(h, user).Handle(new ChangePasswordCommand(Current, Next), default);

        Assert.Equal("AUTH_PASSWORD_CHANGE_CODE_REQUIRED", changed.Error.Code);
        Assert.True(HasPassword(h, user, Current));
        Assert.DoesNotContain(h.Email.Sent, s => s.Kind == "password-changed");
    }

    [Fact]
    public async Task The_emailed_code_changes_it_once()
    {
        using var h = new TestHarness();
        var user = await Seed(h);

        Assert.True((await SendCode(h, user)).IsSuccess);
        var code = Assert.Single(h.Email.PasswordChangeCodes);
        Assert.Equal(6, code.Length);
        Assert.Contains(h.Email.Sent, s => s.Kind == "password-change-code" && s.To.Email == user.Email);

        var changed = await Changer(h, user).Handle(new ChangePasswordCommand(Current, Next, code), default);
        Assert.True(changed.IsSuccess);
        Assert.True(HasPassword(h, user, Next));

        // Spent: the same code does not change it again.
        var again = await Changer(h, user).Handle(new ChangePasswordCommand(Next, "another-pw-22", code), default);
        Assert.Equal("AUTH_INVALID_PASSWORD_CHANGE_CODE", again.Error.Code);
        Assert.True(HasPassword(h, user, Next));
    }

    [Fact]
    public async Task Five_wrong_codes_burn_it_and_an_old_one_expires()
    {
        using var h = new TestHarness();
        var user = await Seed(h);
        await SendCode(h, user);
        var code = h.Email.PasswordChangeCodes.Single();
        var wrong = code == "000000" ? "111111" : "000000";

        for (var i = 0; i < User.MaxPasswordChangeCodeAttempts; i++)
            Assert.Equal("AUTH_INVALID_PASSWORD_CHANGE_CODE",
                (await Changer(h, user).Handle(new ChangePasswordCommand(Current, Next, wrong), default)).Error.Code);
        Assert.Equal("AUTH_INVALID_PASSWORD_CHANGE_CODE",
            (await Changer(h, user).Handle(new ChangePasswordCommand(Current, Next, code), default)).Error.Code);

        await SendCode(h, user);
        h.Clock.UtcNow = h.Clock.UtcNow.Add(User.PasswordChangeCodeLifetime).AddMinutes(1);
        Assert.Equal("AUTH_INVALID_PASSWORD_CHANGE_CODE",
            (await Changer(h, user).Handle(new ChangePasswordCommand(Current, Next, h.Email.PasswordChangeCodes.Last()), default)).Error.Code);
        Assert.True(HasPassword(h, user, Current));
    }

    [Fact]
    public async Task A_wrong_current_password_is_refused_before_the_code_is_looked_at()
    {
        using var h = new TestHarness();
        var user = await Seed(h);
        await SendCode(h, user);

        var changed = await Changer(h, user).Handle(
            new ChangePasswordCommand("not-it-at-all", Next, h.Email.PasswordChangeCodes.Single()), default);

        Assert.Equal("AUTH_CURRENT_PASSWORD_INCORRECT", changed.Error.Code);
        // The code is still good for the owner.
        Assert.True((await Changer(h, user).Handle(
            new ChangePasswordCommand(Current, Next, h.Email.PasswordChangeCodes.Single()), default)).IsSuccess);
    }

    [Fact]
    public async Task An_admin_without_a_passkey_uses_the_emailed_code_too()
    {
        using var h = new TestHarness();
        var admin = await Seed(h, admin: true);
        Assert.True((await SendCode(h, admin)).IsSuccess);

        Assert.True((await Changer(h, admin).Handle(
            new ChangePasswordCommand(Current, Next, h.Email.PasswordChangeCodes.Single()), default)).IsSuccess);
    }

    [Fact]
    public async Task An_admin_with_a_passkey_is_sent_to_the_console_and_changes_it_there()
    {
        using var h = new TestHarness();
        var admin = await Seed(h, admin: true, passkey: true);

        Assert.Equal("AUTH_PASSWORD_CHANGE_IN_CONSOLE", (await SendCode(h, admin)).Error.Code);
        Assert.Empty(h.Email.PasswordChangeCodes);
        Assert.Equal("AUTH_PASSWORD_CHANGE_IN_CONSOLE",
            (await Changer(h, admin).Handle(new ChangePasswordCommand(Current, Next, "123456"), default)).Error.Code);

        var inConsole = await Changer(h, admin).Handle(new ChangeAdminPasswordCommand(Current, Next), default);
        Assert.True(inConsole.IsSuccess);
        Assert.True(HasPassword(h, admin, Next));
    }

    [Fact]
    public async Task The_console_route_is_for_admins_only()
    {
        using var h = new TestHarness();
        var user = await Seed(h);

        Assert.True((await Changer(h, user).Handle(new ChangeAdminPasswordCommand(Current, Next), default)).IsFailure);
        Assert.True(HasPassword(h, user, Current));
    }
}
