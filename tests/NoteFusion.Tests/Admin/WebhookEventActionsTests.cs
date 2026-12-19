using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Admin.Commands;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Admin;

/// <summary>
/// The console's Retry and Dismiss on a parked payment webhook. Before them nothing ever cleared a parked row, so the
/// Webhooks badge counted every one since launch and each restart announced them again.
/// </summary>
public class WebhookEventActionsTests
{
    private static readonly DateTime Now = new(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Retry_applies_a_parked_webhook_whose_payment_went_through()
    {
        using var h = new TestHarness(Now);
        var (admin, payer, plan) = Seed(h);
        var tx = Payment(h, payer, plan, "NF_paid");
        var e = Parked(h, "evt_paid", "NF_paid");

        var result = await Retry(h, admin, e.Id, Answer(succeeded: true));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal("Processed", result.Value.Status);
        Assert.Equal(WebhookStatus.Processed, (await h.Db.WebhookEvents.SingleAsync()).Status);
        Assert.Equal(PaymentStatus.Completed, (await h.Db.PaymentTransactions.SingleAsync(t => t.Id == tx.Id)).Status);
        var log = await h.Db.AdminAuditLogs.SingleAsync();
        Assert.Equal(AdminAuditAction.RetryWebhook, log.Action);
        Assert.Equal(payer.Id, log.TargetUserId);
    }

    [Fact]
    public async Task Retry_that_fails_again_goes_back_through_the_worker_backoff()
    {
        using var h = new TestHarness(Now);
        var (admin, _, _) = Seed(h);
        var e = Parked(h, "evt_foreign", "PSK_not_ours");

        var result = await Retry(h, admin, e.Id, Answer(succeeded: true));

        Assert.True(result.IsSuccess);
        Assert.Equal("Received", result.Value.Status);
        Assert.StartsWith("It failed again:", result.Value.Message);
        var row = await h.Db.WebhookEvents.SingleAsync();
        Assert.Equal(WebhookStatus.Received, row.Status);
        Assert.Equal(1, row.ProcessAttempts);
    }

    [Fact]
    public async Task Dismiss_puts_a_parked_webhook_away_with_its_reason_and_only_once()
    {
        using var h = new TestHarness(Now);
        var (admin, _, _) = Seed(h);
        var e = Parked(h, "evt_refund", null);

        var result = await Dismiss(h, admin, e.Id, "A refund notice, nothing to apply.");

        Assert.True(result.IsSuccess);
        Assert.Equal("Dismissed", result.Value.Status);
        var row = await h.Db.WebhookEvents.SingleAsync();
        Assert.Equal(WebhookStatus.Dismissed, row.Status);
        Assert.Equal(Now, row.ProcessedAtUtc);
        var log = await h.Db.AdminAuditLogs.SingleAsync();
        Assert.Equal(AdminAuditAction.DismissWebhook, log.Action);
        Assert.Equal("A refund notice, nothing to apply.", log.Note);

        var again = await Dismiss(h, admin, e.Id);
        Assert.Equal("WEBHOOK_NOT_PARKED", again.Error.Code);
    }

    [Fact]
    public async Task Only_a_parked_webhook_can_be_retried_or_dismissed()
    {
        using var h = new TestHarness(Now);
        var (admin, _, _) = Seed(h);
        var waiting = WebhookEvent.Receive(PaymentProvider.Paystack, "charge.success:NF_x", "charge.success", "NF_x", "{}", Now);
        h.Db.WebhookEvents.Add(waiting);
        await h.Db.SaveChangesAsync();

        Assert.Equal("WEBHOOK_NOT_PARKED", (await Retry(h, admin, waiting.Id, Answer(succeeded: true))).Error.Code);
        Assert.Equal("WEBHOOK_NOT_PARKED", (await Dismiss(h, admin, waiting.Id)).Error.Code);
        Assert.Equal("WEBHOOK_NOT_FOUND", (await Dismiss(h, admin, Guid.NewGuid())).Error.Code);
        Assert.Equal("WEBHOOK_NOTE_TOO_LONG", (await Dismiss(h, admin, waiting.Id, new string('x', 301))).Error.Code);
        Assert.Empty(h.Db.AdminAuditLogs);
    }

    // ---------------------------------------------------------------- fixtures

    private static Task<Result<AdminWebhookActionResultDto>> Retry(
        TestHarness h, User actor, Guid id, GatewayVerification answer)
        => new RetryWebhookEventCommandHandler(
                h.Db,
                new HarnessSender(h, new FakeFactory(answer)),
                new StubCurrentUser(actor.Id, actor.Role, actor.Email, actor.FullName),
                h.AuditAs(actor),
                h.Clock,
                new BillingSettings())
            .Handle(new RetryWebhookEventCommand(id), CancellationToken.None);

    private static Task<Result<AdminWebhookActionResultDto>> Dismiss(TestHarness h, User actor, Guid id, string? note = null)
        => new DismissWebhookEventCommandHandler(
                h.Db,
                new StubCurrentUser(actor.Id, actor.Role, actor.Email, actor.FullName),
                h.AuditAs(actor),
                h.Clock)
            .Handle(new DismissWebhookEventCommand(id, note), CancellationToken.None);

    private static (User Admin, User Payer, Plan Plan) Seed(TestHarness h)
    {
        var admin = User.Create("Ada Admin", "ada@notefusion.studio", h.Hasher.Hash("password123"), Now.AddDays(-200));
        admin.PromoteToAdmin();
        var payer = User.Create("Pat Pro", "pat@example.com", h.Hasher.Hash("password123"), Now.AddDays(-30));
        var plan = Plan.Create(Guid.NewGuid(), "pro_monthly", "NoteFusion Pro", 499, "USD", BillingInterval.Monthly);
        h.Db.Users.Add(admin);
        h.Db.Users.Add(payer);
        h.Db.Plans.Add(plan);
        h.Db.SaveChanges();
        return (admin, payer, plan);
    }

    private static PaymentTransaction Payment(TestHarness h, User payer, Plan plan, string reference)
    {
        var tx = PaymentTransaction.Create(
            payer.Id, plan.Id, PaymentProvider.Bachs, $"idem:{reference}", reference,
            plan.AmountMinor, plan.Currency, Now.AddHours(-3));
        tx.AttachCheckout($"chk_{reference}", "https://pay.test/session", "{}", Now.AddHours(-3));
        h.Db.PaymentTransactions.Add(tx);
        h.Db.SaveChanges();
        return tx;
    }

    private static WebhookEvent Parked(TestHarness h, string eventId, string? reference)
    {
        var e = WebhookEvent.Receive(PaymentProvider.Bachs, eventId, "checkout.completed", reference, "{}", Now.AddHours(-2));
        h.Db.WebhookEvents.Add(e);
        e.RecordFailure("Payment transaction not found.", maxAttempts: 1, Now.AddHours(-2));
        h.Db.SaveChanges();
        return e;
    }

    private static GatewayVerification Answer(bool succeeded) => new(
        succeeded, 499, Currency: "USD", ProviderReference: "chk_verified",
        ProviderSubscriptionRef: null, Raw: "{}", Terminal: true);

    private sealed class FakeFactory(GatewayVerification answer) : IPaymentGatewayFactory, IPaymentGateway
    {
        public PaymentProvider Provider => PaymentProvider.Bachs;
        public IReadOnlyCollection<string> SupportedCurrencies { get; } = ["USD"];
        public IPaymentGateway Resolve(PaymentProvider provider) => this;
        public Result<IPaymentGateway> SelectForCurrency(string currency) => Result.Success<IPaymentGateway>(this);
        public Task<Result<GatewayInitiation>> InitiateAsync(GatewayInitiationRequest request, CancellationToken ct)
            => throw new NotSupportedException();
        public Task<Result<GatewayVerification>> VerifyAsync(GatewayVerificationRequest request, CancellationToken ct)
            => Task.FromResult(Result.Success(answer));
    }
}
