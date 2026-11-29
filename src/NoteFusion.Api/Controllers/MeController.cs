using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NoteFusion.Api.Common;
using NoteFusion.Api.RateLimiting;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Me.Commands;
using NoteFusion.Application.Me.Queries;
using NoteFusion.Shared.Results;

namespace NoteFusion.Api.Controllers;

/// <summary>Form request payload for a profile picture upload.</summary>
public sealed class UpdateMyPictureRequest
{
    /// <summary>The new avatar (JPEG, PNG, or WebP).</summary>
    public required IFormFile Image { get; init; }
}

/// <summary>The current user's own profile (F: self-service profile).</summary>
[Authorize]
[Route("api/me")]
public sealed class MeController : ApiControllerBase
{
    private const long MaxPictureBytes = 5 * 1024 * 1024; // 5 MB — generous for a 512px avatar

    /// <summary>
    /// Headroom over <see cref="MaxPictureBytes"/> so an oversized upload trips the check below and
    /// comes back as a branded <c>ApiError</c> the app can display, instead of the bare 413 the
    /// framework returns when the transport limit itself is exceeded.
    /// </summary>
    private const long PictureRequestLimit = MaxPictureBytes + (1024 * 1024);

    private static readonly string[] AllowedPictureTypes = ["image/jpeg", "image/png", "image/webp"];

    private readonly ISender _sender;

    public MeController(ISender sender) => _sender = sender;

    /// <summary>Returns the authenticated user's profile.</summary>
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetMyProfileQuery(), ct));

    /// <summary>Updates the authenticated user's name and phone number.</summary>
    [HttpPut]
    public async Task<IActionResult> Update(UpdateMyProfileCommand command, CancellationToken ct)
        => HandleResult(await _sender.Send(command, ct));

    /// <summary>
    /// Replaces the authenticated user's profile picture. The upload is proxied through here rather
    /// than sent to the storage provider directly, so no storage credential ships in the app binary.
    /// </summary>
    [HttpPost("picture")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(PictureRequestLimit)]
    public async Task<IActionResult> UpdatePicture(
        [FromForm] UpdateMyPictureRequest request,
        CancellationToken ct)
    {
        var image = request.Image;

        // Zero bytes is not a JPEG/PNG/WebP either, so it shares the format error rather than
        // earning a fourth code the app would have to learn.
        if (image is null || image.Length == 0)
            return HandleResult(Result.Failure<MyProfileDto>(UserErrors.PictureUnsupportedType));

        if (image.Length > MaxPictureBytes)
            return HandleResult(Result.Failure<MyProfileDto>(UserErrors.PictureTooLarge));

        // ContentType arrives as a full media type and may carry parameters ("image/jpeg; …").
        var mediaType = image.ContentType?.Split(';')[0].Trim();
        if (mediaType is null || !AllowedPictureTypes.Contains(mediaType, StringComparer.OrdinalIgnoreCase))
            return HandleResult(Result.Failure<MyProfileDto>(UserErrors.PictureUnsupportedType));

        await using var stream = image.OpenReadStream();
        var command = new UpdateMyProfilePictureCommand(stream, image.FileName);
        return HandleResult(await _sender.Send(command, ct));
    }

    /// <summary>Clears the authenticated user's profile picture, restoring their initials.</summary>
    [HttpDelete("picture")]
    public async Task<IActionResult> RemovePicture(CancellationToken ct)
        => HandleResult(await _sender.Send(new RemoveMyProfilePictureCommand(), ct));

    /// <summary>
    /// The caller's email choices: <c>{founderNotes}</c>, false once they unsubscribed from the founder's notes
    /// (by the email's link or the app's switch). Mail about the account itself always goes.
    /// </summary>
    [HttpGet("email-preferences")]
    public async Task<IActionResult> EmailPreferences(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetMyEmailPreferencesQuery(), ct));

    /// <summary>Sets <c>founderNotes</c>; answers with the choices as they now stand.</summary>
    [HttpPut("email-preferences")]
    public async Task<IActionResult> SetEmailPreferences(SetMyEmailPreferencesCommand command, CancellationToken ct)
        => HandleResult(await _sender.Send(command, ct));

    /// <summary>
    /// "Help improve NoteFusion": <c>{helpImprove, kept}</c>, whether this account's recordings are kept for the engine's
    /// test set, and how many are kept now.
    /// </summary>
    [HttpGet("help-improve")]
    public async Task<IActionResult> HelpImprove(CancellationToken ct)
        => HandleResult(await _sender.Send(new Application.Transcriptions.Tuning.GetHelpImproveQuery(), ct));

    /// <summary>Turns it on or off; off deletes every recording kept for the account at once.</summary>
    [HttpPut("help-improve")]
    public async Task<IActionResult> SetHelpImprove(Application.Transcriptions.Tuning.SetHelpImproveCommand command, CancellationToken ct)
        => HandleResult(await _sender.Send(command, ct));

    /// <summary>
    /// "Security codes on WhatsApp too": <c>{available, enabled, number}</c>. Available only with WhatsApp codes set up and a
    /// linked number that has not sent STOP; the number masked.
    /// </summary>
    [HttpGet("security-codes")]
    public async Task<IActionResult> SecurityCodes(CancellationToken ct)
    {
        Response.Headers.CacheControl = "private, no-store";
        return HandleResult(await _sender.Send(new Application.Me.GetMySecurityCodesQuery(), ct));
    }

    /// <summary>
    /// Turns it off, or on with proof: <c>{enabled: true, password}</c> for an account with a password (422
    /// <c>AUTH_PASSWORD_REQUIRED</c> / <c>AUTH_CURRENT_PASSWORD_INCORRECT</c>, counted toward the sign-in lockout), a sign-in
    /// in the last 10 minutes for one without (403 <c>REAUTH_REQUIRED</c>), and a number linked a day ago or more (409
    /// <c>WHATSAPP_CODES_TOO_SOON</c>; <c>WHATSAPP_CODES_UNAVAILABLE</c> with none). Answers as for the GET.
    /// </summary>
    [HttpPut("security-codes")]
    [EnableRateLimiting(AuthRateLimiting.Credentials)]
    public async Task<IActionResult> SetSecurityCodes(Application.Me.SetMySecurityCodesCommand command, CancellationToken ct)
        => HandleResult(await _sender.Send(command, ct));

    /// <summary>
    /// "Tips for you": <c>{enabled, tip}</c>, Home's one suggestion for this account from its own activity (a failed take
    /// to try again, a sheet waiting, the week's free one, a habit worth starting), or no tip when there is nothing to say.
    /// <c>?targets=whatsapp</c>: this client opens the WhatsApp tip's link, so that tip may be chosen for it.
    /// </summary>
    [HttpGet("tip")]
    public async Task<IActionResult> Tip([FromQuery] string? targets, CancellationToken ct)
        => HandleResult(await _sender.Send(new Application.Me.Tips.GetMyTipQuery(Application.Me.Tips.UserTipTargets.Parse(targets)), ct));

    /// <summary>Turns the tips on or off for the account, on every device (<c>?targets=</c> as for the GET).</summary>
    [HttpPut("tip")]
    public async Task<IActionResult> SetTips(Application.Me.Tips.SetMyTipsCommand command, [FromQuery] string? targets, CancellationToken ct)
        => HandleResult(await _sender.Send(command with { Targets = Application.Me.Tips.UserTipTargets.Parse(targets) }, ct));

    /// <summary>
    /// Closes the authenticated user's account, taking their library with it. Irreversible;
    /// the current password is re-checked in the handler before anything is removed.
    /// </summary>
    [HttpDelete]
    [NoActivity]
    public async Task<IActionResult> Delete(DeleteMyAccountCommand command, CancellationToken ct)
        => HandleNoContent(await _sender.Send(command, ct));
}
