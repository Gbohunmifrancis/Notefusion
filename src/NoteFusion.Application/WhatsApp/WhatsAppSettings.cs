namespace NoteFusion.Application.WhatsApp;

/// <summary>
/// NoteFusion's WhatsApp number on Meta's Cloud API (section "WhatsApp", <c>WhatsApp__*</c>; docs/DEPLOYMENT.md
/// "WhatsApp"). Read by hand in Infrastructure so an unset variable (an empty string) keeps the default. Here rather than
/// in Infrastructure because the replies need the site's address and the hourly cap, and the webhook needs to know
/// whether it is on.
/// </summary>
public sealed class WhatsAppSettings
{
    /// <summary>The switch: off (the default), the webhook answers 404 and the worker sends nothing.</summary>
    public bool Enabled { get; init; }

    /// <summary>The business phone number's id in Meta (not the number itself): where messages are sent from.</summary>
    public string PhoneNumberId { get; init; } = string.Empty;

    /// <summary>A System User's permanent token with whatsapp_business_messaging and whatsapp_business_management.</summary>
    public string AccessToken { get; init; } = string.Empty;

    /// <summary>The Meta app's secret: every webhook is signed with it (<c>X-Hub-Signature-256</c>).</summary>
    public string AppSecret { get; init; } = string.Empty;

    /// <summary>Our own word, typed into Meta's webhook settings, which Meta echoes when it verifies the address.</summary>
    public string VerifyToken { get; init; } = string.Empty;

    public string ApiVersion { get; init; } = "v27.0";
    public string GraphBaseUrl { get; init; } = "https://graph.facebook.com";

    /// <summary>The website the replies link to (the result, the hymn pages and their PDFs, the account link).</summary>
    public string SiteUrl { get; init; } = "https://notefusion.studio";

    /// <summary>
    /// The chat's address people are sent to (Home's tip, its notification): <c>wa.me</c> with a first "hi" typed for
    /// them. Only ever shown as a link or a QR code, never as a number to read.
    /// </summary>
    public string ChatUrl { get; init; } = "https://wa.me/2349157581398?text=hi";

    /// <summary>Messages one contact may send in an hour before the rest wait out the hour (one "slow down" an hour).</summary>
    public int MessagesPerContactPerHour { get; init; } = 20;

    /// <summary>
    /// The approved template (WhatsApp Manager, category Utility) sent when a sheet is ready after the person's 24-hour
    /// window has closed: body <c>{{1}}</c> the sheet's title, a URL button ending in <c>{{1}}</c> the job's path. Empty:
    /// off, and such a sheet is not sent. Each one is charged by Meta.
    /// </summary>
    public string ReadyTemplate { get; init; } = string.Empty;

    /// <summary>
    /// The approved template for a practice reminder outside the window: body <c>{{1}}</c> the first name, <c>{{2}}</c> the
    /// streak's days. Empty: off, and a reminder goes only inside the window, as a plain message.
    /// </summary>
    public string ReminderTemplate { get; init; } = string.Empty;

    /// <summary>
    /// The approved Authentication template (WhatsApp Manager, category Authentication, a Copy code button) that carries a
    /// security code to an account that asked for its codes here too: the code is the body's <c>{{1}}</c> and the button's
    /// value. Sent inside the window as well, as Meta wants one-time codes in that category. Empty: off.
    /// </summary>
    public string CodeTemplate { get; init; } = string.Empty;

    /// <summary>The templates' language code as approved ("en").</summary>
    public string TemplateLanguage { get; init; } = "en";

    /// <summary>Part tracks one contact may be sent in a day (a rolling 24 hours).</summary>
    public int PartTracksPerContactPerDay { get; init; } = 10;

    /// <summary>
    /// Part tracks all the numbers linked to one account may be sent in a day together (a rolling 24 hours,
    /// <c>WhatsApp__PartTracksPerAccountPerDay</c>), so a second number linked does not double them.
    /// </summary>
    public int PartTracksPerAccountPerDay { get; init; } = 10;

    /// <summary>
    /// The sheet played back as a voice note (<see cref="WhatsAppPlayback"/>: after a ready sheet, and to "play", "slow" or a
    /// part's name), at most this many a rolling day to one number and to all the numbers linked to one account together
    /// (<c>WhatsApp__PlaybacksPerDay</c>). Apart from the carol part tracks, so December's carols and a person's own sheets
    /// never take each other's room.
    /// </summary>
    public int PlaybacksPerDay { get; init; } = 20;

    /// <summary>
    /// WhatsApp numbers one account may have linked at a time (<c>WhatsApp__MaxNumbersPerAccount</c>): one, the person's
    /// own phone, never a Pro account shared out to a group's phones (a choir has its own seats). At 1 a new number takes
    /// the old one's place (<see cref="WhatsAppLinks"/>); set higher, an account keeps that many and the next is refused.
    /// </summary>
    public int MaxNumbersPerAccount { get; init; } = 1;

    /// <summary>
    /// A number's transcriptions count on the number whatever account it is linked to; besides, within this many days
    /// (<c>WhatsApp__RelinkCooldownDays</c>, 0 off) it may move to one other account only: a number that has worked for
    /// one account and then another in the window is refused a third.
    /// </summary>
    public int RelinkCooldownDays { get; init; } = 30;

    /// <summary>
    /// Free previews (the website's one try, for a number not linked to an account) started on WhatsApp in a rolling day,
    /// all numbers together (<c>WhatsApp__PreviewsPerDay</c>; 0: none, every unlinked number is asked to link an
    /// account). A WhatsApp submit has no network address, so the website's per-address ceilings cannot apply; this is
    /// what stops a stack of cheap numbers from each taking a preview.
    /// </summary>
    public int PreviewsPerDay { get; init; } = 100;

    /// <summary>
    /// Messages the number sends in a minute, everyone's together, before the worker waits for the next run
    /// (<c>WhatsApp__SendsPerMinute</c>; 0: no ceiling). Far under Meta's throughput, so a flood of messages never gets the
    /// number rate-limited or its quality rating lowered.
    /// </summary>
    public int SendsPerMinute { get; init; } = 120;

    /// <summary>
    /// Chat replies (<see cref="WhatsAppIntentKind.Chat"/>) one contact linked to an account is sent in a UTC day
    /// (<c>WhatsApp__ChatRepliesPerDay</c>); past it, one line a day saying what still works, then nothing for chat.
    /// </summary>
    public int ChatRepliesPerDay { get; init; } = 30;

    /// <summary>The same for a contact not linked to an account (<c>WhatsApp__ChatRepliesPerDayUnlinked</c>).</summary>
    public int ChatRepliesPerDayUnlinked { get; init; } = 10;

    /// <summary>
    /// The Gemini models the chat asks in turn when Claude is not set up or fails: the blog's <c>Gemini__Model</c> then
    /// its <c>Gemini__FallbackModels</c>. Empty: Gemini is never asked.
    /// </summary>
    public IReadOnlyList<string> ChatGeminiModels { get; init; } = [];

    /// <summary>On, and every secret it needs present.</summary>
    public bool Ready => Enabled
        && PhoneNumberId.Length > 0 && AccessToken.Length > 0 && AppSecret.Length > 0 && VerifyToken.Length > 0;

    public string Site => SiteUrl.TrimEnd('/');
}
