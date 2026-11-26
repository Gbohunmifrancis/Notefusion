namespace NoteFusion.Core.Enums;

/// <summary>Where one person's copy of a "Send to everyone" email is (stored as its name).</summary>
public enum BroadcastRecipientStatus
{
    Queued,
    Sent,
    Skipped,
    Failed,
}

/// <summary>Why a queued copy of a "Send to everyone" email was never sent (stored as its name).</summary>
public enum BroadcastSkipReason
{
    /// <summary>The person turned email from us off (the founder notes' <c>EmailOptOut</c>) after it was queued.</summary>
    OptedOut,

    /// <summary>The account was closed, suspended, lost its verified address, or is gone.</summary>
    NoLongerEligible,

    /// <summary>An admin stopped the send before this copy's turn.</summary>
    Stopped,
}
