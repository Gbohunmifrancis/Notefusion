namespace NoteFusion.Core.Enums;

/// <summary>How often a plan recurs. Drives the length of each subscription period.</summary>
public enum BillingInterval
{
    Monthly = 1,
    Yearly = 2,

    /// <summary>
    /// Bought once, never renews. Not an interval at all, but it lives here because it is the same
    /// decision — how far a payment extends access — and every consumer already switches on this enum.
    /// A lifetime plan is charged as a one-off, so it has no provider-side subscription to renew.
    /// </summary>
    Lifetime = 3,

    /// <summary>
    /// One transcription, bought once: no period and no membership. Not an interval either, and kept here
    /// for the same reason <see cref="Lifetime"/> is — every consumer switches on this enum, so a plan that
    /// buys something other than Pro time has to be a value they are forced to meet, not a flag they can
    /// overlook. <c>BillingPeriod.Advance</c> throws on it: fulfilment records a credit instead
    /// (<c>PaymentFulfillment</c>), and nothing may ever turn it into days of Pro.
    /// </summary>
    Single = 4,

    /// <summary>
    /// A pack of Notes credits (<c>AssistantSettings.PackCredits</c>, 100), bought once by a Pro member: no period and no
    /// membership, here for the reason <see cref="Single"/> is. Fulfilment records it as a
    /// <c>LedgerEntryReason.AssistantCredits</c> credit, <c>BillingPeriod.Advance</c> throws on it, and it is listed only
    /// apart (<c>GET api/billing/plans/notes</c>), never in a list an older client reads as Pro.
    /// </summary>
    NotesPack = 5,

    /// <summary>
    /// The Christmas carol pack: every carol's four parts as rehearsal tracks, bought once by an account that is not Pro
    /// (Pro and choir seats have it already). No period and no membership, here for the reason <see cref="Single"/> is:
    /// fulfilment records a <c>LedgerEntryReason.CarolPack</c> credit, which is the access itself, for good;
    /// <c>BillingPeriod.Advance</c> throws on it, and it is listed only apart (<c>GET api/billing/plans/carols</c>).
    /// </summary>
    CarolPack = 6
}
