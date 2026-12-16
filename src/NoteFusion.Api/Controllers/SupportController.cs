using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using NoteFusion.Api.Auth;
using NoteFusion.Api.Common;
using NoteFusion.Api.RateLimiting;
using NoteFusion.Api.Realtime;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Support;
using NoteFusion.Shared.Results;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// Live support, the customer's side: their thread, a message, and the thread's live stream. Open to website visitors
/// (who send <c>X-Support-Key</c>, a random key their browser keeps) and to signed-in people (known by their token).
/// </summary>
[Route("api/support")]
[NoActivity]
public sealed class SupportController : ApiControllerBase
{
    public const string KeyHeader = "X-Support-Key";

    /// <summary>
    /// How long the typical reply time is remembered on this instance: it is the same for every caller, read from 60
    /// days of messages, and asked for by every page that draws the chat's home.
    /// </summary>
    public static readonly TimeSpan InfoLifetime = TimeSpan.FromMinutes(10);

    private const string InfoKey = "support:info";

    private readonly ISender _sender;
    private readonly IMemoryCache? _cache;

    public SupportController(ISender sender, IMemoryCache? cache = null)
    {
        _sender = sender;
        _cache = cache;
    }

    private string? Key => Request.Headers.TryGetValue(KeyHeader, out var v) ? v.ToString() : null;

    /// <summary>
    /// The signed-in caller's identity for Intercom's Messenger: the website's with no <c>platform</c>, the Android app's
    /// with <c>?platform=android</c> (null while that platform's secret is not set).
    /// </summary>
    [Authorize]
    [HttpGet("intercom")]
    public async Task<IActionResult> Intercom([FromQuery] string? platform, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetIntercomIdentityQuery(platform), ct));

    /// <summary>How quickly customers are answered (the median wait in minutes, null until five answers), for the chat's home.</summary>
    [AllowAnonymous]
    [HttpGet("info")]
    public async Task<IActionResult> Info(CancellationToken ct)
    {
        if (_cache is not null && _cache.TryGetValue(InfoKey, out SupportInfoDto? kept) && kept is not null)
            return Ok(kept);

        var info = await _sender.Send(new GetSupportInfoQuery(), ct);
        if (info.IsSuccess)
            _cache?.Set(InfoKey, info.Value, InfoLifetime);
        return HandleResult(info);
    }

    /// <summary>
    /// The caller's thread (newest 200 messages); <c>conversationId</c> null when they have not written yet. <c>?seen=false</c>
    /// when the chat is not in sight (the button's unread dot, a hidden tab): nothing is marked read.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("thread")]
    public async Task<IActionResult> Thread([FromQuery] bool seen = true, CancellationToken ct = default)
        => HandleResult(await _sender.Send(new GetSupportThreadQuery(Key, seen), ct));

    /// <summary>The caller is typing: the console shows it. Send at most every 3 s while typing; 204 whatever came of it.</summary>
    [AllowAnonymous]
    [HttpPost("typing")]
    [EnableRateLimiting(AuthRateLimiting.SupportTyping)]
    public async Task<IActionResult> Typing(CancellationToken ct)
        => HandleNoContent(await _sender.Send(new SupportCustomerTypingCommand(Key), ct));

    /// <summary>
    /// <c>{ body, source, path?, name?, email? }</c>: a message from the caller; source is "site", "web" or "app".
    /// 422 <c>SUPPORT_TOO_FAST</c> past fifteen in five minutes.
    /// </summary>
    [AllowAnonymous]
    [HttpPost("messages")]
    [EnableRateLimiting(AuthRateLimiting.Support)]
    public async Task<IActionResult> Send(SupportMessageRequest body, CancellationToken ct)
        => HandleResult(await _sender.Send(new SendSupportMessageCommand(
            body.Body, Key, body.Source ?? "site", body.Path, body.Name, body.Email), ct));

    /// <summary>
    /// Multipart <c>picture</c> (a JPEG, PNG or WebP of at most 5 MB, read for what its bytes are, never for its name or
    /// type) with the optional fields <c>body</c>, <c>source</c>, <c>path</c>, <c>name</c>, <c>email</c>: a message carrying a
    /// picture. 422 <c>SUPPORT_PICTURE_TYPE</c>, <c>SUPPORT_PICTURE_TOO_LARGE</c>, <c>SUPPORT_PICTURE_LIMIT</c> (ten a day),
    /// <c>SUPPORT_PICTURE_BUSY</c> (website visitors' pictures for the day, in all).
    /// </summary>
    [AllowAnonymous]
    [HttpPost("pictures")]
    [EnableRateLimiting(AuthRateLimiting.Support)]
    [RequestSizeLimit(SupportPictureUpload.RequestLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = SupportPictureUpload.RequestLimit)]
    public async Task<IActionResult> SendPicture([FromForm] SupportPictureForm form, CancellationToken ct)
    {
        var picture = await SupportPictureUpload.ReadAsync(form.Picture, ct);
        if (picture.IsFailure)
            return HandleResult(Result.Failure<SupportMessageDto>(picture.Error));
        return HandleResult(await _sender.Send(new SendSupportMessageCommand(
            form.Body, Key, form.Source ?? "site", form.Path, form.Name, form.Email, picture.Value), ct));
    }

    /// <summary>A picture in the caller's own thread, as the server's JPEG; 404 for any other.</summary>
    [AllowAnonymous]
    [HttpGet("pictures/{messageId:guid}")]
    public async Task<IActionResult> Picture(Guid messageId, CancellationToken ct)
    {
        var picture = await _sender.Send(new GetSupportPictureQuery(messageId, Key), ct);
        return picture.IsSuccess ? SupportPictureUpload.Serve(this, picture.Value) : HandleResult(picture);
    }

    /// <summary>
    /// The thread's live stream while the chat is open: <c>message</c> when either side writes (the client asks for the
    /// thread then), a ping every 20 s, closed after 10 minutes (the client opens another).
    /// </summary>
    [AllowAnonymous]
    [HttpGet("events")]
    public async Task<IActionResult> Events(
        [FromServices] IJobEvents events, [FromServices] ICurrentUser caller, [FromServices] IOptions<JsonOptions> json,
        [FromQuery] bool away, CancellationToken ct)
    {
        var thread = await _sender.Send(new GetSupportThreadQuery(Key, MarkRead: false), ct);
        if (thread.IsFailure || thread.Value.ConversationId is not { } id)
            return NotFound(new ApiError("SUPPORT_NOT_FOUND", "There is no conversation yet."));
        using (var watch = events.Watch(SupportRules.EventKey(id), caller.UserId is { } u ? $"user:{u}" : $"support:{id}", away))
        {
            if (watch is null)
                return StatusCode(StatusCodes.Status429TooManyRequests, new ApiError(
                    "JOB_STREAMS_FULL", "Too many live views are open at once. Close one and try again."));
            // Online while it is held (and in sight); the console hears both ends, and "last seen" is when it closed.
            if (!away)
                await _sender.Send(new SupportCustomerPresenceCommand(Key), ct);
            await JobEventStream.WriteAsync(Response, SupportRules.EventKey(id), watch, json.Value.JsonSerializerOptions, ct);
        }
        if (!away)
            await _sender.Send(new SupportCustomerPresenceCommand(Key), CancellationToken.None);
        return new EmptyResult();
    }
}

public sealed record SupportMessageRequest(string? Body, string? Source, string? Path, string? Name, string? Email);

/// <summary>The customer's picture form; <see cref="Picture"/> is read for its bytes alone.</summary>
public sealed class SupportPictureForm
{
    public IFormFile? Picture { get; set; }
    public string? Body { get; set; }
    public string? Source { get; set; }
    public string? Path { get; set; }
    public string? Name { get; set; }
    public string? Email { get; set; }
}

/// <summary>The console's picture form.</summary>
public sealed class AdminSupportPictureForm
{
    public IFormFile? Picture { get; set; }
    public string? Body { get; set; }
}

/// <summary>Reading an uploaded support picture and handing a kept one out, the same on both sides of the chat.</summary>
internal static class SupportPictureUpload
{
    /// <summary>The whole request's ceiling: the picture's limit and room for the form's few words and boundaries.</summary>
    public const long RequestLimit = SupportPictureRules.MaxUploadBytes + 64 * 1024;

    /// <summary>
    /// The upload's bytes, at most <see cref="SupportPictureRules.MaxUploadBytes"/>. Its name and Content-Type are ignored: the
    /// command reads the bytes for what they are.
    /// </summary>
    public static async Task<Result<byte[]>> ReadAsync(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return SupportErrors.PictureType;
        if (file.Length > SupportPictureRules.MaxUploadBytes)
            return SupportErrors.PictureTooLarge;
        var bytes = new byte[file.Length];
        await using var stream = file.OpenReadStream();
        await stream.ReadExactlyAsync(bytes, ct);
        return bytes;
    }

    /// <summary>
    /// A kept picture: always the server's JPEG, declared as such and never to be read as anything else (the API's own
    /// headers add nosniff and a policy that runs nothing). Kept by the reader's browser alone; it never changes.
    /// </summary>
    public static IActionResult Serve(ControllerBase controller, byte[] jpeg)
    {
        var headers = controller.Response.Headers;
        headers.CacheControl = "private, max-age=604800, immutable";
        headers.ContentDisposition = "inline; filename=\"picture.jpg\"";
        headers["Cross-Origin-Resource-Policy"] = "same-site";
        return controller.File(jpeg, "image/jpeg");
    }
}

/// <summary>Live support, the console's side: the inbox, a thread, an answer, close and reopen.</summary>
[Authorize(Policy = AuthorizationPolicies.Admin)]
[Route("api/admin/support")]
public sealed class AdminSupportController : ApiControllerBase
{
    private readonly ISender _sender;

    public AdminSupportController(ISender sender) => _sender = sender;

    [HttpGet("conversations")]
    public async Task<IActionResult> Inbox([FromQuery] bool closed = true, CancellationToken ct = default)
        => HandleResult(await _sender.Send(new GetSupportInboxQuery(closed), ct));

    /// <summary>Threads with something unread: the nav badge.</summary>
    [HttpGet("unread")]
    public async Task<IActionResult> Unread(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetSupportUnreadQuery(), ct));

    [HttpGet("conversations/{id:guid}")]
    public async Task<IActionResult> Conversation(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetSupportConversationQuery(id), ct));

    [HttpPost("conversations/{id:guid}/messages")]
    public async Task<IActionResult> Reply(Guid id, AdminSupportReplyRequest body, CancellationToken ct)
        => HandleResult(await _sender.Send(new ReplySupportCommand(id, body.Body), ct));

    /// <summary>Multipart <c>picture</c> and an optional <c>body</c>: an answer carrying a picture, checked as a customer's is.</summary>
    [HttpPost("conversations/{id:guid}/pictures")]
    [RequestSizeLimit(SupportPictureUpload.RequestLimit)]
    [RequestFormLimits(MultipartBodyLengthLimit = SupportPictureUpload.RequestLimit)]
    public async Task<IActionResult> ReplyWithPicture(Guid id, [FromForm] AdminSupportPictureForm form, CancellationToken ct)
    {
        var picture = await SupportPictureUpload.ReadAsync(form.Picture, ct);
        if (picture.IsFailure)
            return HandleResult(Result.Failure<SupportMessageDto>(picture.Error));
        return HandleResult(await _sender.Send(new ReplySupportCommand(id, form.Body, picture.Value), ct));
    }

    /// <summary>A picture in any thread.</summary>
    [HttpGet("pictures/{messageId:guid}")]
    public async Task<IActionResult> Picture(Guid messageId, CancellationToken ct)
    {
        var picture = await _sender.Send(new GetAdminSupportPictureQuery(messageId), ct);
        return picture.IsSuccess ? SupportPictureUpload.Serve(this, picture.Value) : HandleResult(picture);
    }

    /// <summary>The admin is typing an answer: the customer's open chat shows it. At most every 3 s while typing.</summary>
    [HttpPost("conversations/{id:guid}/typing")]
    public async Task<IActionResult> Typing(Guid id, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new SupportAdminTypingCommand(id), ct));

    /// <summary>Claude's draft of the next reply, for the admin to edit and send; nothing is sent or saved.</summary>
    [HttpPost("conversations/{id:guid}/draft")]
    public async Task<IActionResult> Draft(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new DraftSupportReplyCommand(id), ct));

    [HttpPost("conversations/{id:guid}/close")]
    public async Task<IActionResult> Close(Guid id, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new SetSupportClosedCommand(id, true), ct));

    [HttpPost("conversations/{id:guid}/reopen")]
    public async Task<IActionResult> Reopen(Guid id, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new SetSupportClosedCommand(id, false), ct));
}

public sealed record AdminSupportReplyRequest(string? Body);
