using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Errors;

/// <summary>Library/transcription-related error codes (module: library).</summary>
public static class LibraryErrors
{
    public static readonly Error NotFound =
        Error.NotFound("LIBRARY_NOT_FOUND", "The requested transcription was not found.");

    public static readonly Error NotOwnedByUser =
        Error.Forbidden("LIBRARY_NOT_OWNED", "This transcription belongs to another account.");

    public static readonly Error InvalidKey =
        Error.Validation("LIBRARY_INVALID_KEY",
            "Key must be a note (A–G) with an optional #/b and an optional major/minor, e.g. \"C\", \"Bb\", \"F# minor\", \"Am\".");

    public static readonly Error InvalidTempo =
        Error.Validation("LIBRARY_INVALID_TEMPO", "Tempo must be between 20 and 300 BPM.");

    public static readonly Error InvalidScore =
        Error.Validation("LIBRARY_INVALID_SCORE", "The stored score is not well-formed MusicXML, so it cannot be transposed.");

    public static readonly Error InvalidTransposition =
        Error.Validation("LIBRARY_INVALID_TRANSPOSITION", "Transpose by between -12 and 12 semitones.");

    /// <summary>
    /// Fixing notes by hand is Pro's (<see cref="Library.NoteFixing"/>): a free account's correction of a sheet's notes.
    /// The doh it chose, the hymnbook version and a transposition are versions, not corrections, and stay free.
    /// </summary>
    public static readonly Error FixNotesProRequired =
        Error.Forbidden("PRO_REQUIRED_FIX_NOTES", "Fixing notes is part of Pro. Upgrade to correct any note and keep your changes.");

    public static readonly Error ShareNotFound =
        Error.NotFound("SHARE_NOT_FOUND", "This sheet is no longer shared.");

    public static readonly Error InvalidTimeSignature =
        Error.Validation("LIBRARY_INVALID_TIME_SIGNATURE", "Time signature must be in format N/D (e.g. 4/4, 3/4, 6/8).");

    /// <summary>
    /// A bar-line move the clients never make: not whole sixteenths, or one that would leave an empty bar before the tune
    /// (or a note before its start). Sent from a sheet that changed meanwhile, it is refused rather than guessed at.
    /// </summary>
    public static readonly Error InvalidBarLine =
        Error.Validation("LIBRARY_INVALID_BAR_LINE", "The bar line could not move there. Open the sheet again and try once more.");

    public static readonly Error EmptyFolder =
        Error.Validation("LIBRARY_EMPTY_FOLDER", "There are no sheets in that folder to share.");

    /// <summary>
    /// No backing to play: none was kept, it has gone (a link's is held only while its job is fresh), or the sheet or
    /// job is not the caller's — one answer for all of these, so nobody learns what someone else has.
    /// </summary>
    public static readonly Error BackingNotFound =
        Error.NotFound("BACKING_NOT_FOUND", "There is no backing track to play for this.");

    /// <summary>
    /// The sheet shows only its free part, or none, or is rough (pay per song): its notes, key, tempo, meter, lyrics and
    /// parts stay as they are until it is unlocked. Its title, folder, share and delete stay free.
    /// </summary>
    public static readonly Error SongLocked =
        Error.Forbidden("SONG_LOCKED", "Unlock this song to change it.");
}
