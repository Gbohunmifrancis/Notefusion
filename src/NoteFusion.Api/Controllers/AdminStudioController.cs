using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Auth;
using NoteFusion.Api.Common;
using NoteFusion.Application.Admin.Studio;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// The console's publishing studio (Content › Studio, docs/ARRANGEME.md): songs arranged for sale on ArrangeMe. A
/// song's catalogue words are saved, the song is read once on the engine's lowest lane (never ahead of, or
/// alongside, anyone's transcription), and arranged as often as wanted from that reading into an engraved US Letter
/// PDF with the checks against ArrangeMe's rules. Admins only, behind the console lock like every admin route.
/// </summary>
[Authorize(Policy = AuthorizationPolicies.Admin)]
[Route("api/admin/studio/projects")]
public sealed class AdminStudioController : ApiControllerBase
{
    /// <summary>A recording for the studio: a whole song, as a user's upload may be (25 MB).</summary>
    private const long MaxAudioBytes = 25 * 1024 * 1024;

    private readonly ISender _sender;

    public AdminStudioController(ISender sender) => _sender = sender;

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
        => HandleResult(await _sender.Send(new ListStudioProjectsQuery(), ct));

    [HttpPost]
    public async Task<IActionResult> Create(StudioProjectBody body, CancellationToken ct)
        => HandleResult(await _sender.Send(body.ToCommand(null), ct));

    /// <summary>One song; while it is being read, the engine is asked how far it has got.</summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetStudioProjectQuery(id), ct));

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, StudioProjectBody body, CancellationToken ct)
        => HandleResult(await _sender.Send(body.ToCommand(id), ct));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new DeleteStudioProjectCommand(id), ct));

    /// <summary>Reads the song: a form with <c>url</c> (a song link) or <c>audio</c> (a recording).</summary>
    [HttpPost("{id:guid}/read")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxAudioBytes + 1024 * 1024)]
    public async Task<IActionResult> Read(Guid id, [FromForm] string? url, IFormFile? audio)
    {
        if (audio is { Length: > 0 })
        {
            if (audio.Length > MaxAudioBytes)
                return HandleNoContent(NoteFusion.Shared.Results.Error.Validation("STUDIO_TOO_LARGE", "The recording is over 25 MB."));
            // The file is all here (the form is read before the action runs): from now on the song goes to the engine
            // whether or not the admin stays on the page, so the request's own cancellation is not passed on.
            await using var stream = audio.OpenReadStream();
            return HandleResult(await _sender.Send(new ReadStudioSongCommand(id, null, stream, audio.FileName), CancellationToken.None));
        }
        return HandleResult(await _sender.Send(new ReadStudioSongCommand(id, url, null, null), CancellationToken.None));
    }

    /// <summary>Arranges the song from its reading in its format: the PDF, MusicXML and checks are kept on the song.</summary>
    [HttpPost("{id:guid}/arrange")]
    public async Task<IActionResult> Arrange(Guid id)
        => HandleResult(await _sender.Send(new ArrangeStudioSongCommand(id), CancellationToken.None));  // kept even if the page is left

    /// <summary>The latest sheet: <c>pdf</c> (for the ArrangeMe upload) or <c>musicxml</c> (to polish in MuseScore).</summary>
    [HttpGet("{id:guid}/files/{kind}")]
    public async Task<IActionResult> File(Guid id, string kind, CancellationToken ct)
    {
        var file = await _sender.Send(new GetStudioFileQuery(id, kind), ct);
        if (file.IsFailure)
            return HandleResult(file);
        return File(file.Value.Content, file.Value.ContentType, file.Value.FileName);
    }
}

/// <summary>A studio song's catalogue words, format and lyrics, as the console sends them.</summary>
public sealed record StudioProjectBody(
    string? Title, string? Artist, string? Writers, string? CopyrightNotice, string? Arranger, string? Format, string? Lyrics)
{
    public SaveStudioProjectCommand ToCommand(Guid? id) => new(id, Title ?? "", Artist ?? "", Writers ?? "",
        CopyrightNotice ?? "", Arranger ?? "", Format ?? "satb", Lyrics ?? "");
}
