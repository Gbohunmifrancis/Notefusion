using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Auth;
using NoteFusion.Api.Common;
using NoteFusion.Application.Admin.Security;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The console's Security page: every admin account's signed-in sessions (device, address and where it appears to be),
/// and the ways to put an intruder out. Admins only; every action behind a fresh unlock and in the audit log.
/// </summary>
[Authorize(Policy = AuthorizationPolicies.Admin)]
[Route("api/admin/security")]
public sealed class AdminSecurityController : ApiControllerBase
{
    private readonly ISender _sender;

    public AdminSecurityController(ISender sender) => _sender = sender;

    /// <summary>Every admin account, its sessions signed in now (the caller's marked <c>current</c>) and those ended in the last 7 days.</summary>
    [HttpGet("sessions")]
    public async Task<IActionResult> Sessions(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetAdminSessionsQuery(), ct));

    /// <summary>Ends one session: its refresh tokens revoked, its access tokens refused from the next request.</summary>
    [HttpPost("sessions/{id:guid}/end")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> End(Guid id, SecurityReasonBody? body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new EndAdminSessionCommand(id, body?.Reason), ct));

    /// <summary>Ends one session and blocks its address from the admin routes and admin accounts for 30 days.</summary>
    [HttpPost("sessions/{id:guid}/block")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Block(Guid id, SecurityReasonBody? body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new BlockAdminSessionAddressCommand(id, body?.Reason), ct));

    /// <summary>Signs an admin account out everywhere: every session and token it holds ended at once.</summary>
    [HttpPost("admins/{userId:guid}/sign-out-everywhere")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> SignOutEverywhere(Guid userId, SecurityReasonBody? body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new SignOutAdminEverywhereCommand(userId, body?.Reason), ct));

    /// <summary>
    /// Locks an admin account down: every session ended, devices retired, the password reset (a link to its inbox); with
    /// <c>sessionId</c>, that session's address blocked and the passkeys added since it began removed.
    /// </summary>
    [HttpPost("admins/{userId:guid}/lockdown")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Lockdown(Guid userId, LockdownBody? body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new LockDownAdminCommand(userId, body?.SessionId), ct));
}

public sealed record SecurityReasonBody(string? Reason);

public sealed record LockdownBody(Guid? SessionId);
