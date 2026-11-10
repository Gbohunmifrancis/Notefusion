using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Auth;
using NoteFusion.Api.Common;
using NoteFusion.Application.Admin.PhoneLock;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The console's side of setting Admin up on a phone. Not among the lock's own routes
/// (<see cref="AdminPhoneLockController"/>), which answer while locked: this one wants the console unlocked a moment ago.
/// </summary>
[Authorize(Policy = AuthorizationPolicies.Admin)]
[Route("api/admin/phones")]
public sealed class AdminPhonesController : ApiControllerBase
{
    private readonly ISender _sender;

    public AdminPhonesController(ISender sender) => _sender = sender;

    /// <summary>
    /// The codes the caller's phones are waiting for. An admin with a passkey is never emailed one
    /// (<c>POST /api/admin/phone-lock/code</c> answers <c>inConsole</c>): it is read here, behind a fresh unlock, so a
    /// phone joins only with the passkey. A POST, as it shows a secret and nothing should cache or prefetch it.
    /// </summary>
    [HttpPost("codes")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Codes(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetAdminPhoneCodesQuery(), ct));
}
