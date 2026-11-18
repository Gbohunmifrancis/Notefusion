using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NoteFusion.Api.Common;
using NoteFusion.Api.RateLimiting;
using NoteFusion.Application.Admin.Security;
using NoteFusion.Core.Entities;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The links in the admins' security emails (<see cref="AdminSecurityNotices"/>). Anonymous by design: the random,
/// single-use token is the credential, and it reaches only the inbox it was sent to. A GET only shows the page (mail
/// scanners open every link); the page's buttons POST the answer.
/// </summary>
[AllowAnonymous]
[Route("api/security")]
[EnableRateLimiting(AuthRateLimiting.Credentials)]
public sealed class SecurityController : ApiControllerBase
{
    private readonly ISender _sender;

    public SecurityController(ISender sender) => _sender = sender;

    /// <summary>"Was this you?" for a sign-in to an admin account from a new device or network.</summary>
    [HttpGet("sign-ins/{token}")]
    [Produces("text/html")]
    public async Task<IActionResult> SignIn(string token, CancellationToken ct)
    {
        var ask = await _sender.Send(new GetAdminSignInAskQuery(token), ct);
        if (ask.IsFailure)
            return Page(StatusCodes.Status404NotFound, "That link didn't work", ask.Error.Message);
        var a = ask.Value;
        var facts = $"{a.Device}, signed in with {Method(a.Method)}, {a.AtUtc:ddd d MMM yyyy, HH:mm} UTC, to {a.Admin}'s admin account.";
        if (!a.CanAnswer)
            return a.Status switch
            {
                AdminSignInStatus.Confirmed => Page(StatusCodes.Status200OK, "You said this was you", facts, "This device and network are known now."),
                AdminSignInStatus.Denied => Page(StatusCodes.Status200OK, "This account was secured", facts,
                    "Every session was signed out and the password reset. Sign back in with your passkey, or choose a new password from the reset email."),
                _ => Page(StatusCodes.Status410Gone, "This link has run out", facts, "If this wasn't you, change your password and remove any passkey you don't recognise in the console's Settings."),
            };
        var path = $"/api/security/sign-ins/{Uri.EscapeDataString(token)}";
        return PlainPage.Render(Response, StatusCodes.Status200OK, "Was this you?",
            [facts, "If it wasn't, we'll sign out every session at once, reset the password (a link goes to your inbox) and keep that address away from the admin routes for 30 days. You get back in with your passkey."],
            new PlainPageButton("No, secure my account", $"{path}/no"),
            new PlainPageButton("Yes, it was me", $"{path}/yes", Secondary: true));
    }

    [HttpPost("sign-ins/{token}/yes")]
    [Produces("text/html")]
    public Task<IActionResult> Mine(string token, CancellationToken ct) => Answer(token, itWasMe: true, ct);

    [HttpPost("sign-ins/{token}/no")]
    [Produces("text/html")]
    public Task<IActionResult> NotMine(string token, CancellationToken ct) => Answer(token, itWasMe: false, ct);

    private async Task<IActionResult> Answer(string token, bool itWasMe, CancellationToken ct)
    {
        var result = await _sender.Send(new AnswerAdminSignInCommand(token, itWasMe), ct);
        if (result.IsFailure)
            return Page(StatusCodes.Status400BadRequest, "That link didn't work", result.Error.Message);
        return itWasMe
            ? Page(StatusCodes.Status200OK, "Thanks, it was you", "This device and network won't be asked about again.")
            : Page(StatusCodes.Status200OK, "Your account is secured",
                "Every session was signed out, remembered browsers and phone keys retired, and the password reset: a link to choose a new one is in your inbox. That address can't reach the admin routes for 30 days. Sign back in with your passkey.");
    }

    /// <summary>Block an address that probed the admin routes.</summary>
    [HttpGet("blocks/{token}")]
    [Produces("text/html")]
    public async Task<IActionResult> Block(string token, CancellationToken ct)
    {
        var ask = await _sender.Send(new GetBlockAskQuery(token), ct);
        if (ask.IsFailure)
            return Page(StatusCodes.Status404NotFound, "That link didn't work", ask.Error.Message);
        var a = ask.Value;
        var what = $"{a.Reason}, {a.CreatedAtUtc:ddd d MMM yyyy, HH:mm} UTC.";
        if (a.Blocked)
            return Page(StatusCodes.Status200OK, "This address is blocked", what, "It can't reach the admin routes or any admin account for 30 days.");
        if (!a.CanBlock)
            return Page(StatusCodes.Status410Gone, "This link has run out", what);
        return PlainPage.Render(Response, StatusCodes.Status200OK, "Block this address?",
            [what, "Nothing got in. Blocked, it can't reach the admin routes or sign in to any admin account for 30 days; everyone else on the site is unaffected."],
            new PlainPageButton("Block it for 30 days", $"/api/security/blocks/{Uri.EscapeDataString(token)}/block"));
    }

    [HttpPost("blocks/{token}/block")]
    [Produces("text/html")]
    public async Task<IActionResult> StartBlock(string token, CancellationToken ct)
    {
        var result = await _sender.Send(new StartBlockCommand(token), ct);
        return result.IsSuccess
            ? Page(StatusCodes.Status200OK, "Blocked", "That address can't reach the admin routes or any admin account for 30 days.")
            : Page(StatusCodes.Status400BadRequest, "That link didn't work", result.Error.Message);
    }

    private ContentResult Page(int status, string heading, params string[] paragraphs)
        => PlainPage.Render(Response, status, heading, paragraphs);

    private static string Method(string method) => method switch
    {
        "passkey" => "a passkey",
        "google" => "Google",
        "email_code" => "an emailed code",
        _ => "the password",
    };
}
