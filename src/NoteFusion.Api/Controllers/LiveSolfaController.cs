using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Common;
using NoteFusion.Application.LiveSolfa;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// Live Tonic Solfa's meter (Pro): the singing is read in the member's browser, and these routes say whether it may run
/// and for how long (<c>Application/LiveSolfa</c>): a session 3 minutes at most, 30 minutes a local day, a beat every 15 s.
/// </summary>
[Authorize]
[Route("api/live-solfa")]
public sealed class LiveSolfaController : ApiControllerBase
{
    private readonly ISender _sender;

    public LiveSolfaController(ISender sender) => _sender = sender;

    /// <summary>Whether this account is on Pro, the limits, and what is left of today.</summary>
    [HttpGet]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        Response.Headers.CacheControl = "private, no-store";
        return HandleResult(await _sender.Send(new GetLiveSolfaQuery(), ct));
    }

    /// <summary>Starts a session (ending any other of this account's); 403 <c>LIVE_SOLFA_PRO_ONLY</c> or <c>LIVE_SOLFA_DAY_USED</c>.</summary>
    [HttpPost("sessions")]
    public async Task<IActionResult> Start(CancellationToken ct)
        => HandleResult(await _sender.Send(new StartLiveSolfaCommand(), ct));

    /// <summary>The running session's beat: counts its time and says whether to keep listening.</summary>
    [HttpPost("sessions/{id:guid}/beat")]
    [NoActivity]
    public async Task<IActionResult> Beat(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new BeatLiveSolfaCommand(id), ct));

    /// <summary>The member stopped: counts to now and ends the session.</summary>
    [HttpPost("sessions/{id:guid}/end")]
    [NoActivity]
    public async Task<IActionResult> End(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new BeatLiveSolfaCommand(id, End: true), ct));
}
