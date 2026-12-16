using NoteFusion.Application.Hymns.Dtos;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Interfaces;

/// <summary>
/// Client for the Python transcription API (TRD §6): submit compressed audio,
/// then poll the job until done.
/// </summary>
public interface ITranscriptionApi
{
    /// <summary>POST /v1/transcribe — returns the job id from the 202 response.</summary>
    Task<Result<string>> SubmitAsync(
        Stream audio,
        string fileName,
        TranscribeOptions options,
        CancellationToken cancellationToken = default);

    /// <summary>POST /v1/transcribe/score — returns the job id from the 202 response for symbolic score files.</summary>
    Task<Result<string>> SubmitScoreAsync(
        Stream score,
        string fileName,
        TranscribeOptions options,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// POST /v1/transcribe/link — a song behind a YouTube, Spotify or Apple Music link; returns the job id
    /// from the 202 response. <c>options.MaxSeconds</c> caps how much of the song is transcribed.
    /// </summary>
    Task<Result<string>> SubmitLinkAsync(
        string url,
        TranscribeOptions options,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// POST /v1/links/resolve — what a song link points at (title, artist, artwork, length) without
    /// fetching the song. Synchronous; the worker answers in a few seconds at most. A link the worker
    /// cannot read comes back as <see cref="Errors.TranscriptionErrors.InvalidLink"/>.
    /// </summary>
    Task<Result<SourceDto>> ResolveLinkAsync(
        string url,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// POST /v1/grade — judges a sung take against a part. Synchronous; the worker answers in seconds.
    /// <paramref name="maxTakeSeconds"/>, when given, has the worker cut the take there (a drill) instead of
    /// refusing one past its own two-minute bound.
    /// </summary>
    Task<Result<GradeResultDto>> GradeAsync(
        Stream audio,
        string fileName,
        GradeTargetDto target,
        double? maxTakeSeconds = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// POST /v1/identify — names the hymn a hummed clip is, or none (and whether the clip was too short to
    /// tell). Synchronous; about a second for a 15-second hum. Failures are <see cref="Errors.HymnErrors"/>.
    /// </summary>
    Task<Result<HymnIdentificationDto>> IdentifyHymnAsync(
        Stream audio,
        string fileName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// POST /v1/harmonise — writes alto, tenor and bass under a melody the client already holds.
    /// Synchronous; symbolic work only, so the worker answers in milliseconds.
    /// </summary>
    Task<Result<HarmonyDto>> HarmoniseAsync(
        string key,
        int tempoBpm,
        string timeSignature,
        IReadOnlyList<NoteEventDto> notes,
        CancellationToken cancellationToken = default);

    /// <summary>GET /v1/jobs/{jobId} — status, progress, and the result once done.</summary>
    Task<Result<TranscriptionJobDto>> GetJobAsync(
        string jobId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// GET /healthz — whether the worker is answering, and how quickly. For the admin health page: this
    /// is the only tier a client never talks to, so an operator has no other way to tell "the ML service
    /// is down" from "transcriptions are failing".
    /// </summary>
    Task<Result<int>> PingAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// GET /v1/links/health — whether YouTube still takes the worker's sign-in cookies, as its last yt-dlp call or its
    /// own check found it. For the console's alert: expired cookies are why linked songs start failing.
    /// </summary>
    Task<Result<LinkHealth>> GetLinkHealthAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<Result<LinkHealth>>(LinkHealth.Unknown);

    /// <summary>
    /// POST /v1/jobs/{id}/promote — a waiting job moved into the fast lane (a rewarded interstitial's prize, <c>lane:{jobId}</c>).
    /// True only when the worker moved it; false when it had started, ended, was in the lane already, or the worker did not answer.
    /// </summary>
    Task<bool> PromoteJobAsync(string jobId, CancellationToken cancellationToken = default)
        => Task.FromResult(false);

    /// <summary>
    /// POST /v1/render/part — a choir part's rehearsal track (the parts on a soft piano, one loud and the others soft, a bar
    /// of clicks first), as Ogg Opus (<c>audio/ogg</c>, WhatsApp's voice note) or MP3 where the worker has no Opus encoder.
    /// Synchronous; a carol takes a second or two. Refusals are <see cref="Errors.TranscriptionErrors"/>.
    /// </summary>
    Task<Result<RenderedAudio>> RenderPartAsync(PartRenderRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult<Result<RenderedAudio>>(Errors.TranscriptionErrors.ServiceUnavailable);

    /// <summary>
    /// POST /v1/groove/fit: a generated percussion loop stretched to exactly <paramref name="bpm"/> and cut to whole bars of
    /// <paramref name="meter"/>. A loop more than 8% off is <see cref="Music.MusicErrors.GrooveOffTempo"/>, one the worker cannot
    /// read <see cref="Music.MusicErrors.GrooveUnreadable"/>; a worker that does not answer is a network error.
    /// </summary>
    Task<Result<FittedGroove>> FitGrooveAsync(byte[] mp3, int bpm, string meter, CancellationToken ct)
        => Task.FromResult<Result<FittedGroove>>(Errors.TranscriptionErrors.ServiceUnavailable);
}

/// <summary>A practice groove fitted to its tempo: the MP3, its whole bars and its length.</summary>
public sealed record FittedGroove(byte[] Mp3, int Bars, double Seconds);

/// <summary>
/// What <see cref="ITranscriptionApi.RenderPartAsync"/> plays: each voice's notes as <c>[pitchMidi, startBeat, durBeats]</c>
/// rows, each voice's level (0–1; a voice left out is silent), the count-in, the speed (1 or 0.75 as the web's tracks),
/// and what it is played on: <paramref name="Instrument"/> for every voice ("piano", "sax", "trumpet", "violin",
/// "cello" or "guitar", the worker's <c>part_audio.INSTRUMENTS</c>), or a voice's own in <paramref name="Instruments"/>.
/// </summary>
public sealed record PartRenderRequest(
    int Tempo,
    string TimeSignature,
    double PickupBeats,
    IReadOnlyDictionary<string, double[][]> Parts,
    IReadOnlyDictionary<string, double> Gains,
    bool CountIn = true,
    double Speed = 1,
    string Instrument = "piano",
    IReadOnlyDictionary<string, string>? Instruments = null);

/// <summary>A rendered track: its bytes and their media type (<c>audio/ogg</c> or <c>audio/mpeg</c>).</summary>
public sealed record RenderedAudio(byte[] Bytes, string ContentType)
{
    public bool IsVoiceNote => ContentType.StartsWith("audio/ogg", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The worker's YouTube sign-in cookies: <see cref="Rejected"/> since <see cref="SinceUtc"/> when YouTube turned them
/// down (<see cref="Reason"/> in the worker's words), "ok" when a call with them went through, "unknown" before any
/// call or with none mounted (<see cref="Configured"/> false).
/// </summary>
public sealed record LinkHealth(bool Configured, string YouTubeCookies, DateTime? SinceUtc, string? Reason)
{
    public const string RejectedState = "rejected";

    public static readonly LinkHealth Unknown = new(false, "unknown", null, null);

    public bool Rejected => Configured && YouTubeCookies == RejectedState;
}
