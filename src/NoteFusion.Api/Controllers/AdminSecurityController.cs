using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NoteFusion.Api.Auth;
using NoteFusion.Api.Common;
using NoteFusion.Api.RateLimiting;
using NoteFusion.Application.Admin.Security;
using NoteFusion.Application.Auth.Commands;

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

    /// <summary>Whether only the caller's account may use the admin routes ("Only my account can open the console").</summary>
    /// <summary>
    /// The signed-in admin's own password, changed behind a fresh unlock (the passkey, for an admin who has one), which
    /// stands in for the emailed code. Returns a fresh token pair for this console.
    /// </summary>
    [HttpPost("password")]
    [FreshPhoneUnlock]
    [EnableRateLimiting(AuthRateLimiting.Credentials)]
    public async Task<IActionResult> ChangePassword(ChangeAdminPasswordCommand body, CancellationToken ct)
        => HandleResult(await _sender.Send(body, ct));

    [HttpGet("console-owner")]
    public async Task<IActionResult> ConsoleOwner(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetConsoleOwnerQuery(), ct));

    /// <summary>On makes the caller the one account that may use the admin routes; off lets every admin in again.</summary>
    [HttpPut("console-owner")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> SetConsoleOwner(SetConsoleOwnerBody body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new SetConsoleOwnerCommand(body.On), ct));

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

public sealed record SetConsoleOwnerBody(bool On);

public sealed record SecurityReasonBody(string? Reason);

public sealed record LockdownBody(Guid? SessionId);
