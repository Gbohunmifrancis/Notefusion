using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Common;
using NoteFusion.Application.Transcriptions.Tuning;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The engine bench's door (<c>.github/workflows/engine-samples-bench.yml</c>, <c>server/tests/accuracy/feedback_samples.py</c>):
/// no account, the one key <c>X-Engine-Samples-Key</c> (<c>EngineSamples__Key</c>, at least 32 characters). It reads only the
/// recordings people chose to give (Help improve NoteFusion) and called off or close, with what the engine wrote and what
/// they kept, never who they are. Unset or short, the door answers 404; a wrong key 401.
/// </summary>
[AllowAnonymous]
[Route("api/engine/samples")]
public sealed class EngineSamplesController : ApiControllerBase
{
    public const string KeyHeader = "X-Engine-Samples-Key";
    public const int MinKeyLength = 32;

    private readonly ISender _sender;
    private readonly string _key;

    public EngineSamplesController(ISender sender, IConfiguration config)
    {
        _sender = sender;
        _key = config["EngineSamples:Key"]?.Trim() ?? string.Empty;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int limit = 200, CancellationToken ct = default)
        => Refused() ?? HandleResult(await _sender.Send(new ListEngineSamplesQuery(limit), ct));

    [HttpGet("{id:guid}/audio")]
    public async Task<IActionResult> Audio(Guid id, CancellationToken ct)
    {
        if (Refused() is { } refused)
            return refused;
        var audio = await _sender.Send(new GetEngineSampleAudioQuery(id), ct);
        return audio.IsSuccess ? File(audio.Value.Bytes, audio.Value.ContentType) : HandleResult(audio);
    }

    private IActionResult? Refused()
    {
        if (_key.Length < MinKeyLength)
            return NotFound();
        return SocialAutomationController.KeyMatches(Request.Headers[KeyHeader].ToString(), _key) ? null : Unauthorized();
    }
}
