namespace NoteFusion.Application.Social;

/// <summary>
/// The console's Social page (<c>Social__*</c>, read by hand in <c>SocialDependencyInjection</c>): the two platforms'
/// app credentials, where their sign-in returns (<see cref="ApiBaseUrl"/>) and where the browser goes after
/// (<see cref="ConsoleUrl"/>). A platform without its app credentials cannot be connected; the page says so.
/// </summary>
public sealed class SocialSettings
{
    /// <summary><c>Social__Enabled</c>, on unless it says false: off, the worker posts nothing.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>The Meta app's Instagram app id (Instagram API with Instagram Login), <c>Social__InstagramAppId</c>.</summary>
    public string InstagramAppId { get; init; } = string.Empty;

    /// <summary><c>Social__InstagramAppSecret</c>: a secret, env only.</summary>
    public string InstagramAppSecret { get; init; } = string.Empty;

    /// <summary>The TikTok developer app's client key, <c>Social__TikTokClientKey</c>.</summary>
    public string TikTokClientKey { get; init; } = string.Empty;

    /// <summary><c>Social__TikTokClientSecret</c>: a secret, env only.</summary>
    public string TikTokClientSecret { get; init; } = string.Empty;

    /// <summary>
    /// <c>Social__TikTokDirectPost</c>: false (the default) sends each video to the account's TikTok inbox as a draft
    /// to finish in the app (scope video.upload, no audit needed). True posts it outright (video.publish), which
    /// TikTok keeps private until the app passes its audit; while TikTok refuses a public account's direct post from an
    /// unaudited app, the video goes to the inbox as a draft instead.
    /// </summary>
    public bool TikTokDirectPost { get; init; }

    /// <summary>
    /// <c>Social__AutomationKey</c> (the <c>SOCIAL_AUTOMATION_KEY</c> secret, which the scheduled video run sends too): the
    /// one credential of <c>/api/social/automation</c>, which can only hand a video to TikTok (posted outright with
    /// <see cref="TikTokDirectPost"/>, else an inbox draft) or keep it Ready. Empty turns that door off.
    /// </summary>
    public string AutomationKey { get; init; } = string.Empty;

    /// <summary>The API's public origin, for the sign-in return address (<c>{it}/api/social/oauth/{platform}/callback</c>).</summary>
    public string ApiBaseUrl { get; init; } = "https://api.notefusion.studio";

    /// <summary>The console's origin, where the browser is sent back after connecting.</summary>
    public string ConsoleUrl { get; init; } = "https://admin.notefusion.studio";

    /// <summary>
    /// <c>Social__VideoEveryHours</c> (2 unless set; 0 turns it off): the API starts the Social video workflow
    /// (<c>social-video.yml</c>, handing its video over) once in every window of this many hours, counted from midnight
    /// UTC, through <c>GitHub__Token</c>; GitHub's own schedule skipped most runs. 1 to 24.
    /// </summary>
    public int VideoEveryHours { get; init; } = 2;

    /// <summary>
    /// <c>Social__IdlePostHours</c> (48 unless set, at least 1): a post nothing has happened to for this long — a ready video
    /// nobody sent, a draft left in TikTok's inbox, a failed, cancelled or dismissed one — is cleared off the Social page with
    /// its files. A posted one goes 3 hours after the platform confirms it.
    /// </summary>
    public int IdlePostHours { get; init; } = 48;

    /// <summary>The automation door opens only for a long random key (32+ characters); a short one leaves it shut.</summary>
    public bool AutomationReady => AutomationKey.Length >= 32;

    public bool InstagramReady => !string.IsNullOrWhiteSpace(InstagramAppId) && !string.IsNullOrWhiteSpace(InstagramAppSecret);
    public bool TikTokReady => !string.IsNullOrWhiteSpace(TikTokClientKey) && !string.IsNullOrWhiteSpace(TikTokClientSecret);

    public string RedirectUri(Core.Enums.SocialPlatform platform) =>
        $"{ApiBaseUrl.TrimEnd('/')}/api/social/oauth/{platform.ToString().ToLowerInvariant()}/callback";
}
