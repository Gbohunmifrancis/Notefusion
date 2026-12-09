using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using NoteFusion.Api.Common;
using NoteFusion.Api.RateLimiting;
using NoteFusion.Api.Realtime;
using NoteFusion.Application.Common.Interfaces;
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

    /// <summary>One groove asked for on a sheet: making, ready or failed (with its code). The web asks it every few seconds while one is made.</summary>
    [HttpGet("grooves/{id:guid}")]
    public async Task<IActionResult> GetGroove(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetMusicGrooveQuery(id), ct));

    /// <summary>
    /// The written song's recording for its owner, <c>audio/mpeg</c> played inline; <c>?download=1</c> is refused (403
    /// <c>MUSIC_DOWNLOAD_OFF</c>) unless downloads are allowed.
    /// </summary>
    [HttpGet("songs/{id:guid}/audio")]
    public async Task<IActionResult> Audio(Guid id, [FromQuery] int download, CancellationToken ct)
        => MusicFile(await _sender.Send(new GetMusicAudioQuery(id, download == 1), ct), "song.mp3");

    /// <summary>
    /// The owner's song told live (<c>text/event-stream</c>, the <see cref="JobEventStream"/> pattern): <c>stage</c> with
    /// <c>{stage}</c> (writing, composing, reading, ready or failed) as it moves, then <c>ended</c> once it is ready or failed, after
    /// which the client reads the song once. A song already ready or failed ends at once. <c>?away=true</c> for a hidden tab.
    /// </summary>
    [HttpGet("songs/{id:guid}/events")]
    public async Task<IActionResult> Events(
        Guid id, [FromServices] IJobEvents events, [FromServices] ICurrentUser caller, [FromServices] IOptions<JsonOptions> json,
        [FromQuery] bool away, CancellationToken ct)
    {
        var song = await _sender.Send(new GetMusicSongQuery(id), ct);
        if (song.IsFailure)
            return HandleResult(song);
        var key = MusicEvents.Key(id);
        using var watch = events.Watch(key, $"user:{caller.UserId}", away);
        if (watch is null)
            return StatusCode(429, new ApiError("JOB_STREAMS_FULL", "Too many live views are open at once. Close one and try again."));
        // Read again once watched: a song that ended in between is told at once rather than waited on.
        var now = await _sender.Send(new GetMusicSongQuery(id), ct);
        var ended = now.IsFailure || now.Value.Stage is "ready" or "failed";
        await JobEventStream.WriteAsync(Response, key, ended ? null : watch, json.Value.JsonSerializerOptions, ct);
        return new EmptyResult();
    }
}
