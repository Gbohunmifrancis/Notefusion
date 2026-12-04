using MediatR;
using Microsoft.EntityFrameworkCore;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Core.Entities;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Admin.ChoirLeads;

/// <summary>
/// <c>PUT /api/admin/choir-leads/{id}</c>: sets a lead's status and/or notes (what is left out stays; blank notes clear
/// them). Marking it Contacted stamps when. Every change is written to the audit log; a save that changes nothing
/// writes nothing. Nothing is sent to the choir.
/// </summary>
public sealed record UpdateChoirLeadCommand(Guid Id, ChoirLeadStatus? Status = null, string? Notes = null)
    : IRequest<Result<ChoirLeadDto>>;

public sealed class UpdateChoirLeadCommandHandler : IRequestHandler<UpdateChoirLeadCommand, Result<ChoirLeadDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly IAuditLogger _audit;
    private readonly IDateTimeProvider _clock;

    public UpdateChoirLeadCommandHandler(IApplicationDbContext db, IAuditLogger audit, IDateTimeProvider clock)
    {
        _db = db;
        _audit = audit;
        _clock = clock;
    }

    public async Task<Result<ChoirLeadDto>> Handle(UpdateChoirLeadCommand request, CancellationToken ct)
    {
        if (request.Status is null && request.Notes is null)
            return ChoirLeadErrors.NothingToChange;
        if (request.Notes?.Trim() is { Length: > ChoirLead.NotesMaxLength })
            return ChoirLeadErrors.NotesTooLong;
        if (request.Status is { } asked && !Enum.IsDefined(asked))
            return ChoirLeadErrors.UnknownStatus;

        var lead = await _db.ChoirLeads.FirstOrDefaultAsync(l => l.Id == request.Id, ct);
        if (lead is null)
            return ChoirLeadErrors.NotFound;

        var now = _clock.UtcNow;
        var parts = new List<string>();
        if (request.Status is { } status && (status != lead.Status || status == ChoirLeadStatus.Contacted))
        {
            if (status != lead.Status)
                parts.Add($"status {lead.Status} → {status}");
            else
                parts.Add("contacted again");
            lead.SetStatus(status, now);
        }
        if (request.Notes is { } notes)
        {
            var before = lead.Notes;
            lead.SetNotes(notes, now);
            if (lead.Notes != before)
                parts.Add(lead.Notes is null ? "notes cleared" : "notes changed");
        }

        if (parts.Count == 0)
            return ChoirLeadDto.From(lead);

        var summary = $"Choir lead {lead.Name} ({lead.Country}): {string.Join("; ", parts)}.";
        _audit.Record(AdminAuditAction.UpdateChoirLead, null, summary.Length <= 300 ? summary : summary[..299] + "…");
        await _db.SaveChangesAsync(ct);
        return ChoirLeadDto.From(lead);
    }
}
