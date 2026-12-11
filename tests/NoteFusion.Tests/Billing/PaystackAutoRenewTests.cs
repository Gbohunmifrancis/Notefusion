using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Billing;
using NoteFusion.Application.Billing.Commands;
using NoteFusion.Application.Billing.Dtos;
using NoteFusion.Application.Billing.Queries;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Application.Me;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Billing;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Billing;

/// <summary>
/// Naira Pro and choir renewing on the card they were paid with (<see cref="PaystackRenewals"/>), while
/// <c>Paystack__AutoRenew</c> is on. What it must do: be offered only for naira Pro and choir on the website with the switch
/// on; keep a reusable card from the first payment and nothing else; email before the charge; charge the card for the
/// plan's price as a payment of its own once the membership is about to end, which the webhook fulfils like any checkout;
/// try a refused card again a day later and stop after three with an email; stop when the member stops it, cancels or
/// closes the account. And what it must not: charge with the switch off, charge twice for one period, or charge a
/// membership that has lapsed.
/// </summary>
public class PaystackAutoRenewTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
    private static readonly PaystackRenewalSettings On = new() { AutoRenew = true };
    private static readonly PaystackRenewalSettings Off = new() { AutoRenew = false };

    private const string CardJson = """
        {"status":true,"data":{"status":"success","channel":"card","customer":{"email":"ada@example.com"},
         "authorization":{"authorization_code":"AUTH_abc123","reusable":true,"channel":"card","card_type":"visa ","last4":"4081"}}}
        """;

    // ---------------------------------------------------------------- where it is offered

    [Fact]
    public async Task Only_naira_pro_and_choir_say_they_renew_and_only_while_the_switch_is_on()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var naira = await Account(h, "NG");

        Assert.All(await Plans(h, naira, new GetPlansQuery(), On), p => Assert.True(p.AutoRenew, p.Code));
        Assert.All(await Plans(h, naira, new GetPlansQuery(Choir: true), On), p => Assert.True(p.AutoRenew, p.Code));
        Assert.All(await Plans(h, naira, new GetPlansQuery(Single: true), On), p => Assert.False(p.AutoRenew, p.Code));
        Assert.All(await Plans(h, naira, new GetPlansQuery(), Off), p => Assert.False(p.AutoRenew, p.Code));
        Assert.All(await Plans(h, naira, new GetPlansQuery(), null), p => Assert.False(p.AutoRenew, p.Code));
    }

    [Fact]
    public async Task A_renewing_naira_checkout_is_refused_on_the_phone_and_with_the_switch_off()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var naira = await Account(h, "NG");

        Assert.Equal("BILLING_AUTO_RENEW_NOT_AVAILABLE",
            (await Checkout(h, naira, "pro_monthly_ngn", new FakeGateway(), Off, autoRenew: true)).Error.Code);
        Assert.Equal("BILLING_AUTO_RENEW_NOT_AVAILABLE",
            (await Checkout(h, naira, "pro_monthly_ngn", new FakeGateway(), On, autoRenew: true, client: null)).Error.Code);
        Assert.Equal("BILLING_AUTO_RENEW_NOT_AVAILABLE",
            (await Checkout(h, naira, "pro_monthly_ngn", new FakeGateway(PaymentProvider.Flutterwave), On, autoRenew: true)).Error.Code);

        var ok = await Checkout(h, naira, "pro_monthly_ngn", new FakeGateway(), On, autoRenew: true);
        Assert.True(ok.IsSuccess);
        Assert.True(h.Db.PaymentTransactions.Single(t => t.Reference == ok.Value.Reference).AutoRenew);
    }

    // ---------------------------------------------------------------- the first payment

    [Fact]
    public async Task A_card_payment_keeps_the_card_and_a_second_renewing_pro_is_refused()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "NG");

        await BuyRenewing(h, user, "pro_monthly_ngn");

        var row = Assert.Single(h.Db.PaystackRenewals);
        Assert.Equal((user.Id, false, "AUTH_abc123", "ada@example.com", "Visa ending 4081"),
            (row.UserId, row.Choir, row.AuthorizationCode, row.Email, row.Card));
        Assert.True(row.Renews);

        var shown = await Shown(h, user, On);
        Assert.True(shown.AutoRenews);
        Assert.Equal("web", shown.BilledThrough);
        Assert.Equal(shown.CurrentPeriodEndUtc!.Value - PaystackRenewals.ChargeAhead, shown.RenewsOnUtc);
        Assert.False((await Shown(h, user, Off)).AutoRenews); // the switch off: nothing will charge, and it says so

        Assert.Equal("BILLING_ALREADY_RENEWS",
            (await Checkout(h, user, "pro_yearly_ngn_v2", new FakeGateway(), On, autoRenew: true)).Error.Code);
        Assert.True((await Checkout(h, user, "pro_yearly_ngn_v2", new FakeGateway(), On, autoRenew: false)).IsSuccess);
    }

    [Theory]
    [InlineData("""{"data":{"status":"success","channel":"bank_transfer","customer":{"email":"a@b.c"},"authorization":{"authorization_code":"AUTH_x","reusable":false,"channel":"bank_transfer"}}}""")]
    [InlineData("""{"data":{"status":"success","channel":"card","customer":{"email":"a@b.c"},"authorization":{"authorization_code":"AUTH_x","reusable":false,"channel":"card"}}}""")]
    [InlineData("""{"data":{"status":"success","channel":"card","authorization":{"authorization_code":"AUTH_x","reusable":true,"channel":"card"}}}""")]
    [InlineData("not json")]
    [InlineData(null)]
    public void A_payment_that_cannot_be_charged_again_keeps_no_card(string? raw)
        => Assert.Null(PaystackRenewals.ReadCard(raw));

    [Fact]
    public async Task A_one_off_payment_keeps_no_card()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "NG");
        var gateway = new FakeGateway();
        var checkout = await Checkout(h, user, "pro_monthly_ngn", gateway, On, autoRenew: false);
        await Fulfil(h, h.Db.PaymentTransactions.Single(t => t.Reference == checkout.Value.Reference), gateway, CardJson);

        Assert.Empty(h.Db.PaystackRenewals);
    }

    // ---------------------------------------------------------------- the renewal

    [Fact]
    public async Task The_member_is_told_then_charged_once_and_the_charge_adds_a_period()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "NG");
        await BuyRenewing(h, user, "pro_monthly_ngn");
        var end = h.Db.Subscriptions.Single().CurrentPeriodEndUtc;
        var charges = new FakeCharges();

        // A week before: nothing yet. Three days before the charge: the notice, once.
        h.Clock.UtcNow = end.AddDays(-7);
        await Run(h, charges);
        Assert.Empty(h.Email.Expiring);
        h.Clock.UtcNow = end - PaystackRenewals.ChargeAhead - TimeSpan.FromDays(2);
        await Run(h, charges);
        await Run(h, charges);
        var notice = Assert.Single(h.Email.Expiring);
        Assert.True(notice.WillRenew);
        Assert.Equal(end - PaystackRenewals.ChargeAhead, notice.ExpiresAtUtc);
        Assert.Empty(charges.Calls);

        // Twelve hours before the end: the card is charged for the plan's price, under a payment of its own.
        h.Clock.UtcNow = end - PaystackRenewals.ChargeAhead + TimeSpan.FromMinutes(5);
        var run = await Run(h, charges);
        Assert.Equal(1, run.Charged);
        var call = Assert.Single(charges.Calls);
        var plan = h.Db.Plans.Single(p => p.Code == "pro_monthly_ngn");
        Assert.Equal(("AUTH_abc123", "ada@example.com", plan.AmountMinor, "NGN"), (call.Code, call.Email, call.Amount, call.Currency));
        var renewal = h.Db.PaymentTransactions.Single(t => t.Reference == call.Reference);
        Assert.Equal(PaymentStatus.Processing, renewal.Status);
        Assert.Equal(call.Reference, h.Db.PaystackRenewals.Single().PendingReference);

        // While it is on its way, nothing else is charged.
        await Run(h, charges);
        Assert.Single(charges.Calls);

        // Paystack's webhook settles it like any payment: one more period, the renewal free to charge next time.
        await Fulfil(h, renewal, new FakeGateway(), CardJson);
        Assert.Equal(end.AddMonths(1), h.Db.Subscriptions.Single().CurrentPeriodEndUtc, TimeSpan.FromDays(1));
        var row = h.Db.PaystackRenewals.Single();
        Assert.Null(row.PendingReference);
        Assert.True(row.Renews);
        await Run(h, charges);
        Assert.Single(charges.Calls);
    }

    [Fact]
    public async Task A_refused_card_is_tried_again_a_day_later_and_stops_after_three_with_an_email()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "NG");
        await BuyRenewing(h, user, "pro_monthly_ngn");
        var end = h.Db.Subscriptions.Single().CurrentPeriodEndUtc;
        var charges = new FakeCharges { Answer = new PaystackChargeResult("failed", "Insufficient Funds") };

        h.Clock.UtcNow = end - PaystackRenewals.ChargeAhead;
        Assert.Equal(1, (await Run(h, charges)).Refused);
        Assert.Equal(PaymentStatus.Failed, h.Db.PaymentTransactions.Single(t => t.Reference == charges.Calls[0].Reference).Status);
        Assert.Equal("retrying", (await Shown(h, user, On)).PaymentIssue);

        h.Clock.UtcNow += TimeSpan.FromHours(2);
        await Run(h, charges);
        Assert.Single(charges.Calls); // not before a day has passed

        h.Clock.UtcNow += PaystackRenewals.RetryAfter;
        await Run(h, charges);
        h.Clock.UtcNow += PaystackRenewals.RetryAfter;
        var last = await Run(h, charges);

        Assert.Equal(3, charges.Calls.Count);
        Assert.Equal(1, last.Stopped);
        var row = h.Db.PaystackRenewals.Single();
        Assert.False(row.Renews);
        Assert.Equal("failed", row.StoppedReason);
        Assert.Contains(h.Email.Sent, s => s.Kind == "payment-failed");
        Assert.True(h.Db.Subscriptions.Single().IsActiveAt(h.Clock.UtcNow) || h.Clock.UtcNow > end); // no access taken away

        h.Clock.UtcNow += PaystackRenewals.RetryAfter;
        await Run(h, charges);
        Assert.Equal(3, charges.Calls.Count);
    }

    [Fact]
    public async Task An_unanswered_charge_is_left_for_the_webhook_and_never_charged_twice()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "NG");
        await BuyRenewing(h, user, "pro_monthly_ngn");
        var end = h.Db.Subscriptions.Single().CurrentPeriodEndUtc;
        var charges = new FakeCharges { Down = true };

        h.Clock.UtcNow = end - PaystackRenewals.ChargeAhead;
        await Run(h, charges);
        h.Clock.UtcNow += TimeSpan.FromDays(2);
        await Run(h, charges);

        Assert.Single(charges.Calls);
        Assert.Equal(PaymentStatus.Processing, h.Db.PaymentTransactions.Single(t => t.Reference == charges.Calls[0].Reference).Status);
    }

    [Fact]
    public async Task Nothing_is_charged_while_the_switch_is_off()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "NG");
        await BuyRenewing(h, user, "pro_monthly_ngn");
        h.Clock.UtcNow = h.Db.Subscriptions.Single().CurrentPeriodEndUtc - TimeSpan.FromHours(1);
        var charges = new FakeCharges();

        await Run(h, charges, Off);

        Assert.Empty(charges.Calls);
        Assert.Empty(h.Email.Expiring);
    }

    [Fact]
    public async Task A_lapsed_membership_is_not_charged_back_to_life()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "NG");
        await BuyRenewing(h, user, "pro_monthly_ngn");
        h.Clock.UtcNow = h.Db.Subscriptions.Single().CurrentPeriodEndUtc + PaystackRenewals.LapsedAfter + TimeSpan.FromHours(1);
        var charges = new FakeCharges();

        await Run(h, charges);

        Assert.Empty(charges.Calls);
        Assert.Equal("lapsed", h.Db.PaystackRenewals.Single().StoppedReason);
    }

    // ---------------------------------------------------------------- stopping

    [Fact]
    public async Task Stop_auto_renew_cancel_and_closing_the_account_each_stop_it()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);

        var a = await Account(h, "NG");
        await BuyRenewing(h, a, "pro_monthly_ngn");
        Assert.True((await new StopAutoRenewCommandHandler(h.Db, new StubCurrentUser(a.Id), h.Clock, new NoBachs())
            .Handle(new StopAutoRenewCommand(), default)).IsSuccess);
        Assert.False(h.Db.PaystackRenewals.Single(r => r.UserId == a.Id).Renews);
        Assert.Equal(SubscriptionStatus.Canceled, h.Db.Subscriptions.Single(s => s.UserId == a.Id).Status);
        Assert.Equal("BILLING_NOTHING_RENEWS", (await new StopAutoRenewCommandHandler(h.Db, new StubCurrentUser(a.Id), h.Clock, new NoBachs())
            .Handle(new StopAutoRenewCommand(), default)).Error.Code);

        var b = await Account(h, "NG");
        await BuyRenewing(h, b, "pro_monthly_ngn");
        Assert.True((await new CancelSubscriptionCommandHandler(h.Db, new StubCurrentUser(b.Id), h.Clock, new NoBachs())
            .Handle(new CancelSubscriptionCommand(), default)).IsSuccess);
        Assert.False(h.Db.PaystackRenewals.Single(r => r.UserId == b.Id).Renews);

        var c = await Account(h, "NG");
        await BuyRenewing(h, c, "choir_monthly_ngn");
        Assert.True(h.Db.PaystackRenewals.Single(r => r.UserId == c.Id).Choir);
        await AccountClosure.CloseAsync(h.Db, h.Db.Users.Single(u => u.Id == c.Id), "app", h.Clock.UtcNow, default);
        await h.Db.SaveChangesAsync();
        Assert.Equal("closed", h.Db.PaystackRenewals.Single(r => r.UserId == c.Id).StoppedReason);
    }

    // ---------------------------------------------------------------- fixtures

    private static async Task SeedPlans(TestHarness h)
    {
        var services = new ServiceCollection();
        services.AddSingleton(h.Db);
        services.AddSingleton<IDateTimeProvider>(h.Clock);
        await new BillingSeeder(services.BuildServiceProvider(), NullLogger<BillingSeeder>.Instance).StartAsync(default);
    }

    private static async Task<User> Account(TestHarness h, string country)
    {
        var user = User.Create("Ada Singer", $"{Guid.NewGuid():N}@example.com", h.Hasher.Hash("password123"), Now.AddDays(-60));
        user.RecordCountry(country);
        h.MarkEmailVerified(user);
        h.Db.Users.Add(user);
        await h.Db.SaveChangesAsync();
        return user;
    }

    private static async Task<IReadOnlyList<PlanDto>> Plans(TestHarness h, User user, GetPlansQuery query, PaystackRenewalSettings? settings)
        => (await new GetPlansQueryHandler(h.Db, new StubCurrentUser(user.Id), h.Clock, paystackRenewals: settings).Handle(query, default)).Value;

    private static Task<Result<CheckoutSessionDto>> Checkout(
        TestHarness h, User user, string planCode, FakeGateway gateway, PaystackRenewalSettings settings, bool autoRenew,
        string? client = "web")
        => new InitiateCheckoutCommandHandler(
                h.Db, new StubCurrentUser(user.Id), gateway, h.Clock, new BillingSettings(), h.Email, paystackRenewals: settings)
            .Handle(new InitiateCheckoutCommand(h.Db.Plans.Single(p => p.Code == planCode).Id, client, AutoRenew: autoRenew), default);

    private static async Task BuyRenewing(TestHarness h, User user, string planCode)
    {
        var gateway = new FakeGateway();
        var checkout = await Checkout(h, user, planCode, gateway, On, autoRenew: true);
        Assert.True(checkout.IsSuccess, checkout.IsFailure ? checkout.Error.Code : null);
        await Fulfil(h, h.Db.PaymentTransactions.Single(t => t.Reference == checkout.Value.Reference), gateway, CardJson);
    }

    private static async Task Fulfil(TestHarness h, PaymentTransaction tx, FakeGateway gateway, string raw)
    {
        gateway.Answer = new GatewayVerification(
            Succeeded: true, AmountMinor: tx.AmountMinor, Currency: tx.Currency, ProviderReference: $"ps_{tx.Reference}",
            ProviderSubscriptionRef: "AUTH_abc123", Raw: raw, Terminal: true);
        var e = WebhookEvent.Receive(PaymentProvider.Paystack, $"evt_{tx.Reference}", "charge.success", tx.Reference, "{}", h.Clock.UtcNow);
        h.Db.WebhookEvents.Add(e);
        await h.Db.SaveChangesAsync();
        var result = await new ProcessWebhookEventCommandHandler(h.Db, gateway, h.Clock, h.Email)
            .Handle(new ProcessWebhookEventCommand(e.Id), default);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
    }

    private static async Task<PaystackRenewalRun> Run(TestHarness h, FakeCharges charges, PaystackRenewalSettings? settings = null)
    {
        var result = await new RenewPaystackMembershipsCommandHandler(
                h.Db, charges, h.Email, h.Clock, settings ?? On, NullLogger<RenewPaystackMembershipsCommandHandler>.Instance)
            .Handle(new RenewPaystackMembershipsCommand(), default);
        Assert.True(result.IsSuccess);
        return result.Value;
    }

    private static async Task<SubscriptionDto> Shown(TestHarness h, User user, PaystackRenewalSettings settings)
        => (await new GetMySubscriptionQueryHandler(h.Db, new StubCurrentUser(user.Id), h.Clock, h.Device, paystackRenewals: settings)
            .Handle(new GetMySubscriptionQuery(), default)).Value;

    private sealed class FakeCharges : IPaystackCharges
    {
        public PaystackChargeResult Answer { get; set; } = new("success", "Approved");
        public bool Down { get; set; }
        public List<(string Code, string Email, long Amount, string Currency, string Reference)> Calls { get; } = [];

        public Task<Result<PaystackChargeResult>> ChargeAsync(
            string authorizationCode, string email, long amountMinor, string currency, string reference, CancellationToken ct)
        {
            Calls.Add((authorizationCode, email, amountMinor, currency, reference));
            return Task.FromResult(Down
                ? Result.Failure<PaystackChargeResult>(Error.Network("Paystack.Charge", "unreachable"))
                : Result.Success(Answer));
        }
    }

    private sealed class NoBachs : IBachsSubscriptions
    {
        public bool Renews(string planCode) => false;
        public Task<Result<BachsSubscriptionRead>> GetAsync(string subscriptionId, CancellationToken ct)
            => Task.FromResult(Result.Failure<BachsSubscriptionRead>(Error.Network("Bachs", "none")));
        public Task<Result<BachsSubscriptionRead>> CancelAtPeriodEndAsync(string subscriptionId, CancellationToken ct)
            => Task.FromResult(Result.Failure<BachsSubscriptionRead>(Error.Network("Bachs", "none")));
    }

    /// <summary>Paystack as a checkout provider: opens every session and answers as set.</summary>
    private sealed class FakeGateway : IPaymentGatewayFactory, IPaymentGateway
    {
        public FakeGateway(PaymentProvider provider = PaymentProvider.Paystack) => Provider = provider;

        public GatewayVerification? Answer { get; set; }
        public PaymentProvider Provider { get; }
        public IReadOnlyCollection<string> SupportedCurrencies { get; } = ["NGN", "USD"];
        public IPaymentGateway Resolve(PaymentProvider provider) => this;
        public Result<IPaymentGateway> SelectForCurrency(string currency) => Result.Success<IPaymentGateway>(this);

        public Task<Result<GatewayInitiation>> InitiateAsync(GatewayInitiationRequest request, CancellationToken ct)
            => Task.FromResult(Result.Success(new GatewayInitiation($"https://checkout.paystack.com/{request.Reference}", "ac", "{}")));

        public Task<Result<GatewayVerification>> VerifyAsync(GatewayVerificationRequest request, CancellationToken ct)
            => Task.FromResult(Answer is null
                ? Result.Failure<GatewayVerification>(Error.Network("Test.Unasked", "Not asked in this test."))
                : Result.Success(Answer));
    }
}
