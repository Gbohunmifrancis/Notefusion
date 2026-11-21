namespace NoteFusion.Application.Common.Settings;

/// <summary>
/// What the app stores currently carry (section <c>AppRelease</c>). Env-driven like the rest:
/// <c>AppRelease__LatestBuild</c>, <c>AppRelease__ReleaseNotes</c>. Set on the deploy that follows a
/// store release, which is the only moment anything here changes.
/// </summary>
/// <remarks>
/// Builds, not version strings, are what the client compares — <c>"1.10.0" &lt; "1.9.0"</c> when
/// compared as text, and the build number EAS assigns is monotonic by construction. The version
/// string here is for the dialog to read out, nothing more.
/// </remarks>
public sealed class AppReleaseSettings
{
    private readonly string _latestVersion = "1.0.0";
    private readonly int _latestBuild;
    private readonly string _releaseNotes = "";
    private volatile StoreRelease? _store;

    /// <summary>
    /// Human-readable version of the newest store build, for display only: Google Play's own name for the build it serves
    /// (<see cref="FromStore"/>) when that is newer than the configured one.
    /// </summary>
    public string LatestVersion
    {
        get => StoreIsNewer ? _store!.Version : _latestVersion;
        init => _latestVersion = value;
    }

    /// <summary>
    /// Build number of the newest store release. Clients below this are offered an update. The configured value or the build
    /// Google Play's production track serves (<see cref="FromStore"/>, read hourly by <c>AppUpdateNoticeWorker</c>), whichever
    /// is higher, so a release prompts every older phone without a deploy. Zero means "nothing to announce".
    /// </summary>
    public int LatestBuild
    {
        get => Math.Max(_latestBuild, _store?.Build ?? 0);
        init => _latestBuild = value;
    }

    /// <summary>What Google Play's production track last served: its newest fully rolled-out build, its name and its notes.</summary>
    public sealed record StoreRelease(int Build, string Version, string Notes);

    /// <summary>What the store was last read to serve (null before the first read, or with no Play access).</summary>
    public StoreRelease? Store => _store;

    /// <summary>Takes the build Google Play serves: from here it answers <see cref="LatestBuild"/> when newer than the configured one.</summary>
    public void FromStore(StoreRelease release) => _store = release;

    private bool StoreIsNewer => _store is { } s && s.Build > _latestBuild;

    /// <summary>
    /// Oldest build still allowed to run. Clients below this are hard-blocked — no dismiss, no
    /// back button — so raising it is a decision to break every installed copy underneath it.
    /// </summary>
    /// <remarks>
    /// Raise it only once the replacement build is live in the store <em>and</em> propagated. Set
    /// too early it shows an undismissable dialog pointing at an update that is not there yet.
    /// Zero, the default, blocks nobody.
    /// </remarks>
    public int MinimumBuild { get; init; }

    /// <summary>
    /// What changed, shown in the update dialog. Empty is fine; the dialog omits the line. The configured notes, else the
    /// release notes Google Play shows for the build it serves when that is the newer one.
    /// </summary>
    public string ReleaseNotes
    {
        get => !string.IsNullOrWhiteSpace(_releaseNotes) || !StoreIsNewer ? _releaseNotes : _store!.Notes;
        init => _releaseNotes = value;
    }

    /// <summary>Where the Android update button goes.</summary>
    public string AndroidStoreUrl { get; init; } =
        "https://play.google.com/store/apps/details?id=com.notefusion.com";

    /// <summary>Where the iOS update button goes. Empty until the app is listed.</summary>
    public string IosStoreUrl { get; init; } = "";

    /// <summary>
    /// How often the update-notice sweep runs. Hourly is plenty: the notice is once per device per
    /// version, so a tighter loop only re-scans rows it has already handled.
    /// </summary>
    public int NoticeIntervalMinutes { get; init; } = 60;
}
