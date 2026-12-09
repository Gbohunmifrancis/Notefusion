using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Music;

/// <summary>Makes a song from a plan: the audio and the words as sung, with their times. Nothing is retried here, as every send costs money.</summary>
public interface IMusicGenerator
{
    /// <summary>False until the provider's key is set; every compose is then refused with <see cref="MusicErrors.Off"/>.</summary>
    bool Ready { get; }

    Task<Result<ComposedMusic>> ComposeAsync(MusicPlan plan, CancellationToken ct);
}

/// <summary>What to make: sections in order, and whether it has no singing.</summary>
public sealed record MusicPlan(IReadOnlyList<MusicChunk> Chunks, bool Instrumental);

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
}
