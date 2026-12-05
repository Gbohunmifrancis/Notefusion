using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;

namespace NoteFusion.Application.Admin.ChoirLeads;

/// <summary>
/// The choir leads list (<c>choir-leads.json</c>, embedded): public, organisation-level facts each choir publishes on its
/// own website. Run at startup after migrations: adds the leads whose website is not yet held and touches nothing
/// else, so an admin's status and notes are never overwritten and a re-run is a no-op.
/// </summary>
public static class ChoirLeadSeed
{
    public const string ResourceName = "NoteFusion.Admin.ChoirLeads.json";

    private static readonly Lazy<IReadOnlyList<SeedLead>> Embedded = new(ReadEmbedded);

    /// <summary>The leads as the embedded file lists them.</summary>
    public static IReadOnlyList<SeedLead> Leads => Embedded.Value;

    /// <summary>Adds the embedded leads not yet held. Returns how many were added.</summary>
    public static Task<int> RunAsync(IApplicationDbContext db, DateTime utcNow, CancellationToken ct = default)
        => RunAsync(db, Leads, utcNow, ct);

    /// <summary>Adds the given leads whose website (or published inbox) is not yet held. Returns how many were added.</summary>
    public static async Task<int> RunAsync(
        IApplicationDbContext db, IReadOnlyList<SeedLead> leads, DateTime utcNow, CancellationToken ct = default)
    {
        var websites = (await db.ChoirLeads.Select(l => l.Website).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var emails = (await db.ChoirLeads.Where(l => l.Email != null).Select(l => l.Email!).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var added = 0;
        foreach (var seed in leads)
        {
            var website = Text(seed.Website, ChoirLead.UrlMaxLength);
            var name = Text(seed.Name, ChoirLead.NameMaxLength);
            if (website is null || name is null || !websites.Add(website))
                continue;
            // An inbox an admin's lead already holds stays theirs: the new row is added without it.
            var email = Text(seed.Email, ChoirLead.EmailMaxLength)?.ToLowerInvariant();
            if (email is not null && !emails.Add(email))
                email = null;

            db.ChoirLeads.Add(ChoirLead.Create(
                name,
                Text(seed.Type, ChoirLead.TypeMaxLength),
                Text(seed.City, ChoirLead.CityMaxLength),
                Text(seed.Country, ChoirLead.CountryMaxLength) ?? "",
                Text(seed.Region, ChoirLead.RegionMaxLength) ?? "",
                Text(seed.Priority, ChoirLead.PriorityMaxLength) ?? "",
                Text(seed.Sings, ChoirLead.SingsMaxLength),
                Text(seed.TonicSolfa, ChoirLead.TonicSolfaMaxLength),
                Text(seed.Size, ChoirLead.SizeMaxLength),
                website,
                Text(seed.ContactPage, ChoirLead.UrlMaxLength),
                Text(seed.Fit, ChoirLead.FitMaxLength),
                email,
                email is null ? null : Text(seed.EmailFoundOn, ChoirLead.UrlMaxLength),
                Text(seed.Language, ChoirLead.LanguageMaxLength),
                utcNow));
            added++;
        }

        if (added > 0)
            await db.SaveChangesAsync(ct);
        return added;
    }

    /// <summary>Trimmed and cut to fit; blank (or the word "null") is none.</summary>
    private static string? Text(string? value, int max)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed) || trimmed == "null")
            return null;
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }

    private static IReadOnlyList<SeedLead> ReadEmbedded()
    {
        using var stream = typeof(ChoirLeadSeed).Assembly.GetManifestResourceStream(ResourceName)
                           ?? throw new InvalidOperationException($"Embedded resource {ResourceName} is missing.");
        return JsonSerializer.Deserialize<List<SeedLead>>(stream, Options)
               ?? throw new InvalidOperationException("The choir leads list is empty.");
    }

    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };
}

/// <summary>One lead as <c>choir-leads.json</c> lists it.</summary>
public sealed record SeedLead(
    string Name,
    string? Type,
    string? City,
    string? Country,
    string? Region,
    string? Priority,
    string? Sings,
    string? TonicSolfa,
    string? Size,
    string Website,
    string? ContactPage,
    string? Fit,
    string? Email,
    string? EmailFoundOn,
    string? Language);
