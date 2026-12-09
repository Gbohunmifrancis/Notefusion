using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NoteFusion.Api.Common;
using NoteFusion.Api.RateLimiting;
using NoteFusion.Application.Music;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// Write a song: ElevenLabs Music sings words the member wrote, or Claude wrote from their idea, and the engine reads the
/// recording into a sheet. Every route but the status answers 422 <c>MUSIC_OFF</c> while the switch is off or ElevenLabs is not set
/// up; each reads only what the caller owns. The practice groove's own routes are on the library (<c>api/library/{id}/groove</c>).
/// </summary>
[Authorize]
[Route("api/music")]
public sealed class MusicController : ApiControllerBase
{
    private readonly ISender _sender;

    public MusicController(ISender sender) => _sender = sender;

    /// <summary>Whether it is on, the presets, and for a signed-in caller their allowance. Anonymous.</summary>
    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Home(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetMusicHomeQuery(), ct));

    /// <summary>A song asked for: 202 with <c>{ id }</c>, queued for the worker.</summary>
    [HttpPost("songs")]
    [EnableRateLimiting(AuthRateLimiting.Submit)]
    public async Task<IActionResult> RequestSong(SongRequestDto body, CancellationToken ct)
    {
        var asked = await _sender.Send(new RequestSongCommand(body), ct);
        return asked.IsSuccess ? Accepted(new MusicIdDto(asked.Value)) : HandleResult(asked);
    }

    /// <summary>The caller's last 30 songs.</summary>
    [HttpGet("songs")]
    public async Task<IActionResult> List(CancellationToken ct)
        => HandleResult(await _sender.Send(new ListMusicSongsQuery(), ct));

    /// <summary>One song: its status and stage, its title once planned and its sheet once filed.</summary>
    [HttpGet("songs/{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetMusicSongQuery(id), ct));

    /// <summary>
    /// The written song's recording for its owner, <c>audio/mpeg</c> played inline; <c>?download=1</c> is refused (403
    /// <c>MUSIC_DOWNLOAD_OFF</c>) unless downloads are allowed.
    /// </summary>
    [HttpGet("songs/{id:guid}/audio")]
    public async Task<IActionResult> Audio(Guid id, [FromQuery] int download, CancellationToken ct)
        => MusicFile(await _sender.Send(new GetMusicAudioQuery(id, download == 1), ct), "song.mp3");
}
