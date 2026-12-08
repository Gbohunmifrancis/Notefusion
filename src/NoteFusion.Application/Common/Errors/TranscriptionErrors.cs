using NoteFusion.Application.Transcriptions;
using NoteFusion.Application.Transcriptions.Dtos;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Errors;

/// <summary>Transcription/ML-related error codes (module: transcriptions).</summary>
public static class TranscriptionErrors
{
    public static readonly Error InvalidKey =
        Error.Validation("TRANS_INVALID_KEY",
            "Key must be a note (A–G) with an optional #/b and an optional major/minor, e.g. \"C\", \"Bb\", \"F# minor\", \"Am\".");

    /// <summary>A free (metered) submit that names no handset: without one the per-device free limit cannot apply.</summary>
    public static readonly Error DeviceRequired =
        Error.Validation("TRANS_DEVICE_REQUIRED",
            "Please update the app to keep using free transcriptions.");

    public static readonly Error JobNotFound =
        Error.NotFound("TRANS_JOB_NOT_FOUND", "The transcription job was not found.");

    public static readonly Error JobNotDone =
        Error.Conflict("TRANS_JOB_NOT_DONE", "The transcription job has not completed yet.");

    /// <summary>
    /// Pay per song: an unlock (tapped, or named at a checkout) of a take that has no finished sheet yet, still running or
    /// failed. The code is <see cref="JobNotDone"/>'s; nothing is spent.
    /// </summary>
    public static readonly Error NothingToUnlockYet =
        Error.Conflict("TRANS_JOB_NOT_DONE", "This song has no finished sheet to unlock yet. Nothing was spent.");

    /// <summary>
    /// Pay per song: an unlock (tapped, or named at a checkout) of a take the store's 30-second preview stood in for, as
    /// YouTube refused the song (<c>source.preview</c>, <see cref="Transcriptions.JobCharge.StoodIn"/>). It is not the song
    /// asked for, so a credit never opens it; nothing is spent and no payment row is written.
    /// </summary>
    public static readonly Error PreviewNotUnlockable =
        Error.Conflict("TRANS_PREVIEW_NOT_UNLOCKABLE",
            "This sheet came from the store's 30-second preview, not the whole song, so it can't be unlocked. Nothing was spent. Record the song or upload its audio file instead.");

    public static readonly Error ServiceUnavailable =
        Error.Network("TRANS_SERVICE_UNAVAILABLE", "The transcription service is unavailable. Try again shortly.");

    public static readonly Error InvalidLink =
        Error.Validation("TRANS_INVALID_LINK",
            "Paste a link to a YouTube video, a Spotify track or an Apple Music song.");

    /// <summary>The worker looked at the link and found no video behind it.</summary>
    public static readonly Error LinkNotFound =
        Error.Validation("TRANS_LINK_NOT_FOUND", "That video doesn't exist. Check the link and try again.");

    public static readonly Error LinkUnavailable =
        Error.Validation("TRANS_LINK_UNAVAILABLE", "That video is private or unavailable, so it can't be fetched.");

    public static readonly Error LinkLive =
        Error.Validation("TRANS_LINK_LIVE", "That's a live stream or a premiere. Paste a link to the recorded song instead.");

    public static readonly Error LinkRefused =
        Error.Validation("TRANS_LINK_REFUSED", "YouTube is refusing automated downloads right now. Upload the audio file instead.");

    /// <summary>An Instagram or TikTok video the service keeps to signed-in viewers (or would not hand over just now).</summary>
    public static readonly Error LinkPostRefused =
        Error.Validation("TRANS_LINK_POST_REFUSED",
            "Instagram keeps some videos to signed-in viewers, so we couldn't fetch this one. Save it to your phone and upload the file instead.");

    /// <summary>A link to a service the worker does not take yet (Instagram and TikTok, until they pass the link test matrix).</summary>
    public static readonly Error LinkNotSupported =
        Error.Validation("TRANS_LINK_NOT_SUPPORTED",
            "Instagram and TikTok links aren't supported yet. Save the video to your phone and upload the file instead.");

    /// <summary>The video outruns the worker's cap on a linked video; <paramref name="limitSeconds"/> is that cap when it was named.</summary>
    public static Error LinkTooLong(double? limitSeconds) =>
        Error.Validation("TRANS_LINK_TOO_LONG", limitSeconds is { } cap
            ? $"Links are limited to videos up to {SongSections.Length(cap)} long. Upload the song's audio file instead."
            : "That video is too long to fetch from a link. Upload the song's audio file instead.");

    /// <summary>
    /// This API's own words for a reason the worker named by code when it turned a link away; null for a
    /// code it has no words for, which the caller answers as an invalid link. The worker's sentence itself
    /// is never shown.
    /// </summary>
    public static Error? ForLink(string? code, double? limitSeconds = null) => code switch
    {
        "not_found" => LinkNotFound,
        "unavailable" => LinkUnavailable,
        "live" => LinkLive,
        "refused" => LinkRefused,
        "post_refused" => LinkPostRefused,
        // The worker could not ask TikTok as a browser (its yt-dlp outran the image's curl-cffi): a refusal for now.
        "impersonate_unavailable" => LinkPostRefused,
        "not_supported" => LinkNotSupported,
        "too_long" => LinkTooLong(limitSeconds),
        _ => null,
    };

    public static readonly Error SectionStartsBeforeTheSong =
        Error.Validation("TRANS_INVALID_SECTION", "The section must start at 0:00 or later.");

    public static readonly Error SectionEndsBeforeItStarts =
        Error.Validation("TRANS_INVALID_SECTION", "The section must end after it starts.");

    /// <summary>The section starts at or past the song's end (or at no finite time at all).</summary>
    public static readonly Error SectionOutsideTheSong =
        Error.Validation("TRANS_INVALID_SECTION", "Pick a section within the song.");

    /// <summary>The chosen section is longer than this caller may have in one go; <paramref name="maxSeconds"/> is that allowance.</summary>
    public static Error SectionTooLong(double maxSeconds) =>
        Error.Validation("TRANS_SECTION_TOO_LONG", $"Pick up to {SongSections.Clock(maxSeconds)} of the song.");

    public static readonly Error InvalidKeyboardTranspose =
        Error.Validation("TRANS_INVALID_KEYBOARD_TRANSPOSE",
            "Keyboard transpose must be a whole number of semitones from -11 to 11.");

    public static readonly Error InvalidTimeSignature =
        Error.Validation("TRANS_INVALID_TIME_SIGNATURE",
            $"Beats in a bar must be {string.Join(", ", Meters.Supported.SkipLast(1))} or {Meters.Supported[^1]}, or left as Not sure.");

    public static readonly Error InvalidIdempotencyKey =
        Error.Validation("TRANS_INVALID_IDEMPOTENCY_KEY",
            $"The Idempotency-Key header can be at most {Core.Entities.TranscriptionJob.IdempotencyKeyMaxLength} characters.");

    public static readonly Error InvalidTempo =
        Error.Validation("TRANS_INVALID_TEMPO",
            $"Tempo must be between {TranscribeOptions.MinTempo} and {TranscribeOptions.MaxTempo} beats a minute, or left out.");

    public static readonly Error PreviewLimitReached =
        Error.Validation("PREVIEW_LIMIT_REACHED", "You've had your free preview. Sign in or create a free account to keep transcribing.");

    /// <summary>
    /// Pay per song: a website visitor's take claimed after its result was cleared (<c>PreviewJob.KeepUnclaimedResultFor</c>).
    /// Nothing is filed or charged.
    /// </summary>
    public static readonly Error PreviewNoLongerAvailable =
        Error.NotFound("PREVIEW_NO_LONGER_AVAILABLE", "That recording was kept for 30 days and is no longer available. Record or upload it again to get its sheet.");

    /// <summary>Too many visitors' previews at once (<c>PreviewLimits.MaxInFlight</c>): this one was not had, and may be sent again.</summary>
    public static readonly Error PreviewBusy =
        Error.Network("PREVIEW_BUSY", "The free preview is busy right now. Create a free account to transcribe now, or try again in a few minutes.");

    public static readonly Error ProRequired =
        Error.Forbidden("BILLING_PRO_REQUIRED", "Sing-along grading is a Pro feature. Upgrade to have your takes marked note by note.");

    public static readonly Error HarmonyProRequired =
        Error.Forbidden("BILLING_PRO_REQUIRED", "Four-part harmony is a Pro feature. Upgrade to have alto, tenor and bass written under your tune.");

    /// <summary>Trim (transcribing just the clean part of a recording again) is Pro's.</summary>
    public static readonly Error TrimProRequired =
        Error.Forbidden("PRO_REQUIRED_TRIM", "Trimming a recording is a Pro feature. Upgrade to transcribe just the clean part of it.");

    /// <summary>A part of a recording to transcribe (<see cref="TrimWindow"/>) that cannot be read: it must start at 0:00 or later and end more than two seconds after.</summary>
    public static readonly Error InvalidTrim =
        Error.Validation("TRANS_INVALID_TRIM", "Pick a part of the recording longer than two seconds.");

    public static readonly Error TrimTooLong =
        Error.Validation("TRANS_INVALID_TRIM", $"Pick up to {SongSections.Clock(TrimWindow.MaxSeconds)} of the recording.");

    /// <summary>Only a recording can be trimmed; a photo, a PDF or a score file is read whole.</summary>
    public static readonly Error TrimNotARecording =
        Error.Validation("TRANS_INVALID_TRIM", "Only a recording can be trimmed.");

    public static readonly Error InvalidAudio =
        Error.Validation("TRANS_INVALID_AUDIO", "The uploaded audio could not be read. Use a WAV, MP3, or M4A file.");
}
