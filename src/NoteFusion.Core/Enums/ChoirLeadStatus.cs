namespace NoteFusion.Core.Enums;

/// <summary>Where a choir lead stands with us (stored as its name). An admin sets it on the console's Choir leads page.</summary>
public enum ChoirLeadStatus
{
    /// <summary>Not written to yet.</summary>
    New,

    /// <summary>Written to; <c>ChoirLead.LastContactedAtUtc</c> says when.</summary>
    Contacted,

    /// <summary>They wrote back.</summary>
    Replied,

    /// <summary>They want to try the choir plan.</summary>
    Interested,

    /// <summary>They bought it.</summary>
    Customer,

    /// <summary>They said no.</summary>
    NotInterested,

    /// <summary>They asked not to hear from us again.</summary>
    OptedOut,

    /// <summary>The address they publish does not take mail.</summary>
    Bounced,
}
