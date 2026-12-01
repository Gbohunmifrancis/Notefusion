using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Email;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Email;

/// <summary>
/// Two streams: transactional mail (codes, resets, receipts, welcome, support) through Cloudflare Email Service, falling
/// back to Resend whenever Cloudflare kept nothing; marketing mail (offers, templates, founder notes, the checkout
/// reminder) through Resend only, from the marketing domain, as Cloudflare's terms allow transactional mail only. The
/// quota counts each stream against its own provider's room.
/// </summary>
public class EmailRoutingTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    private static EmailMessage Message(bool promotional = false, string? from = null, string? replyTo = null)
        => new("ada@example.com", "Ada", "Subject", "<p>Hi</p>", "Hi", ReplyTo: replyTo, FromAddress: from, Promotional: promotional);

    private static RoutingEmailTransport Router(
        FakeTransport? cloudflare, FakeTransport? resend, EmailSettings? settings = null, FakeTransport? log = null)
        => new(cloudflare, resend, log ?? new FakeTransport(EmailProviders.Log), settings ?? new EmailSettings(),
            NullLogger<RoutingEmailTransport>.Instance);

    // ── Which provider takes it ─────────────────────────────────────────────

    [Fact]
    public async Task Transactional_mail_goes_through_Cloudflare_and_marketing_mail_through_Resend()
    {
        var cloudflare = new FakeTransport(EmailProviders.Cloudflare);
        var resend = new FakeTransport(EmailProviders.Resend);
        var router = Router(cloudflare, resend);

        Assert.Equal(EmailProviders.Cloudflare, await router.SendAsync(Message(), default));
        Assert.Equal(EmailProviders.Resend, await router.SendAsync(Message(promotional: true), default));

        Assert.Single(cloudflare.Sent);
        Assert.False(cloudflare.Sent[0].Promotional);
        Assert.Single(resend.Sent);
        Assert.True(resend.Sent[0].Promotional);
    }

    [Fact]
    public async Task Without_Cloudflare_everything_goes_through_Resend_as_before()
    {
        var resend = new FakeTransport(EmailProviders.Resend);
        var router = Router(null, resend);

        await router.SendAsync(Message(), default);
        await router.SendAsync(Message(promotional: true), default);

        Assert.Equal(2, resend.Sent.Count);
    }

    [Fact]
    public async Task With_neither_provider_everything_is_logged()
    {
        var log = new FakeTransport(EmailProviders.Log);
        var router = Router(null, null, log: log);

        Assert.Equal(EmailProviders.Log, await router.SendAsync(Message(), default));
        Assert.Equal(EmailProviders.Log, await router.SendAsync(Message(promotional: true), default));
        Assert.Equal(2, log.Sent.Count);
    }

    [Fact]
    public async Task Marketing_mail_is_never_handed_to_Cloudflare_even_without_Resend()
    {
        var cloudflare = new FakeTransport(EmailProviders.Cloudflare);
        var router = Router(cloudflare, null);

        await Assert.ThrowsAsync<EmailDeliveryException>(() => router.SendAsync(Message(promotional: true), default));
        Assert.Empty(cloudflare.Sent);
    }

    // ── When Cloudflare does not take it ────────────────────────────────────

    [Theory]
    [InlineData(true, false)] // refused: its limit, its setup, an outage
    [InlineData(false, true)] // its breaker open: nothing left
    public async Task A_transactional_email_Cloudflare_kept_nothing_of_goes_through_Resend(bool refused, bool unavailable)
    {
        var cloudflare = new FakeTransport(EmailProviders.Cloudflare)
        {
            Throws = new EmailDeliveryException("no") { Refused = refused, ProviderUnavailable = unavailable },
        };
        var resend = new FakeTransport(EmailProviders.Resend);

        var provider = await Router(cloudflare, resend).SendAsync(Message(), default);

        Assert.Equal(EmailProviders.Resend, provider);
        Assert.Single(resend.Sent);
    }

    [Fact]
    public async Task An_email_that_may_have_landed_is_not_sent_again_through_Resend()
    {
        // Out of time once it had left (or a 400, about the message itself): neither flag is set.
        var cloudflare = new FakeTransport(EmailProviders.Cloudflare) { Throws = new EmailDeliveryException("late") };
        var resend = new FakeTransport(EmailProviders.Resend);

        await Assert.ThrowsAsync<EmailDeliveryException>(() => Router(cloudflare, resend).SendAsync(Message(), default));
        Assert.Empty(resend.Sent);
    }

    // ── The marketing domain ────────────────────────────────────────────────

    [Fact]
    public async Task Marketing_mail_goes_from_the_marketing_domain_with_replies_to_the_real_inbox()
    {
        var resend = new FakeTransport(EmailProviders.Resend);
        var settings = new EmailSettings { PromotionalDomain = "news.notefusion.studio" };

        await Router(null, resend, settings).SendAsync(Message(promotional: true, from: "francis@notefusion.studio"), default);
        await Router(null, resend, settings).SendAsync(Message(promotional: true), default);
        await Router(null, resend, settings).SendAsync(Message(promotional: true, replyTo: "hello@notefusion.studio"), default);
        await Router(null, resend, settings).SendAsync(Message(), default);

        Assert.Equal("francis@news.notefusion.studio", resend.Sent[0].FromAddress);
        Assert.Equal("francis@notefusion.studio", resend.Sent[0].ReplyTo);
        Assert.Equal("no-reply@news.notefusion.studio", resend.Sent[1].FromAddress);
        Assert.Equal("hello@notefusion.studio", resend.Sent[2].ReplyTo);
        // A transactional email keeps the main domain.
        Assert.Null(resend.Sent[3].FromAddress);
    }

    // ── Cloudflare's REST API ────────────────────────────────────────────────

    [Fact]
    public async Task Cloudflare_is_sent_its_documented_shape_and_its_success_is_Cloudflares()
    {
        var handler = new FakeHandler(HttpStatusCode.OK,
            """{"success":true,"errors":[],"messages":[],"result":{"message_id":"<m1@notefusion.studio>","delivered":["ada@example.com"]}}""");
        var transport = Cloudflare(handler);

        var provider = await transport.SendAsync(
            Message(from: "hello@notefusion.studio", replyTo: "support@notefusion.studio") with { FromName = "NoteFusion" }, default);

        Assert.Equal(EmailProviders.Cloudflare, provider);
        Assert.Equal(HttpMethod.Post, handler.Request!.Method);
        Assert.Equal("https://api.cloudflare.com/client/v4/accounts/acct123/email/sending/send", handler.Request.RequestUri!.ToString());
        Assert.Equal("Bearer", handler.Request.Headers.Authorization!.Scheme);
        Assert.Equal("cf-token", handler.Request.Headers.Authorization.Parameter);
        Assert.False(handler.Request.Headers.Contains("Idempotency-Key"));

        using var body = JsonDocument.Parse(handler.Body!);
        var root = body.RootElement;
        Assert.Equal("hello@notefusion.studio", root.GetProperty("from").GetProperty("address").GetString());
        Assert.Equal("NoteFusion", root.GetProperty("from").GetProperty("name").GetString());
        Assert.Equal("ada@example.com", root.GetProperty("to").GetProperty("address").GetString());
        Assert.Equal("Ada", root.GetProperty("to").GetProperty("name").GetString());
        Assert.Equal("support@notefusion.studio", root.GetProperty("reply_to").GetString());
        Assert.Equal("Subject", root.GetProperty("subject").GetString());
        Assert.Equal("<p>Hi</p>", root.GetProperty("html").GetString());
        Assert.Equal("Hi", root.GetProperty("text").GetString());
        Assert.False(root.TryGetProperty("headers", out _));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, 10004, true)] // its rate or daily limit
    [InlineData(HttpStatusCode.Forbidden, 10204, true)] // the domain not set up for sending yet
    [InlineData(HttpStatusCode.Conflict, 10206, true)] // setup still in progress
    [InlineData(HttpStatusCode.InternalServerError, 10002, true)]
    [InlineData(HttpStatusCode.BadRequest, 10205, false)] // a suppressed recipient: Resend is not handed it either
    [InlineData(HttpStatusCode.BadRequest, 10001, false)]
    public async Task A_refusal_says_whether_Resend_may_send_it(HttpStatusCode status, int code, bool refused)
    {
        var transport = Cloudflare(new FakeHandler(status,
            $$"""{"success":false,"errors":[{"code":{{code}},"message":"email.sending.error"}],"messages":[],"result":null}"""));

        var ex = await Assert.ThrowsAsync<EmailDeliveryException>(() => transport.SendAsync(Message(), default));

        Assert.Equal(refused, ex.Refused);
        Assert.Contains(code.ToString(), ex.Message);
    }

    [Fact]
    public async Task The_Cloudflare_client_refuses_marketing_mail_outright()
    {
        var handler = new FakeHandler(HttpStatusCode.OK, "{}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Cloudflare(handler).SendAsync(Message(promotional: true), default));
        Assert.Null(handler.Request);
    }

    // ── What each email is ───────────────────────────────────────────────────

    [Fact]
    public void Marketing_mail_is_offers_templates_founder_notes_and_the_checkout_reminder()
    {
        Assert.Equal(
            new[] { EmailKind.CheckoutReminder, EmailKind.Outreach, EmailKind.Offer, EmailKind.AdvisorFollowUp, EmailKind.Announcement },
            Enum.GetValues<EmailKind>().Where(EmailStreams.IsPromotional));
    }

    [Fact]
    public async Task The_sender_marks_each_email_with_its_stream_and_records_the_provider()
    {
        var transport = new FakeTransport(EmailProviders.Cloudflare);
        var quota = new RecordingQuota();
        var sender = new EmailSender(new BrandedEmailTemplate(new EmailSettings()), transport, NullLogger<EmailSender>.Instance, quota);
        var ada = new EmailRecipient("ada@example.com", "Ada");

        await sender.SendEmailVerificationAsync(ada, "123456");
        await sender.SendCheckoutAbandonedAsync(ada, "Pro Monthly");
        await sender.SendWelcomeAsync(ada);

        Assert.Equal(new[] { false, true, false }, transport.Sent.Select(m => m.Promotional));
        Assert.All(quota.Recorded, r => Assert.Equal(EmailProviders.Cloudflare, r.Provider));
    }

    // ── The quota, split ─────────────────────────────────────────────────────

    [Fact]
    public async Task Split_streams_count_against_their_own_providers_room()
    {
        using var h = new TestHarness(Now);
        var settings = new EmailQuotaSettings { SplitStreams = true, DailyLimit = 100, MonthlyLimit = 3000, TransactionalDailyLimit = 1000 };
        // 95 codes went through Cloudflare, 10 promotional and 2 old rows (before the provider was kept) through Resend.
        Add(h, 95, EmailKind.Verification, EmailProviders.Cloudflare);
        Add(h, 10, EmailKind.Offer, EmailProviders.Resend);
        Add(h, 2, EmailKind.Receipt, null);
        var quota = new EmailQuota(h.Db, h.Options, settings, h.Clock, NullLogger<EmailQuota>.Instance);

        var usage = await quota.ReadUsageAsync(default);

        Assert.Equal(
            new[] { ("transactional", "day", 95, 1000), ("promotional", "day", 12, 100), ("promotional", "month", 12, 3000) },
            usage.Select(u => (u.Stream!, u.Window, u.Sent, u.Limit)));
        // Resend's day holds 12 of 100, so an offer still goes, although 107 emails left today.
        Assert.True(await quota.AllowsOptionalAsync(EmailKind.Offer, default));
    }

    [Fact]
    public async Task Sign_up_mail_stops_at_its_share_of_the_transactional_day_while_split()
    {
        using var h = new TestHarness(Now);
        var settings = new EmailQuotaSettings { SplitStreams = true, TransactionalDailyLimit = 100, SignUpShare = 0.75 };
        Add(h, 75, EmailKind.Verification, EmailProviders.Cloudflare);
        var quota = new EmailQuota(h.Db, h.Options, settings, h.Clock, NullLogger<EmailQuota>.Instance);

        Assert.False(await quota.AllowsOptionalAsync(EmailKind.Verification, default));
        // Receipts are never held.
        Assert.True(await quota.AllowsAsync(EmailKind.Receipt, "ada@example.com", default));
        // Resend's own room is untouched by Cloudflare's sends.
        Assert.True(await quota.AllowsOptionalAsync(EmailKind.Offer, default));
    }

    [Fact]
    public async Task Without_the_split_every_send_counts_in_one_set_of_windows_as_before()
    {
        using var h = new TestHarness(Now);
        Add(h, 60, EmailKind.Verification, EmailProviders.Cloudflare);
        var quota = new EmailQuota(h.Db, h.Options, new EmailQuotaSettings(), h.Clock, NullLogger<EmailQuota>.Instance);

        var usage = await quota.ReadUsageAsync(default);

        Assert.All(usage, u => Assert.Null(u.Stream));
        Assert.Equal(60, usage.Single(u => u.Window == "day").Sent);
        Assert.False(await quota.AllowsOptionalAsync(EmailKind.Offer, default));
    }

    [Fact]
    public async Task The_provider_is_recorded_on_the_row()
    {
        using var h = new TestHarness(Now);
        var quota = new EmailQuota(h.Db, h.Options, new EmailQuotaSettings(), h.Clock, NullLogger<EmailQuota>.Instance);

        await quota.RecordSentAsync(EmailKind.Receipt, "ada@example.com", EmailProviders.Cloudflare);

        Assert.Equal(EmailProviders.Cloudflare, Assert.Single(h.Db.EmailSends).Provider);
    }

    [Fact]
    public void The_broadcast_paces_itself_on_the_marketing_streams_room_only()
    {
        var usage = new List<EmailWindowUsage>
        {
            new("day", 0, 1000, 600, EmailStreams.Transactional),
            new("day", 0, 50000, 30000, EmailStreams.Promotional),
        };

        Assert.Equal(30000, NoteFusion.Application.Inbox.Broadcasts.BroadcastRules.PerDay(usage));
    }

    // ── Settings ─────────────────────────────────────────────────────────────

    [Fact]
    public void Cloudflare_is_on_with_an_account_and_a_token_and_splits_the_quota()
    {
        var on = Config(("Email:CloudflareAccountId", "acct"), ("Email:CloudflareApiToken", "tok"),
            ("Email:PromotionalDomain", "@News.NoteFusion.studio"), ("Email:TransactionalDailyLimit", "500"));
        var settings = EmailSettings.Resolve(on);
        var quota = EmailSettings.ResolveQuota(on);

        Assert.True(settings.UseCloudflare);
        Assert.Equal("news.notefusion.studio", settings.PromotionalDomain);
        Assert.True(quota.SplitStreams);
        Assert.Equal(500, quota.TransactionalDailyLimit);

        Assert.False(EmailSettings.Resolve(Config(("Email:CloudflareAccountId", "acct"))).UseCloudflare);
        Assert.False(EmailSettings.Resolve(Config(
            ("Email:CloudflareAccountId", "acct"), ("Email:CloudflareApiToken", "tok"), ("Email:UseCloudflare", "false"))).UseCloudflare);
        Assert.False(EmailSettings.ResolveQuota(Config()).SplitStreams);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static CloudflareEmailTransport Cloudflare(FakeHandler handler)
        => new(new EmailSettings { CloudflareAccountId = "acct123", CloudflareApiToken = "cf-token" },
            NullLogger<CloudflareEmailTransport>.Instance, new HttpClient(handler));

    private static void Add(TestHarness h, int count, EmailKind kind, string? provider)
    {
        h.Db.EmailSends.AddRange(Enumerable.Range(0, count).Select(_ => EmailSend.Record(kind, Now.AddMinutes(-5), null, provider)));
        h.Db.SaveChanges();
    }

    private static IConfiguration Config(params (string Key, string Value)[] pairs)
        => new ConfigurationBuilder().AddInMemoryCollection(pairs.ToDictionary(p => p.Key, p => (string?)p.Value)).Build();

    private sealed class FakeTransport(string provider) : IEmailTransport
    {
        public List<EmailMessage> Sent { get; } = [];
        public Exception? Throws { get; init; }

        public Task<string> SendAsync(EmailMessage message, CancellationToken ct)
        {
            if (Throws is not null)
                throw Throws;
            Sent.Add(message);
            return Task.FromResult(provider);
        }
    }

    private sealed class FakeHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Request = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
        }
    }

    private sealed class RecordingQuota : IEmailQuota
    {
        public List<(EmailKind Kind, string? Provider)> Recorded { get; } = [];
        public Task<bool> AllowsOptionalAsync(EmailKind kind, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> AllowsAsync(EmailKind kind, string recipient, CancellationToken ct) => Task.FromResult(true);
        public Task RecordSentAsync(EmailKind kind, string? recipient = null, string? provider = null)
        {
            Recorded.Add((kind, provider));
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<EmailWindowUsage>> ReadUsageAsync(CancellationToken ct)
            => Task.FromResult<IReadOnlyList<EmailWindowUsage>>([]);
    }
}
