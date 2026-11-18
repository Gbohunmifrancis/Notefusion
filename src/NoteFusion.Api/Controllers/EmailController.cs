using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Common;
using NoteFusion.Application.Outreach.Commands;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The unsubscribe link in the founder's notes and the offer emails. Anonymous by design: whoever reads the email clicks it without
/// signing in, and the signed token is the credential. GET is the link in the footer and only asks: mail
/// scanners and link previews open every link in an email, and a GET that unsubscribed did it for people who
/// never chose to. The page's button POSTs to <c>unsubscribe/confirm</c>, which does it. POST <c>unsubscribe</c>
/// is the mail client's own one-click unsubscribe (RFC 8058, the List-Unsubscribe-Post header) and answers
/// with an empty 200.
/// </summary>
[AllowAnonymous]
[Route("api/email")]
public sealed class EmailController : ApiControllerBase
{
    private readonly ISender _sender;

    public EmailController(ISender sender) => _sender = sender;

    [HttpGet("unsubscribe")]
    [Produces("text/html")]
    public IActionResult Unsubscribe([FromQuery] string? token)
        => Page(StatusCodes.Status200OK, "Stop notes and offers from NoteFusion?",
            "Receipts, password resets and other emails about your account still arrive.", confirmToken: token ?? string.Empty);

    /// <summary>The page's button: unsubscribes, and says so (or that the link did not work).</summary>
    [HttpPost("unsubscribe/confirm")]
    [Produces("text/html")]
    public async Task<IActionResult> ConfirmUnsubscribe([FromQuery] string? token, CancellationToken ct)
    {
        var result = await _sender.Send(new UnsubscribeEmailCommand(token), ct);
        return result.IsSuccess
            ? Page(StatusCodes.Status200OK, "You're unsubscribed",
                "You won't get notes and offers from NoteFusion again. Receipts, password resets and other emails about your account still arrive.")
            : Page(StatusCodes.Status400BadRequest, "That link didn't work", result.Error.Message);
    }

    [HttpPost("unsubscribe")]
    public async Task<IActionResult> OneClickUnsubscribe([FromQuery] string? token, CancellationToken ct)
    {
        var result = await _sender.Send(new UnsubscribeEmailCommand(token), ct);
        return result.IsSuccess ? Ok() : BadRequest();
    }

    private ContentResult Page(int status, string heading, string message, string? confirmToken = null)
        => PlainPage.Render(Response, status, heading, [message],
            confirmToken is null ? [] : [new PlainPageButton("Unsubscribe", $"/api/email/unsubscribe/confirm?token={Uri.EscapeDataString(confirmToken)}")]);
}
