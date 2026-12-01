using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Inbox.Commands;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Email;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Email;

/// <summary>
/// Writing from the console's Mail to anyone: a plain letter from a name at the sending domain, each recipient their own copy,
/// replies to the From, never past the email plan's limits, in the audit log.
/// </summary>
public sealed class ComposeEmailTests
{
    private static readonly DateTime Now = new(2026, 11, 6, 15, 0, 0, DateTimeKind.Utc);

    private sealed class Quota(params EmailWindowUsage[] windows) : IEmailQuota
    {
        public Task<bool> AllowsOptionalAsync(EmailKind kind, CancellationToken ct) => Task.FromResult(true);
        public Task RecordSentAsync(EmailKind kind, string? recipient = null, string? provider = null) => Task.CompletedTask;
        public Task<IReadOnlyList<EmailWindowUsage>> ReadUsageAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<EmailWindowUsage>>(windows);
    }

    private static User Admin(TestHarness h)
    {
        var admin = User.CreateAdmin("Francis Gbohunmi", "francis@notefusion.studio", h.Hasher.Hash("pw"), Now.AddDays(-90));
        h.Db.Users.Add(admin);
        h.Db.SaveChanges();
        return admin;
    }

    private static Task<NoteFusion.Shared.Results.Result<ComposeEmailResultDto>> Send(
        TestHarness h, User admin, ComposeEmailCommand command, IEmailQuota? quota = null)
        => new ComposeEmailCommandHandler(h.Db, new StubCurrentUser(admin.Id, UserRole.Admin), h.Email,
                quota ?? new Quota(new EmailWindowUsage("the last 24 hours", 10, 100, 60)), h.AuditAs(admin),
                new NoteFusion.Application.Inbox.Broadcasts.BroadcastSettings { PostalAddress = "NoteFusion Ltd, 1 Example Street, London N1 1AA" },
                new NoteFusion.Infrastructure.Outreach.HmacEmailUnsubscribeTokens(h.Keys))
            .Handle(command, default);

    private static ComposeEmailCommand Letter(params string[] to) => new(
        "partnerships", "Francis from NoteFusion", to, "A music add-on for BethelFlow churches",
        "Hi BethelFlow team,\n\nI'm Francis, founder of NoteFusion.\n\nThanks,\nFrancis");

    [Fact]
    public async Task A_letter_goes_to_an_outside_address_from_the_name_chosen_and_is_in_the_audit_log()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);

        var result = await Send(h, admin, Letter("hello@bethelflow.com", "Team@BethelFlow.com"));

        Assert.True(result.IsSuccess);
        Assert.Equal("partnerships@notefusion.studio", result.Value.From);
        Assert.Equal(2, result.Value.Sent);
        Assert.Empty(result.Value.Failed);
        Assert.Equal(["hello@bethelflow.com", "team@bethelflow.com"], h.Email.Letters.Select(l => l.To.Email));   // each their own copy
        Assert.All(h.Email.Letters, l => Assert.Equal("partnerships", l.FromLocal));
        var audit = Assert.Single(h.Db.AdminAuditLogs.AsNoTracking());
        Assert.Equal(AdminAuditAction.SendEmail, audit.Action);
        Assert.Contains("from partnerships@notefusion.studio to hello@bethelflow.com, team@bethelflow.com", audit.Summary);
    }

    [Fact]
    public async Task Nothing_goes_when_it_would_pass_the_email_plans_limit()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);

        var result = await Send(h, admin, Letter("a@example.com", "b@example.com"),
            new Quota(new EmailWindowUsage("the last 24 hours", 99, 100, 60), new EmailWindowUsage("the last 31 days", 10, 3000, 1800)));

        Assert.True(result.IsFailure);
        Assert.Equal("EMAIL_LIMIT_REACHED", result.Error.Code);
        Assert.Empty(h.Email.Letters);
        Assert.Empty(h.Db.AdminAuditLogs);
    }

    [Fact]
    public async Task An_address_the_service_refuses_is_named_and_the_rest_go()
    {
        using var h = new TestHarness(Now);
        var admin = Admin(h);
        h.Email.RefuseLettersTo.Add("bad@example.com");

        var some = await Send(h, admin, Letter("ok@example.com", "bad@example.com"));
        Assert.True(some.IsSuccess);
        Assert.Equal(1, some.Value.Sent);
        Assert.Equal(["bad@example.com"], some.Value.Failed);

        var none = await Send(h, admin, Letter("bad@example.com"));
        Assert.True(none.IsFailure);
        Assert.Equal("EMAIL_SEND_FAILED", none.Error.Code);
    }

    [Theory]
    [InlineData("Francis", false)]          // capitals
    [InlineData(".francis", false)]
    [InlineData("francis gb", false)]
    [InlineData("francis", true)]
    [InlineData("partner.ships-2", true)]
    public void The_name_before_the_at_is_checked(string local, bool ok)
        => Assert.Equal(ok, new ComposeEmailCommandValidator().Validate(Letter("a@example.com") with { FromLocal = local }).IsValid);

    [Fact]
    public void Addresses_subject_and_count_are_checked()
    {
        var validator = new ComposeEmailCommandValidator();
        Assert.False(validator.Validate(Letter("not an address")).IsValid);
        Assert.False(validator.Validate(Letter("Name <a@example.com>")).IsValid);
        Assert.False(validator.Validate(Letter(Enumerable.Range(0, 21).Select(i => $"p{i}@example.com").ToArray())).IsValid);
        Assert.False(validator.Validate(Letter("a@example.com") with { Subject = "Hi\nBcc: x@example.com" }).IsValid);
        Assert.False(validator.Validate(Letter("a@example.com") with { FromName = "Francis <evil@x.com>" }).IsValid);
        Assert.True(validator.Validate(Letter("a@example.com")).IsValid);
    }

    [Fact]
    public void The_letter_is_plain_encoded_linked_and_replies_to_its_from()
    {
        var template = new BrandedEmailTemplate(new EmailSettings { FromAddress = "no-reply@notefusion.studio" });
        var message = template.Letter(new OutgoingLetter(new EmailRecipient("hello@bethelflow.com"), "francis", "Francis from NoteFusion",
            "Partnership", "Hi <team>,\n\nSee https://notefusion.studio/app?x=1&y=2\nThanks,\nFrancis"));

        Assert.Equal("francis@notefusion.studio", message.FromAddress);
        Assert.Equal("francis@notefusion.studio", message.ReplyTo);
        Assert.Equal("Francis from NoteFusion", message.FromName);
        Assert.Contains("Hi &lt;team&gt;,", message.HtmlBody);
        Assert.Contains("<a href=\"https://notefusion.studio/app?x=1&amp;y=2\"", message.HtmlBody);
        Assert.Contains("Thanks,<br>Francis", message.HtmlBody);
        Assert.DoesNotContain("<img", message.HtmlBody);   // no logo banner: a plain letter
        Assert.StartsWith("Hi <team>,", message.TextBody);
    }

    private sealed class Capture : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"id\":\"1\"}", Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task Resend_is_told_the_letters_own_from()
    {
        var capture = new Capture();
        var transport = new ResendEmailTransport(new EmailSettings { ApiKey = "re_test", FromAddress = "no-reply@notefusion.studio" },
            NullLogger<ResendEmailTransport>.Instance, new HttpClient(capture));
        await transport.SendAsync(new EmailMessage("a@example.com", null, "Hi", "<p>Hi</p>", "Hi",
            ReplyTo: "francis@notefusion.studio", FromName: "Francis from NoteFusion", FromAddress: "francis@notefusion.studio"), default);

        Assert.Contains("\"from\":\"\\u0022Francis from NoteFusion\\u0022 \\u003Cfrancis@notefusion.studio\\u003E\"", capture.Body);
        Assert.Contains("\"reply_to\":\"francis@notefusion.studio\"", capture.Body);
    }
}
