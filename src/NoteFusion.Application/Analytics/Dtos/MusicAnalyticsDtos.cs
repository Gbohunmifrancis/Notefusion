namespace NoteFusion.Application.Analytics.Dtos;

/// <summary>
/// The console's Music page for one window: written songs and practice grooves a day, by style and language, failures by code, the
/// ElevenLabs credits spent, trial against Pro and the sheets' mean confidence. Aggregates only: never a person's words, idea,
/// style text or Claude's draft.
/// </summary>
/// <param name="CreditsSpent">Generations sent to ElevenLabs as the rows record them, times <c>MusicAnalytics.CreditsPerGeneration</c>.</param>
/// <param name="Generations">The generations behind <paramref name="CreditsSpent"/>.</param>
/// <param name="TrialSongs">Songs asked by an account that is not on Pro now (a free account's one try).</param>
/// <param name="ProSongs">Songs asked by an account on Pro now.</param>
/// <param name="MeanConfidence">The mean overall confidence of the filed sheets of finished songs; null with none.</param>
public sealed record MusicAnalyticsDto(
    DateTime FromUtc,
    DateTime ToUtc,
    IReadOnlyList<MusicDayDto> Days,
    IReadOnlyList<MusicCountDto> ByPreset,
    IReadOnlyList<MusicCountDto> ByLanguage,
    IReadOnlyList<MusicCountDto> ByFeel,
    IReadOnlyList<MusicFailureDto> Failures,
    int Songs,
    int Grooves,
    int Generations,
    long CreditsSpent,
    int TrialSongs,
    int ProSongs,
    double? MeanConfidence);

/// <param name="Date">A reporting day (WAT), "2026-12-09".</param>
public sealed record MusicDayDto(string Date, int Songs, int Grooves, int Failed);

public sealed record MusicCountDto(string Id, int Count);

public sealed record MusicFailureDto(string Code, int Count);
