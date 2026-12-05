using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NoteFusion.Application.Billing.Commands;
using NoteFusion.Application.Billing.Dtos;
using NoteFusion.Application.Billing.Queries;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Application.Me.Commands;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Billing;
using NoteFusion.Shared.Results;
using NoteFusion.Tests.Support;

namespace NoteFusion.Tests.Billing;

/// <summary>
/// "Renew automatically": a standard-dollar Pro or choir plan bought on the website as a Bachs subscription. What it must
/// do — be offered only there, open a recurring session, tie the subscription to the account at the first payment, add
/// one period for each renewal Bachs reports (once, at the subscription's price, never the checkout's own invoice again),
/// keep what Bachs says of it, and stop when the member stops it, cancels or closes the account — and what it must not:
/// be sold on the phone, in the regional or naira sets or with an offer, or record a renewal Bachs may still charge.
/// </summary>
public class BachsAutoRenewTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
    private const string Password = "password123";
    private const string SubId = "sub_test_1";

    // ---------------------------------------------------------------- where it is offered

    [Fact]
    public async Task Only_standard_dollar_pro_and_choir_plans_say_they_can_renew_automatically()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var bachs = new FakeBachs();
        var standard = await Account(h, "GB");
        var regional = await Account(h, "KE");
        var naira = await Account(h, "NG");

        var pro = await Plans(h, standard, new GetPlansQuery(), bachs);
        Assert.All(pro, p => Assert.True(p.AutoRenew, p.Code));
        Assert.All(await Plans(h, standard, new GetPlansQuery(Choir: true), bachs), p => Assert.True(p.AutoRenew, p.Code));
        Assert.All(await Plans(h, standard, new GetPlansQuery(Single: true), bachs), p => Assert.False(p.AutoRenew, p.Code));
        Assert.All(await Plans(h, regional, new GetPlansQuery(), bachs), p => Assert.False(p.AutoRenew, p.Code));
        Assert.All(await Plans(h, naira, new GetPlansQuery(), bachs), p => Assert.False(p.AutoRenew, p.Code));

        // Switched off, or a plan with no recurring product, or no Bachs at all: nobody is offered it.
        Assert.All(await Plans(h, standard, new GetPlansQuery(), new FakeBachs { Switch = false }), p => Assert.False(p.AutoRenew));
        Assert.All(await Plans(h, standard, new GetPlansQuery(), new FakeBachs(["pro_monthly_usd"])),
            p => Assert.Equal(p.Code == "pro_monthly_usd", p.AutoRenew));
        Assert.All(await Plans(h, standard, new GetPlansQuery(), bachs: null), p => Assert.False(p.AutoRenew));
    }

    [Fact]
    public async Task A_checkout_with_it_ticked_opens_a_recurring_session_and_without_it_a_one_off()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var gateway = new FakeGateway();

        var renewing = await Checkout(h, user, "pro_monthly_usd", gateway, new FakeBachs(), autoRenew: true);
        Assert.True(renewing.IsSuccess);
        Assert.True(gateway.LastRequest!.Recurring);
        Assert.True(h.Db.PaymentTransactions.Single(t => t.Reference == renewing.Value.Reference).AutoRenew);

        // The one-off is its own checkout, never handed the renewing session (nor the other way round).
        var once = await Checkout(h, user, "pro_monthly_usd", gateway, new FakeBachs(), autoRenew: false);
        Assert.True(once.IsSuccess);
        Assert.NotEqual(renewing.Value.Reference, once.Value.Reference);
        Assert.False(gateway.LastRequest!.Recurring);
        Assert.False(h.Db.PaymentTransactions.Single(t => t.Reference == once.Value.Reference).AutoRenew);
        Assert.Equal(2, gateway.Sessions);
    }

    [Fact]
    public async Task It_is_refused_on_the_phone_in_the_other_price_sets_switched_off_and_through_another_provider()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var standard = await Account(h, "GB");
        var regional = await Account(h, "KE");
        var naira = await Account(h, "NG");

        var cases = new (User User, string Plan, string? Client, FakeGateway Gateway, FakeBachs Bachs)[]
        {
            (standard, "pro_monthly_usd", null, new FakeGateway(), new FakeBachs()),           // the phone (Google Play's rules)
            (standard, "pro_monthly_usd", "app", new FakeGateway(), new FakeBachs()),
            (regional, "pro_monthly_usd_regional", "web", new FakeGateway(), new FakeBachs()), // one-off only
            (naira, "pro_monthly_ngn", "web", new FakeGateway(), new FakeBachs()),
            (standard, "one_song_usd", "web", new FakeGateway(), new FakeBachs()),
            (standard, "pro_monthly_usd", "web", new FakeGateway(), new FakeBachs { Switch = false }),
            (standard, "pro_monthly_usd", "web", new FakeGateway(PaymentProvider.Flutterwave), new FakeBachs()),
        };

        foreach (var (user, plan, client, gateway, bachs) in cases)
        {
            var result = await Checkout(h, user, plan, gateway, bachs, autoRenew: true, client: client);
            Assert.True(result.IsFailure, $"{plan} {client}");
            Assert.Equal("BILLING_AUTO_RENEW_NOT_AVAILABLE", result.Error.Code);
            Assert.Equal(0, gateway.Sessions);
        }
        Assert.Empty(h.Db.PaymentTransactions);
    }

    [Fact]
    public async Task A_second_renewing_pro_is_refused_but_a_renewing_choir_beside_it_is_not()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();
        await BuyRenewing(h, user, "pro_monthly_usd", bachs);

        var again = await Checkout(h, user, "pro_yearly_usd", new FakeGateway(), bachs, autoRenew: true);
        Assert.Equal("BILLING_ALREADY_RENEWS", again.Error.Code);

        // Adding time by hand stays open to them, as does a choir that renews by itself.
        Assert.True((await Checkout(h, user, "pro_yearly_usd", new FakeGateway(), bachs, autoRenew: false)).IsSuccess);
        Assert.True((await Checkout(h, user, "choir_monthly_usd", new FakeGateway(), bachs, autoRenew: true)).IsSuccess);
    }

    // ---------------------------------------------------------------- the first payment

    [Fact]
    public async Task The_first_payment_gives_pro_and_ties_the_subscription_to_the_account()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();

        await BuyRenewing(h, user, "pro_monthly_usd", bachs);

        var row = Assert.Single(h.Db.BachsSubscriptions);
        Assert.Equal((user.Id, SubId, BachsSubscription.StatusActive), (row.UserId, row.SubscriptionId, row.Status));
        Assert.True(row.Renews);
        Assert.True(Assert.Single(h.Db.Subscriptions).IsActiveAt(Now));
    }

    [Fact]
    public async Task A_one_off_payment_never_ties_a_subscription_even_if_one_is_named()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();
        var gateway = new FakeGateway();
        var checkout = await Checkout(h, user, "pro_monthly_usd", gateway, bachs, autoRenew: false);

        await Fulfil(h, h.Db.PaymentTransactions.Single(t => t.Reference == checkout.Value.Reference), gateway, bachs, SubId);

        Assert.Empty(h.Db.BachsSubscriptions);
    }

    // ---------------------------------------------------------------- renewals

    [Fact]
    public async Task A_renewal_adds_one_period_once_however_often_it_is_told()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();
        await BuyRenewing(h, user, "pro_monthly_usd", bachs);
        var endBefore = h.Db.Subscriptions.AsNoTracking().Single().CurrentPeriodEndUtc;
        bachs.Next(Now.AddMonths(1), Now.AddMonths(2));

        // A fee passed to the payer makes the invoice more than the price; it is recorded at the price.
        Assert.True((await Event(h, bachs, "invoice.paid", Invoice("inv_2", Now.AddMonths(1), "10.49"), "evt_r1")).IsSuccess);
        Assert.True((await Event(h, bachs, "invoice.paid", Invoice("inv_2", Now.AddMonths(1), "10.49"), "evt_r2")).IsSuccess);

        var renewal = Assert.Single(h.Db.PaymentTransactions.AsNoTracking(), t => t.Reference == "inv_2");
        Assert.Equal((PaymentProvider.Bachs, 999L, "USD", PaymentStatus.Completed),
            (renewal.Provider, renewal.AmountMinor, renewal.Currency, renewal.Status));
        var endAfter = h.Db.Subscriptions.AsNoTracking().Single().CurrentPeriodEndUtc;
        Assert.InRange((endAfter - endBefore).TotalDays, 28, 31);
        Assert.Equal(2, h.Email.Receipts.Count); // the checkout's and the renewal's, not a third
        Assert.All(h.Db.WebhookEvents.AsNoTracking(), e => Assert.Equal(WebhookStatus.Processed, e.Status));
    }

    [Fact]
    public async Task The_first_cycles_invoice_is_the_checkouts_own_payment_and_is_not_counted_again()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();
        await BuyRenewing(h, user, "pro_monthly_usd", bachs);
        var endBefore = h.Db.Subscriptions.AsNoTracking().Single().CurrentPeriodEndUtc;

        Assert.True((await Event(h, bachs, "invoice.paid", Invoice("inv_1", Now.AddMinutes(-1), "9.99"), "evt_i1")).IsSuccess);

        Assert.DoesNotContain(h.Db.PaymentTransactions, t => t.Reference == "inv_1");
        Assert.Equal(endBefore, h.Db.Subscriptions.AsNoTracking().Single().CurrentPeriodEndUtc);
    }

    [Theory]
    [InlineData("9.00", "USD")] // less than the price
    [InlineData("9.99", "EUR")] // another currency
    public async Task A_renewal_that_does_not_cover_the_price_is_never_recorded(string paid, string currency)
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();
        await BuyRenewing(h, user, "pro_monthly_usd", bachs);
        var endBefore = h.Db.Subscriptions.AsNoTracking().Single().CurrentPeriodEndUtc;

        var result = await Event(h, bachs, "invoice.paid", Invoice("inv_2", Now.AddMonths(1), paid, currency), "evt_bad");

        Assert.Equal("BILLING_VERIFICATION_MISMATCH", result.Error.Code);
        Assert.DoesNotContain(h.Db.PaymentTransactions.AsNoTracking(), t => t.Reference == "inv_2");
        Assert.Equal(endBefore, h.Db.Subscriptions.AsNoTracking().Single().CurrentPeriodEndUtc);
    }

    [Fact]
    public async Task A_paid_invoice_for_a_subscription_not_tied_yet_waits_and_a_notice_about_it_is_let_go()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var bachs = new FakeBachs();
        bachs.Set(new BachsSubscriptionRead(
            "sub_stranger", "active", false, Now, Now.AddMonths(1), Now.AddMonths(1), null, Now.AddMonths(-1), null, 999, "USD", null));

        var invoice = await Event(h, bachs, "invoice.paid", Invoice("inv_x", Now, "9.99", sub: "sub_stranger"), "evt_x1");
        var notice = await Event(h, bachs, "customer.subscription.updated", SubscriptionEvent("sub_stranger"), "evt_x2");

        Assert.Equal(ErrorType.Network, invoice.Error.Type); // retried until its checkout links it
        Assert.True(notice.IsSuccess);
        Assert.Empty(h.Db.BachsSubscriptions);
        Assert.DoesNotContain(h.Db.PaymentTransactions, t => t.Reference == "inv_x");
    }

    [Fact]
    public async Task A_subscription_its_charge_did_not_name_is_tied_through_our_reference_in_its_metadata()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();
        var reference = await BuyRenewing(h, user, "pro_monthly_usd", bachs, namedOnCharge: null);
        Assert.Empty(h.Db.BachsSubscriptions);
        bachs.Set(bachs.Read(SubId) with { CheckoutReference = reference });

        Assert.True((await Event(h, bachs, "customer.subscription.created", SubscriptionEvent(SubId), "evt_c")).IsSuccess);

        var row = Assert.Single(h.Db.BachsSubscriptions);
        Assert.Equal((user.Id, reference), (row.UserId, row.CheckoutReference));
    }

    // ---------------------------------------------------------------- what Bachs says, and the account page

    [Fact]
    public async Task The_account_page_says_when_it_renews_and_when_a_renewal_is_being_retried()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();
        await BuyRenewing(h, user, "pro_monthly_usd", bachs);
        await Event(h, bachs, "customer.subscription.created", SubscriptionEvent(SubId), "evt_c");

        var shown = await Shown(h, user);
        Assert.Equal(("web", true, (string?)null, Now.AddMonths(1)), (shown.BilledThrough, shown.AutoRenews, shown.PaymentIssue, shown.RenewsOnUtc));

        bachs.Set(bachs.Read(SubId) with { Status = "past_due" });
        await Event(h, bachs, "invoice.payment_failed", Invoice("inv_2", Now.AddMonths(1), "0", status: "open"), "evt_f");
        shown = await Shown(h, user);
        Assert.Equal((true, "retrying"), (shown.AutoRenews, shown.PaymentIssue));

        // Out of order: a stale "updated" read back from Bachs as it is now, not as the payload says.
        bachs.Set(bachs.Read(SubId) with { Status = "active", CancelAtPeriodEnd = true, NextBilledAtUtc = null });
        await Event(h, bachs, "customer.subscription.updated", SubscriptionEvent(SubId), "evt_u");
        shown = await Shown(h, user);
        Assert.Equal(("web", false, (string?)null, (DateTime?)null), (shown.BilledThrough, shown.AutoRenews, shown.PaymentIssue, shown.RenewsOnUtc));
    }

    [Fact]
    public async Task No_expiry_notice_goes_to_pro_that_renews_by_itself()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();
        await BuyRenewing(h, user, "pro_monthly_usd", bachs);
        h.Clock.UtcNow = h.Db.Subscriptions.AsNoTracking().Single().CurrentPeriodEndUtc.AddDays(-2);
        var sent = h.Email.Sent.Count;

        var result = await new NotifySubscriptionExpiringCommandHandler(h.Db, h.Clock, h.Email, h.Push)
            .Handle(new NotifySubscriptionExpiringCommand(h.Db.Subscriptions.Single().Id), default);

        Assert.True(result.IsSuccess);
        Assert.Equal(sent, h.Email.Sent.Count);
    }

    // ---------------------------------------------------------------- stopping it

    [Fact]
    public async Task A_monthly_renewal_is_emailed_three_days_before_the_charge_once_with_the_amount()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();
        await BuyRenewing(h, user, "pro_monthly_usd", bachs);
        Assert.True((await Event(h, bachs, "customer.subscription.created", SubscriptionEvent(SubId), "evt_created")).IsSuccess);
        var row = h.Db.BachsSubscriptions.Single();
        var chargeAt = row.NextBilledAtUtc!.Value;

        h.Clock.UtcNow = chargeAt.AddDays(-4);
        Assert.True((await NotifyRenewal(h, row.Id)).IsSuccess);
        Assert.Empty(h.Email.Expiring);

        h.Clock.UtcNow = chargeAt.AddDays(-3).AddHours(1);
        Assert.True((await NotifyRenewal(h, row.Id)).IsSuccess);
        Assert.True((await NotifyRenewal(h, row.Id)).IsSuccess);

        var notice = Assert.Single(h.Email.Expiring);
        Assert.True(notice.WillRenew);
        Assert.Equal((chargeAt, 3, "$9.99"), (notice.ExpiresAtUtc, notice.DaysLeft, notice.Amount));
        Assert.Contains(h.Email.Sent, s => s.Kind == "subscription-expiring" && s.To.Email == user.Email);
    }

    [Fact]
    public async Task A_yearly_renewal_is_emailed_a_week_before_and_each_new_charge_date_again()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();
        await BuyRenewing(h, user, "choir_yearly_usd", bachs);
        var row = await h.Db.BachsSubscriptions.SingleAsync();
        var chargeAt = Now.AddYears(1);
        row.Record("active", false, chargeAt, chargeAt, null, null, Now);
        await h.Db.SaveChangesAsync();

        h.Clock.UtcNow = chargeAt.AddDays(-6.5);
        await NotifyRenewal(h, row.Id);
        Assert.Equal("$199.00", Assert.Single(h.Email.Expiring).Amount);

        // The next cycle has its own charge date, and its own notice.
        var nextCharge = chargeAt.AddYears(1);
        h.Db.ChangeTracker.Clear();
        row = await h.Db.BachsSubscriptions.SingleAsync();
        row.Record("active", false, nextCharge, nextCharge, null, null, chargeAt);
        await h.Db.SaveChangesAsync();
        h.Clock.UtcNow = nextCharge.AddDays(-2);
        await NotifyRenewal(h, row.Id);
        Assert.Equal(2, h.Email.Expiring.Count);
    }

    [Fact]
    public async Task No_renewal_email_once_auto_renew_is_stopped()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();
        await BuyRenewing(h, user, "pro_monthly_usd", bachs);
        Assert.True((await Event(h, bachs, "customer.subscription.created", SubscriptionEvent(SubId), "evt_created")).IsSuccess);
        var row = h.Db.BachsSubscriptions.Single();
        var chargeAt = row.NextBilledAtUtc!.Value;
        Assert.True((await Stop(h, user, bachs)).IsSuccess);

        h.Clock.UtcNow = chargeAt.AddDays(-1);
        Assert.True((await NotifyRenewal(h, row.Id)).IsSuccess);
        Assert.Empty(h.Email.Expiring);
    }

    [Fact]
    public async Task Stop_auto_renew_asks_bachs_to_stop_at_the_cycles_end_and_keeps_the_time_paid_for()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();
        await BuyRenewing(h, user, "pro_monthly_usd", bachs);
        var end = h.Db.Subscriptions.AsNoTracking().Single().CurrentPeriodEndUtc;

        var result = await Stop(h, user, bachs);

        Assert.True(result.IsSuccess);
        Assert.Equal([SubId], bachs.Cancelled);
        Assert.False(h.Db.BachsSubscriptions.AsNoTracking().Single().Renews);
        var sub = h.Db.Subscriptions.AsNoTracking().Single();
        Assert.Equal((SubscriptionStatus.Canceled, end), (sub.Status, sub.CurrentPeriodEndUtc));
        Assert.True(sub.IsActiveAt(Now));
        Assert.Equal("BILLING_NOTHING_RENEWS", (await Stop(h, user, bachs)).Error.Code);
    }

    [Fact]
    public async Task When_bachs_cannot_be_reached_nothing_is_recorded_as_stopped()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();
        await BuyRenewing(h, user, "pro_monthly_usd", bachs);
        bachs.Down = true;

        Assert.Equal("BILLING_STOP_AUTO_RENEW_FAILED", (await Stop(h, user, bachs)).Error.Code);
        Assert.Equal("BILLING_STOP_AUTO_RENEW_FAILED", (await Cancel(h, user, bachs)).Error.Code);

        Assert.True(h.Db.BachsSubscriptions.AsNoTracking().Single().Renews);
        Assert.Equal(SubscriptionStatus.Active, h.Db.Subscriptions.AsNoTracking().Single().Status);
    }

    [Fact]
    public async Task Cancelling_pro_stops_the_renewal_too()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();
        await BuyRenewing(h, user, "pro_monthly_usd", bachs);

        Assert.True((await Cancel(h, user, bachs)).IsSuccess);

        Assert.Equal([SubId], bachs.Cancelled);
        Assert.False(h.Db.BachsSubscriptions.AsNoTracking().Single().Renews);
        Assert.Equal(SubscriptionStatus.Canceled, h.Db.Subscriptions.AsNoTracking().Single().Status);
    }

    [Fact]
    public async Task Closing_the_account_stops_every_renewal()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();
        await BuyRenewing(h, user, "pro_monthly_usd", bachs);

        var closed = await new DeleteMyAccountCommandHandler(
                h.Db, h.Hasher, new StubGoogleTokenValidator(), new StubCurrentUser(user.Id), h.Clock, bachs)
            .Handle(new DeleteMyAccountCommand(Password, null), default);

        Assert.True(closed.IsSuccess);
        Assert.Equal([SubId], bachs.Cancelled);
        Assert.False(h.Db.BachsSubscriptions.AsNoTracking().Single().Renews);
    }

    [Fact]
    public async Task A_renewal_of_a_closed_account_bachs_could_not_stop_is_stopped_when_it_next_speaks()
    {
        using var h = new TestHarness(Now);
        await SeedPlans(h);
        var user = await Account(h, "GB");
        var bachs = new FakeBachs();
        await BuyRenewing(h, user, "pro_monthly_usd", bachs);
        bachs.Down = true;
        await new DeleteMyAccountCommandHandler(
                h.Db, h.Hasher, new StubGoogleTokenValidator(), new StubCurrentUser(user.Id), h.Clock, bachs)
            .Handle(new DeleteMyAccountCommand(Password, null), default);
        Assert.True(h.Db.BachsSubscriptions.AsNoTracking().Single().Renews);
        bachs.Down = false;

        Assert.True((await Event(h, bachs, "customer.subscription.updated", SubscriptionEvent(SubId), "evt_late")).IsSuccess);

        Assert.Equal([SubId], bachs.Cancelled);
        Assert.False(h.Db.BachsSubscriptions.AsNoTracking().Single().Renews);
    }

    // ---------------------------------------------------------------- reading Bachs

    [Fact]
    public void A_subscription_is_read_at_the_top_level_or_inside_data()
    {
        const string body = """
            {"id":"sub_9","status":"Past_Due","cancel_at_period_end":true,"current_period_start":"2026-12-05T12:00:00Z",
             "current_period_end":"2027-01-05T12:00:00Z","next_billed_at":"2027-01-05T12:00:00Z","created_at":"2026-12-05T11:59:00Z",
             "customer":{"customer_id":"cust_1"},"amount":"9.99","currency":"usd","metadata":{"reference":"NF_abc","plan_code":"pro_monthly_usd"}}
            """;

        foreach (var raw in new[] { body, $$"""{"data":{{body}}}""" })
        {
            var read = BachsSubscriptionsClient.Read(raw)!;
            Assert.Equal(("sub_9", "past_due", true, "cust_1", 999L, "USD", "NF_abc"),
                (read.Id, read.Status, read.CancelAtPeriodEnd, read.CustomerId, read.AmountMinor, read.Currency, read.CheckoutReference));
            Assert.Equal(new DateTime(2027, 1, 5, 12, 0, 0, DateTimeKind.Utc), read.CurrentPeriodEndUtc);
        }
        Assert.Null(BachsSubscriptionsClient.Read("""{"status":"active"}"""));
        Assert.Null(BachsSubscriptionsClient.Read("not json"));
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
        var user = User.Create("Ada Singer", $"{Guid.NewGuid():N}@example.com", h.Hasher.Hash(Password), Now.AddDays(-60));
        user.RecordCountry(country);
        h.MarkEmailVerified(user);
        h.Db.Users.Add(user);
        await h.Db.SaveChangesAsync();
        return user;
    }

    private static async Task<IReadOnlyList<PlanDto>> Plans(TestHarness h, User user, GetPlansQuery query, IBachsSubscriptions? bachs)
        => (await new GetPlansQueryHandler(h.Db, new StubCurrentUser(user.Id), h.Clock, bachs).Handle(query, default)).Value;

    private static Task<Result<CheckoutSessionDto>> Checkout(
        TestHarness h, User user, string planCode, FakeGateway gateway, IBachsSubscriptions bachs, bool autoRenew,
        string? client = "web")
        => new InitiateCheckoutCommandHandler(
                h.Db, new StubCurrentUser(user.Id), gateway, h.Clock, new BillingSettings(), h.Email, bachs: bachs)
            .Handle(new InitiateCheckoutCommand(h.Db.Plans.Single(p => p.Code == planCode).Id, client, AutoRenew: autoRenew), default);

    /// <summary>
    /// A renewing checkout opened and paid. Bachs names the subscription on the charge (or not), and from then on reports it
    /// active, a cycle a month long that started a minute ago. Returns the checkout's reference.
    /// </summary>
    private static async Task<string> BuyRenewing(
        TestHarness h, User user, string planCode, FakeBachs bachs, string? namedOnCharge = SubId)
    {
        var gateway = new FakeGateway();
        var checkout = await Checkout(h, user, planCode, gateway, bachs, autoRenew: true);
        Assert.True(checkout.IsSuccess, checkout.IsFailure ? checkout.Error.Code : null);
        bachs.Set(new BachsSubscriptionRead(
            SubId, "active", false, Now.AddMinutes(-1), Now.AddMonths(1), Now.AddMonths(1), null, Now.AddMinutes(-1), "cust_1",
            h.Db.Plans.Single(p => p.Code == planCode).AmountMinor, "USD", null));
        await Fulfil(h, h.Db.PaymentTransactions.Single(t => t.Reference == checkout.Value.Reference), gateway, bachs, namedOnCharge);
        return checkout.Value.Reference;
    }

    private static async Task Fulfil(TestHarness h, PaymentTransaction tx, FakeGateway gateway, FakeBachs bachs, string? subscriptionId)
    {
        gateway.Answer = new GatewayVerification(
            Succeeded: true, AmountMinor: tx.AmountMinor, Currency: tx.Currency, ProviderReference: $"chk_{tx.Reference}",
            ProviderSubscriptionRef: subscriptionId, Raw: "{}", Terminal: true);
        var e = WebhookEvent.Receive(PaymentProvider.Bachs, $"evt_{tx.Reference}", "checkout.completed", tx.Reference, "{}", h.Clock.UtcNow);
        h.Db.WebhookEvents.Add(e);
        await h.Db.SaveChangesAsync();
        var result = await new ProcessWebhookEventCommandHandler(h.Db, gateway, h.Clock, h.Email, bachs)
            .Handle(new ProcessWebhookEventCommand(e.Id), default);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
    }

    private static async Task<Result> Event(TestHarness h, FakeBachs bachs, string type, string data, string eventId)
    {
        var e = WebhookEvent.Receive(PaymentProvider.Bachs, eventId, type, null, $$"""{"id":"{{eventId}}","type":"{{type}}","data":{{data}}}""", h.Clock.UtcNow);
        h.Db.WebhookEvents.Add(e);
        await h.Db.SaveChangesAsync();
        return await new ProcessWebhookEventCommandHandler(h.Db, new FakeGateway(), h.Clock, h.Email, bachs)
            .Handle(new ProcessWebhookEventCommand(e.Id), default);
    }

    private static string Invoice(
        string id, DateTime periodStart, string paid, string currency = "USD", string status = "paid", string sub = SubId)
        => $$$"""{"invoice_id":"{{{id}}}","status":"{{{status}}}","currency":"{{{currency}}}","amount_paid":"{{{paid}}}","period_start":"{{{periodStart:O}}}","subscription":{"subscription_id":"{{{sub}}}"}}""";

    private static string SubscriptionEvent(string sub) => $$"""{"subscription_id":"{{sub}}","status":"active"}""";

    private static async Task<SubscriptionDto> Shown(TestHarness h, User user)
        => (await new GetMySubscriptionQueryHandler(h.Db, new StubCurrentUser(user.Id), h.Clock, h.Device)
            .Handle(new GetMySubscriptionQuery(), default)).Value;

    private static Task<Result> NotifyRenewal(TestHarness h, Guid rowId)
        => new NotifyAutoRenewalCommandHandler(h.Db, h.Clock, h.Email).Handle(new NotifyAutoRenewalCommand(rowId), default);

    private static Task<Result> Stop(TestHarness h, User user, FakeBachs bachs)
        => new StopAutoRenewCommandHandler(h.Db, new StubCurrentUser(user.Id), h.Clock, bachs).Handle(new StopAutoRenewCommand(), default);

    private static Task<Result> Cancel(TestHarness h, User user, FakeBachs bachs)
        => new CancelSubscriptionCommandHandler(h.Db, new StubCurrentUser(user.Id), h.Clock, bachs).Handle(new CancelSubscriptionCommand(), default);

    /// <summary>Bachs' subscriptions as a test sets them; a cancel stops one at its cycle's end.</summary>
    private sealed class FakeBachs : IBachsSubscriptions
    {
        private readonly HashSet<string>? _codes;
        private readonly Dictionary<string, BachsSubscriptionRead> _subs = [];

        public FakeBachs(IEnumerable<string>? codes = null) => _codes = codes?.ToHashSet();

        /// <summary><c>Bachs__AutoRenew</c>.</summary>
        public bool Switch { get; init; } = true;

        /// <summary>Every call answers as if Bachs were unreachable.</summary>
        public bool Down { get; set; }

        public List<string> Cancelled { get; } = [];

        public void Set(BachsSubscriptionRead sub) => _subs[sub.Id] = sub;
        public BachsSubscriptionRead Read(string id) => _subs[id];

        /// <summary>The next cycle has started.</summary>
        public void Next(DateTime start, DateTime end)
            => _subs[SubId] = _subs[SubId] with { CurrentPeriodStartUtc = start, CurrentPeriodEndUtc = end, NextBilledAtUtc = end };

        public bool Renews(string planCode)
            => Switch && (_codes?.Contains(planCode)
                          ?? planCode is "pro_monthly_usd" or "pro_yearly_usd" or "choir_monthly_usd" or "choir_yearly_usd");

        public Task<Result<BachsSubscriptionRead>> GetAsync(string subscriptionId, CancellationToken ct)
            => Task.FromResult(Down || !_subs.TryGetValue(subscriptionId, out var sub)
                ? Result.Failure<BachsSubscriptionRead>(Error.Network("Bachs.Subscription", "unreachable"))
                : Result.Success(sub));

        public Task<Result<BachsSubscriptionRead>> CancelAtPeriodEndAsync(string subscriptionId, CancellationToken ct)
        {
            if (Down || !_subs.TryGetValue(subscriptionId, out var sub))
                return Task.FromResult(Result.Failure<BachsSubscriptionRead>(Error.Network("Bachs.SubscriptionCancel", "unreachable")));
            Cancelled.Add(subscriptionId);
            _subs[subscriptionId] = sub with { CancelAtPeriodEnd = true, NextBilledAtUtc = null };
            return Task.FromResult(Result.Success(_subs[subscriptionId]));
        }
    }

    /// <summary>A checkout provider (Bachs unless told otherwise) that opens every session and answers as set.</summary>
    private sealed class FakeGateway : IPaymentGatewayFactory, IPaymentGateway
    {
        public FakeGateway(PaymentProvider provider = PaymentProvider.Bachs) => Provider = provider;

        public GatewayVerification? Answer { get; set; }
        public int Sessions { get; private set; }
        public GatewayInitiationRequest? LastRequest { get; private set; }

        public PaymentProvider Provider { get; }
        public IReadOnlyCollection<string> SupportedCurrencies { get; } = ["USD", "NGN"];
        public IPaymentGateway Resolve(PaymentProvider provider) => this;
        public Result<IPaymentGateway> SelectForCurrency(string currency) => Result.Success<IPaymentGateway>(this);

        public Task<Result<GatewayInitiation>> InitiateAsync(GatewayInitiationRequest request, CancellationToken ct)
        {
            LastRequest = request;
            var n = ++Sessions;
            return Task.FromResult(Result.Success(new GatewayInitiation($"https://checkout.bachs.io/s{n}", $"chk_{n}", "{}")));
        }

        public Task<Result<GatewayVerification>> VerifyAsync(GatewayVerificationRequest request, CancellationToken ct)
            => Task.FromResult(Answer is null
                ? Result.Failure<GatewayVerification>(Error.Network("Test.Unasked", "Not asked in this test."))
                : Result.Success(Answer));
    }
}
