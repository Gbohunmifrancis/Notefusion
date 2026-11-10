namespace NoteFusion.Core.Entities;

/// <summary>
/// Something the Advisor noticed by itself and told the admins of (<c>AdvisorWatchWorker</c>): a person ready to pay, a
/// member going quiet, transcriptions failing, a traffic source that turns into paying accounts. Worked out in code from
/// the app's own rows, never by Claude; Claude only drafts the note a person's alert opens on. One row per
/// <see cref="Key"/>, so the same thing is told once. A person's alerts go with the account.
/// </summary>
public class AdvisorAlert
{
    public const string ReadyToPay = "ready_to_pay";
    public const string GoingQuiet = "going_quiet";
    public const string FailureSpike = "failure_spike";
    public const string SourceConverts = "source_converts";

    public const int TitleMaxLength = 80;
    public const int DetailMaxLength = 400;
    public const int NextStepMaxLength = 300;
    public const int KeyMaxLength = 120;

    private AdvisorAlert()
    {
    }

    public Guid Id { get; private set; }

    /// <summary><see cref="ReadyToPay"/>, <see cref="GoingQuiet"/>, <see cref="FailureSpike"/> or <see cref="SourceConverts"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>What makes it the same alert: the kind, its subject and the window it may be told once in.</summary>
    public string Key { get; private set; } = string.Empty;

    /// <summary>The account it is about; null for an alert about the whole product.</summary>
    public Guid? UserId { get; private set; }

    public string Title { get; private set; } = string.Empty;

    /// <summary>What was seen, with its figures.</summary>
    public string Detail { get; private set; } = string.Empty;

    /// <summary>What to do about it, in one line.</summary>
    public string NextStep { get; private set; } = string.Empty;

    /// <summary>The console page it opens on (<c>/advisor?person=…</c>, <c>/transcriptions</c>, <c>/traffic</c>).</summary>
    public string Url { get; private set; } = "/advisor";

    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>When the admins' consoles and phones were told; null while it waits (the night, the day's cap).</summary>
    public DateTime? PushedAtUtc { get; private set; }

    /// <summary>When Claude's note for the person was drafted, so the alert opens on it ready to send.</summary>
    public DateTime? DraftedAtUtc { get; private set; }

    /// <summary>When an admin put it away.</summary>
    public DateTime? DismissedAtUtc { get; private set; }

    public static AdvisorAlert Create(
        string kind, string key, Guid? userId, string title, string detail, string nextStep, string url, DateTime utcNow)
        => new()
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            Key = Clip(key, KeyMaxLength),
            UserId = userId,
            Title = Clip(title, TitleMaxLength),
            Detail = Clip(detail, DetailMaxLength),
            NextStep = Clip(nextStep, NextStepMaxLength),
            Url = url,
            CreatedAtUtc = utcNow,
        };

    public void MarkPushed(DateTime utcNow) => PushedAtUtc ??= utcNow;

    public void MarkDrafted(DateTime utcNow) => DraftedAtUtc ??= utcNow;

    public void Dismiss(DateTime utcNow) => DismissedAtUtc ??= utcNow;

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
