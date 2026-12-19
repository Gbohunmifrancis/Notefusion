namespace NoteFusion.Core.Enums;

/// <summary>
/// What an admin did. Stored as a string so a trail written today still reads correctly after this
/// enum gains members, and so a query can filter on the name without a lookup table.
/// </summary>
/// <remarks>
/// One member per operator-visible action, not per code path: the point of the trail is to answer
/// "who changed this account, when, and from where", so the granularity that matters is the one an
/// operator would recognise in a support thread.
/// </remarks>
public enum AdminAuditAction
{
    GiftPro = 1,
    RevokePro = 2,
    ExtendSubscription = 3,
    EndSubscription = 4,
    SuspendUser = 5,
    ReactivateUser = 6,
    CreateUser = 7,
    SendPasswordReset = 8,
    ChangeRole = 9,

    /// <summary>
    /// An operator asked the provider what happened to one payment, ahead of the sweep that would have
    /// asked anyway. Recorded even though it changes no account by itself, because the answer can: a
    /// verification that lands writes a ledger entry and a subscription, and the trail is where "who
    /// went looking, and when" has to be readable afterwards.
    /// </summary>
    ReconcilePayment = 10,

    /// <summary>An operator sent a custom email to an account.</summary>
    SendEmail = 11,

    /// <summary>An operator reset the free-trial usage on an account.</summary>
    ResetTrialQuota = 12,

    /// <summary>An operator set or cleared a global system broadcast announcement.</summary>
    SetAnnouncement = 13,

    /// <summary>An operator executed a pre-production purge of test users and data (the endpoint is gone; old rows keep it).</summary>
    PurgeTestData = 14,

    /// <summary>An operator marked an account as the team's own or a test account, or back to a customer.</summary>
    SetInternalAccount = 15,

    /// <summary>An operator put a blog post on the site (now or on a schedule).</summary>
    PublishBlogPost = 16,

    /// <summary>An operator took a blog post off the site, or cancelled its schedule.</summary>
    UnpublishBlogPost = 17,

    /// <summary>An operator archived a blog post.</summary>
    ArchiveBlogPost = 18,

    /// <summary>An operator deleted a blog post.</summary>
    DeleteBlogPost = 19,

    /// <summary>An operator asked the Gemini API for blog drafts.</summary>
    GenerateBlogDrafts = 20,

    /// <summary>An admin added a passkey to their own account.</summary>
    AddPasskey = 21,

    /// <summary>An admin removed one of their passkeys.</summary>
    RemovePasskey = 22,

    /// <summary>An admin signed in to the console with a passkey (actor and target are the same account).</summary>
    PasskeySignIn = 23,

    /// <summary>An admin changed a feature flag (the Christmas season): switched it, its admin preview or its end date.</summary>
    SetFeatureFlag = 24,

    /// <summary>An admin set Admin up on a phone (password, emailed code, then the phone's fingerprint or face).</summary>
    SetUpAdminPhone = 25,

    /// <summary>An admin created a seasonal offer (Money › Offers).</summary>
    CreateOffer = 26,

    /// <summary>An admin changed an offer's price, dates, name or email words.</summary>
    UpdateOffer = 27,

    /// <summary>An admin switched an offer on or off.</summary>
    SetOfferEnabled = 28,

    /// <summary>An admin pressed Send: the offer email was queued for its audience (the count is in the summary).</summary>
    SendOffer = 29,

    /// <summary>An admin sent the offer email to their own address as a test.</summary>
    SendOfferTest = 30,

    /// <summary>An admin paused or resumed an offer's sending.</summary>
    SetOfferSending = 31,

    /// <summary>An admin sent an offer's last call: the follow-up before it ends was queued (the count is in the summary).</summary>
    SendOfferLastCall = 32,

    /// <summary>An admin sent an offer's email (or its last call) as a notification too (the count is in the summary).</summary>
    SendOfferPush = 33,

    /// <summary>An admin connected NoteFusion's Instagram or TikTok account for scheduled posts.</summary>
    ConnectSocialAccount = 34,

    /// <summary>An admin disconnected it.</summary>
    DisconnectSocialAccount = 35,

    /// <summary>An admin scheduled a post (or posted one now) from the Social page.</summary>
    ScheduleSocialPost = 36,

    /// <summary>An admin cancelled a scheduled post.</summary>
    CancelSocialPost = 37,

    /// <summary>An admin retried a post that failed.</summary>
    RetrySocialPost = 38,

    /// <summary>An admin read the words of an account's Notes requests that Claude declined (nothing else of its conversations).</summary>
    ReadNotesDeclined = 39,

    /// <summary>An admin switched Notes off on an account (their reason is the note).</summary>
    BlockNotes = 40,

    /// <summary>An admin switched Notes back on for an account.</summary>
    UnblockNotes = 41,

    /// <summary>An admin cleared an account's automatic Notes pause: the requests declined until then no longer count.</summary>
    ClearNotesPause = 42,

    /// <summary>An admin said a sign-in to their account was not them: every session ended, devices retired, the password reset, the address blocked.</summary>
    SecureAdminAccount = 43,

    /// <summary>An admin blocked an address that probed the admin routes, from the security email.</summary>
    BlockAddress = 44,

    /// <summary>An admin restored an account its owner had closed, within the grace period.</summary>
    RestoreAccount = 45,

    /// <summary>An admin placed (or reworded) a legal hold: the account is never erased while it holds (the reason is the note).</summary>
    PlaceLegalHold = 46,

    /// <summary>An admin lifted a legal hold; a closed account past its grace period is then erased on the next run.</summary>
    LiftLegalHold = 47,

    /// <summary>An admin ended one admin session from the Security page: its access and refresh tokens refused at once.</summary>
    EndAdminSession = 48,

    /// <summary>An admin signed an admin account out everywhere from the Security page: every session and token it holds ended.</summary>
    SignOutAdminEverywhere = 49,

    /// <summary>An admin built the "Export for AI" document: every analytics page's aggregates as one Markdown file (the window is in the summary).</summary>
    ExportAnalytics = 50,

    /// <summary>An admin sent a template from the email library to everyone (the template and the count are in the summary).</summary>
    SendBroadcast = 51,

    /// <summary>An admin stopped a "Send to everyone" email: what was still queued was skipped.</summary>
    StopBroadcast = 52,

    /// <summary>An admin changed a choir lead's status or notes on the Choir leads page (the lead is in the summary).</summary>
    UpdateChoirLead = 53,

    /// <summary>An admin closed a checkout as incomplete, having confirmed with the provider that it will not be paid.</summary>
    MarkPaymentIncomplete = 54,

    /// <summary>An admin opened a WhatsApp conversation on the console and read its messages.</summary>
    ReadWhatsAppMessages = 55,

    /// <summary>An admin wrote to a person on WhatsApp from the console (the words are in the note).</summary>
    SendWhatsAppMessage = 56,

    /// <summary>An admin blocked a WhatsApp number: nothing it sends is answered and nothing is sent to it.</summary>
    BlockWhatsAppNumber = 57,

    /// <summary>An admin unblocked a WhatsApp number.</summary>
    UnblockWhatsAppNumber = 58,

    /// <summary>An admin changed the WhatsApp bot's switches (answers, AI chat replies, reminders).</summary>
    SetWhatsAppControls = 59,

    /// <summary>An admin froze an account's invite code: no new invites, none counted and no weeks paid (reason in the note).</summary>
    FreezeReferrals = 60,

    /// <summary>An admin unfroze an account's invite code.</summary>
    UnfreezeReferrals = 61,

    /// <summary>An admin turned "Only my account can open the console" on (the caller becomes the owner) or off.</summary>
    SetConsoleOwner = 62,

    /// <summary>An admin changed their own password from the console's Settings, behind a fresh unlock.</summary>
    ChangeOwnPassword = 63,

    /// <summary>Put a parked payment webhook back in the worker's queue (the console's Webhooks › Retry).</summary>
    RetryWebhook = 64,

    /// <summary>Put a parked payment webhook away as needing nothing (the console's Webhooks › Dismiss).</summary>
    DismissWebhook = 65
}
