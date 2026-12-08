using NoteFusion.Core.Seedwork;
using NoteFusion.Shared.Guards;

namespace NoteFusion.Core.Entities;

/// <summary>
/// One row per anonymous try-it-free transcription from the website: a thirty-second preview made
/// with no account. The row is the job's credential (only a job id that is here can be polled
/// anonymously), the per-device and per-address throttle counts it, and the dashboard's web funnel
/// reads it — a preview that is later <see cref="Claim">claimed</see> by a new account is a conversion.
/// </summary>
public class PreviewJob : BaseEntity
{
    private PreviewJob() { } // EF Core

    /// <summary>The ML service's job id — what the browser polls with.</summary>
    public string JobId { get; private set; } = string.Empty;

    /// <summary>"upload" (a recording or file) or "link" (a song behind a streaming link).</summary>
    public string Kind { get; private set; } = "upload";

    /// <summary>The browser, as the opaque device hash the client sends; null when it sent none.</summary>
    public string? DeviceFingerprint { get; private set; }

    public string? Ip { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>When the worker reported a terminal state; null while running or never polled to the end.</summary>
    public DateTime? CompletedAtUtc { get; private set; }
    public bool Succeeded { get; private set; }

    /// <summary>A linked song's title, for the dashboard's feed. Null for a recording.</summary>
    public string? SourceTitle { get; private set; }

    /// <summary>The account that signed up after seeing this preview, when one did.</summary>
    public Guid? ClaimedByUserId { get; private set; }
    public DateTime? ClaimedAtUtc { get; private set; }

    /// <summary>
    /// The whole result of a finished preview, kept for the account that claims it (pay per song: the claimed sheet is
    /// its owner's, shown in part until a credit opens it). Null until the preview settles, and cleared with the claim.
    /// </summary>
    public string? ResultJson { get; private set; }

    /// <summary>The preview's sheet cut to its free part (<c>FreePartDto</c> as JSON), when the worker returned one.</summary>
    public string? FreePartJson { get; private set; }

    /// <summary>The job the claimed preview became in its new owner's account; null until claimed.</summary>
    public Guid? ClaimedJobId { get; private set; }

    /// <summary>
    /// Pay per song: the preview was sent while the switch was on, so its result is shown to nobody until an account
    /// claims it, and then only as that account's take. Stamped at submit and kept, so turning the switch off later
    /// never hands a whole sheet read for an account to a visitor.
    /// </summary>
    public bool HiddenUntilClaimed { get; private set; }

    /// <summary>
    /// How long a hidden preview nobody claimed keeps its result after it settled; then the result and free part are
    /// cleared (the row stays, for the counts and limits that read it), and a claim finds nothing to file.
    /// </summary>
    public static readonly TimeSpan KeepUnclaimedResultFor = TimeSpan.FromDays(30);

    /// <summary>Keeps the finished preview's result and its free part, for a claim.</summary>
    public void KeepResult(string? resultJson, string? freePartJson)
    {
        ResultJson = resultJson;
        FreePartJson = freePartJson;
    }

    /// <summary>Records the job the claim made.</summary>
    public void ClaimedAs(Guid jobId) => ClaimedJobId = Guard.AgainstEmpty(jobId);

    /// <param name="hiddenUntilClaimed">Pay per song: see <see cref="HiddenUntilClaimed"/>.</param>
    public static PreviewJob Record(
        string jobId, string kind, string? deviceFingerprint, string? ip, DateTime utcNow, bool hiddenUntilClaimed = false)
        => new()
        {
            Id = Guid.NewGuid(),
            JobId = Guard.NotNullOrWhiteSpace(jobId),
            Kind = kind == "link" ? "link" : "upload",
            DeviceFingerprint = string.IsNullOrWhiteSpace(deviceFingerprint) ? null : deviceFingerprint,
            Ip = string.IsNullOrWhiteSpace(ip) ? null : ip.Trim(),
            CreatedAtUtc = utcNow,
            HiddenUntilClaimed = hiddenUntilClaimed
        };

    /// <summary>Idempotent: the first terminal observation wins.</summary>
    public bool Complete(bool succeeded, string? sourceTitle, DateTime utcNow)
    {
        if (CompletedAtUtc is not null) return false;
        CompletedAtUtc = utcNow;
        Succeeded = succeeded;
        SourceTitle = string.IsNullOrWhiteSpace(sourceTitle) ? null : sourceTitle.Trim();
        return true;
    }

    /// <summary>Idempotent: the first account to claim keeps the credit.</summary>
    public bool Claim(Guid userId, DateTime utcNow)
    {
        if (ClaimedByUserId is not null) return false;
        ClaimedByUserId = Guard.AgainstEmpty(userId);
        ClaimedAtUtc = utcNow;
        return true;
    }
}
