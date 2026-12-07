using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Analytics.Queries;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Billing.Commands;
using NoteFusion.Application.Billing.Dtos;
using NoteFusion.Application.Billing.Queries;
using NoteFusion.Application.Common;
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
/// The Notes credit pack: 100 more Notes credits, bought once on the website by a Pro member. What it must do — list only
/// to Pro, in the member's own price set; credit 100 once per payment, whenever the payment lands; give back only what is
/// unspent on a refund — and what it must not: appear in any list older clients read as Pro, start or extend a membership,
/// count as run-rate, or be sold to a free account.
/// </summary>
public class NotesPackTests
{
    private static readonly DateTime Now = new(2026, 11, 12, 12, 0, 0, DateTimeKind.Utc);
    private static readonly AssistantSettings Notes = new() { Enabled = true };

    // ---------------------------------------------------------------- the lists

    [Fact]
    public async Task Plans_notes_lists_the_regions_pack_to_pro_only()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var naira = Member(h, "NG");
        var regional = Member(h, "KE");
        var standard = Member(h, "GB");
        var free = Account(h, "NG");
        var lapsed = Account(h, "GB");
        GoPro(h, lapsed, Now.AddDays(-40), Now.AddDays(-1));

        Assert.Equal(["notes_100_ngn"], Codes(await NotesPlans(h, naira)));
        Assert.Equal(["notes_100_usd"], Codes(await NotesPlans(h, regional))); // once regional: one international price
        Assert.Equal(["notes_100_usd"], Codes(await NotesPlans(h, standard)));
        Assert.Empty(await NotesPlans(h, free));
        Assert.Empty(await NotesPlans(h, lapsed));

        var pack = Assert.Single(await NotesPlans(h, naira));
        Assert.Equal(("100 Notes credits", 450_000L, "NGN", BillingInterval.NotesPack), (pack.Name, pack.AmountMinor, pack.Currency, pack.Interval));
    }

    [Fact]
    public async Task Main_single_choir_and_public_lists_never_carry_a_pack()
    {
        // Shipped phone apps label every plan in the main list as Pro: a pack there would read as a month of it.
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var member = Member(h, "NG");
        var free = Account(h, "NG");

        foreach (var user in new[] { member, free })
        {
            Assert.DoesNotContain(await Plans(h, user, new GetPlansQuery()), p => p.Interval == BillingInterval.NotesPack);
            Assert.DoesNotContain(await Plans(h, user, new GetPlansQuery(Single: true)), p => p.Interval == BillingInterval.NotesPack);
            Assert.DoesNotContain(await Plans(h, user, new GetPlansQuery(Choir: true)), p => p.Interval == BillingInterval.NotesPack);
        }
        Assert.Equal(["pro_monthly_ngn", "pro_yearly_ngn_v2"], Codes(await Plans(h, free, new GetPlansQuery())).Order());
        Assert.Equal(["one_song_ngn_v3", "songs_5_ngn"], Codes(await Plans(h, free, new GetPlansQuery(Single: true))));

        foreach (var country in new[] { "NG", "KE", "US", null })
        {
            h.Country.Country = country;
            var pub = (await new GetPublicPricingQueryHandler(h.Db, h.Country).Handle(new GetPublicPricingQuery(), default)).Value;
            Assert.DoesNotContain(pub.Plans, p => p.Interval == BillingInterval.NotesPack);
            Assert.DoesNotContain(pub.Choir ?? [], p => p.Interval == BillingInterval.NotesPack);
            Assert.Equal(BillingInterval.Single, pub.Single?.Interval);
        }
    }

    // ---------------------------------------------------------------- checkout

    [Fact]
    public async Task Checkout_refuses_a_pack_for_a_free_account()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var free = Account(h, "NG");
        var lapsed = Account(h, "NG");
        GoPro(h, lapsed, Now.AddDays(-40), Now.AddDays(-1));

        foreach (var user in new[] { free, lapsed })
        {
            var result = await Checkout(h, user, SeededPlan(h, "notes_100_ngn"));
            Assert.Equal("BILLING_NOTES_PACK_PRO_ONLY", result.Error.Code);
            Assert.Equal(ErrorType.Forbidden, result.Error.Type);
            Assert.Equal("Notes credit packs are for Pro members.", result.Error.Message);
        }
        Assert.Empty(h.Db.PaymentTransactions);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("app")]
    public async Task A_pack_is_sold_on_the_website_only(string? client)
    {
        // Google Play's payments policy: the app sells no pack. Refused before a row is written or a provider is asked.
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var member = Member(h, "NG");
        var gateway = new FakeGateway();

        var result = await new InitiateCheckoutCommandHandler(
                h.Db, new StubCurrentUser(member.Id), gateway, h.Clock, new BillingSettings(), h.Email)
            .Handle(new InitiateCheckoutCommand(SeededPlan(h, "notes_100_ngn").Id, client), default);

        Assert.Equal("BILLING_NOTES_PACK_WEB_ONLY", result.Error.Code);
        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
        Assert.Equal("Notes credit packs can't be bought here.", result.Error.Message);
        Assert.Empty(h.Db.PaymentTransactions);
        Assert.Equal(0, gateway.Sessions);
    }

    [Fact]
    public async Task A_pro_member_buys_a_pack_again_and_again_however_their_pro_is_paid()
    {
        // A pack buys no time, so a membership Google Play renews and a lifetime one are no reason to refuse it.
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var member = Member(h, "NG");
        var viaPlay = Account(h, "NG");
        GoPro(h, viaPlay, Now.AddDays(-5), Now.AddDays(25), PaymentProvider.GooglePlay);
        var lifetime = Account(h, "NG");
        GoPro(h, lifetime, Now.AddDays(-400), Subscription.LifetimeEndUtc);
        var pack = SeededPlan(h, "notes_100_ngn");

        var first = await Checkout(h, member, pack);
        await Fulfil(h, h.Db.PaymentTransactions.Single(t => t.Reference == first.Value.Reference), "evt_1");
        var second = await Checkout(h, member, pack);
        await Fulfil(h, h.Db.PaymentTransactions.Single(t => t.Reference == second.Value.Reference), "evt_2");

        Assert.NotEqual(first.Value.Reference, second.Value.Reference);
        Assert.Equal(200, (await Credits(h, member)).BoughtTotal);
        Assert.True((await Checkout(h, viaPlay, pack)).IsSuccess);
        Assert.True((await Checkout(h, lifetime, pack)).IsSuccess);
        Assert.Equal("BILLING_PLAN_NOT_AVAILABLE_IN_REGION", (await Checkout(h, member, SeededPlan(h, "notes_100_usd"))).Error.Code);
    }

    [Fact]
    public async Task An_earlier_pack_checkout_found_paid_says_the_credits_are_there_instead_of_charging_again()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var member = Member(h, "NG");
        var pack = SeededPlan(h, "notes_100_ngn");
        var earlier = PaymentTransaction.Create(
            member.Id, pack.Id, PaymentProvider.Paystack, "checkout:NF_old", "NF_old", pack.AmountMinor, pack.Currency, Now.AddMinutes(-45));
        earlier.AttachCheckout("ps_old", "https://checkout.paystack.com/old", "{}", Now.AddMinutes(-45));
        h.Db.PaymentTransactions.Add(earlier);
        h.Db.SaveChanges();

        var result = await Checkout(h, member, pack, Paid(earlier));

        Assert.Equal("BILLING_PAYMENT_ALREADY_RECEIVED", result.Error.Code);
        Assert.Contains("Notes credits", result.Error.Message);
        Assert.DoesNotContain("Pro is now active", result.Error.Message);
        Assert.Equal(PaymentStatus.Completed, earlier.Status);
        Assert.Equal(100, (await Credits(h, member)).BoughtLeft);
    }

    // ---------------------------------------------------------------- fulfilment

    [Fact]
    public async Task A_paid_pack_adds_100_credits()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var member = Member(h, "NG");
        var sub = h.Db.Subscriptions.Single(s => s.UserId == member.Id);
        var (endBefore, planBefore) = (sub.CurrentPeriodEndUtc, sub.PlanId);
        var before = await Credits(h, member);
        Assert.Equal((0, 0), (before.BoughtLeft, before.BoughtTotal));
        var tx = PackPayment(h, member, "notes_100_ngn", Now.AddMinutes(-5));

        await Fulfil(h, tx, "evt_1");
        await Fulfil(h, tx, "evt_2"); // the webhook again, or the sweep after it: one credit

        var entry = Assert.Single(h.Db.LedgerEntries);
        Assert.Equal((LedgerEntryReason.AssistantCredits, LedgerDirection.Credit, 450_000L, "NGN", tx.Id),
            (entry.Reason, entry.Direction, entry.AmountMinor, entry.Currency, entry.PaymentTransactionId));
        var credits = await Credits(h, member);
        Assert.Equal((100, 100, 200), (credits.BoughtLeft, credits.BoughtTotal, credits.Remaining));

        // No membership moved: the same row, the same plan, the same end.
        var after = Assert.Single(h.Db.Subscriptions.AsNoTracking());
        Assert.Equal((endBefore, planBefore), (after.CurrentPeriodEndUtc, after.PlanId));

        // The receipt is for the credits, not "You're on Pro".
        var receipt = Assert.Single(h.Email.Receipts);
        Assert.True(receipt.NotesCredits);
        Assert.False(receipt.OneTranscription);
        Assert.Equal("100 Notes credits", receipt.PlanName);
        Assert.Null(receipt.RenewsAtUtc);
    }

    [Fact]
    public async Task A_pack_paid_after_pro_lapsed_still_credits()
    {
        // The checkout opened while Pro ran; the money landed after it ended. Money was taken, so the credits are owed,
        // and bought credits are spent after any allowance, free or Pro.
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var member = Account(h, "NG");
        GoPro(h, member, Now.AddDays(-31), Now.AddHours(-1));
        var tx = PackPayment(h, member, "notes_100_ngn", Now.AddHours(-2));

        await Fulfil(h, tx);

        Assert.Equal(LedgerEntryReason.AssistantCredits, Assert.Single(h.Db.LedgerEntries).Reason);
        Assert.Equal(Now.AddHours(-1), Assert.Single(h.Db.Subscriptions.AsNoTracking()).CurrentPeriodEndUtc); // nothing renewed
        for (var i = 0; i < 5; i++)
            Turn(h, member, AssistantCreditPool.Free, 2, Now.AddDays(-3 + i));
        var credits = await Credits(h, member);
        Assert.False(credits.Pro);
        Assert.Equal((0, 100, 100), (credits.AllowanceLeft, credits.BoughtLeft, credits.BoughtTotal));
        Assert.Equal(AssistantCreditPool.Bought, credits.PoolFor(1, Notes));
    }

    [Fact]
    public async Task A_refunded_pack_takes_back_only_unspent()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var member = Account(h, "NG");
        var song = PaymentTransaction.Create(
            member.Id, SeededPlan(h, "one_song_ngn_v3").Id, PaymentProvider.Paystack, "checkout:NF_song", "NF_song", 300_000, "NGN", Now.AddDays(-20));
        h.Db.PaymentTransactions.Add(song);
        h.Db.LedgerEntries.Add(LedgerEntry.Create(
            member.Id, song.Id, LedgerDirection.Credit, LedgerEntryReason.TranscriptionPurchase, 300_000, "NGN", "One song", Now.AddDays(-20)));
        h.Db.SaveChanges();
        GoPro(h, member, Now.AddDays(-10), Now.AddDays(20));
        var tx = PackPayment(h, member, "notes_100_ngn", Now.AddDays(-5).AddMinutes(-5));
        h.Clock.UtcNow = Now.AddDays(-5);
        await Fulfil(h, tx);
        h.Clock.UtcNow = Now;
        for (var day = 4; day >= 2; day--)
            Turn(h, member, AssistantCreditPool.Bought, 10, Now.AddDays(-day));

        h.Db.LedgerEntries.Add(LedgerEntry.Create(
            member.Id, tx.Id, LedgerDirection.Debit, LedgerEntryReason.Refund, tx.AmountMinor, tx.Currency, "Refund", Now.AddDays(-1)));
        h.Db.SaveChanges();

        var credits = await Credits(h, member);
        Assert.Equal((0, 0), (credits.BoughtLeft, credits.BoughtTotal)); // the 70 unspent went back; the 30 spent stay spent
        Assert.Equal(100, credits.Remaining); // the month's allowance is untouched
        Assert.Equal(1, await TrialUsage.CountBoughtAsync(h.Db, member.Id, Now)); // and so is the one song
        Assert.Equal(Now.AddDays(20), Assert.Single(h.Db.Subscriptions.AsNoTracking()).CurrentPeriodEndUtc); // and Pro
    }

    // ---------------------------------------------------------------- reminders and the dashboard

    [Fact]
    public async Task An_unfinished_pack_checkout_is_never_reminded_about()
    {
        // The reminder sells Pro. A member whose Pro ran out after they left a pack checkout did not ask for that email.
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var member = Account(h, "NG");
        GoPro(h, member, Now.AddDays(-31), Now.AddHours(-1));
        var tx = PackPayment(h, member, "notes_100_ngn", Now.AddHours(-5));
        tx.MarkFailed("Checkout session expired", Now.AddHours(-4));
        h.Db.SaveChanges();

        var reminded = await new RemindAbandonedCheckoutsCommandHandler(h.Db, h.Clock, h.Email)
            .Handle(new RemindAbandonedCheckoutsCommand(), default);

        Assert.Equal(0, reminded.Value);
        Assert.Empty(h.Email.Sent);
    }

    [Fact]
    public async Task A_pack_is_revenue_collected_but_never_run_rate()
    {
        using var h = new TestHarness(Now);
        var member = Account(h, "NG");
        h.Db.LedgerEntries.Add(LedgerEntry.Create(
            member.Id, Guid.NewGuid(), LedgerDirection.Credit, LedgerEntryReason.AssistantCredits, 450_000, "NGN", "100 Notes credits", Now.AddDays(-1)));
        h.Db.SaveChanges();

        var overview = await new GetAnalyticsOverviewQueryHandler(h.Db, h.Clock).Handle(new GetAnalyticsOverviewQuery(), default);

        var m = overview.Value.Membership;
        Assert.Equal([("NGN", 450_000L)], m.Revenue.Select(r => (r.Currency, r.AmountMinor)));
        Assert.Empty(m.MonthlyRunRate);
        Assert.Equal(0, m.ActiveMembers);
    }

    // ---------------------------------------------------------------- fixtures

    /// <summary>The plans the product ships, seeded by the real hosted service.</summary>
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

    /// <summary>An account whose Pro runs a month either side of now.</summary>
    private static User Member(TestHarness h, string country)
    {
        var user = Account(h, country);
        GoPro(h, user, Now.AddDays(-10), Now.AddDays(20));
        return user;
    }

    private static void GoPro(TestHarness h, User user, DateTime from, DateTime until, PaymentProvider provider = PaymentProvider.Paystack)
    {
        var monthly = h.Db.Plans.FirstOrDefault(p => p.Code == "pro_monthly_ngn")
                      ?? throw new InvalidOperationException("Seed the plans first.");
        h.Db.Subscriptions.Add(Subscription.Start(user.Id, monthly.Id, provider, from, until, null, from));
        h.Db.SaveChanges();
    }

    private static PaymentTransaction PackPayment(TestHarness h, User user, string code, DateTime openedAt)
    {
        var plan = SeededPlan(h, code);
        var reference = $"NF_{Guid.NewGuid():N}";
        var tx = PaymentTransaction.Create(
            user.Id, plan.Id, PaymentProvider.Paystack, $"checkout:{reference}", reference, plan.AmountMinor, plan.Currency, openedAt);
        tx.AttachCheckout($"ps_{reference}", "https://checkout.paystack.com/x", "{}", openedAt);
        h.Db.PaymentTransactions.Add(tx);
        h.Db.SaveChanges();
        return tx;
    }

    private static GatewayVerification Paid(PaymentTransaction tx) => new(
        Succeeded: true, AmountMinor: tx.AmountMinor, Currency: tx.Currency, ProviderReference: $"ps_{tx.Reference}",
        ProviderSubscriptionRef: null, Raw: "{}", Terminal: true);

    /// <summary>Drives fulfilment the way production does: through the webhook handler.</summary>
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

    private static Task<IReadOnlyList<PlanDto>> NotesPlans(TestHarness h, User user) => Plans(h, user, new GetPlansQuery(Notes: true));

    private static string[] Codes(IEnumerable<PlanDto> plans) => plans.Select(p => p.Code).ToArray();

    private static Task<AssistantBalance> Credits(TestHarness h, User user)
        => AssistantCredits.ReadAsync(h.Db, h.Clock, Notes, user.Id, null, default);

    private static void Turn(TestHarness h, User user, AssistantCreditPool pool, int credits, DateTime at)
    {
        var conversation = AssistantConversation.Start(user.Id, null, at);
        var turn = AssistantTurn.Queue(conversation.Id, user.Id, 0, "Why fe?", pool, credits, "low", null, at);
        turn.Start(at);
        turn.Answer("{}", credits, at);
        h.Db.AssistantConversations.Add(conversation);
        h.Db.AssistantTurns.Add(turn);
        h.Db.SaveChanges();
    }

    /// <summary>A gateway that opens every checkout and confirms every payment with the given answer.</summary>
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
