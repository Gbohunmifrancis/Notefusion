using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Billing.Commands;
using NoteFusion.Application.Billing.Dtos;
using NoteFusion.Application.Billing.Queries;
using NoteFusion.Application.Carols;
using NoteFusion.Application.Carols.Queries;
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
/// The Christmas carol pack: every carol's four parts as rehearsal tracks. What it must do — list to an account without
/// every carol in its own price set; open every carol for good once paid, once per payment; give the free carol to anyone
/// and the rest to Pro (a choir seat too) or an owner; refuse the parts to anyone else — and what it must not: appear in a
/// list older clients read as Pro, start or extend a membership, or be sold to someone who has every carol already.
/// </summary>
public class CarolPackTests
{
    private static readonly DateTime Now = new(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);

    // ---------------------------------------------------------------- the catalogue

    [Fact]
    public void The_embedded_catalogue_holds_every_carol_with_four_parts_and_the_free_one()
    {
        var catalogue = CarolCatalogue.Load();

        Assert.True(catalogue.Carols.Count >= 20);
        Assert.NotNull(catalogue.Find(CarolCatalogue.FreeSlug));
        Assert.Null(catalogue.Find("no-such-carol"));
        foreach (var carol in catalogue.Carols)
        {
            Assert.Equal(CarolCatalogue.Voices.Order(), carol.Parts.Keys.Order());
            Assert.All(carol.Parts.Values, notes =>
            {
                Assert.NotEmpty(notes);
                Assert.All(notes, n => Assert.Equal(3, n.Length));
            });
            Assert.Matches(@"^[A-G][b#]? (major|minor)$", carol.Key);
            // The printed sheet's words: the tune's underlay and every verse (a tune page or piece may have neither).
            Assert.NotNull(carol.Words);
            Assert.NotNull(carol.Verses);
        }
        Assert.True(catalogue.Carols.Count(c => !string.IsNullOrWhiteSpace(c.Words) && c.Verses!.Count > 0) >= 40);
        // O Holy Night and the other carols filed under Christmas are in the pack.
        foreach (var slug in new[] { "o-holy-night", "god-rest-ye-merry-gentlemen", "what-child-is-this", "in-the-bleak-midwinter", "deck-the-halls", "we-three-kings" })
            Assert.NotNull(catalogue.Find(slug));
    }

    // ---------------------------------------------------------------- access and the parts

    [Fact]
    public async Task The_free_carol_is_anyones_the_rest_want_the_pack_or_pro()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var free = Account(h, "NG");
        var member = Member(h, "NG");
        var owner = Account(h, "NG");
        await Fulfil(h, PackPayment(h, owner, "carols_2026_ngn"));
        var other = CarolCatalogue.Load().Carols.First(c => c.Slug != CarolCatalogue.FreeSlug).Slug;

        // Anyone, a visitor included, rehearses the free carol.
        foreach (Guid? who in new Guid?[] { null, free.Id, member.Id, owner.Id })
            Assert.True((await Parts(h, who, CarolCatalogue.FreeSlug)).IsSuccess);

        foreach (Guid? who in new Guid?[] { null, free.Id })
        {
            var refused = await Parts(h, who, other);
            Assert.Equal(("CAROL_PACK_REQUIRED", ErrorType.Forbidden), (refused.Error.Code, refused.Error.Type));
        }
        foreach (var who in new[] { member.Id, owner.Id })
        {
            var parts = (await Parts(h, who, other)).Value;
            Assert.Equal(4, parts.Parts.Count);
            Assert.All(parts.Parts.Values, v => Assert.NotEmpty(v));
            Assert.NotEmpty(parts.Words);
            Assert.NotEmpty(parts.Verses);
        }
        Assert.Equal("CAROL_NOT_FOUND", (await Parts(h, member.Id, "no-such-carol")).Error.Code);

        // The list says the same, without any parts in it.
        Assert.Equal(("guest", 1), Open(await List(h, null)));
        Assert.Equal(("free", 1), Open(await List(h, free.Id)));
        var every = CarolCatalogue.Load().Carols.Count;
        Assert.Equal(("pro", every), Open(await List(h, member.Id)));
        Assert.Equal(("owned", every), Open(await List(h, owner.Id)));
        var list = await List(h, free.Id);
        Assert.Equal(CarolCatalogue.FreeSlug, list.Carols[0].Slug);
        Assert.True(list.Carols[0].Free);
    }

    [Fact]
    public async Task A_choir_seat_opens_every_carol()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var director = Account(h, "NG");
        var singer = Account(h, "NG");
        var choirPlan = SeededPlan(h, "choir_monthly_ngn");
        var choir = Choir.Start(director.Id, director.FullName, "ABCD2345", choirPlan.Id, 25, PaymentProvider.Paystack,
            Now.AddDays(-3), Now.AddDays(27), Now.AddDays(-3));
        h.Db.Choirs.Add(choir);
        h.Db.ChoirMembers.Add(ChoirMember.Create(choir.Id, singer.Id, Now.AddDays(-1)));
        h.Db.SaveChanges();

        Assert.Equal("pro", (await List(h, singer.Id)).Access);
        Assert.Empty(await CarolPlans(h, singer));
    }

    // ---------------------------------------------------------------- the lists

    [Fact]
    public async Task Plans_carols_lists_the_regions_pack_to_an_account_without_every_carol()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var naira = Account(h, "NG");
        var regional = Account(h, "KE");
        var standard = Account(h, "GB");
        var member = Member(h, "NG");
        var owner = Account(h, "NG");
        await Fulfil(h, PackPayment(h, owner, "carols_2026_ngn"));

        Assert.Equal(["carols_2026_ngn"], Codes(await CarolPlans(h, naira)));
        Assert.Equal(["carols_2026_usd"], Codes(await CarolPlans(h, regional))); // once regional: one international price
        Assert.Equal(["carols_2026_usd"], Codes(await CarolPlans(h, standard)));
        Assert.Empty(await CarolPlans(h, member));
        Assert.Empty(await CarolPlans(h, owner));

        var pack = Assert.Single(await CarolPlans(h, naira));
        Assert.Equal(("Christmas carol pack", 500_000L, "NGN", BillingInterval.CarolPack),
            (pack.Name, pack.AmountMinor, pack.Currency, pack.Interval));
    }

    [Fact]
    public async Task No_other_list_carries_the_pack()
    {
        // Shipped phone apps label every plan in the main list as Pro: the pack there would read as a month of it.
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var free = Account(h, "NG");
        var member = Member(h, "NG");

        foreach (var user in new[] { free, member })
        foreach (var query in new[] { new GetPlansQuery(), new GetPlansQuery(Single: true), new GetPlansQuery(Choir: true), new GetPlansQuery(Notes: true) })
            Assert.DoesNotContain(await Plans(h, user, query), p => p.Interval == BillingInterval.CarolPack);

        foreach (var country in new[] { "NG", "KE", "US", null })
        {
            h.Country.Country = country;
            var pub = (await new GetPublicPricingQueryHandler(h.Db, h.Country).Handle(new GetPublicPricingQuery(), default)).Value;
            Assert.DoesNotContain(pub.Plans, p => p.Interval == BillingInterval.CarolPack);
            Assert.NotEqual(BillingInterval.CarolPack, pub.Single?.Interval);
        }
    }

    // ---------------------------------------------------------------- checkout

    [Fact]
    public async Task Checkout_refuses_the_pack_to_someone_with_every_carol()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var member = Member(h, "NG");
        var owner = Account(h, "NG");
        await Fulfil(h, PackPayment(h, owner, "carols_2026_ngn"));
        var before = h.Db.PaymentTransactions.Count();

        foreach (var user in new[] { member, owner })
        {
            var result = await Checkout(h, user, SeededPlan(h, "carols_2026_ngn"));
            Assert.Equal(("BILLING_CAROL_PACK_NOT_NEEDED", ErrorType.Conflict), (result.Error.Code, result.Error.Type));
        }
        Assert.Equal(before, h.Db.PaymentTransactions.Count());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("app")]
    public async Task The_pack_is_sold_on_the_website_only(string? client)
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var free = Account(h, "NG");
        var gateway = new FakeGateway();

        var result = await new InitiateCheckoutCommandHandler(
                h.Db, new StubCurrentUser(free.Id), gateway, h.Clock, new BillingSettings(), h.Email)
            .Handle(new InitiateCheckoutCommand(SeededPlan(h, "carols_2026_ngn").Id, client), default);

        Assert.Equal(("BILLING_CAROL_PACK_WEB_ONLY", ErrorType.Forbidden), (result.Error.Code, result.Error.Type));
        Assert.Empty(h.Db.PaymentTransactions);
        Assert.Equal(0, gateway.Sessions);
    }

    [Fact]
    public async Task A_free_account_checks_out_in_its_own_price_set_only()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var free = Account(h, "NG");

        Assert.True((await Checkout(h, free, SeededPlan(h, "carols_2026_ngn"))).IsSuccess);
        Assert.Equal("BILLING_PLAN_NOT_AVAILABLE_IN_REGION", (await Checkout(h, free, SeededPlan(h, "carols_2026_usd"))).Error.Code);
    }

    [Fact]
    public async Task An_earlier_pack_checkout_found_paid_says_the_carols_are_there_instead_of_charging_again()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var free = Account(h, "NG");
        var earlier = PackPayment(h, free, "carols_2026_ngn", Now.AddMinutes(-45));

        var result = await Checkout(h, free, SeededPlan(h, "carols_2026_ngn"), Paid(earlier));

        Assert.Equal("BILLING_PAYMENT_ALREADY_RECEIVED", result.Error.Code);
        Assert.Contains("carol", result.Error.Message);
        Assert.Equal(PaymentStatus.Completed, earlier.Status);
        Assert.Equal("owned", (await List(h, free.Id)).Access);
    }

    // ---------------------------------------------------------------- fulfilment

    [Fact]
    public async Task A_paid_pack_opens_every_carol_once_and_starts_no_membership()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var free = Account(h, "NG");
        var tx = PackPayment(h, free, "carols_2026_ngn");

        await Fulfil(h, tx, "evt_1");
        await Fulfil(h, tx, "evt_2"); // the webhook again, or the sweep after it: one credit

        var entry = Assert.Single(h.Db.LedgerEntries);
        Assert.Equal((LedgerEntryReason.CarolPack, LedgerDirection.Credit, 500_000L, "NGN", tx.Id),
            (entry.Reason, entry.Direction, entry.AmountMinor, entry.Currency, entry.PaymentTransactionId));
        Assert.Empty(h.Db.Subscriptions);
        Assert.True(await CarolAccess.OwnsAsync(h.Db, free.Id, default));

        var receipt = Assert.Single(h.Email.Receipts);
        Assert.True(receipt.CarolPack);
        Assert.False(receipt.NotesCredits || receipt.OneTranscription);
        Assert.Equal("Christmas carol pack", receipt.PlanName);
        Assert.Null(receipt.RenewsAtUtc);
    }

    [Fact]
    public async Task A_refunded_pack_closes_the_carols_again()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var free = Account(h, "NG");
        var tx = PackPayment(h, free, "carols_2026_ngn");
        await Fulfil(h, tx);

        h.Db.LedgerEntries.Add(LedgerEntry.Create(free.Id, tx.Id, LedgerDirection.Debit, LedgerEntryReason.Refund,
            tx.AmountMinor, tx.Currency, "Refund", Now));
        h.Db.SaveChanges();

        Assert.False(await CarolAccess.OwnsAsync(h.Db, free.Id, default));
        Assert.Equal("free", (await List(h, free.Id)).Access);
    }

    // ---------------------------------------------------------------- fixtures

    private static async Task SeedPlans(TestHarness h)
    {
        var services = new ServiceCollection();
        services.AddSingleton(h.Db);
        services.AddSingleton<IDateTimeProvider>(h.Clock);
        await new BillingSeeder(services.BuildServiceProvider(), NullLogger<BillingSeeder>.Instance).StartAsync(default);
    }

    private static Plan SeededPlan(TestHarness h, string code) => h.Db.Plans.Single(p => p.Code == code);

    private static User Account(TestHarness h, string country)
    {
        var user = User.Create("Ada Singer", $"{Guid.NewGuid():N}@example.com", "hash", Now.AddDays(-60));
        user.RecordCountry(country);
        h.Db.Users.Add(user);
        h.Db.SaveChanges();
        return user;
    }

    private static User Member(TestHarness h, string country)
    {
        var user = Account(h, country);
        var monthly = SeededPlan(h, "pro_monthly_ngn");
        h.Db.Subscriptions.Add(Subscription.Start(user.Id, monthly.Id, PaymentProvider.Paystack, Now.AddDays(-10), Now.AddDays(20), null, Now.AddDays(-10)));
        h.Db.SaveChanges();
        return user;
    }

    private static PaymentTransaction PackPayment(TestHarness h, User user, string code, DateTime? openedAt = null)
    {
        var at = openedAt ?? Now.AddMinutes(-5);
        var plan = SeededPlan(h, code);
        var reference = $"NF_{Guid.NewGuid():N}";
        var tx = PaymentTransaction.Create(
            user.Id, plan.Id, PaymentProvider.Paystack, $"checkout:{reference}", reference, plan.AmountMinor, plan.Currency, at);
        tx.AttachCheckout($"ps_{reference}", "https://checkout.paystack.com/x", "{}", at);
        h.Db.PaymentTransactions.Add(tx);
        h.Db.SaveChanges();
        return tx;
    }

    private static GatewayVerification Paid(PaymentTransaction tx) => new(
        Succeeded: true, AmountMinor: tx.AmountMinor, Currency: tx.Currency, ProviderReference: $"ps_{tx.Reference}",
        ProviderSubscriptionRef: null, Raw: "{}", Terminal: true);

    private static async Task Fulfil(TestHarness h, PaymentTransaction tx, string eventId = "evt_paid")
    {
        var e = WebhookEvent.Receive(PaymentProvider.Paystack, eventId, "charge.success", tx.Reference, "{}", h.Clock.UtcNow);
        h.Db.WebhookEvents.Add(e);
        await h.Db.SaveChangesAsync();
        var result = await new ProcessWebhookEventCommandHandler(h.Db, new FakeGateway(Paid(tx)), h.Clock, h.Email)
            .Handle(new ProcessWebhookEventCommand(e.Id), default);
        Assert.True(result.IsSuccess);
    }

    private static Task<Result<CheckoutSessionDto>> Checkout(TestHarness h, User user, Plan plan, GatewayVerification? answer = null)
        => new InitiateCheckoutCommandHandler(
                h.Db, new StubCurrentUser(user.Id), new FakeGateway(answer), h.Clock, new BillingSettings(), h.Email)
            .Handle(new InitiateCheckoutCommand(plan.Id, "web"), default);

    private static async Task<IReadOnlyList<PlanDto>> Plans(TestHarness h, User user, GetPlansQuery query)
        => (await new GetPlansQueryHandler(h.Db, new StubCurrentUser(user.Id), h.Clock).Handle(query, default)).Value;

    private static Task<IReadOnlyList<PlanDto>> CarolPlans(TestHarness h, User user) => Plans(h, user, new GetPlansQuery(Carols: true));

    private static string[] Codes(IEnumerable<PlanDto> plans) => plans.Select(p => p.Code).ToArray();

    private static Task<Result<CarolPartsDto>> Parts(TestHarness h, Guid? userId, string slug)
        => new GetCarolPartsQueryHandler(h.Db, new StubCurrentUser(userId), h.Clock).Handle(new GetCarolPartsQuery(slug), default);

    private static async Task<CarolsDto> List(TestHarness h, Guid? userId)
        => (await new GetCarolsQueryHandler(h.Db, new StubCurrentUser(userId), h.Clock).Handle(new GetCarolsQuery(), default)).Value;

    private static (string, int) Open(CarolsDto list) => (list.Access, list.Carols.Count(c => c.Open));

    private sealed class FakeGateway : IPaymentGatewayFactory, IPaymentGateway
    {
        private readonly GatewayVerification? _answer;

        public FakeGateway(GatewayVerification? answer = null) => _answer = answer;

        /// <summary>Checkout sessions it was asked to open.</summary>
        public int Sessions { get; private set; }

        public PaymentProvider Provider => PaymentProvider.Paystack;
        public IReadOnlyCollection<string> SupportedCurrencies { get; } = ["NGN", "USD"];
        public IPaymentGateway Resolve(PaymentProvider provider) => this;
        public Result<IPaymentGateway> SelectForCurrency(string currency) => Result.Success<IPaymentGateway>(this);

        public Task<Result<GatewayInitiation>> InitiateAsync(GatewayInitiationRequest request, CancellationToken ct)
        {
            var n = ++Sessions;
            return Task.FromResult(Result.Success(new GatewayInitiation($"https://checkout.paystack.com/s{n}", $"ps_{n}", "{}")));
        }

        public Task<Result<GatewayVerification>> VerifyAsync(GatewayVerificationRequest request, CancellationToken ct)
            => _answer is null
                ? Task.FromResult(Result.Failure<GatewayVerification>(Error.Network("Test.Unasked", "Not asked in this test.")))
                : Task.FromResult(Result.Success(_answer));
    }
}
