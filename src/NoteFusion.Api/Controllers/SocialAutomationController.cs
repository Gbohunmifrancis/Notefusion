using System.Security.Cryptography;
using System.Text;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Social;
using NoteFusion.Application.Social.Commands;
using NoteFusion.Shared.Results;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The scheduled video run's door (<c>.github/workflows/social-video.yml</c>): no account, the one key
/// <c>X-Social-Automation-Key</c> (<c>Social__AutomationKey</c>). It can only hand over a video, which goes to TikTok
/// (posted outright with <c>Social__TikTokDirectPost</c>, else an inbox draft) or waits as a Ready video on the Social
/// page, and read the recent captions. Unset or short, the
/// door answers 404; a wrong key 401.
/// </summary>
[AllowAnonymous]
[Route("api/social/automation")]
public sealed class SocialAutomationController : ApiControllerBase
{
    public const string KeyHeader = "X-Social-Automation-Key";
    private const long UploadLimit = (SocialUploads.VideoMegabytes + 1) * 1024L * 1024;

    private readonly ISender _sender;
    private readonly SocialSettings _settings;

    public SocialAutomationController(ISender sender, SocialSettings settings)
    {
        _sender = sender;
        _settings = settings;
    }

    [HttpGet("recent")]
    public async Task<IActionResult> Recent(CancellationToken ct)
        => Refused() ?? HandleResult(await _sender.Send(new GetRecentSocialCaptionsQuery(), ct));

    /// <summary>
    /// One MP4 (multipart <c>file</c>) and its <c>caption</c>: a TikTok post while TikTok takes more today, else a Ready
    /// video on the Social page (the answer's <c>ready</c>). <c>tiktok-drafts</c> is the first name it had.
    /// </summary>
    [HttpPost("videos")]
    [HttpPost("tiktok-drafts")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(UploadLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = UploadLimit)]
    public async Task<IActionResult> TikTokDraft([FromForm] SocialAutomationForm form, CancellationToken ct)
    {
        if (Refused() is { } refused)
            return refused;
        if (form.File is not { Length: > 0 } file)
            return HandleResult(Result.Failure<SocialPostDto>(SocialErrors.AutomationVideoOnly));
        await using var stream = file.OpenReadStream();
        return HandleResult(await _sender.Send(
            new CreateAutomaticTikTokDraftCommand(stream, file.ContentType ?? string.Empty, file.Length, form.Caption), ct));
    }

    /// <summary>Null when the key is right; else the answer to give.</summary>
    private IActionResult? Refused()
    {
        if (!_settings.AutomationReady)
            return NotFound();
        var given = Request.Headers[KeyHeader].ToString();
        return KeyMatches(given, _settings.AutomationKey) ? null : Unauthorized();
    }

    /// <summary>Compared as SHA-256 digests in fixed time, so neither the length nor the content leaks through timing.</summary>
    public static bool KeyMatches(string given, string expected)
    {
        if (string.IsNullOrEmpty(given) || string.IsNullOrEmpty(expected))
            return false;
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(given)), SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
    }
}

public sealed class SocialAutomationForm
{
    public IFormFile? File { get; set; }
    public string? Caption { get; set; }
}
