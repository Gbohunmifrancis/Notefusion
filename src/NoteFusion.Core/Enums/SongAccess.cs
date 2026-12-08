namespace NoteFusion.Core.Enums;

/// <summary>
/// How much of a finished sheet its owner may see, stamped when the job is submitted (pay per song). The values are
/// stored, so they never change.
/// </summary>
public enum SongAccess
{
    /// <summary>Made before pay per song, or with the switch off: the old rules (trial, bought one, ad, Pro) decide.</summary>
    Legacy = 0,

    /// <summary>Shown whole: Pro, a choir seat, a trial, a bought transcription.</summary>
    Whole = 1,

    /// <summary>A free account's sheet: its first seconds (the free part) until a song credit opens the rest.</summary>
    FreePart = 2,

    /// <summary>
    /// A free account's take once its month's free take is used: nothing is shown until a song credit is spent. At most
    /// <c>PayPerSong.LockedPerDay</c> locked takes may be sent in a rolling day.
    /// </summary>
    Locked = 3
}
