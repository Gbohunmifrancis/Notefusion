using NoteFusion.Application.Common;
using NoteFusion.Application.Common.Errors;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Transcriptions;

/// <summary>
/// Pro's Trim: an upload or a mic take sent again with only its clean part chosen, from <c>startSeconds</c> to
/// <c>endSeconds</c> of the recording the device kept. A new job like any other (charged as its kind is); the worker cuts
/// the part with ffmpeg (<c>server/app/api/routes.py</c> <c>_trim_window</c>). The clients check the same rule first
/// (web <c>assets/trim-window.js</c> ↔ phone <c>lib/trimWindow.ts</c>).
/// </summary>
public static class TrimWindow
{
    /// <summary>A part must be longer than this, in seconds.</summary>
    public const double MinSeconds = 2;

    /// <summary>The longest part: what Pro reads of any recording.</summary>
    public const double MaxSeconds = SongCredits.ProMaxSeconds;

    /// <summary>True when a part was asked for at all.</summary>
    public static bool Asked(double? start, double? end) => start is not null || end is not null;

    /// <summary>Why a part cannot be read, or null when it can: it starts at 0:00 or later and ends more than two
    /// seconds after, at most fifteen minutes later.</summary>
    public static Error? Problem(double? start, double? end)
    {
        if (!Asked(start, end))
            return null;
        if (end is null)
            return TranscriptionErrors.InvalidTrim;
        var from = start ?? 0;
        if (!double.IsFinite(from) || from < 0 || !double.IsFinite(end.Value) || end.Value - from <= MinSeconds)
            return TranscriptionErrors.InvalidTrim;
        if (end.Value - from > MaxSeconds + 0.01)
            return TranscriptionErrors.TrimTooLong;
        return null;
    }
}
