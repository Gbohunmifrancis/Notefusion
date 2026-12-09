using NoteFusion.Core.Entities;

namespace NoteFusion.Application.Music;

/// <summary>
/// <c>POST /api/music/songs</c>: what to write. <c>Words</c> (at most 2,000 characters) or the idea is enough, so either may be left
/// out (null reads as ""); with no words Claude writes them from <c>Idea</c> (3 to 500 characters) in <c>Language</c> ("en" or "yo"). <c>Style</c> is a preset id
/// (<see cref="MusicPresets.SongStyles"/>) or "custom" with <c>StyleText</c> (at most 200 characters).
/// </summary>
public sealed record SongRequestDto(
    string? Words, string? Idea, string Language, string Style, string? StyleText, string Voice, string Pace, string Length, string Meter)
{
    public const int WordsMax = 2000, IdeaMin = 3, IdeaMax = 500, StyleTextMax = 200;

    public static readonly string[] Voices = ["female", "male"];
    public static readonly string[] Paces = ["slow", "medium", "lively"];
    public static readonly string[] Lengths = ["short", "full"];
    public static readonly string[] Meters = ["4/4", "3/4"];
}

/// <summary><c>POST /api/library/{id}/groove</c>: a preset's id or "custom" with its words (at most 200 characters).</summary>
public sealed record GrooveRequestDto(string Feel, string? FeelText);

/// <summary>A request taken: the row to follow.</summary>
public sealed record MusicIdDto(Guid Id);

public sealed record MusicOptionDto(string Id, string Name);

/// <summary>
/// <c>GET /api/music</c> (anonymous): whether it is on, the caller's allowance and what is offered. The counts are null for a
/// visitor; <c>SongsPerMonth</c>/<c>GroovesPerMonth</c> are what Pro gets, so a free account is shown what it would have.
/// <c>TrialSong</c>/<c>TrialGroove</c>: a free account whose one try of that kind is still to be had.
/// </summary>
public sealed record MusicHomeDto(
    bool Enabled,
    bool SignedIn,
    bool Pro,
    int? SongsLeft,
    int SongsPerMonth,
    int? GroovesLeft,
    int GroovesPerMonth,
    bool? TrialSong,
    bool? TrialGroove,
    DateTime? ResetsAtUtc,
    IReadOnlyList<MusicOptionDto> Presets,
    IReadOnlyList<MusicOptionDto> GrooveFeels,
    IReadOnlyList<MusicOptionDto> Languages,
    bool AllowDownload);

/// <summary>A song as its owner follows it: <c>Stage</c> is writing, composing, reading, ready or failed; <c>Error</c> the code a failed one gave.</summary>
public sealed record MusicSongDto(
    Guid Id, string Status, string Stage, string? Title, string? JobId, Guid? SavedId, string? Error, DateTime CreatedAtUtc)
{
    public static MusicSongDto Of(MusicSong song) => new(
        song.Id, song.Status.ToString().ToLowerInvariant(), StageOf(song.Status), song.Title, song.JobId, song.SavedId,
        song.FailureCode, song.CreatedAtUtc);

    public static string StageOf(MusicStatus status) => status switch
    {
        MusicStatus.Queued => "writing",
        MusicStatus.Planned => "composing",
        MusicStatus.Composed or MusicStatus.Reading => "reading",
        MusicStatus.Done => "ready",
        _ => "failed",
    };
}

/// <summary>
/// A groove as its owner follows it (<c>GET /api/music/grooves/{id}</c>): <c>Stage</c> is making, ready or failed; <c>Error</c> the
/// code a failed one gave. Once ready, the sheet's own read carries the groove.
/// </summary>
public sealed record MusicGrooveDto(Guid Id, string Status, string Stage, string? Error)
{
    public static MusicGrooveDto Of(MusicGroove groove) => new(
        groove.Id, groove.Status.ToString().ToLowerInvariant(), StageOf(groove.Status), groove.FailureCode);

    public static string StageOf(MusicStatus status) => status switch
    {
        MusicStatus.Done => "ready",
        MusicStatus.Failed => "failed",
        _ => "making",
    };
}

/// <summary>A saved sheet's practice groove: the feel it was made in, its length in bars and the tempo it was fitted to.</summary>
public sealed record GrooveDto(string Feel, int Bars, double Bpm);
