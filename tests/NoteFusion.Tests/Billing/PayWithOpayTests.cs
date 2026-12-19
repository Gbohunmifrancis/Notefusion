using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Billing;
using NoteFusion.Application.Billing.Commands;
using NoteFusion.Application.Billing.Dtos;
using NoteFusion.Application.Billing.Queries;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Billing;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Billing;

/// <summary>
/// "Pay with OPay" (<see cref="BachsOpay"/>): a naira plan bought on the website as a one-off through Bachs, restricted to its
/// NGN_OPAY method. Offered only while <c>Bachs__OPay</c> is on, only from the plan's floor up, only on the web, never beside
/// auto-renew or an offer; its checkout is a Bachs row in naira that a Paystack link is never handed out for, nor the reverse;
/// and a naira Bachs payment is credited exactly as a Paystack one is.
/// </summary>
public class PayWithOpayTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);
    private static readonly BachsOpaySettings On = new() { On = true };
    private static readonly BachsOpaySettings Off = new() { On = false };

    [Fact]
    public async Task Naira_plans_at_or_above_the_floor_offer_opay_while_it_is_on()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var naira = await Account(h, "NG");
        var abroad = await Account(h, "GB");

        var shown = await Plans(h, naira, On);
        Assert.NotEmpty(shown);
        Assert.All(shown, p => Assert.Equal(p.AmountMinor >= BachsOpay.MinimumMinor, p.PayWithOpay));
        Assert.Contains(shown, p => p.PayWithOpay);

        var dollars = await Plans(h, abroad, On);
        Assert.NotEmpty(dollars);
        Assert.All(dollars, p => Assert.False(p.PayWithOpay, p.Code));

        Assert.All(await Plans(h, naira, Off), p => Assert.False(p.PayWithOpay, p.Code));
        Assert.All(await Plans(h, naira, null), p => Assert.False(p.PayWithOpay, p.Code));
    }

    [Fact]
    public async Task An_opay_checkout_goes_to_bachs_in_naira_for_opay_only()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "NG");
        var factory = new Gateways();

        var result = await Checkout(h, user, "pro_monthly_ngn", factory, On, payWith: "OPay");

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        Assert.Equal(PaymentProvider.Bachs, result.Value.Provider);
        var sent = Assert.Single(factory.Bachs.Requests);
        Assert.Equal("NGN", sent.Currency);
        Assert.Equal(["NGN_OPAY"], sent.PaymentMethodTypes);
        Assert.False(sent.Recurring);
        Assert.Empty(factory.Paystack.Requests);
        var row = Assert.Single(h.Db.PaymentTransactions);
        Assert.Equal((PaymentProvider.Bachs, "NGN"), (row.Provider, row.Currency));
    }

    [Theory]
    [InlineData("autoRenew")]
    [InlineData("offer")]
    [InlineData("app")]
    [InlineData("cash")]
    [InlineData("tiny")]
    [InlineData("off")]
    public async Task Opay_is_refused_with_no_row_written(string why)
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "NG");
        var cheap = Plan.Create(Guid.NewGuid(), "cheap_ngn", "Cheap", BachsOpay.MinimumMinor - 1, "NGN", BillingInterval.Single);
        h.Db.Plans.Add(cheap);
        await h.Db.SaveChangesAsync();

        var result = await Checkout(
            h, user, why == "tiny" ? "cheap_ngn" : "pro_monthly_ngn", new Gateways(), why == "off" ? Off : On,
            payWith: why == "cash" ? "cash" : "opay",
            client: why == "app" ? "app" : "web",
            autoRenew: why == "autoRenew",
            offerKey: why == "offer" ? "halloween-2026" : null);

        Assert.True(result.IsFailure);
        Assert.Equal("BILLING_OPAY_NOT_AVAILABLE", result.Error.Code);
        Assert.Empty(h.Db.PaymentTransactions);
    }

    [Fact]
    public async Task An_opay_checkout_never_reuses_a_pending_paystack_link_and_back()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "NG");
        var factory = new Gateways();

        var paystack = await Checkout(h, user, "pro_monthly_ngn", factory, On, payWith: null);
        var opay = await Checkout(h, user, "pro_monthly_ngn", factory, On, payWith: "opay");
        var paystackAgain = await Checkout(h, user, "pro_monthly_ngn", factory, On, payWith: null);
        var opayAgain = await Checkout(h, user, "pro_monthly_ngn", factory, On, payWith: "opay");

        Assert.Equal(PaymentProvider.Paystack, paystack.Value.Provider);
        Assert.Equal(PaymentProvider.Bachs, opay.Value.Provider);
        Assert.NotEqual(paystack.Value.CheckoutUrl, opay.Value.CheckoutUrl);
        Assert.Equal(paystack.Value.CheckoutUrl, paystackAgain.Value.CheckoutUrl);
        Assert.Equal(opay.Value.CheckoutUrl, opayAgain.Value.CheckoutUrl);
        Assert.Equal(2, h.Db.PaymentTransactions.Count());
    }

    [Fact]
    public async Task A_naira_payment_through_bachs_is_credited_as_a_paystack_one_is()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "NG");
        var factory = new Gateways();
        var checkout = await Checkout(h, user, "pro_monthly_ngn", factory, On, payWith: "opay");
        var tx = h.Db.PaymentTransactions.Single(t => t.Reference == checkout.Value.Reference);

        // What Bachs reports for an OPay payment of the plan's price: succeeded, in naira, the method NGN_OPAY.
        factory.Bachs.Answer = new GatewayVerification(
            Succeeded: true, AmountMinor: tx.AmountMinor, Currency: "NGN", ProviderReference: "chk_opay",
            ProviderSubscriptionRef: null, Raw: """{"payment_method":"NGN_OPAY"}""", Terminal: true);
        var e = WebhookEvent.Receive(PaymentProvider.Bachs, "evt_opay", "checkout.completed", tx.Reference, "{}", h.Clock.UtcNow);
        h.Db.WebhookEvents.Add(e);
        await h.Db.SaveChangesAsync();
        var done = await new ProcessWebhookEventCommandHandler(h.Db, factory, h.Clock, h.Email)
            .Handle(new ProcessWebhookEventCommand(e.Id), default);

        Assert.True(done.IsSuccess, done.IsFailure ? done.Error.Code : null);
        Assert.Equal(PaymentStatus.Completed, h.Db.PaymentTransactions.Single(t => t.Id == tx.Id).Status);
        var sub = Assert.Single(h.Db.Subscriptions);
        Assert.Equal(user.Id, sub.UserId);
        Assert.True(sub.IsActiveAt(h.Clock.UtcNow));
    }

    // ---------------------------------------------------------------- helpers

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

    private static async Task<IReadOnlyList<PlanDto>> Plans(TestHarness h, User user, BachsOpaySettings? opay)
        => (await new GetPlansQueryHandler(h.Db, new StubCurrentUser(user.Id), h.Clock, bachsOpay: opay)
            .Handle(new GetPlansQuery(), default)).Value;

    private static Task<Result<CheckoutSessionDto>> Checkout(
        TestHarness h, User user, string planCode, Gateways gateways, BachsOpaySettings opay, string? payWith,
        string? client = "web", bool autoRenew = false, string? offerKey = null)
        => new InitiateCheckoutCommandHandler(
                h.Db, new StubCurrentUser(user.Id), gateways, h.Clock, new BillingSettings(), h.Email, bachsOpay: opay)
            .Handle(new InitiateCheckoutCommand(
                h.Db.Plans.Single(p => p.Code == planCode).Id, client, offerKey, autoRenew, PayWith: payWith), default);

    /// <summary>Paystack for naira and Bachs for dollars, as in production; Bachs is also reachable by name.</summary>
    private sealed class Gateways : IPaymentGatewayFactory
    {
        public Fake Paystack { get; } = new(PaymentProvider.Paystack);
        public Fake Bachs { get; } = new(PaymentProvider.Bachs);

        public IPaymentGateway Resolve(PaymentProvider provider) => provider == PaymentProvider.Bachs ? Bachs : Paystack;

        public Result<IPaymentGateway> SelectForCurrency(string currency)
            => Result.Success<IPaymentGateway>(currency == "NGN" ? Paystack : Bachs);
    }

    private sealed class Fake(PaymentProvider provider) : IPaymentGateway
    {
        public List<GatewayInitiationRequest> Requests { get; } = [];
        public GatewayVerification? Answer { get; set; }
        public PaymentProvider Provider { get; } = provider;
        public IReadOnlyCollection<string> SupportedCurrencies { get; } = provider == PaymentProvider.Bachs ? ["USD"] : ["NGN"];

        public Task<Result<GatewayInitiation>> InitiateAsync(GatewayInitiationRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(Result.Success(
                new GatewayInitiation($"https://checkout.{Provider}.example/{request.Reference}", "pr", "{}")));
        }

        public Task<Result<GatewayVerification>> VerifyAsync(GatewayVerificationRequest request, CancellationToken ct)
            => Task.FromResult(Answer is null
                ? Result.Failure<GatewayVerification>(Error.Network("Test.Unasked", "Not asked in this test."))
                : Result.Success(Answer));
    }
}
