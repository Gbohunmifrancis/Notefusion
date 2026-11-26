using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Auth;
using NoteFusion.Api.Common;
using NoteFusion.Application.Inbox.Broadcasts;
using NoteFusion.Application.Inbox.Templates;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The console's email library and "Send to everyone" (Mail): the templates and their pictures, a template's preview as
/// it goes out, and the sends to everyone with their progress. Admins only, behind the console lock like every admin
/// route; sending and stopping also want a fresh unlock and are written to the audit log.
/// </summary>
[Authorize(Policy = AuthorizationPolicies.Admin)]
[Route("api/admin/mail")]
public sealed class AdminMailController : ApiControllerBase
{
    private readonly ISender _sender;

    public AdminMailController(ISender sender) => _sender = sender;

    /// <summary>The email library: every template, the pictures it allows, and whether the postal address is set.</summary>
    [HttpGet("templates")]
    public async Task<IActionResult> Templates(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetEmailTemplatesQuery(), ct));

    /// <summary>A template with the admin's words and picture, as it goes out (to "Ada"; its unsubscribe link goes nowhere).</summary>
    [HttpPost("templates/preview")]
    public async Task<IActionResult> Preview(TemplatePreviewBody body, CancellationToken ct)
        => HandleResult(await _sender.Send(new PreviewEmailTemplateQuery(body.TemplateKey, body.ImageKey, body.Subject, body.Heading, body.Body), ct));

    /// <summary>Every send to everyone, newest first, with its progress and an estimate of the days left.</summary>
    [HttpGet("broadcasts")]
    public async Task<IActionResult> Broadcasts(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetBroadcastsQuery(), ct));

    /// <summary>How many a send to everyone would reach now, and who is left out.</summary>
    [HttpGet("broadcasts/audience")]
    public async Task<IActionResult> Audience([FromQuery] bool includeTeam, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetBroadcastAudienceQuery(includeTeam), ct));

    /// <summary>Queues a template for everyone; it goes over the following days as optional mail.</summary>
    [HttpPost("broadcasts")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Send(BroadcastBody body, CancellationToken ct)
        => HandleResult(await _sender.Send(new CreateBroadcastCommand(
            body.TemplateKey, body.ImageKey, body.Subject, body.Heading, body.Body, body.IncludeTeam), ct));

    /// <summary>Stops a send to everyone: what is still queued is skipped.</summary>
    [HttpPost("broadcasts/{id:guid}/stop")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Stop(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new StopBroadcastCommand(id), ct));

    public sealed record TemplatePreviewBody(string TemplateKey, string? ImageKey, string? Subject, string? Heading, string? Body);

    public sealed record BroadcastBody(string TemplateKey, string? ImageKey, string Subject, string Heading, string Body, bool IncludeTeam);
}
