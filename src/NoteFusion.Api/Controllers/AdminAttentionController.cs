using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Auth;
using NoteFusion.Api.Common;
using NoteFusion.Application.Admin.Attention;

namespace NoteFusion.Api.Controllers;

/// <summary>The console's nav badges: what waits for the caller, and "I've looked" for Feedback and Mail.</summary>
[Authorize(Policy = AuthorizationPolicies.Admin)]
[Route("api/admin/attention")]
public sealed class AdminAttentionController : ApiControllerBase
{
    private readonly ISender _sender;

    public AdminAttentionController(ISender sender) => _sender = sender;

    /// <summary><c>{ socialReady, feedbackNew, mailNew }</c>.</summary>
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetAdminAttentionQuery(), ct));

    /// <summary>The caller opened Feedback (<c>feedback</c>) or Mail (<c>mail</c>): its badge clears.</summary>
    [HttpPost("{area}/seen")]
    public async Task<IActionResult> Seen(string area, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new MarkAdminSeenCommand(area), ct));
}
