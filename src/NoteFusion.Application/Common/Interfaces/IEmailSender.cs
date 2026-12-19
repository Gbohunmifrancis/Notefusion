using NoteFusion.Core.Enums;
using NoteFusion.Application.Offers;
using NoteFusion.Application.Outreach;
using NoteFusion.Application.Support;
using NoteFusion.Shared.Results;

namespace NoteFusion.Application.Common.Interfaces;

/// <summary>An email recipient. The name is optional — Google accounts can arrive without one.</summary>
public sealed record EmailRecipient(string Email, string? Name = null);

/// <summary>
/// A letter written in the console's Mail to anyone, account or not: from <paramref name="FromLocal"/> at the sending domain
/// with the name <paramref name="FromName"/>, the admin's own words as plain text.
/// </summary>
public sealed record OutgoingLetter(EmailRecipient To, string FromLocal, string FromName, string Subject, string Body);

/// <summary>
/// The facts a subscription receipt states. Minor units (cents) because that is what the payment
/// providers settle in and what the ledger stores — formatting for humans happens at render time.
/// </summary>
/// <param name="RenewsAtUtc">
/// When the next charge falls due, or <c>null</c> for a plan that was bought outright and never
/// renews. Nullable rather than a far-future date so the renderer cannot print the internal sentinel:
/// a lifetime receipt reading "renews on 31 December 9999" would look like a bug to the one person
/// who just paid us the most.
/// </param>
/// <param name="OneTranscription">
/// A one-song purchase rather than Pro time: the receipt says one transcription was added, and nothing about
/// a membership.
/// </param>
/// <param name="Songs">
/// How many songs a song purchase bought: 1, or a pack's 5 (pay per song). The receipt names that many.
/// </param>
/// <param name="SongUnlocked">
/// The purchase opened the take its checkout named with one of those songs: the receipt says that song is unlocked.
/// </param>
/// <param name="NotesCredits">
/// A Notes pack rather than Pro time: the receipt says the credits (<paramref name="PlanName"/>, "100 Notes credits")
/// were added, and nothing about a membership.
/// </param>
/// <param name="CarolPack">
/// The Christmas carol pack rather than Pro time: the receipt says every carol's part tracks are theirs, and nothing about
/// a membership.
/// </param>
public sealed record SubscriptionReceipt(
    string PlanName,
    long AmountMinor,
    string Currency,
    DateTime? RenewsAtUtc,
    string Reference,
    bool OneTranscription = false,
    bool NotesCredits = false,
    bool CarolPack = false,
    int Songs = 1,
    bool SongUnlocked = false);

/// <summary>
/// The facts an "expiring soon" notice states. <paramref name="WillRenew"/> is the difference between
/// a reminder and a warning: a cancelled subscription is about to stop, an active one is about to
/// charge. Getting that line wrong is worse than not sending the email. <paramref name="Amount"/> is what a renewal
/// will charge ("$9.99"), stated so the member is never surprised by the card statement.
/// </summary>
public sealed record SubscriptionExpiry(
    string PlanName,
    DateTime ExpiresAtUtc,
    int DaysLeft,
    bool WillRenew,
    string? Amount = null);

/// <summary>
/// The transactional emails the app sends. Methods name the event, not the message, so the copy and
/// the layout can change without touching a handler — and so a handler cannot accidentally decide
/// what an email looks like.
/// </summary>
/// <remarks>
/// Delivery is best-effort: implementations log failures and never throw. An email provider being
/// down must not fail a registration or, worse, abort a payment that already settled. Callers should
/// send after their <c>SaveChangesAsync</c> for the same reason — the state change is what matters.
/// The optional ones (welcome, waitlist confirmation, checkout reminder, transcription tips, outreach) are
/// skipped while the sending quota holds them (<see cref="EmailBudget"/>); a batch that must not lose one
/// asks <see cref="IEmailQuota"/> before claiming it.
/// </remarks>
public interface IEmailSender
{
    /// <summary>Sent once, when an account is created (password sign-up or first Google sign-in).</summary>
    Task SendWelcomeAsync(EmailRecipient to, CancellationToken ct = default);

    /// <summary>
    /// Security notice for a password change. Sent even though the user just did it themselves:
    /// if they did not, this is the only way they find out.
    /// </summary>
    Task SendPasswordChangedAsync(EmailRecipient to, CancellationToken ct = default);

    /// <summary>
    /// The six-digit code that lets a signed-in account change its password (15 minutes). The caller passes the
    /// plaintext and has stored only its hash.
    /// </summary>
    Task SendPasswordChangeCodeAsync(EmailRecipient to, string code, CancellationToken ct = default);

    /// <summary>
    /// Tells the owner of an address that somebody tried to register it again, in place of the "already
    /// exists" answer registration no longer gives (that answer told anyone who asked who has an account).
    /// </summary>
    Task SendAccountAlreadyExistsAsync(EmailRecipient to, CancellationToken ct = default);

    /// <summary>Receipt for a payment that has been verified and fulfilled.</summary>
    Task SendSubscriptionReceiptAsync(
        EmailRecipient to, SubscriptionReceipt receipt, CancellationToken ct = default);

    /// <summary>
    /// Sent when the provider reports a checkout did not go through, so the user knows the upgrade
    /// did not happen and can retry rather than waiting for a subscription that will never start.
    /// </summary>
    Task SendPaymentFailedAsync(EmailRecipient to, string planName, CancellationToken ct = default);

    /// <summary>
    /// Sent a couple of hours after a Pro checkout was opened and not finished: nothing was charged,
    /// here is the way back, and write to us if something went wrong.
    /// </summary>
    Task SendCheckoutAbandonedAsync(EmailRecipient to, string planName, CancellationToken ct = default);

    /// <summary>
    /// Sent once per billing period, shortly before it ends, so a renewal charge is never a surprise
    /// and a lapse is never a silent one.
    /// </summary>
    Task SendSubscriptionExpiringAsync(
        EmailRecipient to, SubscriptionExpiry expiry, CancellationToken ct = default);

    /// <summary>
    /// Sends a password-reset link. The link expires in 1 hour and contains the raw
    /// token — the caller must have already stored the <em>hash</em> on the user row.
    /// </summary>
    Task SendPasswordResetAsync(EmailRecipient to, string resetUrl, CancellationToken ct = default);

    /// <summary>
    /// Sends the six-digit code that confirms a new account's address. As with the reset link, the
    /// caller passes the plaintext and must already have stored only its hash.
    /// </summary>
    /// <remarks>
    /// The one email in this interface whose delivery a user is actively waiting on: until the code
    /// arrives they have no account they can sign into. Still best-effort by contract — a mail outage
    /// leaves them able to ask for another code, whereas a failed registration leaves them nothing.
    /// </remarks>
    Task SendEmailVerificationAsync(EmailRecipient to, string code, CancellationToken ct = default);

    /// <summary>
    /// The six-digit code that sets Admin up on a phone (<paramref name="setup"/>) or opens it on a phone with no
    /// fingerprint or face sensor. Asked for with the account password, so the inbox is the second thing proved.
    /// </summary>
    Task SendAdminCodeAsync(EmailRecipient to, string code, bool setup, CancellationToken ct = default);

    /// <summary>Security notice: Admin was set up on a phone. If it was not the admin, this is how they find out.</summary>
    Task SendAdminPhoneAddedAsync(EmailRecipient to, string phoneLabel, DateTime atUtc, CancellationToken ct = default);

    /// <summary>
    /// Security notice: a passkey was added to an admin account. A passkey signs in for good, past password changes,
    /// so one added by somebody else must not go unnoticed.
    /// </summary>
    Task SendAdminPasskeyAddedAsync(EmailRecipient to, string passkeyName, DateTime atUtc, CancellationToken ct = default);

    /// <summary>
    /// Sends a custom branded message drafted by an administrator to the specified recipient.
    /// </summary>
    Task SendCustomEmailAsync(
        EmailRecipient to,
        string subject,
        string heading,
        string bodyHtml,
        string? ctaText = null,
        string? ctaUrl = null,
        CancellationToken ct = default);

    /// <summary>
    /// The assistant handing a customer over to an admin ("Support needs you", "Feedback needs you"): the custom
    /// layout, counted as <see cref="NoteFusion.Core.Enums.EmailKind.AdminNotice"/> so a stranger filling the support
    /// chat cannot spend the day's sending quota on it (at most <c>EmailBudget.AdminNoticesPerDay</c>).
    /// </summary>
    Task SendAdminNoticeAsync(
        EmailRecipient to, string subject, string heading, string bodyHtml, string? ctaText = null, string? ctaUrl = null,
        CancellationToken ct = default)
        => SendCustomEmailAsync(to, subject, heading, bodyHtml, ctaText, ctaUrl, ct);

    /// <summary>
    /// The admins' security mail (a sign-in from a new device, routes being probed, an account secured), in the custom
    /// layout, counted as <see cref="NoteFusion.Core.Enums.EmailKind.AdminSecurity"/> (at most
    /// <c>EmailBudget.AdminSecurityPerDay</c>, as a prober can cause some).
    /// </summary>
    Task SendAdminSecurityAsync(
        EmailRecipient to, string subject, string heading, string bodyHtml, string? ctaText = null, string? ctaUrl = null,
        CancellationToken ct = default)
        => SendCustomEmailAsync(to, subject, heading, bodyHtml, ctaText, ctaUrl, ct);

    /// <summary>
    /// The console's status alerts (a service down or unhealthy, and back), in the custom layout, counted as
    /// <see cref="NoteFusion.Core.Enums.EmailKind.AdminStatus"/> (at most <c>EmailBudget.AdminStatusPerDay</c>) and
    /// marked as the highest priority a mail app knows (<c>X-Priority: 1</c>).
    /// </summary>
    Task SendAdminStatusAsync(
        EmailRecipient to, string subject, string heading, string bodyHtml, string? ctaText = null, string? ctaUrl = null,
        CancellationToken ct = default)
        => SendCustomEmailAsync(to, subject, heading, bodyHtml, ctaText, ctaUrl, ct);

    /// <summary>
    /// The account deletion page's emails (the confirmation link, the "deleted" notice): the custom layout, counted
    /// as <see cref="NoteFusion.Core.Enums.EmailKind.AccountDeletion"/>, which anyone can ask for by typing an address.
    /// </summary>
    Task SendAccountDeletionAsync(
        EmailRecipient to, string subject, string heading, string bodyHtml, string? ctaText = null, string? ctaUrl = null,
        CancellationToken ct = default)
        => SendCustomEmailAsync(to, subject, heading, bodyHtml, ctaText, ctaUrl, ct);

    /// <summary>
    /// A notice to the account's own inbox that a security setting changed (its security codes now also go to WhatsApp):
    /// the custom layout, counted as <see cref="NoteFusion.Core.Enums.EmailKind.SecurityNotice"/>, account mail.
    /// </summary>
    Task SendSecurityNoticeAsync(
        EmailRecipient to, string subject, string heading, string bodyHtml, string? ctaText = null, string? ctaUrl = null,
        CancellationToken ct = default)
        => SendCustomEmailAsync(to, subject, heading, bodyHtml, ctaText, ctaUrl, ct);

    /// <summary>The domain every email goes from; a letter's From is a name on it ("notefusion.studio").</summary>
    string SendingDomain { get; }

    /// <summary>
    /// Sends a letter written in the console (<see cref="OutgoingLetter"/>) as a plain email, replies to its From. Counted against
    /// the quota as an admin's message; the caller checks the plan's limits first. A refusal comes back as a failure.
    /// </summary>
    Task<Result> SendLetterAsync(OutgoingLetter letter, CancellationToken ct = default);

    /// <summary>
    /// Sends a template from the email library (<see cref="Inbox.Templates.AnnouncementEmail"/>). As
    /// <see cref="EmailKind.Announcement"/> ("Send to everyone") it is optional mail: held by the quota
    /// (<c>EMAIL_QUOTA_HELD</c>, nothing sent) once optional mail has used its share. As <see cref="EmailKind.Custom"/> (a
    /// Write to chosen addresses, whose limits the caller checks first) it always goes. A refusal comes back as a failure.
    /// </summary>
    Task<Result> SendAnnouncementAsync(
        EmailRecipient to, Inbox.Templates.AnnouncementEmail email, EmailKind kind, CancellationToken ct = default);

    /// <summary>
    /// Sends a branded confirmation email to a newly registered waitlist subscriber.
    /// </summary>
    Task SendWaitlistConfirmationAsync(EmailRecipient to, CancellationToken ct = default);

    /// <summary>
    /// Sent after a transcription of theirs failed (at most once a week): it cost nothing, three things that
    /// make the next one work, and the way back to the app.
    /// </summary>
    /// <param name="onPro">Pro accounts are told their allowance is untouched rather than their free tries.</param>
    Task SendTranscriptionFailedAsync(EmailRecipient to, bool onPro, CancellationToken ct = default);

    /// <summary>
    /// A personal customer-research note from the founder (<c>SendOutreach</c>), with replies going to
    /// <see cref="OutreachEmail.ReplyTo"/> and a one-click unsubscribe link. The one send here that reports
    /// how it went: the outreach audit trail records a failed delivery, and tries it once more. Never throws.
    /// </summary>
    Task<Result> SendOutreachAsync(EmailRecipient to, OutreachEmail email, CancellationToken ct = default);

    /// <summary>
    /// A seasonal offer's email (<see cref="OfferEmailContent"/>), optional mail held by the quota like outreach, with
    /// the one-click unsubscribe headers. Reports how it went, for the offer's queue; never throws. A
    /// <paramref name="test"/> send (an admin's own copy) is recorded as written-for-one-case mail and always goes.
    /// </summary>
    Task<Result> SendOfferAsync(EmailRecipient to, OfferEmailContent email, bool test = false, CancellationToken ct = default);

    /// <summary>
    /// The support assistant's check-in after a complaint went quiet (<see cref="SupportFollowUpEmail"/>): did our answer
    /// sort it out, and the day the conversation closes if we hear nothing. Optional mail, held by the quota.
    /// </summary>
    Task SendSupportFollowUpAsync(EmailRecipient to, SupportFollowUpEmail email, CancellationToken ct = default);

    /// <summary>
    /// A follow-up an admin sent from the console's Advisor (<see cref="Admin.Advisor.AdvisorFollowUpEmail"/>): the founder's
    /// personal note, replies to the founder, the founder-notes unsubscribe. Optional mail held by the quota
    /// (<see cref="EmailBudget.Held"/>); reports how it went and never throws.
    /// </summary>
    Task<Result> SendAdvisorFollowUpAsync(EmailRecipient to, Admin.Advisor.AdvisorFollowUpEmail email, CancellationToken ct = default);
}
