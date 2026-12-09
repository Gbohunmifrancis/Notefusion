using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// A percussion loop made for one saved sheet to rehearse over: Queued, then Done or Failed in one step. When it is done its
/// file is kept on the sheet (<see cref="Transcription.KeepGroove"/>); the row stays as the account's count of grooves made.
/// </summary>
public class MusicGroove : BaseEntity
{
    public const int FeelTextMaxLength = 200;

    private MusicGroove() { } // EF Core

    public Guid UserId { get; private set; }
    public Guid TranscriptionId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public string? DeviceFingerprint { get; private set; }

    /// <summary>A preset's id, or "custom" with <see cref="FeelText"/>.</summary>
    public string Feel { get; private set; } = string.Empty;
    public string? FeelText { get; private set; }
    public int Bpm { get; private set; }

    /// <summary>"4/4" or "3/4".</summary>
    public string Meter { get; private set; } = "4/4";
    public MusicStatus Status { get; private set; }
    public int Attempts { get; private set; }

    /// <summary>ElevenLabs generations sent for this groove, counted and saved before each send (an off-tempo second loop counts again; a send that never left is taken back).</summary>
    public int Generations { get; private set; }

    /// <summary>Asked as a free account's one try (stamped at the request), whatever the account is later.</summary>
    public bool Trial { get; private set; }
    public string? AudioKey { get; private set; }
    public int? Bars { get; private set; }
    public string? FailureCode { get; private set; }
    public DateTime? ClaimedAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }

    public static MusicGroove Queue(Guid userId, Guid transcriptionId, string feel, string? feelText, int bpm, string meter,
        string? deviceFingerprint, DateTime utcNow, bool trial = false)
    {
        var text = feelText?.Trim();
        return new MusicGroove
        {
            Id = Guid.NewGuid(),
            UserId = Guard.AgainstEmpty(userId),
            TranscriptionId = Guard.AgainstEmpty(transcriptionId),
            Feel = Guard.NotNullOrWhiteSpace(feel),
            FeelText = string.IsNullOrEmpty(text) ? null : text.Length <= FeelTextMaxLength ? text : text[..FeelTextMaxLength],
            Bpm = bpm,
            Meter = Guard.NotNullOrWhiteSpace(meter),
            DeviceFingerprint = deviceFingerprint,
            Status = MusicStatus.Queued,
            CreatedAtUtc = utcNow,
            Trial = trial,
        };
    }

    public void Finish(string audioKey, int bars, DateTime utcNow)
    {
        if (Status != MusicStatus.Queued)
            throw new InvalidOperationException($"A {Status} groove cannot finish.");
        AudioKey = Guard.NotNullOrWhiteSpace(audioKey);
        Bars = bars;
        Status = MusicStatus.Done;
        ClaimedAtUtc = null;
        CompletedAtUtc = utcNow;
    }

    public void Fail(string code, DateTime utcNow)
    {
        if (Status != MusicStatus.Queued)
            throw new InvalidOperationException($"A {Status} groove cannot fail.");
        FailureCode = Guard.NotNullOrWhiteSpace(code);
        Status = MusicStatus.Failed;
        ClaimedAtUtc = null;
        CompletedAtUtc = utcNow;
    }

    public void Claim(DateTime utcNow)
    {
        if (Status != MusicStatus.Queued)
            throw new InvalidOperationException($"A {Status} groove cannot be claimed.");
        ClaimedAtUtc = utcNow;
        Attempts++;
    }

    public void Release() => ClaimedAtUtc = null;

    /// <summary>The sheet it was made for was replaced by a Save (<see cref="Transcription.TakePlaybackFrom"/>): it belongs to the kept one.</summary>
    public void MoveTo(Guid transcriptionId) => TranscriptionId = Guard.AgainstEmpty(transcriptionId);
}
