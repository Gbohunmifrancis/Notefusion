using NoteFusion.Application.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Common.Settings;
using NoteFusion.Core.Entities.Billing;
using NoteFusion.Core.Enums;
using NoteFusion.Infrastructure.Persistence;

namespace NoteFusion.Infrastructure.Billing;

/// <summary>
/// Seeds the fixed plans (Pro, the one-song purchase and the Notes pack) at startup. Plans are product-defined (not user- or config-created), so
/// they live in code with deterministic ids derived from their code — re-running never duplicates a
/// plan, and an existing plan is left untouched (price changes ship as new plan codes, so historical
/// charges stay traceable to the price the user actually agreed to).
/// </summary>
public sealed class BillingSeeder : IHostedService
{
    // The billing model (docs/geo-billing-plan.md): a Nigerian account subscribes in naira through
    // Paystack; everyone else subscribes in dollars through Bachs. The international tier is priced
    // higher on purpose — choirs abroad are the target market and the naira tier is priced to local
    // purchasing power. Amounts are minor units — cents for USD, kobo for NGN. Yearly is priced at eight
    // months to reward the annual commitment. Lifetime is no longer sold.
    //
    // Currency is what routes a charge: PaymentGatewayFactory.SelectForCurrency sends NGN to the provider
    // that lists it (Paystack__SupportedCurrencies=NGN) and USD to Bachs (Bachs__SupportedCurrencies=USD,
    // Billing__DefaultProvider=Bachs). A Bachs subscription is a catalog product, so each USD code here
    // needs Bachs__ProductMap__<code> (a bare pro_monthly / pro_yearly mapping is honoured too). What
    // this table cannot check — that the Bachs account can bill USD cards on a schedule — is the one
    // thing to confirm in the Bachs dashboard before the dollar tier goes on sale.
    //
    // Two tiers (PlanEligibility): naira for Nigeria and the standard dollar set for everyone else. International
    // prices were made one on 5 December 2026: the regional dollar set (codes carrying "_regional", for the rest of
    // Africa and South and Southeast Asia) is retired below.
    //
    // One song (BillingInterval.Single) is one more transcription for a free account, bought once with no
    // membership: PaymentFulfillment records it as a ledger credit the free-tier gate counts.
    //
    // A Notes pack (BillingInterval.NotesPack) is 100 more Notes credits for a Pro member, bought once on the website
    // with no membership: PaymentFulfillment records it as the ledger credit AssistantCredits counts. Priced at about
    // 3 cents a credit or more in each set (the owner's decision of 12 November 2026).
    //
    // The Christmas carol pack (BillingInterval.CarolPack) is every carol's four parts as rehearsal tracks for an account that
    // is not Pro, bought once on the website with no membership: PaymentFulfillment records it as the ledger credit that is
    // the access (Carols.CarolAccess). Pro and choir seats have it already. ₦5,000 / $4.99: one Nigerian
    // seller's parts for a single song were $4.99 in November 2026, and this is twenty carols.
    //
    // The choir plans (Seats set) are bought by a choir director: the payment opens or extends the director's
    // Choir, whose members — up to Seats singers besides the director — are Pro while it runs and share one
    // monthly song pool (SongCredits.ChoirMonthlyPool). Same two tiers.
    private static readonly (string Code, string Name, long AmountMinor, string Currency, BillingInterval Interval, int? Seats, int Songs)[] Plans =
    [
        ("pro_monthly_ngn",          "NoteFusion Pro (Monthly)", 750_000,   "NGN", BillingInterval.Monthly, null, 1),
        ("pro_yearly_ngn_v2",        "NoteFusion Pro (Yearly)",  6_000_000, "NGN", BillingInterval.Yearly, null, 1),
        ("pro_monthly_usd",          "NoteFusion Pro (Monthly)", 999,       "USD", BillingInterval.Monthly, null, 1),
        ("pro_yearly_usd",           "NoteFusion Pro (Yearly)",  7_900,     "USD", BillingInterval.Yearly, null, 1),
        ("one_song_usd",             "One song",                 199,       "USD", BillingInterval.Single, null, 1),
        ("notes_100_ngn",            "100 Notes credits",        450_000,   "NGN", BillingInterval.NotesPack, null, 1),
        ("notes_100_usd",            "100 Notes credits",        499,       "USD", BillingInterval.NotesPack, null, 1),
        ("carols_2026_ngn",          "Christmas carol pack",     500_000,   "NGN", BillingInterval.CarolPack, null, 1),
        ("carols_2026_usd",          "Christmas carol pack",     499,       "USD", BillingInterval.CarolPack, null, 1),
        ("choir_monthly_ngn",          "NoteFusion Choir (Monthly)", 2_500_000,  "NGN", BillingInterval.Monthly, ChoirSeats, 1),
        ("choir_yearly_ngn",           "NoteFusion Choir (Yearly)",  25_000_000, "NGN", BillingInterval.Yearly,  ChoirSeats, 1),
        ("choir_monthly_usd",          "NoteFusion Choir (Monthly)", 1_999,      "USD", BillingInterval.Monthly, ChoirSeats, 1),
        ("choir_yearly_usd",           "NoteFusion Choir (Yearly)",  19_900,     "USD", BillingInterval.Yearly,  ChoirSeats, 1),

    ];

    // Local currencies (PlanEligibility.LocalCurrencies): Ghana, Kenya and South Africa pay in their own money, by mobile
    // money or a local card through Paystack (or Flutterwave). A currency's set is on sale only while Pricing__LocalCurrencyCountries
    // names its country (off by default), and off sale again when it no longer does, so readiness never asks a provider
    // for a currency nobody is offered. Priced about the dollar set in round local figures (December 2026), not lower: the
    // analytics showed the same 1.4% paying at naira and dollar prices, and the dollar checkouts there were closed on the
    // card page.
    private static readonly (string Code, string Name, long AmountMinor, string Currency, BillingInterval Interval, int? Seats, int Songs)[] LocalPlans =
    [
        ("pro_monthly_ghs",            "NoteFusion Pro (Monthly)",   9_900,      "GHS", BillingInterval.Monthly, null, 1),
        ("pro_yearly_ghs",             "NoteFusion Pro (Yearly)",    79_900,     "GHS", BillingInterval.Yearly, null, 1),
        ("one_song_ghs",               "One song",                   2_000,      "GHS", BillingInterval.Single, null, 1),
        ("notes_100_ghs",              "100 Notes credits",          4_900,      "GHS", BillingInterval.NotesPack, null, 1),
        ("carols_2026_ghs",            "Christmas carol pack",       4_900,      "GHS", BillingInterval.CarolPack, null, 1),
        ("choir_monthly_ghs",          "NoteFusion Choir (Monthly)", 19_900,     "GHS", BillingInterval.Monthly, ChoirSeats, 1),
        ("choir_yearly_ghs",           "NoteFusion Choir (Yearly)",  199_900,    "GHS", BillingInterval.Yearly,  ChoirSeats, 1),
        ("pro_monthly_kes",            "NoteFusion Pro (Monthly)",   99_900,     "KES", BillingInterval.Monthly, null, 1),
        ("pro_yearly_kes",             "NoteFusion Pro (Yearly)",    790_000,    "KES", BillingInterval.Yearly, null, 1),
        ("one_song_kes",               "One song",                   19_900,     "KES", BillingInterval.Single, null, 1),
        ("notes_100_kes",              "100 Notes credits",          49_900,      "KES", BillingInterval.NotesPack, null, 1),
        ("carols_2026_kes",            "Christmas carol pack",       49_900,     "KES", BillingInterval.CarolPack, null, 1),
        ("choir_monthly_kes",          "NoteFusion Choir (Monthly)", 199_900,    "KES", BillingInterval.Monthly, ChoirSeats, 1),
        ("choir_yearly_kes",           "NoteFusion Choir (Yearly)",  1_990_000,  "KES", BillingInterval.Yearly,  ChoirSeats, 1),
        ("pro_monthly_zar",            "NoteFusion Pro (Monthly)",   14_900,     "ZAR", BillingInterval.Monthly, null, 1),
        ("pro_yearly_zar",             "NoteFusion Pro (Yearly)",    119_900,    "ZAR", BillingInterval.Yearly, null, 1),
        ("one_song_zar",               "One song",                   2_900,      "ZAR", BillingInterval.Single, null, 1),
        ("notes_100_zar",              "100 Notes credits",          7_900,      "ZAR", BillingInterval.NotesPack, null, 1),
        ("carols_2026_zar",            "Christmas carol pack",       7_900,      "ZAR", BillingInterval.CarolPack, null, 1),
        ("choir_monthly_zar",          "NoteFusion Choir (Monthly)", 29_900,     "ZAR", BillingInterval.Monthly, ChoirSeats, 1),
        ("choir_yearly_zar",           "NoteFusion Choir (Yearly)",  299_900,    "ZAR", BillingInterval.Yearly,  ChoirSeats, 1),
    ];

    // The song purchases that follow pay per song's switch (Pricing__PayPerSong), read once at startup like every setting:
    // off, the naira song is ₦3,000 (one_song_ngn_v2) and no pack is sold, exactly as before pay per song; on, a song credit
    // opens one take's whole sheet, the naira song is ₦1,500 (one_song_ngn_v3) and five are $7.99 / ₦6,000 (Songs 5, a
    // ledger credit of five song credits that never expire). The set the switch names is seeded and put on sale; the other
    // set's rows, when they exist, are taken off sale and kept, so a payment made on them still reads its plan.
    private static readonly (string Code, string Name, long AmountMinor, string Currency, BillingInterval Interval, int? Seats, int Songs)[] BeforePayPerSong =
    [
        ("one_song_ngn_v2",          "One song",                 300_000,   "NGN", BillingInterval.Single, null, 1),
    ];

    private static readonly (string Code, string Name, long AmountMinor, string Currency, BillingInterval Interval, int? Seats, int Songs)[] PayPerSongOnly =
    [
        ("one_song_ngn_v3",          "One song",                 150_000,   "NGN", BillingInterval.Single, null, 1),
        ("songs_5_ngn",              "5 songs",                  600_000,   "NGN", BillingInterval.Single, null, 5),
        ("songs_5_usd",              "5 songs",                  799,       "USD", BillingInterval.Single, null, 5),
    ];

    /// <summary>Singers a choir plan seats besides the director.</summary>
    private const int ChoirSeats = 25;

    // Codes that must no longer be sold, for two different reasons. The two USD subscriptions are not merely
    // superseded, they are unpayable: Bachs subscriptions are card-only, this account has no USD card rail,
    // and their checkout renders an empty payment-method list — so leaving them active would offer an
    // international buyer two tiers that cannot complete. test_ngn_monthly was only ever a probe. pro_lifetime
    // is different: it was sellable and correct, just at $79, and lifetime is now $200 — which ships as
    // pro_lifetime_v2 rather than an edit, because a price is only traceable if it never moves under an
    // existing code. Retiring is a flag flip and not a delete, because fulfilment and every receipt read the
    // plan by id long after it stops being on sale, and a $79 buyer's receipt must keep saying $79.
    //
    // pro_lifetime_v2 and pro_yearly_ngn are retired the same way: lifetime is withdrawn as a product (an
    // existing lifetime subscription keeps its far-future period end and stays Pro), and the naira yearly
    // moved from ₦75,000 to ₦60,000, which ships as pro_yearly_ngn_v2 rather than an edit.
    //
    // one_song_usd_regional was $0.99, under Bachs' minimum checkout (1 USD; 100 NGN): every one of its checkouts
    // was refused before the payment page. It moved to $1.00 as one_song_usd_regional_v2, keeping the marker.
    //
    // No region sells a song for less than $1.99: the regional one song moved from $1.00 to $1.99 as
    // one_song_usd_regional_v3, and the naira one from ₦1,500 (about $1) to ₦3,000 as one_song_ngn_v2.
    //
    // The whole regional dollar set was retired on 5 December 2026, when every country outside Nigeria was given
    // the standard dollar prices. A member on a regional plan keeps the time paid for; buying again is at the
    // standard price.
    private static readonly string[] RetiredCodes =
        ["pro_monthly", "pro_yearly", "test_ngn_monthly", "pro_lifetime", "pro_lifetime_v2", "pro_yearly_ngn",
         "one_song_usd_regional", "one_song_usd_regional_v2", "one_song_ngn",
         "pro_monthly_usd_regional", "pro_yearly_usd_regional", "one_song_usd_regional_v3", "notes_100_usd_regional",
         "carols_2026_usd_regional", "choir_monthly_usd_regional", "choir_yearly_usd_regional"];

    private readonly IServiceProvider _services;
    private readonly ILogger<BillingSeeder> _logger;

    public BillingSeeder(IServiceProvider services, ILogger<BillingSeeder> logger)
    {
        _services = services;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();

        // Runs after DatabaseSeeder has applied migrations (hosted services start in registration
        // order), so the schema is in place — same assumption the admin seeder makes.
        var pricing = scope.ServiceProvider.GetService<PricingSettings>();
        if (scope.ServiceProvider.GetService<LocalCurrencyRouting.Dropped>() is { Countries.Count: > 0 } dropped)
            _logger.LogWarning(
                "Pricing__LocalCurrencyCountries names {Countries}, but no live provider lists their currency "
                + "(Paystack__SupportedCurrencies, or a live Flutterwave): they keep the dollar plans.",
                string.Join(", ", dropped.Countries));
        var payPerSong = pricing?.PayPerSong ?? false;
        var (onSale, offSale) = payPerSong ? (PayPerSongOnly, BeforePayPerSong) : (BeforePayPerSong, PayPerSongOnly);
        var localOn = PlanEligibility.LocalCurrencies
            .Where(c => pricing?.LocalCurrencyCountryList.Contains(c.Key) ?? false)
            .Select(c => c.Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        offSale = [.. offSale, .. LocalPlans.Where(p => !localOn.Contains(p.Currency))];

        var seeded = 0;
        foreach (var (code, name, amountMinor, currency, interval, seats, songs) in Plans.Concat(onSale).Concat(LocalPlans))
        {
            var id = DeterministicId(code);
            if (await db.Plans.AnyAsync(p => p.Id == id, cancellationToken))
                continue;

            var plan = Plan.Create(id, code, name, amountMinor, currency, interval, seats, songs);
            // A local set seeded while its country is not switched on starts off sale (the query below reads saved rows).
            if (LocalPlans.Any(p => p.Code == code) && !localOn.Contains(currency))
                plan.Retire();
            db.Plans.Add(plan);
            seeded++;
        }

        // Matched on code rather than on the deterministic id, because a plan can also have been created by
        // hand against the live database — which is exactly what test_ngn_monthly was.
        var retired = await db.Plans
            .Where(p => p.IsActive && RetiredCodes.Contains(p.Code))
            .ToListAsync(cancellationToken);

        foreach (var plan in retired)
            plan.Retire();

        // The song purchases pay per song's switch does not name come off sale, and those it names go back on (a switch
        // turned off and on again).
        var offCodes = offSale.Select(p => p.Code).ToList();
        var onCodes = onSale.Concat(LocalPlans.Where(p => localOn.Contains(p.Currency))).Select(p => p.Code).ToList();
        var switched = await db.Plans
            .Where(p => (p.IsActive && offCodes.Contains(p.Code)) || (!p.IsActive && onCodes.Contains(p.Code)))
            .ToListAsync(cancellationToken);
        foreach (var plan in switched)
        {
            if (plan.IsActive)
                plan.Retire();
            else
                plan.PutOnSale();
        }

        if (seeded > 0 || retired.Count > 0 || switched.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
            _logger.LogInformation(
                "Seeded {Seeded} billing plan(s), retired {Retired}, {Switched} on or off sale with pay per song and local currencies.",
                seeded, retired.Count, switched.Count);
        }

        // Can what is on sale be paid for? Optional dependencies, because the seeder also runs in tests
        // that register no gateways; in the API they are always there.
        var gateways = scope.ServiceProvider.GetService<IPaymentGatewayFactory>();
        if (gateways is not null)
        {
            var active = await db.Plans.Where(p => p.IsActive).ToListAsync(cancellationToken);
            foreach (var problem in BillingReadiness.Check(active, gateways, scope.ServiceProvider.GetService<BachsOptions>()))
                _logger.LogError("Billing is not ready: {Problem}", problem);
        }

        var settings = scope.ServiceProvider.GetService<BillingSettings>();
        if (settings is not null && BillingReadiness.CheckCallbackUrl(settings.CheckoutCallbackUrl) is { } callbackProblem)
            _logger.LogWarning("Billing callback: {Problem}", callbackProblem);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static Guid DeterministicId(string code)
    {
        using var md5 = System.Security.Cryptography.MD5.Create();
        var hash = md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes($"plan:{code}"));
        return new Guid(hash);
    }
}
