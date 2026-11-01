using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Auth;
using NoteFusion.Api.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Application.Social;
using NoteFusion.Application.Social.Commands;
using NoteFusion.Application.Social.Drafting;
using NoteFusion.Shared.Results;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The console's Social page: NoteFusion's Instagram and TikTok accounts, and posts scheduled to them. Admins only,
/// behind the console lock; connecting, disconnecting, scheduling and retrying also want a fresh unlock (a post goes
/// out in NoteFusion's name). Every change is written to the audit log.
/// </summary>
[Authorize(Policy = AuthorizationPolicies.Admin)]
[Route("api/admin/social")]
public sealed class AdminSocialController : ApiControllerBase
{
    /// <summary>A video's limit and the form around it.</summary>
    private const long UploadLimit = (SocialUploads.VideoMegabytes + 1) * 1024L * 1024;

    private readonly ISender _sender;

    public AdminSocialController(ISender sender) => _sender = sender;

    /// <summary>Both platforms' connections and the latest posts.</summary>
    [HttpGet]
    public async Task<IActionResult> Overview(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetSocialOverviewQuery(), ct));

    /// <summary>The platform's sign-in address; the console opens it and the platform returns to the API.</summary>
    [HttpPost("connect/{platform}")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Connect(string platform, CancellationToken ct)
        => HandleResult(await _sender.Send(new StartSocialConnectCommand(platform), ct));

    [HttpDelete("connections/{platform}")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Disconnect(string platform, CancellationToken ct)
        => HandleResult(await _sender.Send(new DisconnectSocialAccountCommand(platform), ct));

    /// <summary>One photo or video for a post (multipart field <c>file</c>).</summary>
    [HttpPost("media")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(UploadLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = UploadLimit)]
    public async Task<IActionResult> Upload([FromForm] SocialUploadForm form, CancellationToken ct)
    {
        if (form.File is not { Length: > 0 } file)
            return HandleResult(Result.Failure<SocialMediaDto>(SocialErrors.NoMedia));
        await using var stream = file.OpenReadStream();
        return HandleResult(await _sender.Send(new UploadSocialMediaCommand(stream, file.ContentType ?? string.Empty, file.Length), ct));
    }

    /// <summary>Claude drafts a post from an idea (hooks, caption, on-screen text, script, shots, slides). Nothing is saved.</summary>
    [HttpPost("drafts")]
    public async Task<IActionResult> Draft(SocialDraftBody body, CancellationToken ct)
        => HandleResult(await _sender.Send(new DraftSocialPostCommand(body.Idea, body.Format, body.Platforms), ct));

    /// <summary>Draws cards (one flyer, or a carousel's slides) as images and stores them for a post.</summary>
    [HttpPost("slides")]
    public async Task<IActionResult> Slides(SocialSlidesBody body, CancellationToken ct)
        => HandleResult(await _sender.Send(new RenderSocialSlidesCommand(body.Slides, body.Theme), ct));

    /// <summary>Schedules a post, or posts it now when no time is given.</summary>
    [HttpPost("posts")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Schedule(SocialPostBody body, CancellationToken ct)
        => HandleResult(await _sender.Send(
            new ScheduleSocialPostCommand(body.Caption, body.MediaKeys ?? [], body.Platforms ?? [], body.ScheduledAtUtc), ct));

    /// <summary>Cancels what has not gone out yet.</summary>
    [HttpDelete("posts/{id:guid}")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new CancelSocialPostCommand(id), ct));

    /// <summary>Starts the failed platforms' copies again.</summary>
    /// <summary>Sends a Ready video (the scheduled run's, past TikTok's daily drafts) to the platforms chosen, now.</summary>
    [HttpPost("posts/{id:guid}/send")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Send(Guid id, SocialSendBody body, CancellationToken ct)
        => HandleResult(await _sender.Send(new SendReadySocialPostCommand(id, body.Platforms ?? []), ct));

    [HttpPost("posts/{id:guid}/retry")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Retry(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new RetrySocialPostCommand(id), ct));
}

public sealed class SocialUploadForm
{
    public IFormFile? File { get; set; }
}

public sealed record SocialDraftBody(string? Idea, string? Format, IReadOnlyList<string>? Platforms);

public sealed record SocialSendBody(IReadOnlyList<string>? Platforms);

public sealed record SocialSlidesBody(IReadOnlyList<SocialSlide>? Slides, string? Theme);

public sealed record SocialPostBody(
    string? Caption, IReadOnlyList<string>? MediaKeys, IReadOnlyList<string>? Platforms, DateTime? ScheduledAtUtc);

/// <summary>
/// Where Instagram and TikTok send the browser back after an admin signs in to connect an account. Anonymous: the
/// signed, single-use <c>state</c> names the admin and the platform. Always ends on the console's Social page, saying
/// whether it worked.
/// </summary>
[AllowAnonymous]
[Route("api/social/oauth")]
public sealed class SocialOAuthController : ControllerBase
{
    private readonly ISender _sender;
    private readonly SocialSettings _settings;

    public SocialOAuthController(ISender sender, SocialSettings settings)
    {
        _sender = sender;
        _settings = settings;
    }

    [HttpGet("{platform}/callback")]
    public async Task<IActionResult> Callback(string platform, [FromQuery] string? code, [FromQuery] string? state,
        [FromQuery] string? error, CancellationToken ct)
    {
        var done = await _sender.Send(new CompleteSocialConnectCommand(platform, code, state, error), ct);
        var page = $"{_settings.ConsoleUrl.TrimEnd('/')}/social";
        return Redirect(done.IsSuccess
            ? $"{page}?connected={done.Value.ToString().ToLowerInvariant()}"
            : $"{page}?connectError={Uri.EscapeDataString(done.Error.Message)}");
    }
}
