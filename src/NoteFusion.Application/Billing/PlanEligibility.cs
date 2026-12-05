namespace NoteFusion.Application.Billing;

/// <summary>
/// Which pricing tier a user may buy, given where their account was first seen. Two tiers: Nigerian accounts buy
/// in naira; everyone else buys the standard dollar set. One rule in one place because it has two callers that must
/// never disagree — the paywall list and the checkout handler — and a plan hidden from the list but purchasable by
/// id is not enforcement, it is decoration.
/// </summary>
/// <remarks>
/// Currency is what routes a charge to a provider: naira reaches Paystack, dollars reach Bachs (see
/// <c>PaymentGatewayFactory.SelectForCurrency</c>). A third set, the regional dollar prices for the rest of Africa
/// and South and Southeast Asia, was sold until 5 December 2026, when international prices were made one; its plans
/// (codes carrying <see cref="RegionalCodeMarker"/>) are retired, so no country is offered them, but they still
/// name the tier of the payments made on them.
/// </remarks>
public static class PlanEligibility
{
    private const string NairaCountry = "NG";
    private const string NairaCurrency = "NGN";

    /// <summary>The part of a plan code that marks it as one of the retired regional dollar plans.</summary>
    public const string RegionalCodeMarker = "_regional";

    /// <summary>The price tiers. An account is offered naira or the standard dollar set; the regional set is retired and offered to no one.</summary>
    public enum Tier
    {
        Naira,
        StandardDollar,
        RegionalDollar
    }

    /// <summary>The tier a plan belongs to, from its currency and code.</summary>
    public static Tier TierOf(string code, string currency)
    {
        if (string.Equals(currency, NairaCurrency, StringComparison.OrdinalIgnoreCase))
            return Tier.Naira;

        return code.Contains(RegionalCodeMarker, StringComparison.OrdinalIgnoreCase)
            ? Tier.RegionalDollar
            : Tier.StandardDollar;
    }

    /// <summary>
    /// True when a plan (its <paramref name="code"/> and <paramref name="currency"/>) may be sold to an account
    /// whose country is <paramref name="country"/> (ISO 3166-1 alpha-2, or null when unknown).
    /// </summary>
    public static bool IsOffered(string code, string currency, string? country)
    {
        var tier = TierOf(code, currency);

        // Unknown country is offered the standard dollar set only. A failed or missing country lookup is no
        // evidence of a Nigerian account, so the naira tier is not open to it; otherwise blanking the country would
        // be the cheapest way to buy.
        if (string.IsNullOrWhiteSpace(country))
            return tier == Tier.StandardDollar;

        // Exactly one tier per known country, in every direction: a Nigerian account is not offered dollars and
        // an international one is not offered naira. Barring only one direction would leave the cheaper tier open
        // to whoever thought to ask for it by id. The regional tier is no country's, so it is never offered.
        return tier == TierFor(country);
    }

    /// <summary>The one tier an account in a known <paramref name="country"/> buys from.</summary>
    public static Tier TierFor(string country)
    {
        if (string.Equals(country.Trim(), NairaCountry, StringComparison.OrdinalIgnoreCase))
            return Tier.Naira;

        return Tier.StandardDollar;
    }
}
