using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NoteFusion.Api.Common;
using NoteFusion.Api.RateLimiting;
using NoteFusion.Application.Referrals;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The referral programme: the caller's invite code, link and rewards, and whether an invite code
/// belongs to someone (for the "X invited you" note on the sign-up form).
/// </summary>
[Authorize]
[Route("api/referrals")]
public sealed class ReferralsController : ApiControllerBase
{
    private readonly ISender _sender;

    public ReferralsController(ISender sender) => _sender = sender;

    /// <summary>The caller's invite code, shareable link and rewards so far.</summary>
    [HttpGet("me")]
    public async Task<IActionResult> Mine(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetMyReferralStatusQuery(), ct));

    /// <summary>
    /// Whether an invite code belongs to someone, and their first name. Anonymous and rate-limited like
    /// registration: a code is random, and a first name is all it names.
    /// </summary>
    [AllowAnonymous]
    [EnableRateLimiting(AuthRateLimiting.ReferralCheck)]
    [HttpGet("validate")]
    public async Task<IActionResult> Validate([FromQuery] string? code, CancellationToken ct)
        => HandleResult(await _sender.Send(new ValidateReferralCodeQuery(code), ct));
}
