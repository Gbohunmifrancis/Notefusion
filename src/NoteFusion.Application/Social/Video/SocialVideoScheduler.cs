using NoteFusion.Application.Blog.Publishing;

namespace NoteFusion.Application.Social.Video;

/// <summary>What one look at the clock did.</summary>
public enum SocialVideoTick
{
    /// <summary>Not set up: <c>Social__VideoEveryHours</c> 0, posting off, no automation key, or no <c>GitHub__Token</c>.</summary>
    Off,
    /// <summary>This window's video was already started (here, by hand, or by an earlier API before a restart).</summary>
    Done,
    /// <summary>Started now.</summary>
    Started,
    /// <summary>GitHub did not answer or refused; tried again after <see cref="SocialVideoScheduler.RetryAfter"/>.</summary>
    Failed,
    /// <summary>Waiting out a failure.</summary>
    Waiting,
}

/// <summary>
/// The API's clock for the Social video workflow (<c>social-video.yml</c>): one run in every window of
/// <see cref="SocialSettings.VideoEveryHours"/> hours from midnight UTC, started by workflow_dispatch with the video handed
/// over (a TikTok draft, or Ready). GitHub's own schedule skipped most runs. Before it starts one it asks GitHub whether a
/// run of the workflow was already created in this window, so a restart, a second API or a run by hand never doubles it.
/// A singleton: it remembers the window it has done.
/// </summary>
public sealed class SocialVideoScheduler
{
    public const string Workflow = "social-video.yml";
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);

    public static readonly IReadOnlyDictionary<string, string> Inputs = new Dictionary<string, string>
    {
        ["send_to_tiktok"] = "true",
        ["theme"] = "auto",
        ["idea"] = "",
    };

    private readonly SocialSettings _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private DateTime? _doneWindow;
    private DateTime _waitUntil = DateTime.MinValue;

    public SocialVideoScheduler(SocialSettings settings) => _settings = settings;

    /// <summary>The start of the window <paramref name="utcNow"/> falls in: whole multiples of the hours from midnight UTC.</summary>
    public static DateTime WindowStart(DateTime utcNow, int everyHours)
    {
        var start = utcNow.Date;
        var hour = utcNow.Hour - utcNow.Hour % everyHours;
        return DateTime.SpecifyKind(start.AddHours(hour), DateTimeKind.Utc);
    }

    public bool IsOn(IGitHubActions github) =>
        _settings.Enabled && _settings.VideoEveryHours > 0 && _settings.AutomationReady && github.IsConfigured;

    public async Task<SocialVideoTick> TickAsync(IGitHubActions github, DateTime utcNow, CancellationToken ct)
    {
        if (!IsOn(github))
            return SocialVideoTick.Off;
        await _gate.WaitAsync(ct);
        try
        {
            var window = WindowStart(utcNow, _settings.VideoEveryHours);
            if (_doneWindow == window)
                return SocialVideoTick.Done;
            if (utcNow < _waitUntil)
                return SocialVideoTick.Waiting;

            var runs = await github.CountRunsSinceAsync(Workflow, window, ct);
            if (runs.IsFailure)
            {
                _waitUntil = utcNow + RetryAfter;
                return SocialVideoTick.Failed;
            }
            if (runs.Value > 0)
            {
                _doneWindow = window;
                return SocialVideoTick.Done;
            }

            var started = await github.DispatchWorkflowAsync(Workflow, Inputs, ct);
            if (started.IsFailure)
            {
                _waitUntil = utcNow + RetryAfter;
                return SocialVideoTick.Failed;
            }
            _doneWindow = window;
            return SocialVideoTick.Started;
        }
        finally
        {
            _gate.Release();
        }
    }
}
