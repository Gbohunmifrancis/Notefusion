using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Auth;
using NoteFusion.Api.Common;
using NoteFusion.Application.Assistant;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The console's hand on Notes misuse: the accounts that need a look, the words of only the requests Claude declined, and an
/// account's Notes switched off, back on, or its automatic pause cleared. Reading the words and every change want a fresh
/// unlock and are written to the audit log; the list is names and counts only. An unknown account is 404 on every route.
/// Numbers of use and cost are <c>GET /api/admin/analytics/assistant</c>.
/// </summary>
[Authorize(Policy = AuthorizationPolicies.Admin)]
[Route("api/admin/assistant")]
public sealed class AdminAssistantController : ApiControllerBase
{
    private readonly ISender _sender;

    public AdminAssistantController(ISender sender) => _sender = sender;

    /// <summary>
    /// Accounts with a request Claude declined in the last 30 days or a restriction: id, name, email, declined in 24 hours and
    /// 30 days, the newest, paused (until when), blocked and why. The paused first.
    /// </summary>
    [HttpGet("flags")]
    public async Task<IActionResult> Flags(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetAssistantFlagsQuery(), ct));

    /// <summary>
    /// The account's requests Claude declined in the last 30 days, newest first, at most 50: when, the words asked and when their
    /// conversation was started; one whose conversation was deleted shows as removed. Nothing else of any conversation (not its
    /// title), never an answer.
    /// </summary>
    [HttpGet("flags/{userId:guid}/declined")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Declined(Guid userId, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetAssistantDeclinedQuery(userId), ct));

    /// <summary><c>{ reason }</c> (1 to 300 characters): switches Notes off on the account. 204.</summary>
    [HttpPut("users/{userId:guid}/block")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Block(Guid userId, BlockAssistantRequest body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new BlockAssistantCommand(userId, body.Reason), ct));

    /// <summary>Switches Notes back on for the account. 204.</summary>
    [HttpDelete("users/{userId:guid}/block")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Unblock(Guid userId, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new UnblockAssistantCommand(userId), ct));

    /// <summary>Clears the account's automatic pause: the requests declined until now no longer count. 204.</summary>
    [HttpPost("users/{userId:guid}/clear-pause")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> ClearPause(Guid userId, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new ClearAssistantPauseCommand(userId), ct));
}

/// <summary>JSON body of <c>PUT /api/admin/assistant/users/{userId}/block</c>.</summary>
public sealed record BlockAssistantRequest(string? Reason);
