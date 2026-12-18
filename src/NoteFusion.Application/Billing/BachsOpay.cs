namespace NoteFusion.Application.Billing;

/// <summary>
/// <c>Bachs__OPay</c> (<c>BACHS_OPAY</c>, off): "Pay with OPay" on the website's naira plans. Off, none is offered and a checkout
/// asking for it is refused.
/// </summary>
public sealed class BachsOpaySettings
{
    public bool On { get; init; }
}

/// <summary>
/// Pay with OPay: a naira plan bought as a one-off through Bachs, restricted to its <c>NGN_OPAY</c> method (<see cref="Corridor"/>),
/// next to the usual Paystack checkout. Bachs takes OPay in naira only, from <see cref="MinimumMinor"/> (NGN 200), for one-time
/// payments only and cannot refund it, so it is never offered for auto-renew, an offer or the phone (the checkout holds those).
/// </summary>
public static class BachsOpay
{
    /// <summary>The checkout's <c>payWith</c> value.</summary>
    public const string PayWith = "opay";

    /// <summary>Bachs's corridor (and the payment method it reports) for OPay.</summary>
    public const string Corridor = "NGN_OPAY";

    /// <summary>NGN 200 in kobo, Bachs's minimum for the corridor.</summary>
    public const long MinimumMinor = 20_000;

    /// <summary>Whether a plan of this currency and price may be paid with OPay while the switch is on.</summary>
    public static bool Offered(string currency, long amountMinor, BachsOpaySettings? settings)
        => settings is { On: true }
           && string.Equals(currency, "NGN", StringComparison.OrdinalIgnoreCase)
           && amountMinor >= MinimumMinor;
}
