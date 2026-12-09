namespace NoteFusion.Application.Music;

/// <summary>
/// Write a song's and Practice grooves' switches and limits, from the <c>Music</c> section (<c>Music__Enabled</c>, …), read by hand
/// (<c>Infrastructure/Music/MusicSettingsResolver</c>) so an unset variable, which arrives as "", keeps the default. The model
/// (<c>Music__Model</c>) is ElevenLabs' own setting (<c>ElevenLabsSettings</c>), not repeated here.
/// </summary>
public sealed class MusicSettings
{
    /// <summary>Two requests in flight per account, songs and grooves together (a row not yet Done or Failed).</summary>
    public const int InFlightPerAccount = 2;

    /// <summary>
    /// Off by default, until the owner has ElevenLabs' written confirmation of the grant's rights: every route answers
    /// <c>MUSIC_OFF</c> (the anonymous status excepted) and the worker does nothing.
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// Off by default: nothing ElevenLabs made (a written song's recording, its band backing, a groove) may be downloaded,
    /// only played in the app.
    /// </summary>
    public bool AllowDownload { get; init; }

    /// <summary>Songs a Pro account may ask for in a UTC month.</summary>
    public int ProSongsPerMonth { get; init; } = 10;

    /// <summary>Grooves a Pro account may ask for in a UTC month.</summary>
    public int ProGroovesPerMonth { get; init; } = 30;

    /// <summary>Songs and grooves the worker composes at once (ElevenLabs' two on our tier).</summary>
    public int AtOnce { get; init; } = 2;

    /// <summary>Songs and grooves asked for in a UTC day, all accounts, failed ones included. 0 turns the cap off.</summary>
    public int SongsPerDay { get; init; } = 300;
}
