namespace NoteFusion.Application.Preview;

/// <summary>
/// The website's try-it-free preview: how much of a clip is transcribed, and how many previews a browser
/// or an address gets before being asked to sign up.
/// </summary>
/// <remarks>
/// One per browser, ever: a preview is a taste, and an account is where the free transcriptions are. It
/// used to be five a day, renewed daily, which was a free tier with no end for anyone who never signed up.
/// The browser id is the visitor's own to clear, so the address ceiling backs it up; it stays above one
/// because a church's Wi-Fi or a carrier NAT puts many people behind a single IP.
/// <para>
/// A visitor never holds up an account. Previews run in the worker's own lane, behind every signed-in job, Pro or free
/// (<c>TranscribePriority.Preview</c>); at most <see cref="MaxInFlight"/> wait or run at once, and at most
/// <see cref="MaxInFlightPerAddress"/> from one address, past which a visitor is asked to make a free account or come
/// back shortly; and a preview's file may be <see cref="MaxUploadBytes"/> at most, as only its first
/// <see cref="Seconds"/> are read.
/// </para>
/// </remarks>
public static class PreviewLimits
{
    public const double Seconds = 30;
    public const int PerDevice = 1;
    public const int PerAddressPerDay = 10;

    /// <summary>Visitors' previews waiting or running at once, everyone's together.</summary>
    public const int MaxInFlight = 8;

    /// <summary>...and from one address: a church's Wi-Fi may try two at once, a script may not try ten.</summary>
    public const int MaxInFlightPerAddress = 2;

    /// <summary>A preview's largest file: a song as MP3 or M4A fits, and thirty seconds of it is all that is read.</summary>
    public const long MaxUploadBytes = 10 * 1024 * 1024;

    /// <summary>
    /// A preview with no end recorded counts as in flight this long. The worker's webhook and the completion sweep
    /// settle every one, so this only keeps a row that somehow never settled from holding a place for good.
    /// </summary>
    public static readonly TimeSpan InFlightFor = TimeSpan.FromHours(1);
}
