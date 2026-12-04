using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.ChoirLeads;

/// <summary>One choir lead, for the console's Choir leads page.</summary>
public sealed record ChoirLeadDto(
    Guid Id,
    string Name,
    string? Type,
    string? City,
    string Country,
    string Region,
    string Priority,
    string? Sings,
    string? TonicSolfa,
    string? Size,
    string Website,
    string? ContactPage,
    string? Fit,
    string? Email,
    string? EmailFoundOn,
    string? Language,
    ChoirLeadStatus Status,
    string? Notes,
    DateTime? LastContactedAtUtc,
    DateTime UpdatedAtUtc)
{
    internal static ChoirLeadDto From(ChoirLead l) => new(
        l.Id, l.Name, l.Type, l.City, l.Country, l.Region, l.Priority, l.Sings, l.TonicSolfa, l.Size, l.Website,
        l.ContactPage, l.Fit, l.Email, l.EmailFoundOn, l.Language, l.Status, l.Notes, l.LastContactedAtUtc, l.UpdatedAtUtc);
}

/// <summary>How many leads are at one status.</summary>
public sealed record ChoirLeadStatusCountDto(ChoirLeadStatus Status, int Count);

/// <summary>How many leads are in one region.</summary>
public sealed record ChoirLeadRegionCountDto(string Region, int Count);

/// <param name="Total">Every lead held, whatever the filters.</param>
/// <param name="Matching">Leads matching the filters (the list holds at most <see cref="GetChoirLeadsQuery.Cap"/>).</param>
/// <param name="ByStatus">Every lead by status, whatever the filters.</param>
/// <param name="ByRegion">Every lead by region, whatever the filters.</param>
public sealed record ChoirLeadsDto(
    int Total,
    int Matching,
    int WithEmail,
    IReadOnlyList<ChoirLeadStatusCountDto> ByStatus,
    IReadOnlyList<ChoirLeadRegionCountDto> ByRegion,
    IReadOnlyList<ChoirLeadDto> Leads);

/// <summary>
/// <c>GET /api/admin/choir-leads</c>: the leads matching every filter given (high priority first, then by country and
/// name), with counts by status and region over the whole list. <paramref name="Q"/> looks in the name, city and country.
/// </summary>
public sealed record GetChoirLeadsQuery(
    string? Region = null,
    string? Country = null,
    ChoirLeadStatus? Status = null,
    string? Priority = null,
    bool? HasEmail = null,
    string? Q = null) : IRequest<Result<ChoirLeadsDto>>
{
    /// <summary>The most one answer lists (the whole list is a few hundred).</summary>
    public const int Cap = 1000;
}

public sealed class GetChoirLeadsQueryHandler : IRequestHandler<GetChoirLeadsQuery, Result<ChoirLeadsDto>>
{
    private readonly IApplicationDbContext _db;

    public GetChoirLeadsQueryHandler(IApplicationDbContext db) => _db = db;

    public async Task<Result<ChoirLeadsDto>> Handle(GetChoirLeadsQuery request, CancellationToken ct)
    {
        // A few hundred short rows: read once and filtered in memory, so the counts and the list agree.
        var all = await _db.ChoirLeads.AsNoTracking().ToListAsync(ct);

        IEnumerable<ChoirLead> leads = all;
        if (Given(request.Region) is { } region)
            leads = leads.Where(l => string.Equals(l.Region, region, StringComparison.OrdinalIgnoreCase));
        if (Given(request.Country) is { } country)
            leads = leads.Where(l => string.Equals(l.Country, country, StringComparison.OrdinalIgnoreCase));
        if (request.Status is { } status)
            leads = leads.Where(l => l.Status == status);
        if (Given(request.Priority) is { } priority)
            leads = leads.Where(l => string.Equals(l.Priority, priority, StringComparison.OrdinalIgnoreCase));
        if (request.HasEmail is { } hasEmail)
            leads = leads.Where(l => (l.Email is not null) == hasEmail);
        if (Given(request.Q) is { } q)
            leads = leads.Where(l => Has(l.Name, q) || Has(l.City, q) || Has(l.Country, q));

        var matching = leads
            .OrderBy(l => PriorityRank(l.Priority))
            .ThenBy(l => l.Country, StringComparer.OrdinalIgnoreCase)
            .ThenBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var byStatus = Enum.GetValues<ChoirLeadStatus>()
            .Select(s => new ChoirLeadStatusCountDto(s, all.Count(l => l.Status == s)))
            .ToList();
        var byRegion = all.GroupBy(l => l.Region)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key)
            .Select(g => new ChoirLeadRegionCountDto(g.Key, g.Count()))
            .ToList();

        return new ChoirLeadsDto(
            all.Count,
            matching.Count,
            all.Count(l => l.Email is not null),
            byStatus,
            byRegion,
            matching.Take(GetChoirLeadsQuery.Cap).Select(ChoirLeadDto.From).ToList());
    }

    private static string? Given(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool Has(string? field, string q) => field?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;

    private static int PriorityRank(string priority) => priority.ToLowerInvariant() switch
    {
        "high" => 0,
        "medium" => 1,
        "low" => 2,
        _ => 3,
    };
}
