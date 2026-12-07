using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NoteFusion.Api.Common;
using NoteFusion.Api.RateLimiting;
using NoteFusion.Application.WhatsApp;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The signed-in account's WhatsApp link: the link sent in the chat (<c>/app?wa=…</c>) is opened here, the account page
/// reads what is linked, and unlinking makes the number's messages anonymous again. Works whether or not WhatsApp is on.
/// </summary>
[Authorize]
[Route("api/whatsapp")]
public sealed class WhatsAppController : ApiControllerBase
{
    private readonly ISender _sender;

    public WhatsAppController(ISender sender) => _sender = sender;

    public sealed record LinkRequest(string? Token);

    /// <summary>Links the WhatsApp contact the token was sent to; 422 <c>WHATSAPP_LINK_INVALID</c>, 409 <c>WHATSAPP_LINK_TAKEN</c>.</summary>
    [HttpPost("link")]
    [EnableRateLimiting(AuthRateLimiting.Credentials)]
    public async Task<IActionResult> Link([FromBody] LinkRequest request, CancellationToken ct)
        => HandleResult(await _sender.Send(new LinkWhatsAppCommand(request.Token ?? string.Empty), ct));

    /// <summary>
    /// A code to connect WhatsApp from this account (the app's Settings, the web's Account): <c>confirmCode</c>,
    /// <c>confirmUrl</c> (the chat with "link 123456" typed in), <c>confirmByUtc</c>, <c>replaces</c>; 503
    /// <c>WHATSAPP_OFF</c>, 422 <c>WHATSAPP_START_TOO_MANY</c>.
    /// </summary>
    [HttpPost("link/start")]
    [EnableRateLimiting(AuthRateLimiting.Credentials)]
    public async Task<IActionResult> Start(CancellationToken ct)
    {
        Response.Headers.CacheControl = "private, no-store";
        return HandleResult(await _sender.Send(new StartWhatsAppLinkCommand(), ct));
    }

    [HttpGet("me")]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        Response.Headers.CacheControl = "private, no-store";
        return HandleResult(await _sender.Send(new GetMyWhatsAppQuery(), ct));
    }

    /// <summary>Unlinks the account's number; answers what <c>GET me</c> now says (its <c>lastChange</c> the disconnect).</summary>
    [HttpDelete("me")]
    public async Task<IActionResult> Unlink(CancellationToken ct)
    {
        Response.Headers.CacheControl = "private, no-store";
        return HandleResult(await _sender.Send(new UnlinkWhatsAppCommand(), ct));
    }
}
