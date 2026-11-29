using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Admin.PhoneLock;
using NoteFusion.Application.Auth.Commands;
using NoteFusion.Application.Auth.Services;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Me;
using NoteFusion.Application.WhatsApp;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Security;
using NoteFusion.Infrastructure.WhatsApp;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;
using NoteFusion.Tests.WhatsApp;

namespace NoteFusion.Tests.Auth;

/// <summary>
/// "Security codes on WhatsApp too": who may turn it on, where a code goes (and where it never goes), the Authentication
/// template's shape, the reset by code (right, expired, reused, guessed at), and that the email is as it always was.
/// </summary>
public class WhatsAppSecurityCodesTests
{
    private const string Password = "correct horse battery";

    // ── The setting ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task It_is_unavailable_without_a_linked_number_and_cannot_be_turned_on()
    {
        using var w = World();
        var user = w.Account();

        var read = await Get(w, user);
        Assert.Equal(new SecurityCodesDto(false, false, null), read.Value);

        var on = await Set(w, user, true);
        Assert.Equal("WHATSAPP_CODES_UNAVAILABLE", on.Error.Code);
    }

    [Fact]
    public async Task It_is_unavailable_until_the_code_template_is_named()
    {
        using var w = World(template: "");
        var user = w.Account();
        w.Contact(user.Id);

        Assert.False((await Get(w, user)).Value.Available);
        Assert.True((await Set(w, user, true)).IsFailure);
    }

    [Fact]
    public async Task It_is_unavailable_for_a_contact_that_sent_stop_or_shows_no_number()
    {
        using var w = World();
        var user = w.Account();
        var stopped = w.Contact(user.Id);
        stopped.OptOut(WhatsAppWorld.Now);
        w.Contact(user.Id, bsuid: "US.2", phone: null);
        w.H.Db.SaveChanges();

        Assert.False((await Get(w, user)).Value.Available);
    }

    [Fact]
    public async Task Off_by_default_then_on_tells_the_inbox_once_and_shows_the_number_masked()
    {
        using var w = World();
        var user = w.Account();
        w.Contact(user.Id);

        Assert.Equal(new SecurityCodesDto(true, false, "+155 •••• 1111"), (await Get(w, user)).Value);

        var on = await Set(w, user, true);
        Assert.Equal(new SecurityCodesDto(true, true, "+155 •••• 1111"), on.Value);
        var notice = Assert.Single(w.H.Email.CustomEmails);
        Assert.Equal(user.Email, notice.To.Email);
        Assert.Contains("+155 •••• 1111", notice.BodyHtml);
        Assert.DoesNotContain("—", notice.Subject + notice.Heading + notice.BodyHtml);

        await Set(w, user, true); // already on: no second notice
        Assert.Single(w.H.Email.CustomEmails);

        var off = await Set(w, user, false);
        Assert.Equal(new SecurityCodesDto(true, false, "+155 •••• 1111"), off.Value);
        Assert.Null(w.H.Db.WhatsAppContacts.AsNoTracking().Single().SecurityCodesFromUtc);
    }

    [Fact]
    public async Task Unlinking_turns_it_off()
    {
        using var w = World();
        var user = w.Account();
        w.Contact(user.Id);
        await Set(w, user, true);

        var unlinked = await new UnlinkWhatsAppCommandHandler(w.H.Db, new StubCurrentUser(user.Id))
            .Handle(new UnlinkWhatsAppCommand(), default);
        Assert.True(unlinked.IsSuccess);

        var contact = w.H.Db.WhatsAppContacts.AsNoTracking().Single();
        Assert.Null(contact.SecurityCodesFromUtc);
        Assert.False((await Get(w, user)).Value.Available);
    }

    // ── Forgot password ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Forgot_password_emails_the_link_as_ever_and_sends_a_code_to_an_opted_in_number()
    {
        using var w = World();
        var user = w.Account();
        w.Contact(user.Id);
        await Set(w, user, true);

        await Forgot(w, user.Email);

        // The email is exactly what it was: one reset link.
        Assert.StartsWith(w.H.Auth.ResetPasswordUrl + "?token=", Assert.Single(w.H.Email.ResetUrls));
        Assert.Single(w.H.Email.Sent, s => s.Kind == "password-reset");

        var sent = Assert.Single(w.Client.Templates);
        Assert.Equal("security_code", sent.Name);
        Assert.Equal("en", sent.Language);
        Assert.Equal(WhatsAppWorld.Phone, sent.To.WaId);
        var code = Assert.Single(sent.Params);
        Assert.Matches("^[0-9]{6}$", code);
        Assert.Equal(code, sent.UrlSuffix); // the copy-code button carries it too

        var row = Assert.Single(w.H.Db.WhatsAppMessages.AsNoTracking(), m => m.Type == WhatsAppSecurityCodes.Kind);
        Assert.Equal(WhatsAppDirection.Out, row.Direction);
        Assert.Null(row.Text); // the code is never kept

        var stored = w.H.Db.Users.AsNoTracking().Single(u => u.Id == user.Id);
        Assert.NotNull(stored.PasswordResetCodeHash);
        Assert.NotEqual(code, stored.PasswordResetCodeHash);
    }

    [Fact]
    public async Task No_code_is_made_or_sent_for_an_account_that_did_not_opt_in()
    {
        using var w = World();
        var user = w.Account();
        w.Contact(user.Id);

        await Forgot(w, user.Email);

        Assert.Single(w.H.Email.ResetUrls);
        Assert.Empty(w.Client.Templates);
        Assert.Null(w.H.Db.Users.AsNoTracking().Single(u => u.Id == user.Id).PasswordResetCodeHash);
    }

    [Fact]
    public async Task A_contact_that_sent_stop_gets_no_code_even_with_the_switch_on()
    {
        using var w = World();
        var user = w.Account();
        var contact = w.Contact(user.Id);
        await Set(w, user, true);
        contact.OptOut(WhatsAppWorld.Now);
        w.H.Db.SaveChanges();

        await Forgot(w, user.Email);

        Assert.Single(w.H.Email.ResetUrls);
        Assert.Empty(w.Client.Templates);
        Assert.False((await Get(w, user)).Value.Available);
    }

    [Fact]
    public async Task A_failed_send_never_stops_the_email_and_withdraws_the_code()
    {
        using var w = World();
        var user = w.Account();
        w.Contact(user.Id);
        await Set(w, user, true);
        w.Client.Refuse = Error.Failure("WHATSAPP_REFUSED", "no");

        var result = await Forgot(w, user.Email);

        Assert.True(result.IsSuccess);
        Assert.Single(w.H.Email.ResetUrls);
        Assert.Null(w.H.Db.Users.AsNoTracking().Single(u => u.Id == user.Id).PasswordResetCodeHash);
        Assert.DoesNotContain(w.H.Db.WhatsAppMessages, m => m.Type == WhatsAppSecurityCodes.Kind);
    }

    [Fact]
    public async Task At_most_eight_codes_a_day_go_to_one_account()
    {
        using var w = World();
        var user = w.Account();
        w.Contact(user.Id);
        await Set(w, user, true);

        for (var i = 0; i < 10; i++)
        {
            await Forgot(w, user.Email);
            w.H.Clock.UtcNow += User.PasswordResetResendCooldown + TimeSpan.FromSeconds(1);
        }

        Assert.Equal(10, w.H.Email.ResetUrls.Count); // the email is not held by WhatsApp's cap
        Assert.Equal(WhatsAppSecurityCodes.PerDay, w.Client.Templates.Count);
    }

    [Fact]
    public async Task Forgot_password_answers_alike_for_an_unknown_address_and_sends_nothing()
    {
        using var w = World();

        var result = await Forgot(w, "nobody@example.com");

        Assert.True(result.IsSuccess);
        Assert.Empty(w.H.Email.Sent);
        Assert.Empty(w.Client.Templates);
    }

    [Fact]
    public async Task The_code_is_never_written_to_the_log()
    {
        using var w = World();
        var user = w.Account();
        w.Contact(user.Id);
        await Set(w, user, true);
        var log = new CapturingLogger<WhatsAppSecurityCodes>();

        await new ForgotPasswordCommandHandler(w.H.Db, w.H.Tokens, w.H.Clock, w.H.Email, w.H.Auth,
                NullLogger<ForgotPasswordCommandHandler>.Instance,
                new WhatsAppSecurityCodes(w.H.Db, w.Client, w.Settings, w.H.Clock, log))
            .Handle(new ForgotPasswordCommand(user.Email), default);
        w.Client.Refuse = Error.Failure("WHATSAPP_REFUSED", "no");
        w.H.Clock.UtcNow += User.PasswordResetResendCooldown + TimeSpan.FromSeconds(1);
        await new ForgotPasswordCommandHandler(w.H.Db, w.H.Tokens, w.H.Clock, w.H.Email, w.H.Auth,
                NullLogger<ForgotPasswordCommandHandler>.Instance,
                new WhatsAppSecurityCodes(w.H.Db, w.Client, w.Settings, w.H.Clock, log))
            .Handle(new ForgotPasswordCommand(user.Email), default);

        var code = Assert.Single(w.Client.Templates).Params[0];
        Assert.NotEmpty(log.Lines);
        Assert.DoesNotContain(log.Lines, l => l.Contains(code));
    }

    // ── Reset by code ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_code_resets_the_password_once_and_spends_the_link_too()
    {
        using var w = World();
        var user = w.Account();
        w.Contact(user.Id);
        await Set(w, user, true);
        await Forgot(w, user.Email);
        var code = w.Client.Templates.Single().Params[0];

        var reset = await Reset(w, user.Email, code);
        Assert.True(reset.IsSuccess);
        var stored = w.H.Db.Users.AsNoTracking().Single(u => u.Id == user.Id);
        Assert.True(w.H.Hasher.Verify("brand-new-pw1", stored.PasswordHash!));
        Assert.Null(stored.PasswordResetTokenHash);
        Assert.Null(stored.PasswordResetCodeHash);
        Assert.Contains(w.H.Email.Sent, s => s.Kind == "password-changed");

        var again = await Reset(w, user.Email, code);
        Assert.Equal("AUTH_INVALID_RESET_CODE", again.Error.Code);
    }

    [Fact]
    public async Task An_expired_code_is_refused()
    {
        using var w = World();
        var user = w.Account();
        w.Contact(user.Id);
        await Set(w, user, true);
        await Forgot(w, user.Email);
        var code = w.Client.Templates.Single().Params[0];

        w.H.Clock.UtcNow += User.PasswordResetCodeLifetime + TimeSpan.FromSeconds(1);

        Assert.Equal("AUTH_INVALID_RESET_CODE", (await Reset(w, user.Email, code)).Error.Code);
    }

    [Fact]
    public async Task Five_wrong_guesses_burn_the_code()
    {
        using var w = World();
        var user = w.Account();
        w.Contact(user.Id);
        await Set(w, user, true);
        await Forgot(w, user.Email);
        var code = w.Client.Templates.Single().Params[0];
        var wrong = code == "000000" ? "111111" : "000000";

        for (var i = 0; i < User.MaxPasswordResetCodeAttempts; i++)
            Assert.Equal("AUTH_INVALID_RESET_CODE", (await Reset(w, user.Email, wrong)).Error.Code);

        Assert.Equal("AUTH_INVALID_RESET_CODE", (await Reset(w, user.Email, code)).Error.Code);
        Assert.Null(w.H.Db.Users.AsNoTracking().Single(u => u.Id == user.Id).PasswordResetCodeHash);
        // The emailed link still works: the code burning leaves it alone.
        Assert.NotNull(w.H.Db.Users.AsNoTracking().Single(u => u.Id == user.Id).PasswordResetTokenHash);
    }

    [Fact]
    public async Task A_code_for_an_unknown_address_answers_as_a_wrong_one()
    {
        using var w = World();

        var result = await Reset(w, "nobody@example.com", "123456");

        Assert.Equal("AUTH_INVALID_RESET_CODE", result.Error.Code);
    }

    [Fact]
    public async Task The_link_still_resets_and_spends_the_code()
    {
        using var w = World();
        var user = w.Account();
        w.Contact(user.Id);
        await Set(w, user, true);
        await Forgot(w, user.Email);
        var code = w.Client.Templates.Single().Params[0];
        var token = Uri.UnescapeDataString(w.H.Email.ResetUrls.Single().Split("token=")[1].Split('&')[0]);

        var byLink = await new ResetPasswordCommandHandler(w.H.Db, w.H.Hasher, w.H.Clock, w.H.Email)
            .Handle(new ResetPasswordCommand(user.Email, token, "brand-new-pw1"), default);
        Assert.True(byLink.IsSuccess);

        Assert.Equal("AUTH_INVALID_RESET_CODE", (await Reset(w, user.Email, code)).Error.Code);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("a-token", "123456")]
    [InlineData(null, "12345")]
    [InlineData(null, "12a456")]
    public void The_request_takes_a_link_or_a_six_digit_code_never_both(string? token, string? code)
    {
        var result = new ResetPasswordCommandValidator()
            .Validate(new ResetPasswordCommand("ada@example.com", token, "brand-new-pw1", code));
        Assert.False(result.IsValid);
    }

    [Fact]
    public void The_request_with_a_code_alone_is_valid()
    {
        Assert.True(new ResetPasswordCommandValidator()
            .Validate(new ResetPasswordCommand("ada@example.com", null, "brand-new-pw1", "123456")).IsValid);
    }

    // ── The admin's phone code ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_admins_phone_code_goes_to_their_whatsapp_too_when_they_opted_in()
    {
        using var w = World();
        var admin = User.CreateAdmin("Francis", "francis@notefusion.studio", w.H.Hasher.Hash(Password), WhatsAppWorld.Now.AddDays(-90));
        w.H.Db.Users.Add(admin);
        w.H.Db.SaveChanges();
        w.Contact(admin.Id);
        await Set(w, admin, true);

        var sent = await new RequestAdminCodeCommandHandler(
                w.H.Db, new StubCurrentUser(admin.Id, UserRole.Admin), w.H.Hasher, new InMemoryAdminPhoneLock(), w.H.Email,
                w.H.Clock, whatsApp: Codes(w))
            .Handle(new RequestAdminCodeCommand(Password, AdminPhoneLockRules.PurposeSetup), default);

        Assert.True(sent.IsSuccess);
        var emailed = Assert.Single(w.H.Email.AdminCodes);
        Assert.Equal(emailed, Assert.Single(w.Client.Templates).Params[0]);
    }

    // ── The template on the wire ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_authentication_template_carries_the_code_in_the_body_and_the_copy_code_button()
    {
        var handler = new StubHttpMessageHandler((_, _) =>
            StubHttpMessageHandler.Respond(HttpStatusCode.OK, """{"messages":[{"id":"wamid.1"}]}"""));
        var settings = new WhatsAppSettings
        {
            Enabled = true, PhoneNumberId = "100", AccessToken = "t", AppSecret = "s", VerifyToken = "v",
            CodeTemplate = "security_code",
        };
        var client = new GraphWhatsAppClient(new HttpClient(handler), settings, NullLogger<GraphWhatsAppClient>.Instance);

        var sent = await client.SendAuthCodeAsync(new WhatsAppRecipient("2348000000000", "US.1"), "security_code", "en", "042917");

        Assert.Equal("wamid.1", sent.Value);
        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body!);
        var root = body.RootElement;
        Assert.Equal("whatsapp", root.GetProperty("messaging_product").GetString());
        Assert.Equal("2348000000000", root.GetProperty("to").GetString());
        Assert.Equal("template", root.GetProperty("type").GetString());
        var template = root.GetProperty("template");
        Assert.Equal("security_code", template.GetProperty("name").GetString());
        Assert.Equal("en", template.GetProperty("language").GetProperty("code").GetString());
        var components = template.GetProperty("components");
        Assert.Equal(2, components.GetArrayLength());
        Assert.Equal("body", components[0].GetProperty("type").GetString());
        Assert.Equal("042917", components[0].GetProperty("parameters")[0].GetProperty("text").GetString());
        Assert.Equal("button", components[1].GetProperty("type").GetString());
        Assert.Equal("url", components[1].GetProperty("sub_type").GetString());
        Assert.Equal("0", components[1].GetProperty("index").GetString());
        Assert.Equal("042917", components[1].GetProperty("parameters")[0].GetProperty("text").GetString());
    }

    // ── fixtures ────────────────────────────────────────────────────────────────────────────────────────────────

    private static WhatsAppWorld World(string template = "security_code")
    {
        var w = new WhatsAppWorld();
        w.Settings = new WhatsAppSettings
        {
            Enabled = true,
            PhoneNumberId = "100000000000001",
            AccessToken = "test-access-token",
            AppSecret = "test-app-secret",
            VerifyToken = "test-verify-token",
            CodeTemplate = template,
        };
        return w;
    }

    private static WhatsAppSecurityCodes Codes(WhatsAppWorld w) => new(w.H.Db, w.Client, w.Settings, w.H.Clock);

    private static Task<Result<SecurityCodesDto>> Get(WhatsAppWorld w, User user)
        => new GetMySecurityCodesQueryHandler(new StubCurrentUser(user.Id), Codes(w)).Handle(new GetMySecurityCodesQuery(), default);

    private static Task<Result<SecurityCodesDto>> Set(WhatsAppWorld w, User user, bool on)
        => new SetMySecurityCodesCommandHandler(w.H.Db, new StubCurrentUser(user.Id), w.H.Clock, Codes(w), w.H.Email)
            .Handle(new SetMySecurityCodesCommand(on), default);

    private static Task<Result<MediatR.Unit>> Forgot(WhatsAppWorld w, string email)
        => new ForgotPasswordCommandHandler(w.H.Db, w.H.Tokens, w.H.Clock, w.H.Email, w.H.Auth,
                NullLogger<ForgotPasswordCommandHandler>.Instance, Codes(w))
            .Handle(new ForgotPasswordCommand(email), default);

    private static Task<Result<MediatR.Unit>> Reset(WhatsAppWorld w, string email, string code)
        => new ResetPasswordCommandHandler(w.H.Db, w.H.Hasher, w.H.Clock, w.H.Email)
            .Handle(new ResetPasswordCommand(email, null, "brand-new-pw1", code), default);

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Lines.Add(formatter(state, exception));
    }
}
