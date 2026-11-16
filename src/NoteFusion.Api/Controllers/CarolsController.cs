using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Common;
using NoteFusion.Application.Carols.Queries;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The Christmas carol pack: every carol's soprano, alto, tenor and bass, for the clients to play and save as rehearsal
/// tracks in the choir's key. Anonymous: a visitor sees the list and rehearses the free carol; the rest are handed to an
/// account with the pack or Pro (<c>Carols/CarolAccess</c>), and the pack itself is bought at
/// <c>GET api/billing/plans/carols</c>.
/// </summary>
[AllowAnonymous]
[Route("api/carols")]
public sealed class CarolsController : ApiControllerBase
{
    private readonly ISender _sender;

    public CarolsController(ISender sender) => _sender = sender;

    /// <summary>Every carol in the pack (titles, keys, which is free and which this caller may open) and the caller's access.</summary>
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        Response.Headers.CacheControl = "private, no-store";
        return HandleResult(await _sender.Send(new GetCarolsQuery(), ct));
    }

    /// <summary>One carol's four parts; 403 <c>CAROL_PACK_REQUIRED</c> without the pack or Pro (the free carol is never refused).</summary>
    [HttpGet("{slug}")]
    public async Task<IActionResult> Parts(string slug, CancellationToken ct)
    {
        Response.Headers.CacheControl = "private, no-store";
        return HandleResult(await _sender.Send(new GetCarolPartsQuery(slug), ct));
    }
}
