using MediatR;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

using NoteFusion.Api.Common;
using NoteFusion.Api.RateLimiting;
using Microsoft.Extensions.Options;
using NoteFusion.Application.Common.Interfaces;
using NoteFusion.Application.Transcriptions.Commands;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Application.Transcriptions.Queries;
using NoteFusion.Core.Enums;
using NoteFusion.Shared.Results;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// Form request payload for audio transcription upload.
/// </summary>
/// <summary>Multipart body of a grading request: the take, and the part as JSON.</summary>
public sealed class GradeTakeRequest
{
    public IFormFile? Audio { get; set; }
    public string? Target { get; set; }

    /// <summary>The saved sheet practised, when there is one; recorded with the practice if the singer may open it.</summary>
    public Guid? TranscriptionId { get; set; }

    /// <summary>The part sung: "soprano", "alto", "tenor" or "bass" (or S/A/T/B).</summary>
    public string? Part { get; set; }
}

public sealed class SubmitTranscriptionRequest
{
    /// <summary>Audio clip file to transcribe (e.g. m4a, wav, mp3).</summary>
    public required IFormFile Audio { get; init; }

    /// <summary>Transcription mode. Wire values: "melody" / "poly" / "choir" / "chords".</summary>
    public TranscriptionMode Mode { get; init; } = TranscriptionMode.Melody;

    /// <summary>Optional key override (e.g. 'C major', 'A minor').</summary>
    public string? Key { get; init; }

    /// <summary>True when the file is a whole song with instruments: the voice is isolated before transcription.</summary>
    public bool Separate { get; init; }

    /// <summary>False when the client renders its own playback and does not want the synthesised preview WAV.</summary>
    public bool AudioPreview { get; init; } = true;

    /// <summary>Optional tempo in BPM (20 to 400).</summary>
    public int? Tempo { get; init; }

    /// <summary>Optional beats in a bar: "2/4", "3/4", "4/4" or "6/8" (<c>Meters.Supported</c>). Omit to leave it to the worker.</summary>
    public string? TimeSignature { get; init; }

    /// <summary>The transpose setting on the player's keyboard, -11 to 11 semitones; 0 when it is off.</summary>
    public int KeyboardTranspose { get; init; }

    /// <summary>
    /// Melody only: a take that turns out to hold no voice is read as chords. Sent by Listen from anywhere, whose takes
    /// are music caught with no idea what it is (see <see cref="TranscribeOptions.NoVoiceAsChords"/>).
    /// </summary>
    public bool NoVoiceAsChords { get; init; }

    /// <summary>
    /// Read the instruments, not the singer (a sax intro, a guitar solo): the voice is taken out and the band read in
    /// <see cref="Mode"/>. It needs the separation a song does, so it is allowed and charged as <see cref="Separate"/> is.
    /// </summary>
    public bool Instruments { get; init; }

    /// <summary>
    /// "solfa" for a photo or PDF of a page of tonic solfa (the Sheet music tab's choice): its tune is read by Claude. Anything
    /// else (or nothing) reads a page as staff notation, as before.
    /// </summary>
    public string? Notation { get; init; }

    /// <summary>Pro's Trim: read the recording from here (seconds), the clean part of a take sent again. Refused <c>PRO_REQUIRED_TRIM</c> (403) for a free account.</summary>
    public double? StartSeconds { get; init; }

    /// <summary>...to here (seconds): more than two seconds after <see cref="StartSeconds"/>, at most six minutes later.</summary>
    public double? EndSeconds { get; init; }

    /// <summary>
    /// Pay per song: the take a free account is trimming, a song it unlocked with a credit, which gets one Trim. Ignored for
    /// Pro; else without it, or after that one, <see cref="StartSeconds"/> is refused <c>PRO_REQUIRED_TRIM</c>.
    /// </summary>
    public string? TrimOfJobId { get; init; }
}

/// <summary>JSON body for transcribing a song behind a streaming link.</summary>
public sealed class SubmitLinkRequest
{
    /// <summary>A YouTube video, Spotify track or Apple Music song link.</summary>
    public required string Url { get; init; }

    public TranscriptionMode Mode { get; init; } = TranscriptionMode.Melody;
    public string? Key { get; init; }
    public int? Tempo { get; init; }

    /// <summary>Optional beats in a bar: "2/4", "3/4", "4/4" or "6/8" (<c>Meters.Supported</c>). Omit to leave it to the worker.</summary>
    public string? TimeSignature { get; init; }

    /// <summary>False when the client renders its own playback and does not want the synthesised preview WAV.</summary>
    public bool AudioPreview { get; init; } = true;

    /// <summary>The transpose setting on the player's keyboard, -11 to 11 semitones; 0 when it is off.</summary>
    public int KeyboardTranspose { get; init; }

    /// <summary>Where in the song to start, in seconds. Omit both for the first part of the song.</summary>
    public double? StartSeconds { get; init; }

    /// <summary>Where in the song to stop, in seconds; the section may not exceed the account's allowance.</summary>
    public double? EndSeconds { get; init; }

    /// <summary>Read the instruments, not the singer: the band with the voice taken out (a sax intro, a guitar solo).</summary>
    public bool Instruments { get; init; }
}

/// <summary>JSON body for asking what a song link points at.</summary>
public sealed record LinkInfoRequest(string? Url);

/// <summary>
/// The transcription gateway. The client uploads captured audio here and polls the returned job — the
/// C# backend is the only entry point to the Python ML service (architecture decision).
/// </summary>
[Authorize]
public sealed class TranscriptionsController : ApiControllerBase
{
    private const long MaxAudioBytes = 25 * 1024 * 1024; // 25 MB — a few minutes of compressed audio

    private readonly ISender _sender;

    public TranscriptionsController(ISender sender) => _sender = sender;

    /// <summary>
    /// Submits captured audio for transcription; returns the job envelope to poll. An <c>Idempotency-Key</c> (the
    /// phone sends its take's own id) makes a repeat from the same account return the job the first one started.
    /// </summary>
    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxAudioBytes)]
    [EnableRateLimiting(AuthRateLimiting.Submit)]
    [NoActivity]
    public async Task<IActionResult> Submit(
        [FromForm] SubmitTranscriptionRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken ct)
    {
        if (request.Audio is null || request.Audio.Length == 0)
            return HandleResult(Result.Failure<TranscriptionJobDto>(
                Application.Common.Errors.TranscriptionErrors.InvalidAudio));

        await using var stream = request.Audio.OpenReadStream();
        // The instruments are read off the separated song, so they are allowed and charged as a song is.
        var command = new SubmitTranscriptionCommand(stream, request.Audio.FileName, request.Mode, request.Key, request.Tempo, request.TimeSignature, request.Separate || request.Instruments, request.AudioPreview, request.KeyboardTranspose, request.Audio.ContentType, request.Audio.Length, idempotencyKey,
            NoVoiceAsChords: request.NoVoiceAsChords,
            Instruments: request.Instruments,
            SolfaPage: string.Equals(request.Notation, "solfa", StringComparison.OrdinalIgnoreCase),
            StartSeconds: request.StartSeconds,
            EndSeconds: request.EndSeconds,
            TrimOfJobId: request.TrimOfJobId);
        var result = await _sender.Send(command, ct);

        if (result.IsFailure)
            return HandleResult(Result.Failure<TranscriptionJobDto>(result.Error));

        var jobDto = new TranscriptionJobDto(
            result.Value,
            TranscriptionStatus.Pending,
            0.0,
            null);

        return HandleResult(Result.Success(jobDto));
    }

    /// <summary>
    /// Transcribes the lead vocal of a song behind a YouTube, Spotify or Apple Music link. Pro accounts get
    /// the first six minutes of up to twenty songs a month in the fast lane; a free account gets one
    /// one-minute preview to see what it does. Returns the job envelope to poll, like an upload.
    /// </summary>
    [HttpPost("link")]
    [EnableRateLimiting(AuthRateLimiting.LinkInfo)] // a section given is looked up on the worker, as link/info is
    [NoActivity]
    public async Task<IActionResult> SubmitLink([FromBody] SubmitLinkRequest request, CancellationToken ct)
    {
        var result = await _sender.Send(
            new SubmitLinkTranscriptionCommand(
                request.Url, request.Mode, request.Key, request.Tempo, request.TimeSignature, request.AudioPreview, request.KeyboardTranspose,
                request.StartSeconds, request.EndSeconds, request.Instruments), ct);

        if (result.IsFailure)
            return HandleResult(Result.Failure<TranscriptionJobDto>(result.Error));

        return HandleResult(Result.Success(new TranscriptionJobDto(result.Value, TranscriptionStatus.Pending, 0.0, null, null, "fetching")));
    }

    /// <summary>
    /// What a song link points at — title, artist, artwork, length — and how much of it this account may
    /// transcribe in one go, so the client can offer a section of the song. Costs nothing.
    /// </summary>
    [HttpPost("link/info")]
    [EnableRateLimiting(AuthRateLimiting.LinkInfo)]
    public async Task<IActionResult> LinkInfo([FromBody] LinkInfoRequest request, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetLinkInfoQuery(request.Url ?? string.Empty), ct));

    /// <summary>Polls a transcription job for status, progress, and the result once done.</summary>
    /// <summary>
    /// Sing-along grading (Pro): a recorded take and the part it was sung to, as multipart with the
    /// part as JSON in the <c>target</c> field (and, optionally, <c>transcriptionId</c> and <c>part</c>).
    /// Returns every note's verdict with its cents offset, and the practice it earned as <c>reward</c>.
    /// </summary>
    [HttpPost("grade")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxAudioBytes)]
    [EnableRateLimiting(AuthRateLimiting.Submit)]
    public async Task<IActionResult> Grade([FromForm] GradeTakeRequest request, CancellationToken ct)
    {
        if (request.Audio is null || request.Audio.Length == 0)
            return HandleResult(Result.Failure<GradeResultDto>(Application.Common.Errors.TranscriptionErrors.InvalidAudio));
        GradeTargetDto? target;
        try
        {
            target = System.Text.Json.JsonSerializer.Deserialize<GradeTargetDto>(
                request.Target ?? "", new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        }
        catch (System.Text.Json.JsonException)
        {
            target = null;
        }
        if (target is null || target.Notes is null || target.Notes.Count == 0)
            return HandleResult(Result.Failure<GradeResultDto>(Application.Common.Errors.TranscriptionErrors.InvalidAudio));

        await using var stream = request.Audio.OpenReadStream();
        return HandleResult(await _sender.Send(
            new GradeTakeCommand(stream, request.Audio.FileName, target, request.TranscriptionId, request.Part), ct));
    }

    /// <summary>
    /// Transposes a result the client still holds (not yet saved). Stateless; the saved-sheet
    /// equivalent is <c>POST /api/library/{id}/transpose</c>.
    /// </summary>
    [HttpPost("transpose")]
    public async Task<IActionResult> Transpose([FromBody] TransposeSheetCommand command, CancellationToken ct)
        => HandleResult(await _sender.Send(command, ct));

    /// <summary>
    /// Four-part harmony (Pro), on request: alto, tenor and bass written under the melody the client
    /// holds. A transcription never carries parts unasked; this is where they come from.
    /// </summary>
    [HttpPost("harmonise")]
    [EnableRateLimiting(AuthRateLimiting.Submit)]
    public async Task<IActionResult> Harmonise([FromBody] HarmoniseSheetCommand command, CancellationToken ct)
        => HandleResult(await _sender.Send(command, ct));

    /// <summary>
    /// Polls a transcription job for status, progress, and the result once done. <c>?backing=false</c> leaves the
    /// backing's bytes out of the result (<c>hasBacking</c> still says whether there is one, fetched from
    /// <c>jobs/{jobId}/backing</c>); without it the result carries them, as it always has.
    /// </summary>
    [HttpGet("jobs/{jobId}")]
    public async Task<IActionResult> GetJob(string jobId, [FromQuery] bool backing = true, CancellationToken ct = default)
        => HandleResult(await _sender.Send(new GetTranscriptionJobQuery(jobId, backing), ct));

    /// <summary>
    /// Pay per song: opens the take's whole sheet with one of the account's song credits, answered with the job as its GET
    /// now reads it (the backing's bytes apart). A take that is not locked is answered as it is and spends nothing. 403
    /// <c>BILLING_NO_SONG_CREDITS</c> with none left, 409 <c>TRANS_JOB_NOT_DONE</c> before it has a sheet, 404 for another
    /// account's.
    /// </summary>
    [HttpPost("jobs/{jobId}/unlock")]
    public async Task<IActionResult> UnlockSong(string jobId, CancellationToken ct)
        => HandleResult(await _sender.Send(new UnlockSongCommand(jobId), ct));

    /// <summary>
    /// "Which hymn is it?" answered in the owner's words: the hymn among those the job's tune was offered that a typed
    /// title or line names (Claude), or <c>slug: null</c>. Nothing is changed; the client picks it as if it were tapped.
    /// </summary>
    [HttpPost("jobs/{jobId}/hymn")]
    [EnableRateLimiting(AuthRateLimiting.LinkInfo)]
    public async Task<IActionResult> FindHymn(string jobId, FindHymnRequest body, CancellationToken ct)
        => HandleResult(await _sender.Send(new Application.Transcriptions.HymnFinder.FindHymnCommand(jobId, body.Text ?? ""), ct));

    /// <summary>
    /// The finished job's backing, the song's instrumental, as <c>audio/mpeg</c>: for the job's owner, while it is
    /// held (kept with an upload's sheet; a link's only while the job is fresh). 404 <c>BACKING_NOT_FOUND</c> otherwise.
    /// </summary>
    [HttpGet("jobs/{jobId}/backing")]
    public async Task<IActionResult> GetJobBacking(string jobId, CancellationToken ct)
        => Backing(await _sender.Send(new GetJobBackingQuery(jobId), ct));

    /// <summary>
    /// The job's live events (<c>text/event-stream</c>), held while a client watches it instead of polling
    /// <c>jobs/{jobId}</c>: <c>ready</c>, then <c>job</c> as it moves, then <c>ended</c> (see <c>JobEventStream</c>).
    /// <c>?away=true</c> from a hidden tab: it is told, but its owner is still pushed.
    /// </summary>
    [HttpGet("jobs/{jobId}/events")]
    public Task<IActionResult> JobEvents(
        string jobId, [FromQuery] bool away, [FromServices] IJobEvents events, [FromServices] IOptions<JsonOptions> json,
        CancellationToken ct)
        => StreamJobAsync(_sender, events, json.Value.JsonSerializerOptions, new GetJobWatchQuery(jobId), away, ct);
}

public sealed record FindHymnRequest(string? Text);
