using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using NoteFusion.Api.Common;
using NoteFusion.Api.RateLimiting;
using NoteFusion.Api.Realtime;
using NoteFusion.Application.Assistant;
using NoteFusion.Application.Common.Interfaces;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// Notes, the in-app assistant: the credits and conversations, a conversation (opened on a sheet or not), a message (with a photo
/// or PDF of a page), the conversation's live stream, and a proposal applied or dismissed. While Notes is off, or in phase 1 for
/// anyone the database does not call an Admin, every route answers 404 <c>ASSISTANT_OFF</c>.
/// </summary>
[Authorize]
[Route("api/assistant")]
public sealed class AssistantController : ApiControllerBase
{
    /// <summary>A page: the Sheet music tab's 25 MB.</summary>
    private const long MaxPageBytes = 25 * 1024 * 1024;

    private readonly ISender _sender;

    public AssistantController(ISender sender) => _sender = sender;

    /// <summary>The credits and the newest conversations.</summary>
    [HttpGet]
    public async Task<IActionResult> Home(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetAssistantHomeQuery(), ct));

    /// <summary><c>{ sheetId? }</c>: a new conversation, about that sheet when given (the caller's own, or their choir's).</summary>
    [HttpPost("conversations")]
    [EnableRateLimiting(AuthRateLimiting.Assistant)]
    public async Task<IActionResult> Start(
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] StartAssistantConversationRequest? body, CancellationToken ct)
        => HandleResult(await _sender.Send(new StartAssistantConversationCommand(body?.SheetId), ct));

    [HttpGet("conversations/{id:guid}")]
    public async Task<IActionResult> Thread(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetAssistantThreadQuery(id), ct));

    /// <summary>
    /// The conversation, hidden for good with what was said in it and its pages (its turns still count the credits they used);
    /// 409 <c>ASSISTANT_BUSY</c> while one is being answered.
    /// </summary>
    [HttpDelete("conversations/{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new DeleteAssistantConversationCommand(id), ct));

    /// <summary>
    /// Multipart <c>text</c>, <c>page?</c> (JPG, PNG, WebP or PDF) and <c>notation?</c> ("staff" or "solfa"): 202 with the turn,
    /// queued. A page is sent for transcription first, and a refusal there is this message's, with its own code.
    /// </summary>
    [HttpPost("conversations/{id:guid}/messages")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxPageBytes)]
    [EnableRateLimiting(AuthRateLimiting.Assistant)]
    [NoActivity]
    public async Task<IActionResult> Send(Guid id, [FromForm] AssistantMessageForm form, CancellationToken ct)
    {
        await using var page = form.Page is { Length: > 0 } file ? file.OpenReadStream() : null;
        var sent = await _sender.Send(new SendAssistantMessageCommand(
            id, form.Text ?? "", page, form.Page?.FileName, form.Page?.ContentType, form.Notation), ct);
        return sent.IsSuccess ? Accepted(sent.Value) : HandleResult(sent);
    }

    /// <summary>
    /// The conversation's live stream while it is open: <c>turn</c> when one of its turns starts, moves on or ends (the client
    /// reads the thread then), a ping every 20 s, closed after 10 minutes (the client opens another).
    /// </summary>
    [HttpGet("conversations/{id:guid}/events")]
    public async Task<IActionResult> Events(
        Guid id, [FromServices] IJobEvents events, [FromServices] ICurrentUser caller, [FromServices] IOptions<JsonOptions> json,
        [FromQuery] bool away, CancellationToken ct)
    {
        var thread = await _sender.Send(new GetAssistantThreadQuery(id), ct);
        if (thread.IsFailure)
            return HandleResult(thread);
        using var watch = events.Watch(AssistantEvents.Key(id), $"user:{caller.UserId}", away);
        if (watch is null)
            return StatusCode(StatusCodes.Status429TooManyRequests, new ApiError(
                "JOB_STREAMS_FULL", "Too many live views are open at once. Close one and try again."));
        await JobEventStream.WriteAsync(Response, AssistantEvents.Key(id), watch, json.Value.JsonSerializerOptions, ct);
        return new EmptyResult();
    }

    /// <summary>The owner applied the proposal (the sheet was changed through Fix a note first).</summary>
    [HttpPost("proposals/{id:guid}/applied")]
    [EnableRateLimiting(AuthRateLimiting.Assistant)]
    public async Task<IActionResult> Applied(Guid id, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new DecideAssistantProposalCommand(id, Applied: true), ct));

    [HttpPost("proposals/{id:guid}/dismissed")]
    [EnableRateLimiting(AuthRateLimiting.Assistant)]
    public async Task<IActionResult> Dismissed(Guid id, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new DecideAssistantProposalCommand(id, Applied: false), ct));
}

public sealed record StartAssistantConversationRequest(Guid? SheetId);

/// <summary>Multipart body of a message to Notes.</summary>
public sealed class AssistantMessageForm
{
    public string? Text { get; init; }

    /// <summary>A photo (JPG, PNG, WebP) or PDF of a page.</summary>
    public IFormFile? Page { get; init; }

    /// <summary>"staff" (or nothing) or "solfa": how the page is written.</summary>
    public string? Notation { get; init; }
}
