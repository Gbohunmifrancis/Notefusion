using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities.Billing;

/// <summary>
/// One Bachs subscription: a dollar Pro or choir plan bought on the website with "Renew automatically" ticked, which
/// Bachs charges again on the card at the end of every cycle. Bachs' state is the truth; this row is what we last read
/// of it (always from Bachs' own subscription, never from an event's payload alone), kept so a renewal's invoice finds its
/// account and plan, the account page can say "renews on …", and the member can stop it. The membership itself is still
/// the <see cref="Subscription"/> or <see cref="Choir"/> row: every paid cycle adds one period to it, as every payment does.
/// </summary>
public class BachsSubscription : BaseEntity
{
    public const int IdMaxLength = 100;
    public const int StatusMaxLength = 30;

    /// <summary>Bachs' statuses (<c>trialing</c>, <c>active</c>, <c>past_due</c>, <c>unpaid</c>, <c>canceled</c>).</summary>
    public const string StatusActive = "active";
    public const string StatusTrialing = "trialing";
    public const string StatusPastDue = "past_due";
    public const string StatusUnpaid = "unpaid";
    public const string StatusCanceled = "canceled";

    private BachsSubscription() { } // EF Core

    public Guid UserId { get; private set; }

    /// <summary>The plan the subscription bills: each renewal is recorded as a payment for it.</summary>
    public Guid PlanId { get; private set; }

    /// <summary>Bachs' <c>sub_…</c> id; unique, so one subscription is one account's.</summary>
    public string SubscriptionId { get; private set; } = string.Empty;

    /// <summary>Bachs' <c>cust_…</c> id, when it has been read.</summary>
    public string? CustomerId { get; private set; }

    /// <summary>Our checkout reference that started it.</summary>
    public string? CheckoutReference { get; private set; }

    public string Status { get; private set; } = StatusActive;

    /// <summary>Bachs stops it when the current cycle ends (the member stopped auto-renew).</summary>
    public bool CancelAtPeriodEnd { get; private set; }

    /// <summary>When Bachs' current cycle ends, as it last said.</summary>
    public DateTime? CurrentPeriodEndUtc { get; private set; }

    /// <summary>When Bachs will charge next; null once nothing more will be charged.</summary>
    public DateTime? NextBilledAtUtc { get; private set; }

    public DateTime? CanceledAtUtc { get; private set; }

    /// <summary>
    /// The charge the member was last emailed about (<see cref="NextBilledAtUtc"/> as it stood), so each renewal is
    /// announced once: a new charge date is a new notice.
    /// </summary>
    public DateTime? RenewalNoticeSentForUtc { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Bachs will charge again: not cancelled, and not set to stop at the cycle's end.</summary>
    public bool Renews => (Status is StatusActive or StatusTrialing or StatusPastDue) && !CancelAtPeriodEnd;

    /// <summary>A renewal Bachs could not take and is retrying (or has given up on, keeping it unpaid).</summary>
    public bool HasPaymentIssue => Status is StatusPastDue or StatusUnpaid;

    /// <summary>Still a subscription Bachs holds open: anything but cancelled.</summary>
    public bool IsOpen => Status != StatusCanceled;

    public static BachsSubscription Link(
        Guid userId, Guid planId, string subscriptionId, string? checkoutReference, DateTime utcNow) => new()
    {
        Id = Guid.NewGuid(),
        UserId = Guard.AgainstEmpty(userId),
        PlanId = Guard.AgainstEmpty(planId),
        SubscriptionId = Guard.NotNullOrWhiteSpace(subscriptionId),
        CheckoutReference = checkoutReference,
        Status = StatusActive,
        CreatedAtUtc = utcNow,
        UpdatedAtUtc = utcNow
    };

    /// <summary>What Bachs reports for the subscription now.</summary>
    public void Record(
        string status, bool cancelAtPeriodEnd, DateTime? currentPeriodEndUtc, DateTime? nextBilledAtUtc,
        DateTime? canceledAtUtc, string? customerId, DateTime utcNow)
    {
        Status = Guard.NotNullOrWhiteSpace(status).Trim().ToLowerInvariant();
        CancelAtPeriodEnd = cancelAtPeriodEnd;
        CurrentPeriodEndUtc = currentPeriodEndUtc ?? CurrentPeriodEndUtc;
        NextBilledAtUtc = Status == StatusCanceled || cancelAtPeriodEnd ? null : nextBilledAtUtc;
        CanceledAtUtc = canceledAtUtc ?? (Status == StatusCanceled ? CanceledAtUtc ?? utcNow : null);
        CustomerId = customerId ?? CustomerId;
        UpdatedAtUtc = utcNow;
    }
}
