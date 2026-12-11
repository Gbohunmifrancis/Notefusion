using Microsoft.Extensions.Configuration;
using NoteFusion.Application.Billing;
using NoteFusion.Application.Common;

namespace NoteFusion.Infrastructure.Billing;

/// <summary>
/// A country named in <c>Pricing__LocalCurrencyCountries</c> sees only its own currency's plans, so naming one whose
/// currency nothing can collect would leave its people with no way to pay. This keeps, of the named countries, only those
/// whose currency a live provider lists: Paystack (<c>Paystack__SupportedCurrencies</c>, with its key) first, as the
/// checkout's own routing prefers it for these currencies, or Flutterwave once it is live (key, base URL and webhook
/// hash). The rest are dropped, and those countries keep the standard dollar set.
/// </summary>
public static class LocalCurrencyRouting
{
    /// <summary>The named countries left out because nothing can collect their currency, logged at startup.</summary>
    public sealed record Dropped(IReadOnlyList<string> Countries);

    public static PricingSettings Collectable(PricingSettings pricing, IConfiguration configuration, out IReadOnlyList<string> dropped)
    {
        var paystack = configuration.GetSection("Paystack").Get<PaymentProviderOptions>() ?? new PaymentProviderOptions();
        var flutterwave = configuration.GetSection("Flutterwave").Get<PaymentProviderOptions>() ?? new PaymentProviderOptions();

        bool Live(string currency)
            => paystack.IsConfigured && paystack.Currencies.Contains(currency)
               || flutterwave.IsConfigured && !string.IsNullOrWhiteSpace(flutterwave.WebhookSecret)
                                           && flutterwave.Currencies.Contains(currency);

        var kept = new List<string>();
        var lost = new List<string>();
        foreach (var country in pricing.LocalCurrencyCountryList.OrderBy(c => c, StringComparer.Ordinal))
            (PlanEligibility.LocalCurrencies.TryGetValue(country, out var currency) && Live(currency) ? kept : lost).Add(country);

        dropped = lost;
        pricing.LocalCurrencyCountries = string.Join(",", kept);
        return pricing;
    }
}
