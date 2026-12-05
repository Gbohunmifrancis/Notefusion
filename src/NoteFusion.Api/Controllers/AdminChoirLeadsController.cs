using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Auth;
using NoteFusion.Api.Common;
using NoteFusion.Application.Admin.ChoirLeads;
using NoteFusion.Core.Enums;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The console's Choir leads page: choirs the choir plan may be offered to, with each one's status and the admins'
/// notes. Admins only, behind the console lock like every admin route; a change is a low-risk edit (no fresh unlock)
/// and is written to the audit log. Nothing here sends mail.
/// </summary>
[Authorize(Policy = AuthorizationPolicies.Admin)]
[Route("api/admin/choir-leads")]
public sealed class AdminChoirLeadsController : ApiControllerBase
{
    private readonly ISender _sender;

    public AdminChoirLeadsController(ISender sender) => _sender = sender;

    /// <summary>The leads matching every filter given, with counts by status and region over the whole list.</summary>
    /// <param name="q">Looked for in the name, city and country.</param>
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? region, [FromQuery] string? country, [FromQuery] ChoirLeadStatus? status,
        [FromQuery] string? priority, [FromQuery] bool? hasEmail, [FromQuery] string? q, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetChoirLeadsQuery(region, country, status, priority, hasEmail, q), ct));

    /// <summary>Sets a lead's status and/or notes; what is left out stays. Audit <c>UpdateChoirLead</c>.</summary>
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, ChoirLeadChange body, CancellationToken ct)
        => HandleResult(await _sender.Send(new UpdateChoirLeadCommand(id, body.Status, body.Notes), ct));
}

/// <param name="Status">The new status, or null to keep it.</param>
/// <param name="Notes">The new notes (blank clears them), or null to keep them.</param>
public sealed record ChoirLeadChange(ChoirLeadStatus? Status, string? Notes);
