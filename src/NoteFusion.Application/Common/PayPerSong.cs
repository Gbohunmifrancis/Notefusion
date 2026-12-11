using Microsoft.Extensions.Configuration;

namespace NoteFusion.Application.Common;

/// <summary>
/// Pay per song: a free account's take is read in full, but it sees only its first <see cref="FreeSeconds"/> (the free
/// part) for its month's free take, and nothing of a take after that (locked), until it spends a song credit. At most
/// <see cref="LockedPerDay"/> locked takes are sent in a rolling day. The switch is
/// <c>Pricing__PayPerSong</c>, off until the clients can show it.
/// </summary>
public static class PayPerSong
{
    /// <summary>How much of a free account's recording its free part shows, in seconds.</summary>
    public const int FreeSeconds = 30;

    /// <summary>
    /// How many locked takes (sent once the month's free take is used) a free account may send in a rolling 24 hours; the
    /// next is refused <c>BILLING_LOCKED_TAKES_LIMIT</c>.
    /// </summary>
    public const int LockedPerDay = 3;

    /// <summary>Whether pay per song is on (<c>Pricing:PayPerSong</c>, default false).</summary>
    public static bool On(IConfiguration configuration) => bool.TryParse(configuration["Pricing:PayPerSong"], out var on) && on;
}

/// <summary>
/// Section <c>Pricing</c>: <c>Pricing__PayPerSong</c> turns pay per song on; <c>Pricing__LocalCurrencyCountries</c> (a
/// comma list of <c>GH</c>, <c>KE</c>, <c>ZA</c>, empty by default) lets those countries pay in their own currency
/// (<c>PlanEligibility.LocalCurrencies</c>), only while a live provider lists the currency: Paystack
/// (<c>Paystack__SupportedCurrencies</c>) or, once live, Flutterwave; a country whose currency none lists is dropped at
/// startup (<c>LocalCurrencyRouting</c>) and keeps the dollar plans.
/// </summary>
public sealed class PricingSettings
{
    public bool PayPerSong { get; set; }

    public string? LocalCurrencyCountries { get; set; }

    public IReadOnlySet<string> LocalCurrencyCountryList =>
        (LocalCurrencyCountries ?? "").Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries)
            .Select(c => c.Trim().ToUpperInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
}
