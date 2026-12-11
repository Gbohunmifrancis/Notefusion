using Microsoft.Extensions.Configuration;
using NoteFusion.Application.Common;
using NoteFusion.Infrastructure.Billing;

namespace NoteFusion.Tests.Billing;

/// <summary>
/// A country named for local prices sees only its own currency's plans, so it is kept only while a live provider can
/// collect that currency: Paystack listing it, or Flutterwave once it is live. Otherwise it keeps the dollar plans.
/// </summary>
public class LocalCurrencyRoutingTests
{
    private static (string? Countries, IReadOnlyList<string> Dropped) Route(string countries, params (string Key, string Value)[] settings)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(s => s.Key, s => (string?)s.Value))
            .Build();
        var pricing = LocalCurrencyRouting.Collectable(new PricingSettings { LocalCurrencyCountries = countries }, config, out var dropped);
        return (pricing.LocalCurrencyCountries, dropped);
    }

    private static readonly (string, string)[] Paystack =
    [
        ("Paystack:SecretKey", "sk_test_x"), ("Paystack:BaseUrl", "https://api.paystack.co"),
    ];

    [Fact]
    public void A_country_whose_currency_paystack_lists_is_kept_and_the_rest_dropped()
    {
        var (countries, dropped) = Route("GH,KE,ZA", [.. Paystack, ("Paystack:SupportedCurrencies", "NGN,GHS")]);
        Assert.Equal("GH", countries);
        Assert.Equal(["KE", "ZA"], dropped);
    }

    [Fact]
    public void Nothing_live_for_the_currency_drops_every_country()
    {
        // Paystack with naira only, and a Flutterwave that lists the currencies but has no key: nothing can collect them.
        var (countries, dropped) = Route("GH,KE,ZA",
            [.. Paystack, ("Paystack:SupportedCurrencies", "NGN"), ("Flutterwave:SupportedCurrencies", "GHS,KES,ZAR")]);
        Assert.Equal("", countries);
        Assert.Equal(["GH", "KE", "ZA"], dropped);
    }

    [Fact]
    public void A_live_flutterwave_counts_but_only_with_its_webhook_hash()
    {
        (string, string)[] flutterwave =
        [
            ("Flutterwave:SecretKey", "FLWSECK"), ("Flutterwave:BaseUrl", "https://api.flutterwave.com"),
            ("Flutterwave:SupportedCurrencies", "KES"),
        ];
        Assert.Equal("", Route("KE", flutterwave).Countries);
        Assert.Equal("KE", Route("KE", [.. flutterwave, ("Flutterwave:WebhookSecret", "hash")]).Countries);
    }

    [Fact]
    public void An_unknown_country_is_dropped_and_none_named_changes_nothing()
    {
        Assert.Equal(["US"], Route("US", [.. Paystack, ("Paystack:SupportedCurrencies", "USD")]).Dropped);
        Assert.Empty(Route("", Paystack).Dropped);
    }
}
