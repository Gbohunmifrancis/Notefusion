using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>Where a written song or a practice groove is: queued for the music worker, moving through it, done or failed.</summary>
public enum MusicStatus
{
    Queued,
    Planned,
    Composed,
    Reading,
    Done,
    Failed,
}

/// <summary>
/// A song a member asked ElevenLabs Music to write: Queued, then Planned (Claude's plan and title), Composed (the audio and the
/// words kept), Reading (the engine's job reading it into a sheet) and Done (the filed sheet), or Failed. Each move refuses to
/// be made out of order, so a worker that lost its place throws instead of overwriting.
/// </summary>
public class MusicSong : BaseEntity
{
    public const int KeyMaxLength = 200;
    public const int TitleMaxLength = 200;
    public const int CodeMaxLength = 100;

    private MusicSong() { } // EF Core

    public Guid UserId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public string? DeviceFingerprint { get; private set; }

    /// <summary>What the member asked for, as JSON (the preset or their idea, language, key, length).</summary>
    public string RequestJson { get; private set; } = "{}";
    public MusicStatus Status { get; private set; }
    public string? Title { get; private set; }
    public string? PlanJson { get; private set; }

    /// <summary>
    /// The written song's audio in the file store (an unguessable path, never handed to a client); deleted with this row, or
    /// let go when its owner deletes the song's sheet (<see cref="ForgetAudio"/>).
    /// </summary>
    public string? AudioKey { get; private set; }

    /// <summary>The words as written (JSON).</summary>
    public string? WordsJson { get; private set; }

    /// <summary>ElevenLabs' own id for the song, when it gave one.</summary>
    public string? ProviderSongId { get; private set; }

    /// <summary>The engine's job reading the song (<see cref="TranscriptionJob.JobId"/>).</summary>
    public string? JobId { get; private set; }
    public Guid? SavedId { get; private set; }
    public string? FailureCode { get; private set; }
    public int Attempts { get; private set; }

    /// <summary>Steps that stopped on an error (or whose claim went stale) before it moved on: the worker waits longer after each, then gives up.</summary>
    public int StepErrors { get; private set; }

    /// <summary>After a step stopped on an error, not tried again before this.</summary>
    public DateTime? RetryAtUtc { get; private set; }

    /// <summary>ElevenLabs generations sent for this song, counted and saved before each send (a refusal's retry counts again; a send that never left is taken back).</summary>
    public int Generations { get; private set; }

    /// <summary>Asked as a free account's one try (stamped at the request), whatever the account is later.</summary>
    public bool Trial { get; private set; }
    public DateTime? ClaimedAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }

    public static MusicSong Queue(Guid userId, string requestJson, string? deviceFingerprint, DateTime utcNow, bool trial = false)
        => new()
        {
            Id = Guid.NewGuid(),
            UserId = Guard.AgainstEmpty(userId),
            RequestJson = Guard.NotNullOrWhiteSpace(requestJson),
            DeviceFingerprint = deviceFingerprint,
            Status = MusicStatus.Queued,
            CreatedAtUtc = utcNow,
            Trial = trial,
        };

    public void Plan(string planJson, string title)
    {
        Expect(MusicStatus.Queued);
        PlanJson = Guard.NotNullOrWhiteSpace(planJson);
        var text = Guard.NotNullOrWhiteSpace(title).Trim();
        Title = text.Length <= TitleMaxLength ? text : text[..TitleMaxLength];
        Status = MusicStatus.Planned;
    }

    public void Compose(string audioKey, string wordsJson, string? providerSongId)
    {
        Expect(MusicStatus.Planned);
        var key = Guard.NotNullOrWhiteSpace(audioKey);
        if (key.Length > KeyMaxLength)
            throw new ArgumentException($"An audio key is at most {KeyMaxLength} characters.", nameof(audioKey));
        AudioKey = key;
        WordsJson = Guard.NotNullOrWhiteSpace(wordsJson);
        ProviderSongId = providerSongId;
        Status = MusicStatus.Composed;
    }

    public void Read(string jobId)
    {
        Expect(MusicStatus.Composed);
        JobId = Guard.NotNullOrWhiteSpace(jobId);
        Status = MusicStatus.Reading;
    }

    public void Finish(Guid savedId, DateTime utcNow)
    {
        Expect(MusicStatus.Reading);
        SavedId = Guard.AgainstEmpty(savedId);
        Status = MusicStatus.Done;
        ClaimedAtUtc = null;
        CompletedAtUtc = utcNow;
    }

    /// <summary>Gives up with a code; a song already done or failed cannot.</summary>
    public void Fail(string code, DateTime utcNow)
    {
        if (Status is MusicStatus.Done or MusicStatus.Failed)
            throw new InvalidOperationException($"A {Status} song cannot fail.");
        FailureCode = Guard.NotNullOrWhiteSpace(code);
        Status = MusicStatus.Failed;
        ClaimedAtUtc = null;
        CompletedAtUtc = utcNow;
    }

    /// <summary>
    /// The song's sheet was deleted by its owner: the recording goes with it (BackingCleanupInterceptor deletes the file once
    /// this commits), and the row stays for the counts.
    /// </summary>
    public void ForgetAudio() => AudioKey = null;

    /// <summary>The song's filed sheet was replaced by its owner's Save: the kept sheet is the song's now.</summary>
    public void MoveSaved(Guid savedId)
    {
        if (SavedId is null)
            throw new InvalidOperationException("A song with no sheet has none to move.");
        SavedId = Guard.AgainstEmpty(savedId);
    }

    /// <summary>A worker takes the song for one more try.</summary>
    public void Claim(DateTime utcNow)
    {
        if (Status is MusicStatus.Done or MusicStatus.Failed)
            throw new InvalidOperationException($"A {Status} song cannot be claimed.");
        ClaimedAtUtc = utcNow;
        Attempts++;
    }

    public void Release() => ClaimedAtUtc = null;

    private void Expect(MusicStatus status)
    {
        if (Status != status)
            throw new InvalidOperationException($"A {Status} song cannot make that move (it must be {status}).");
    }
}
