using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Auth;
using NoteFusion.Api.Common;
using NoteFusion.Application.Ads;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The phone admin's Ad check (More › Ad check): the ad settings the server runs with and the ads phones said they showed.
/// An admin is never shown ads, so this is how one sees whether ads work at all.
/// </summary>
[Authorize(Policy = AuthorizationPolicies.Admin)]
[Route("api/admin/ads")]
public sealed class AdminAdsController : ApiControllerBase
{
    private readonly ISender _sender;

    public AdminAdsController(ISender sender) => _sender = sender;

    /// <param name="email">An account to read as the ad rule does: whether it is shown ads and, if not, why.</param>
    /// <param name="ct">Cancellation token.</param>
    [HttpGet("check")]
    public async Task<IActionResult> Check([FromQuery] string? email, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetAdsCheckQuery(email), ct));
}
