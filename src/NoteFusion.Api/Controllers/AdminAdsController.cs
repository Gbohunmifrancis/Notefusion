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

    [HttpGet("check")]
    public async Task<IActionResult> Check(CancellationToken ct) => HandleResult(await _sender.Send(new GetAdsCheckQuery(), ct));
}
