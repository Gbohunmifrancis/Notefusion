using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Auth;
using NoteFusion.Api.Common;
using NoteFusion.Application.Admin.Status;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The console's Status page: every server, website, background job and outside service, looked at each minute, with
/// the week's incidents. Admins only. Reading it changes nothing, so it wants no fresh unlock.
/// </summary>
[Authorize(Policy = AuthorizationPolicies.Admin)]
[Route("api/admin/status")]
public sealed class AdminStatusController : ApiControllerBase
{
    private readonly ISender _sender;

    public AdminStatusController(ISender sender) => _sender = sender;

    /// <summary>The last look (a new one with <c>?fresh=true</c>, the page's Check now).</summary>
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] bool fresh, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetServiceStatusQuery(fresh), ct));

    /// <summary>Sends the status email and pushes to the asking admin alone, so they can see the alert arrives.</summary>
    [HttpPost("test")]
    public async Task<IActionResult> Test(CancellationToken ct)
        => HandleResult(await _sender.Send(new SendStatusTestAlertCommand(), ct));
}
