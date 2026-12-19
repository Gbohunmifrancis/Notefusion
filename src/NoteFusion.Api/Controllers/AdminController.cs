using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NoteFusion.Api.Auth;
using NoteFusion.Api.Common;
using NoteFusion.Application.Admin.Commands;
using NoteFusion.Application.Admin.Queries;
using NoteFusion.Application.Billing.Commands;
using NoteFusion.Application.Inbox.Commands;
using NoteFusion.Application.Inbox.Queries;
using NoteFusion.Application.Inbox.Sent;
using NoteFusion.Application.Referrals;
using NoteFusion.Core.Enums;

namespace NoteFusion.Api.Controllers;

/// <summary>
/// Operational actions for the admin console (<c>web-admin/</c>): read one account in full, act on its
/// access and its subscription, reconcile the money, and read the trail of everything that has been done.
/// </summary>
/// <remarks>
/// Gated on the Admin policy at the controller rather than per-action, matching
/// <see cref="AnalyticsController"/> — every route here either exposes one person's personal and payment
/// history or changes what they can do, and a new action added without an attribute would publish that to
/// any signed-in user.
/// <para>
/// Every mutation is a POST, including the ones that undo something. None of them are idempotent in the
/// HTTP sense worth honouring with PUT: each writes an audit row naming the operator who did it, so
/// "reactivate an already-active account" is still an event somebody chose to cause. The handlers refuse
/// or no-op as appropriate; the trail records the attempt either way.
/// </para>
/// <para>
/// The target account is always in the route and never in the body. A command carrying its own
/// <c>UserId</c> would let a mismatched body act on a different account than the URL names — which is the
/// one thing an audit trail cannot help with, because the row would be truthful about the wrong person.
/// </para>
/// </remarks>
[Authorize(Policy = AuthorizationPolicies.Admin)]
[Route("api/admin")]
public sealed class AdminController : ApiControllerBase
{
    private readonly ISender _sender;

    public AdminController(ISender sender) => _sender = sender;

    // ------------------------------------------------------------------- reading

    /// <summary>
    /// One account in full: profile, status, trial usage, current subscription, payment and ledger
    /// history, and the admin actions taken against it.
    /// </summary>
    /// <param name="id">The account to read.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <remarks>
    /// Named <c>Account</c> rather than <c>User</c> because <see cref="ControllerBase.User"/> is the
    /// caller's own principal, and shadowing it inside a controller that authorizes on the caller is a
    /// trap worth not setting.
    /// </remarks>
    [HttpGet("users/{id:guid}")]
    public async Task<IActionResult> Account(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetUserAccountQuery(id), ct));

    /// <summary>Every admin action taken, newest first.</summary>
    /// <param name="page">1-based page number. Out-of-range values are clamped.</param>
    /// <param name="pageSize">Rows per page, capped at 100.</param>
    /// <param name="action">Only this kind of action.</param>
    /// <param name="targetUserId">Only actions against this account.</param>
    /// <param name="search">Case-insensitive substring of actor email, target email or summary.</param>
    /// <param name="ct">Cancellation token.</param>
    [HttpGet("audit-log")]
    public async Task<IActionResult> AuditLog(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        [FromQuery] AdminAuditAction? action = null,
        [FromQuery] Guid? targetUserId = null,
        [FromQuery] string? search = null,
        CancellationToken ct = default)
        => HandleResult(await _sender.Send(
            new GetAuditLogQuery(page, pageSize, action, targetUserId, search), ct));

    /// <summary>Subscribers on the early access waitlist, newest first.</summary>
    /// <param name="page">1-based page number.</param>
    /// <param name="pageSize">Rows per page, capped at 100.</param>
    /// <param name="search">Filter by email or name.</param>
    /// <param name="ct">Cancellation token.</param>
    [HttpGet("waitlist")]
    public async Task<IActionResult> Waitlist(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        [FromQuery] string? search = null,
        CancellationToken ct = default)
        => HandleResult(await _sender.Send(new GetWaitlistEntriesQuery(page, pageSize, search), ct));

    // --------------------------------------------------------------- inbox (inbound email)

    /// <summary>Received emails from the Resend inbound route, newest first.</summary>
    [HttpGet("inbox")]
    public async Task<IActionResult> Inbox(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken ct = default)
        => HandleResult(await _sender.Send(new GetInboxQuery(page, pageSize), ct));

    /// <summary>One received email in full (subject, from/to, HTML and text bodies).</summary>
    [HttpGet("inbox/{id:guid}")]
    public async Task<IActionResult> InboxEmail(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetInboxEmailQuery(id), ct));

    /// <summary>Attachments on one received email.</summary>
    [HttpGet("inbox/{id:guid}/attachments")]
    public async Task<IActionResult> InboxAttachments(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetInboxAttachmentsQuery(id), ct));

    /// <summary>Email the app sent, newest first, with the provider's latest word on each; a code in a subject masked.</summary>
    [HttpGet("inbox/sent")]
    public async Task<IActionResult> SentMail(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken ct = default)
        => HandleResult(await _sender.Send(new GetSentMailQuery(page, pageSize), ct));

    /// <summary>One sent email; the body of one holding a code or a one-time link is withheld.</summary>
    [HttpGet("inbox/sent/{id:guid}")]
    public async Task<IActionResult> SentEmail(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetSentEmailQuery(id), ct));

    /// <summary>The Write form's sending domain and a suggested From.</summary>
    [HttpGet("inbox/compose")]
    public async Task<IActionResult> ComposeInfo(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetComposeEmailInfoQuery(), ct));

    /// <summary>
    /// A plain letter to anyone, account or not, from a name at the sending domain; each recipient their own copy, replies to
    /// the From. Refused whole when it would pass any of the email plan's limits. Behind a fresh unlock, as it speaks for the domain.
    /// </summary>
    [HttpPost("inbox/compose")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Compose(ComposeEmailBody body, CancellationToken ct)
        => HandleResult(await _sender.Send(new ComposeEmailCommand(body.FromLocal, body.FromName, body.To, body.Subject, body.Body, body.TemplateKey, body.ImageKey, body.Heading), ct));

    /// <summary>Sends a branded reply to the original sender of the specified received email.</summary>
    [HttpPost("inbox/{id:guid}/reply")]
    public async Task<IActionResult> ReplyToEmail(Guid id, InboxReplyBody body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new ReplyToEmailCommand(id, body.Subject, body.BodyHtml), ct));

    /// <summary>
    /// The state of every tier this stack can prove something about, plus the ones it cannot and why.
    /// </summary>
    /// <remarks>
    /// Always 200 while the API itself is up: a dependency being down is the answer, not a failure to
    /// answer, and a health page that 500s during an incident is a health page nobody can use.
    /// </remarks>
    [HttpGet("health")]
    public async Task<IActionResult> Health(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetSystemHealthQuery(), ct));

    // -------------------------------------------------------------- subscription

    /// <summary>
    /// Grants Pro at no charge for a month, a year, or for life. Records no payment and no ledger entry —
    /// a gift is not revenue — and is refused if the account already has an active subscription, because
    /// extending is the explicit action for that.
    /// </summary>
    [HttpPost("users/{id:guid}/gift-pro")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> GiftPro(Guid id, GiftBody body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new GiftProCommand(id, body.Duration, body.Note), ct));

    /// <summary>
    /// Takes a gift back, ending access now. Refused for a subscription somebody paid for: cutting off a
    /// paying customer is <c>subscription/end</c>, which is a separate and separately confirmed act.
    /// </summary>
    [HttpPost("users/{id:guid}/revoke-pro")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> RevokePro(Guid id, NoteBody? body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new RevokeProCommand(id, body?.Note), ct));

    /// <summary>Moves the end of the current period out. Charges nothing and takes no payment.</summary>
    [HttpPost("users/{id:guid}/subscription/extend")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> ExtendSubscription(Guid id, ExtendBody body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(
            new ExtendSubscriptionCommand(id, body.NewEndUtc, body.Note), ct));

    /// <summary>
    /// Ends a subscription now, gift or paid, forfeiting whatever remained of the period. Refunds nothing —
    /// money already taken is moved back through the provider, not through here.
    /// </summary>
    [HttpPost("users/{id:guid}/subscription/end")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> EndSubscription(Guid id, NoteBody? body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new EndSubscriptionCommand(id, body?.Note), ct));

    // ----------------------------------------------------------------- lifecycle

    /// <summary>
    /// Blocks an account from signing in and revokes its refresh tokens.
    /// </summary>
    /// <remarks>
    /// Not instant. An access token already in that account's hands keeps working until it expires, up to
    /// <c>Auth:AccessTokenMinutes</c> (15 by default) — there is no server-side session to tear down. The
    /// console states that window rather than implying the account is cut off the moment this returns.
    /// </remarks>
    [HttpPost("users/{id:guid}/suspend")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Suspend(Guid id, NoteBody? body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new SuspendUserCommand(id, body?.Note), ct));

    /// <summary>Accounts their owners closed (kept 30 days, then erased) and accounts under a legal hold.</summary>
    [HttpGet("accounts/closed")]
    public async Task<IActionResult> ClosedAccounts(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetClosedAccountsQuery(), ct));

    /// <summary>Restores an account its owner closed, within the 30 days; 409 <c>ADMIN_ACCOUNT_NOT_CLOSED</c> otherwise.</summary>
    [HttpPost("users/{id:guid}/restore")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Restore(Guid id, NoteBody? body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new RestoreAccountCommand(id, body?.Note), ct));

    /// <summary>Places a legal hold (a reason is required) or lifts it: while held the account is never erased.</summary>
    [HttpPost("users/{id:guid}/legal-hold")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> LegalHold(Guid id, LegalHoldBody body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new SetLegalHoldCommand(id, body.Hold, body.Reason), ct));

    /// <summary>The other accounts flagged on this account's phone or browser (SharedDevices), newest first.</summary>
    [HttpGet("users/{id:guid}/same-device")]
    public async Task<IActionResult> SameDevice(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new NoteFusion.Application.Admin.SharedDevices.GetSameDeviceAccountsQuery(id), ct));

    /// <summary>Why the server suspended this account by itself (AutoSuspend), newest first; empty when it never did.</summary>
    [HttpGet("users/{id:guid}/auto-suspensions")]
    public async Task<IActionResult> AutoSuspensions(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new NoteFusion.Application.Admin.AutoSuspend.GetAutoSuspensionsQuery(id), ct));

    /// <summary>An account's referrals: its code and whether it is frozen, who invited it, and the people it invited with their checks.</summary>
    [HttpGet("users/{id:guid}/referrals")]
    public async Task<IActionResult> Referrals(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new AdminReferralsQuery(id), ct));

    /// <summary>Freezes an account's invite code (a reason is required) or unfreezes it.</summary>
    [HttpPost("users/{id:guid}/referrals/freeze")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> FreezeReferrals(Guid id, ReferralFreezeBody body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new SetReferralFreezeCommand(id, body.Freeze, body.Reason), ct));

    /// <summary>Lets a suspended account sign in again. Their old refresh tokens stay revoked.</summary>
    [HttpPost("users/{id:guid}/reactivate")]
    public async Task<IActionResult> Reactivate(Guid id, NoteBody? body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new ReactivateUserCommand(id, body?.Note), ct));

    /// <summary>
    /// Promotes an account to Admin or demotes it back. Refused for your own account, and refused when it
    /// would leave the system with no active admin.
    /// </summary>
    /// <summary>
    /// Marks an account as the team's own or a test account (left out of every analytics figure and list),
    /// or back to a customer.
    /// </summary>
    [HttpPost("users/{id:guid}/internal")]
    public async Task<IActionResult> Internal(Guid id, InternalBody body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new SetInternalAccountCommand(id, body.IsInternal, body.Note), ct));

    [HttpPost("users/{id:guid}/role")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> Role(Guid id, RoleBody body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new SetUserRoleCommand(id, body.Role, body.Note), ct));

    /// <summary>
    /// Emails the account a password-reset link — the supported way to help someone locked out, because it
    /// puts the new password in their hands and not in an operator's.
    /// </summary>
    [HttpPost("users/{id:guid}/send-password-reset")]
    public async Task<IActionResult> SendPasswordReset(Guid id, NoteBody? body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new SendPasswordResetCommand(id, body?.Note), ct));

    /// <summary>
    /// Sends a branded custom email to the target user with an optional heading, CTA button, and audit note.
    /// </summary>
    [HttpPost("users/{id:guid}/email")]
    public async Task<IActionResult> SendUserEmail(Guid id, SendEmailBody body, CancellationToken ct)
        => HandleNoContent(await _sender.Send(
            new SendUserEmailCommand(id, body.Subject, body.Heading, body.BodyHtml, body.CtaText, body.CtaUrl, body.Note), ct));

    /// <summary>
    /// Resets an account's consumed free-trial generations so they can generate free transcriptions again.
    /// </summary>
    [HttpPost("users/{id:guid}/reset-trial")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> ResetTrialQuota(Guid id, NoteBody? body, CancellationToken ct)
        => HandleResult(await _sender.Send(new ResetUserTrialQuotaCommand(id, body?.Note), ct));

    /// <summary>Global list of user transcriptions for monitoring ML quality and outputs.</summary>
    [HttpGet("transcriptions")]
    public async Task<IActionResult> Transcriptions(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        [FromQuery] TranscriptionStatus? status = null,
        [FromQuery] string? search = null,
        CancellationToken ct = default)
        => HandleResult(await _sender.Send(new GetAdminTranscriptionsQuery(page, pageSize, status, search), ct));

    /// <summary>
    /// Saved sheets' dohs against the engine's, anonymised: the correction rate, how often the "or is
    /// it…?" prompt held the doh kept, and the rows as training data for the doh chooser.
    /// </summary>
    [HttpGet("key-corrections")]
    public async Task<IActionResult> KeyCorrections(
        [FromQuery] int days = 30,
        [FromQuery] int limit = 500,
        [FromQuery] bool includeRows = false,
        CancellationToken ct = default)
        => HandleResult(await _sender.Send(new GetKeyCorrectionsQuery(days, limit, includeRows), ct));

    /// <summary>
    /// What owners said of their results and corrected on them over the last <paramref name="days"/> days, and where the
    /// engine's tuned settings stand and why (the engine tunes itself from these once a day).
    /// </summary>
    [HttpGet("engine/feedback")]
    public async Task<IActionResult> EngineFeedback([FromQuery] int days = 30, CancellationToken ct = default)
        => HandleResult(await _sender.Send(new Application.Transcriptions.Tuning.GetEngineFeedbackQuery(days), ct));

    /// <summary>The recordings people gave and called off or close, with what the engine wrote and what they kept; no names.</summary>
    [HttpGet("engine/samples")]
    public async Task<IActionResult> EngineSamples([FromQuery] int limit = 200, CancellationToken ct = default)
        => HandleResult(await _sender.Send(new Application.Transcriptions.Tuning.ListEngineSamplesQuery(limit), ct));

    /// <summary>One kept recording's audio, to hear what went wrong.</summary>
    [HttpGet("engine/samples/{id:guid}/audio")]
    public async Task<IActionResult> EngineSampleAudio(Guid id, CancellationToken ct)
    {
        var audio = await _sender.Send(new Application.Transcriptions.Tuning.GetEngineSampleAudioQuery(id), ct);
        return audio.IsSuccess ? File(audio.Value.Bytes, audio.Value.ContentType) : HandleResult(audio);
    }

    // ------------------------------------------------ payments & reconciliation

    /// <summary>
    /// The state of the money right now: payments per state, how many are overdue, how the webhook inbox is
    /// draining, and what the ledger sums to.
    /// </summary>
    /// <remarks>
    /// Also carries the grace window and the sweep interval, so the console can say what "overdue" means
    /// rather than printing a number the reader has to take on trust.
    /// </remarks>
    [HttpGet("payments/summary")]
    public async Task<IActionResult> PaymentsSummary(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetPaymentOpsSummaryQuery(), ct));

    /// <summary>Payment attempts across every account, newest first.</summary>
    /// <param name="page">1-based page number. Out-of-range values are clamped.</param>
    /// <param name="pageSize">Rows per page, capped at 100.</param>
    /// <param name="status">Only payments in this state.</param>
    /// <param name="provider">Only payments through this gateway.</param>
    /// <param name="stuckOnly">Only what the reconciliation sweep would pick up.</param>
    /// <param name="fromUtc">Created at or after this instant.</param>
    /// <param name="toUtc">Created strictly before this instant.</param>
    /// <param name="search">Case-insensitive substring of our reference, the provider's, or the account's email.</param>
    /// <param name="needsLook">Only paid-with-no-Pro (Verified) and stuck checkouts.</param>
    /// <param name="ct">Cancellation token.</param>
    [HttpGet("payments")]
    public async Task<IActionResult> Payments(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        [FromQuery] PaymentStatus? status = null,
        [FromQuery] PaymentProvider? provider = null,
        [FromQuery] bool stuckOnly = false,
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        [FromQuery] string? search = null,
        [FromQuery] bool needsLook = false,
        CancellationToken ct = default)
        => HandleResult(await _sender.Send(
            new GetPaymentsQuery(page, pageSize, status, provider, stuckOnly, fromUtc, toUtc, search, needsLook), ct));

    /// <summary>
    /// One payment in full, including the raw provider payloads and everything it caused.
    /// </summary>
    /// <remarks>
    /// The raw payloads are the evidence in a dispute — what the gateway said, verbatim — and this is the
    /// only route that returns them. Admin-only for that reason, like the rest of this controller.
    /// </remarks>
    [HttpGet("payments/{id:guid}")]
    public async Task<IActionResult> Payment(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetPaymentQuery(id), ct));

    /// <summary>
    /// Asks the provider what happened to one payment and applies the answer, without waiting for the
    /// sweep that would have asked in the next few minutes.
    /// </summary>
    /// <remarks>
    /// Runs the same command the background worker runs, so an operator cannot reach an outcome the sweep
    /// could not. Safe to repeat: a settled payment is a no-op, and the response says which it was.
    /// </remarks>
    [HttpPost("payments/{id:guid}/reconcile")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> ReconcilePayment(Guid id, NoteBody? body, CancellationToken ct)
        => HandleResult(await _sender.Send(new ReconcilePaymentAdminCommand(id, body?.Note), ct));

    /// <summary>
    /// Marks a checkout that is still waiting as incomplete, once the admin has confirmed with the provider that it will
    /// not be paid. The provider is asked once more first, so a payment that went through is credited instead.
    /// </summary>
    [HttpPost("payments/{id:guid}/mark-incomplete")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> MarkPaymentIncomplete(Guid id, NoteBody? body, CancellationToken ct)
        => HandleResult(await _sender.Send(new MarkPaymentIncompleteCommand(id, body?.Note), ct));

    /// <summary>
    /// Sweeps and clears stale payments (abandoned Pending and expired Processing) that can no longer be processed,
    /// without waiting for the scheduled background worker.
    /// </summary>
    [HttpPost("payments/clear-stale")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> ClearStalePayments(CancellationToken ct)
        => HandleResult(await _sender.Send(new ClearStalePaymentsCommand(), ct));

    /// <summary>Stored provider callbacks, newest first — the inbox that makes processing exactly-once.</summary>
    /// <param name="page">1-based page number. Out-of-range values are clamped.</param>
    /// <param name="pageSize">Rows per page, capped at 100.</param>
    /// <param name="status">Only events in this processing state.</param>
    /// <param name="provider">Only this gateway's callbacks.</param>
    /// <param name="search">Case-insensitive substring of the provider event id, the event type, or the payment reference.</param>
    /// <param name="ct">Cancellation token.</param>
    [HttpGet("webhooks")]
    public async Task<IActionResult> Webhooks(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        [FromQuery] WebhookStatus? status = null,
        [FromQuery] PaymentProvider? provider = null,
        [FromQuery] string? search = null,
        CancellationToken ct = default)
        => HandleResult(await _sender.Send(
            new GetWebhookEventsQuery(page, pageSize, status, provider, search), ct));

    /// <summary>One stored callback, with the request body the provider sent.</summary>
    [HttpGet("webhooks/{id:guid}")]
    public async Task<IActionResult> Webhook(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new GetWebhookEventQuery(id), ct));

    /// <summary>
    /// Puts a parked callback back in the queue and tries it once at once. Safe to repeat: processing is exactly-once.
    /// </summary>
    [HttpPost("webhooks/{id:guid}/retry")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> RetryWebhook(Guid id, CancellationToken ct)
        => HandleResult(await _sender.Send(new RetryWebhookEventCommand(id), ct));

    /// <summary>Puts a parked callback away as needing nothing, so it is no longer counted as a problem.</summary>
    [HttpPost("webhooks/{id:guid}/dismiss")]
    [FreshPhoneUnlock]
    public async Task<IActionResult> DismissWebhook(Guid id, NoteBody? body, CancellationToken ct)
        => HandleResult(await _sender.Send(new DismissWebhookEventCommand(id, body?.Note), ct));

    /// <summary>Money in and money out across every account, newest first.</summary>
    /// <param name="page">1-based page number. Out-of-range values are clamped.</param>
    /// <param name="pageSize">Rows per page, capped at 100.</param>
    /// <param name="direction">Credits or debits. Omit for both.</param>
    /// <param name="reason">Only entries written for this reason.</param>
    /// <param name="fromUtc">Written at or after this instant.</param>
    /// <param name="toUtc">Written strictly before this instant.</param>
    /// <param name="search">Case-insensitive substring of the account's email or the payment's reference.</param>
    /// <param name="ct">Cancellation token.</param>
    [HttpGet("ledger")]
    public async Task<IActionResult> Ledger(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        [FromQuery] LedgerDirection? direction = null,
        [FromQuery] LedgerEntryReason? reason = null,
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        [FromQuery] string? search = null,
        CancellationToken ct = default)
        => HandleResult(await _sender.Send(
            new GetLedgerEntriesQuery(page, pageSize, direction, reason, fromUtc, toUtc, search), ct));

    // ------------------------------------------------ announcements

    /// <summary>Current active system announcement, if any.</summary>
    [HttpGet("announcement")]
    public async Task<IActionResult> GetAnnouncement(CancellationToken ct)
        => HandleResult(await _sender.Send(new GetSystemAnnouncementQuery(), ct));

    /// <summary>Publishes or updates a global broadcast announcement to client apps.</summary>
    [HttpPost("announcement")]
    public async Task<IActionResult> SetAnnouncement(SetAnnouncementBody body, CancellationToken ct)
        => HandleResult(await _sender.Send(
            new SetSystemAnnouncementCommand(body.Message, body.Severity ?? "info", body.ExpiresAtUtc, body.Note), ct));

    /// <summary>Clears/deactivates the active system announcement.</summary>
    [HttpDelete("announcement")]
    public async Task<IActionResult> ClearAnnouncement([FromQuery] string? note, CancellationToken ct)
        => HandleNoContent(await _sender.Send(new ClearSystemAnnouncementCommand(note), ct));

    // ------------------------------------------------------------------- bodies

    /// <summary>
    /// The operator's reason, carried by every action that has nothing else to say. Optional, and stored
    /// verbatim on the audit row: the trail can always show what happened, and this is the only place it
    /// can show why.
    /// </summary>
    public sealed record NoteBody(string? Note);

    /// <summary>How long the gift lasts. Maps to the real seeded plan for that interval.</summary>
    public sealed record GiftBody(BillingInterval Duration, string? Note);

    /// <summary>
    /// The new end of the current period, which must be later than the one it replaces. A date with no
    /// time lands at midnight UTC.
    /// </summary>
    public sealed record ExtendBody(DateTime NewEndUtc, string? Note);

    /// <summary>The role to leave the account in — not a direction, so the call is unambiguous on retry.</summary>
    public sealed record RoleBody(UserRole Role, string? Note);
    public sealed record InternalBody(bool IsInternal, string? Note);

    public sealed record LegalHoldBody(bool Hold, string? Reason);

    public sealed record ReferralFreezeBody(bool Freeze, string? Reason);

    /// <summary>Details for a custom email message drafted by an administrator.</summary>
    public sealed record SendEmailBody(
        string Subject,
        string? Heading,
        string BodyHtml,
        string? CtaText,
        string? CtaUrl,
        string? Note);

    /// <summary>The reply to send back to the original sender of a received email.</summary>
    public sealed record InboxReplyBody(string Subject, string BodyHtml);

    /// <summary>
    /// A letter from the console's Mail: From is <c>FromLocal</c> at the sending domain. With <c>TemplateKey</c> it goes as that
    /// email library template, with its picture <c>ImageKey</c> (checked against the library) and <c>Heading</c>.
    /// </summary>
    public sealed record ComposeEmailBody(
        string FromLocal, string FromName, IReadOnlyList<string> To, string Subject, string Body,
        string? TemplateKey = null, string? ImageKey = null, string? Heading = null);

    /// <summary>Body for broadcasting a system announcement.</summary>
    public sealed record SetAnnouncementBody(string Message, string? Severity, DateTime? ExpiresAtUtc, string? Note);
}
