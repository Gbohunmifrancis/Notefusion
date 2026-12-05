using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Interfaces;

/// <summary>
/// Bachs' subscriptions, for the dollar Pro and choir plans bought with "Renew automatically" ticked: whether a plan may
/// renew by itself, what Bachs says of a subscription now, and stopping one at the end of its cycle. A subscription is
/// opened by a checkout (<see cref="IPaymentGateway"/>, a recurring catalog product), never here.
/// </summary>
public interface IBachsSubscriptions
{
    /// <summary>
    /// The website may offer "Renew automatically" for this plan: auto-renew is switched on (<c>Bachs__AutoRenew</c>) and
    /// the plan is mapped to a recurring Bachs product (<c>Bachs__ProductMap__&lt;plan&gt;</c>).
    /// </summary>
    bool Renews(string planCode);

    /// <summary>Bachs' subscription as it stands (<c>GET /v1/subscriptions/{id}</c>).</summary>
    Task<Result<BachsSubscriptionRead>> GetAsync(string subscriptionId, CancellationToken ct);

    /// <summary>Stops the subscription when its current cycle ends (<c>DELETE /v1/subscriptions/{id}</c>, at period end).</summary>
    Task<Result<BachsSubscriptionRead>> CancelAtPeriodEndAsync(string subscriptionId, CancellationToken ct);
}

/// <summary>What Bachs says of a subscription. Money in minor units; dates UTC; any of them may be missing.</summary>
/// <param name="CheckoutReference">Our checkout reference, when Bachs kept the checkout's metadata on the subscription.</param>
public sealed record BachsSubscriptionRead(
    string Id,
    string Status,
    bool CancelAtPeriodEnd,
    DateTime? CurrentPeriodStartUtc,
    DateTime? CurrentPeriodEndUtc,
    DateTime? NextBilledAtUtc,
    DateTime? CanceledAtUtc,
    DateTime? CreatedAtUtc,
    string? CustomerId,
    long? AmountMinor,
    string? Currency,
    string? CheckoutReference);
