using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities.Billing;

/// <summary>
/// A naira Pro or choir plan that renews by itself on the card it was first paid with: Paystack's reusable authorization
/// from that checkout, charged again by us (<c>/transaction/charge_authorization</c>) just before the membership ends.
/// We keep the schedule, so stopping is this row alone and nothing at Paystack can go on charging. One row an account and
/// kind (Pro or choir); a new checkout with renewal on replaces its card.
/// </summary>
public class PaystackRenewal : BaseEntity
{
    public const int CodeMaxLength = 100;
    public const int EmailMaxLength = 254;
    public const int CardMaxLength = 60;
    public const int ReferenceMaxLength = 100;
    public const int ReasonMaxLength = 40;

    /// <summary>Charges in a row that may fail before the renewal stops by itself (one a day).</summary>
    public const int MaxFailedCharges = 3;

    private PaystackRenewal() { } // EF Core

    public Guid UserId { get; private set; }

    /// <summary>The plan charged each time: the one the member chose at checkout.</summary>
    public Guid PlanId { get; private set; }

    public bool Choir { get; private set; }

    /// <summary>Paystack's reusable card authorization; usable only with our secret key. Never logged or shown.</summary>
    public string AuthorizationCode { get; private set; } = "";

    /// <summary>The address Paystack has for the card's customer, which the charge must name.</summary>
    public string Email { get; private set; } = "";

    /// <summary>"Visa ending 4081", for the member's account page.</summary>
    public string? Card { get; private set; }

    public bool Renews { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    public DateTime? StoppedAtUtc { get; private set; }

    /// <summary>Why it stopped: <c>member</c>, <c>closed</c>, <c>failed</c>, <c>lapsed</c>, <c>cancelled</c>.</summary>
    public string? StoppedReason { get; private set; }

    /// <summary>The renewal charge on its way: its payment's reference, until it settles.</summary>
    public string? PendingReference { get; private set; }

    public DateTime? LastAttemptAtUtc { get; private set; }

    public int FailedCharges { get; private set; }

    /// <summary>The membership end the renewal notice was sent for, so one end is announced once.</summary>
    public DateTime? NoticeSentForUtc { get; private set; }

    public bool HasPaymentIssue => Renews && FailedCharges > 0;

    public static PaystackRenewal Start(
        Guid userId, Guid planId, bool choir, string authorizationCode, string email, string? card, DateTime utcNow)
        => new()
        {
            Id = Guid.NewGuid(),
            UserId = Guard.AgainstEmpty(userId),
            PlanId = Guard.AgainstEmpty(planId),
            Choir = choir,
            AuthorizationCode = Clip(Guard.NotNullOrWhiteSpace(authorizationCode), CodeMaxLength),
            Email = Clip(Guard.NotNullOrWhiteSpace(email), EmailMaxLength),
            Card = card is null ? null : Clip(card, CardMaxLength),
            Renews = true,
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow,
        };

    /// <summary>A new checkout with renewal on: its card and plan from now, renewing again, failures forgotten.</summary>
    public void Replace(Guid planId, string authorizationCode, string email, string? card, DateTime utcNow)
    {
        PlanId = Guard.AgainstEmpty(planId);
        AuthorizationCode = Clip(Guard.NotNullOrWhiteSpace(authorizationCode), CodeMaxLength);
        Email = Clip(Guard.NotNullOrWhiteSpace(email), EmailMaxLength);
        Card = card is null ? null : Clip(card, CardMaxLength);
        Renews = true;
        StoppedAtUtc = null;
        StoppedReason = null;
        FailedCharges = 0;
        UpdatedAtUtc = utcNow;
    }

    public void Stop(string reason, DateTime utcNow)
    {
        if (!Renews)
            return;
        Renews = false;
        StoppedAtUtc = utcNow;
        StoppedReason = Clip(reason, ReasonMaxLength);
        UpdatedAtUtc = utcNow;
    }

    /// <summary>A renewal charge sent, its payment named, before the answer is known.</summary>
    public void Charging(string reference, DateTime utcNow)
    {
        PendingReference = Clip(Guard.NotNullOrWhiteSpace(reference), ReferenceMaxLength);
        LastAttemptAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
    }

    public void Charged(DateTime utcNow)
    {
        PendingReference = null;
        FailedCharges = 0;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>A charge refused: counted, and after <see cref="MaxFailedCharges"/> the renewal stops. True when it stopped.</summary>
    public bool ChargeFailed(DateTime utcNow)
    {
        PendingReference = null;
        FailedCharges++;
        UpdatedAtUtc = utcNow;
        if (FailedCharges < MaxFailedCharges)
            return false;
        Stop("failed", utcNow);
        return true;
    }

    public void NoticeSent(DateTime membershipEndUtc) => NoticeSentForUtc = membershipEndUtc;

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];
}
