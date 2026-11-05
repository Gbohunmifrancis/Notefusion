using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// When one admin last looked at a console page whose new items wear an unread badge (Feedback, Mail, the Advisor's
/// brief, Payments): anything newer is unread for them. One row per admin and page.
/// </summary>
public class AdminSeen : BaseEntity
{
    public const string Feedback = "feedback";
    public const string Mail = "mail";
    public const string Advisor = "advisor";
    public const string Payments = "payments";

    public static readonly string[] Areas = [Feedback, Mail, Advisor, Payments];

    private AdminSeen() { } // EF Core

    public Guid AdminId { get; private set; }

    /// <summary><see cref="Feedback"/>, <see cref="Mail"/>, <see cref="Advisor"/> or <see cref="Payments"/>.</summary>
    public string Area { get; private set; } = Feedback;

    public DateTime SeenAtUtc { get; private set; }

    public static AdminSeen For(Guid adminId, string area, DateTime utcNow)
        => new() { Id = Guid.NewGuid(), AdminId = Guard.AgainstEmpty(adminId), Area = area, SeenAtUtc = utcNow };

    public void Saw(DateTime utcNow)
    {
        if (utcNow > SeenAtUtc)
            SeenAtUtc = utcNow;
    }
}
