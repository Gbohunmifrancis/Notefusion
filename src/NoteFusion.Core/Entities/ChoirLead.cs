using NoteFusion.Core.Enums;
using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// A choir somewhere in the world that NoteFusion may offer its choir plan to: the organisation-level facts it
/// publishes on its own website (name, place, website, the contact inbox its site lists), seeded at startup from
/// <c>Admin/ChoirLeads/choir-leads.json</c> (one row per <see cref="Website"/>), and what an admin has made of it
/// since (<see cref="Status"/>, <see cref="Notes"/>). The seed never overwrites those. Nothing here sends mail.
/// </summary>
public sealed class ChoirLead : BaseEntity
{
    public const int NameMaxLength = 200;
    public const int TypeMaxLength = 40;
    public const int CityMaxLength = 100;
    public const int CountryMaxLength = 60;
    public const int RegionMaxLength = 20;
    public const int PriorityMaxLength = 10;
    public const int SingsMaxLength = 300;
    public const int TonicSolfaMaxLength = 10;
    public const int SizeMaxLength = 120;
    public const int UrlMaxLength = 300;
    public const int FitMaxLength = 600;
    public const int EmailMaxLength = 320;
    public const int LanguageMaxLength = 8;
    public const int NotesMaxLength = 2000;

    private ChoirLead() { } // EF Core

    public string Name { get; private set; } = string.Empty;

    /// <summary>church, gospel, community, school, university, professional, male voice, other.</summary>
    public string? Type { get; private set; }

    public string? City { get; private set; }

    public string Country { get; private set; } = string.Empty;

    /// <summary>Africa, Europe, North America, Caribbean, Asia, Oceania.</summary>
    public string Region { get; private set; } = string.Empty;

    /// <summary>High, Medium or Low: how well the choir plan fits them.</summary>
    public string Priority { get; private set; } = string.Empty;

    /// <summary>What they sing, in their own site's words.</summary>
    public string? Sings { get; private set; }

    /// <summary>yes, no or unknown: whether they read tonic solfa.</summary>
    public string? TonicSolfa { get; private set; }

    public string? Size { get; private set; }

    /// <summary>Their website: the lead's identity (unique), so a re-seed finds it.</summary>
    public string Website { get; private set; } = string.Empty;

    public string? ContactPage { get; private set; }

    /// <summary>Why NoteFusion fits them, one or two sentences.</summary>
    public string? Fit { get; private set; }

    /// <summary>The contact inbox their site lists, when it lists one (unique where present).</summary>
    public string? Email { get; private set; }

    /// <summary>The page the address was read on.</summary>
    public string? EmailFoundOn { get; private set; }

    /// <summary>en or fr: the language to write to them in.</summary>
    public string? Language { get; private set; }

    public ChoirLeadStatus Status { get; private set; } = ChoirLeadStatus.New;

    /// <summary>The admins' own notes, at most <see cref="NotesMaxLength"/> characters.</summary>
    public string? Notes { get; private set; }

    /// <summary>When an admin last marked it Contacted.</summary>
    public DateTime? LastContactedAtUtc { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>A lead as the seed describes it: New, no notes.</summary>
    public static ChoirLead Create(
        string name, string? type, string? city, string country, string region, string priority, string? sings,
        string? tonicSolfa, string? size, string website, string? contactPage, string? fit, string? email,
        string? emailFoundOn, string? language, DateTime utcNow)
        => new()
        {
            Name = Guard.NotNullOrWhiteSpace(name).Trim(),
            Type = type,
            City = city,
            Country = country.Trim(),
            Region = region.Trim(),
            Priority = priority.Trim(),
            Sings = sings,
            TonicSolfa = tonicSolfa,
            Size = size,
            Website = Guard.NotNullOrWhiteSpace(website).Trim(),
            ContactPage = contactPage,
            Fit = fit,
            Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant(),
            EmailFoundOn = emailFoundOn,
            Language = language,
            CreatedAtUtc = utcNow,
            UpdatedAtUtc = utcNow,
        };

    /// <summary>Sets the status; marking it Contacted stamps <see cref="LastContactedAtUtc"/>.</summary>
    public void SetStatus(ChoirLeadStatus status, DateTime utcNow)
    {
        Status = status;
        if (status == ChoirLeadStatus.Contacted)
            LastContactedAtUtc = utcNow;
        UpdatedAtUtc = utcNow;
    }

    /// <summary>Replaces the notes; blank clears them.</summary>
    public void SetNotes(string? notes, DateTime utcNow)
    {
        var trimmed = notes?.Trim();
        if (trimmed is { Length: > NotesMaxLength })
            throw new ArgumentException($"Notes are at most {NotesMaxLength} characters.", nameof(notes));
        Notes = string.IsNullOrEmpty(trimmed) ? null : trimmed;
        UpdatedAtUtc = utcNow;
    }
}
