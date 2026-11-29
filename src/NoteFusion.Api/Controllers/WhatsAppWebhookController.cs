using System.Text;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Common;
using NoteFusion.Application.WhatsApp;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// Meta's webhook for NoteFusion's WhatsApp number. GET is Meta checking the address (our verify token echoed back as its
/// challenge); POST is a delivery of messages and status reports, signed with the app secret over the exact bytes
/// (<c>X-Hub-Signature-256</c>), checked before anything is read. A signed delivery is stored and answered 200 at once
/// (also when it holds nothing we read, so Meta does not retry junk); the replies are the worker's. 404 for both while
/// WhatsApp is not set up. Anonymous by design: Meta authenticates by signature.
/// </summary>
[AllowAnonymous]
[ApiController]
[Route("api/whatsapp/webhook")]
public sealed class WhatsAppWebhookController : ControllerBase
{
    internal const long MaxBodyBytes = 1024 * 1024;

    private readonly ISender _sender;
    private readonly WhatsAppSettings _settings;
    private readonly ILogger<WhatsAppWebhookController> _logger;

    public WhatsAppWebhookController(ISender sender, WhatsAppSettings settings, ILogger<WhatsAppWebhookController> logger)
    {
        _sender = sender;
        _settings = settings;
        _logger = logger;
    }

    [HttpGet]
    public IActionResult Verify(
        [FromQuery(Name = "hub.mode")] string? mode,
        [FromQuery(Name = "hub.challenge")] string? challenge,
        [FromQuery(Name = "hub.verify_token")] string? verifyToken)
    {
        if (!_settings.Ready)
            return NotFound();
        var tokenMatches = verifyToken is not null && System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(verifyToken), Encoding.UTF8.GetBytes(_settings.VerifyToken));
        if (mode != "subscribe" || !tokenMatches || string.IsNullOrEmpty(challenge) || challenge.Length > 200)
            return StatusCode(StatusCodes.Status403Forbidden);
        return Content(challenge, "text/plain", Encoding.UTF8);
    }

    [HttpPost]
    [RequestSizeLimit(MaxBodyBytes)]
    [NoActivity]
    public async Task<IActionResult> Receive(CancellationToken ct)
    {
        if (!_settings.Ready)
            return NotFound();

        // The bytes as sent: the signature is over them exactly, so no model binding re-serialises the body.
        byte[] body;
        using (var buffer = new MemoryStream())
        {
            await Request.Body.CopyToAsync(buffer, ct);
            body = buffer.ToArray();
        }
        if (!WhatsAppSignature.IsValid(body, Request.Headers[WhatsAppSignature.Header].ToString(), _settings.AppSecret))
            return StatusCode(StatusCodes.Status401Unauthorized);

        try
        {
            await _sender.Send(new IngestWhatsAppWebhookCommand(Encoding.UTF8.GetString(body)), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Not stored: a 503, which Meta retries, rather than a 200 that would drop the delivery.
            _logger.LogError(ex, "A WhatsApp webhook delivery could not be stored.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        return Ok();
    }
}
