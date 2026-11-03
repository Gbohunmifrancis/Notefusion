namespace NoteFusion.Core.Entities;

/// <summary>
/// A recording kept to improve the engine, only for an account with "Help improve NoteFusion" on (<see cref="User.HelpImprove"/>,
/// on by default): every upload or mic take of theirs is held <c>EngineSampleRules.Pending</c> after it is
/// sent, and kept <c>EngineSampleRules.Kept</c> once its owner says the result was off or close; anything else is deleted when
/// its time is up, when they say "spot on", or when they turn the switch off. The audio sits in the backings' store under the
/// owner's own folder (<see cref="StorageKey"/>), so a closed account takes it with it; the row goes with the account too.
/// </summary>
public class EngineSample
{
    public const int ContentTypeMaxLength = 60;
    public const int IssueMaxLength = 16;

    private EngineSample()
    {
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public string JobId { get; private set; } = string.Empty;
    public string StorageKey { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = "application/octet-stream";
    public long Bytes { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>When it is deleted, unless a verdict keeps it longer.</summary>
    public DateTime KeepUntilUtc { get; private set; }

    /// <summary>The owner's verdict that kept it (1 off, 3 close) and what was off; null while it only waits.</summary>
    public int? Verdict { get; private set; }

    public string? Issue { get; private set; }

    public static EngineSample Hold(Guid userId, string jobId, string storageKey, string contentType, long bytes, DateTime utcNow, TimeSpan pending)
        => new()
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            JobId = jobId,
            StorageKey = storageKey,
            ContentType = contentType.Length > ContentTypeMaxLength ? contentType[..ContentTypeMaxLength] : contentType,
            Bytes = bytes,
            CreatedAtUtc = utcNow,
            KeepUntilUtc = utcNow + pending,
        };

    /// <summary>Its owner said the result was off or close: kept for the test set until <paramref name="until"/>.</summary>
    public void Keep(int verdict, string? issue, DateTime until)
    {
        Verdict = verdict;
        Issue = issue is { Length: > IssueMaxLength } ? issue[..IssueMaxLength] : issue;
        KeepUntilUtc = until;
    }

    /// <summary>Not needed (a "spot on", a changed mind): deleted at the next sweep.</summary>
    public void Release(DateTime utcNow)
    {
        Verdict = null;
        Issue = null;
        KeepUntilUtc = utcNow;
    }
}
