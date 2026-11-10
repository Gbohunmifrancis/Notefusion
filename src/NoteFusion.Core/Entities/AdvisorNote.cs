namespace NoteFusion.Core.Entities;

/// <summary>What one Advisor note holds: the day's brief, one account's reading and email, a follow-up sent, the week's decisions, or a question answered.</summary>
public enum AdvisorNoteKind
{
    /// <summary>Claude's brief on the business: what is happening, what to do next, per traffic source.</summary>
    Brief = 0,

    /// <summary>Claude's reading of one account (pain points, churn and payment read, next step) and the email it drafted.</summary>
    Person = 1,

    /// <summary>A follow-up email an admin sent from the Advisor: its subject and why it went, for its outcome later.</summary>
    FollowUp = 2,

    /// <summary>Claude's decisions for the week, written on what the people who pay and stay did in their first week.</summary>
    Decisions = 3,

    /// <summary>A question an admin asked the Advisor, and Claude's answer from the business's numbers.</summary>
    Ask = 4,
}

/// <summary>
/// One thing the console's Advisor (<c>/advisor</c>) wrote or did, kept so a page load never asks Claude again for what it
/// already said, so the day's asks can be counted against their cap, and so a follow-up's outcome (paid since, came back)
/// can be read later. The text is the JSON the page shows. An account's notes go with the account.
/// </summary>
public class AdvisorNote
{
    private AdvisorNote()
    {
    }

    public Guid Id { get; private set; }
    public AdvisorNoteKind Kind { get; private set; }

    /// <summary>The account it is about (a person's reading, a follow-up); null for a brief.</summary>
    public Guid? UserId { get; private set; }

    /// <summary>The admin who asked for it or sent it; null for the morning brief the worker writes.</summary>
    public Guid? AdminId { get; private set; }

    public string Json { get; private set; } = "{}";
    public DateTime CreatedAtUtc { get; private set; }

    public static AdvisorNote Create(AdvisorNoteKind kind, Guid? userId, Guid? adminId, string json, DateTime utcNow)
        => new()
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            UserId = userId,
            AdminId = adminId,
            Json = json,
            CreatedAtUtc = utcNow,
        };
}
