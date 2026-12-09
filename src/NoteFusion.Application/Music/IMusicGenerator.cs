using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Music;

/// <summary>Makes a song from a plan: the audio and the words as sung, with their times. Nothing is retried here, as every send costs money.</summary>
public interface IMusicGenerator
{
    /// <summary>False until the provider's key is set; every compose is then refused with <see cref="MusicErrors.Off"/>.</summary>
    bool Ready { get; }

    Task<Result<ComposedMusic>> ComposeAsync(MusicPlan plan, CancellationToken ct);
}

/// <summary>
/// What to make: sections in order, and whether it has no singing. <paramref name="FixedStyles"/> are the planner's own words among
/// each section's styles (one lead voice, the meter, tempo and key; a groove's percussion only), kept on a refusal's retry.
/// </summary>
public sealed record MusicPlan(IReadOnlyList<MusicChunk> Chunks, bool Instrumental, IReadOnlyList<string>? FixedStyles = null);

/// <summary>One section: its words or direction, its length, and the styles to lean toward and away from.</summary>
public sealed record MusicChunk(string Text, int DurationMs, IReadOnlyList<string> Positive, IReadOnlyList<string> Negative);

/// <summary>What came back: the MP3, the sung words, the provider's id for the song and the plan it actually used (raw JSON).</summary>
public sealed record ComposedMusic(byte[] Mp3, IReadOnlyList<SungWord> Words, string? SongId, string? PlanUsedJson);

public sealed record SungWord(string Word, int StartMs, int EndMs);

public static class MusicErrors
{
    public static readonly Error Off = Error.Validation("MUSIC_OFF", "Writing a song isn't set up.");

    /// <summary>429, or the breaker is open: nothing was made.</summary>
    public static readonly Error Busy = Error.Network("MUSIC_BUSY", "The song maker is busy. Try again in a little while.");

    public static readonly Error Failed = Error.Failure("MUSIC_FAILED", "The song couldn't be made just now.");

    /// <summary>The provider turned the request down; its suggested rewrite (raw JSON) rides in <see cref="Error.Cause"/>.</summary>
    public static Error Refused(string? suggestionJson)
        => Error.Validation("MUSIC_REFUSED", "That song couldn't be made as asked.") with { Cause = suggestionJson };

    /// <summary>A row claimed for a step that never finished (a stop or a crash past the send): failed, never sent again.</summary>
    public static readonly Error Stalled = Error.Failure("MUSIC_STALLED", "The song stopped part way. Try again.");

    /// <summary>Waited too long for a turn (the maker or Claude busy or off for hours): failed, and never counted.</summary>
    public static readonly Error TimedOut = Error.Failure("MUSIC_TIMED_OUT", "The song couldn't be made in time. Try again.");

    /// <summary>The made audio could not be kept.</summary>
    public static readonly Error NotStored = Error.Failure("MUSIC_NOT_STORED", "The song couldn't be kept just now.");

    /// <summary>The song was read but no sheet came of it.</summary>
    public static readonly Error NoSheet = Error.Failure("MUSIC_NO_SHEET", "The song couldn't be written down.");

    /// <summary>A written song's reading failed without a code of its own.</summary>
    public static readonly Error ReadFailed = Error.Failure("MUSIC_READ_FAILED", "The song couldn't be written down.");

    /// <summary>The song's submit key names a job that is not this song's: never taken as its reading.</summary>
    public static readonly Error JobMismatch = Error.Failure("MUSIC_JOB_MISMATCH", "The song couldn't be written down.");

    /// <summary>A step was asked of a song that is not at that step.</summary>
    public static readonly Error NotReady = Error.Conflict("MUSIC_NOT_READY", "That song isn't ready for this yet.");

    /// <summary>The loop came back more than 8% off the sheet's tempo (the worker's <c>groove_off_tempo</c>).</summary>
    public static readonly Error GrooveOffTempo = Error.Validation("MUSIC_GROOVE_OFF_TEMPO", "The groove didn't keep the sheet's tempo.");

    /// <summary>The worker could not find a beat in the loop (<c>groove_unreadable</c>).</summary>
    public static readonly Error GrooveUnreadable = Error.Validation("MUSIC_GROOVE_UNREADABLE", "The groove couldn't be fitted to the sheet.");

    /// <summary>The worker did not fit the loop (busy or down) after a few tries.</summary>
    public static readonly Error GrooveNotFitted = Error.Failure("MUSIC_GROOVE_NOT_FITTED", "The groove couldn't be fitted just now.");

    /// <summary>A sheet tempo the fitter cannot keep (outside 40 to 220).</summary>
    public static readonly Error GrooveTempo = Error.Validation("MUSIC_GROOVE_TEMPO", "A groove needs a tempo between 40 and 220.");

    /// <summary>The sheet was deleted before its groove was made.</summary>
    public static readonly Error SheetGone = Error.NotFound("MUSIC_SHEET_GONE", "That sheet is gone.");
}
