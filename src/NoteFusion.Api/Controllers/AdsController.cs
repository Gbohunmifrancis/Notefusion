using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Common;
using NoteFusion.Application.Ads;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// AdMob's server-side verification callback for the rewarded ad (<see cref="RewardedAds"/>): Google calls it when someone
/// watched the ad to its end, its query signed. Anonymous, as Google carries no token; nothing in it is believed until
/// the signature checks out (403 otherwise). A verified callback is answered 200 whatever became of it, so AdMob stops
/// sending it.
/// </summary>
[ApiController]
[AllowAnonymous]
[NoActivity]
[Route("api/ads")]
public sealed class AdsController : ApiControllerBase
{
    private readonly ISender _sender;

    public AdsController(ISender sender) => _sender = sender;

    [HttpGet("admob/reward")]
    public async Task<IActionResult> Reward(CancellationToken ct)
    {
        var result = await _sender.Send(new GrantRewardedAdCommand(Request.QueryString.Value), ct);
        return result.IsSuccess ? Ok() : HandleResult(result);
    }
}
