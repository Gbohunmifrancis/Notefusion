namespace NoteFusion.Core.Enums;

/// <summary>
/// What an email is, recorded with every send (<see cref="Entities.EmailSend"/>) so the sending quota can
/// tell the mail an account needs from the mail it can do without (<c>EmailBudget.IsOptional</c>). Stored by
/// name.
/// </summary>
public enum EmailKind
{
    // Essential: always sent, whatever the quota says.

    /// <summary>The six-digit code that confirms a new account's address.</summary>
    Verification = 0,

    /// <summary>A password-reset link.</summary>
    PasswordReset = 1,

    /// <summary>Security notice: the password was changed.</summary>
    PasswordChanged = 2,

    /// <summary>Security notice: someone tried to register this address again.</summary>
    AccountAlreadyExists = 3,

    /// <summary>A receipt for a payment that was verified and fulfilled.</summary>
    Receipt = 4,

    /// <summary>A checkout the provider refused: the upgrade did not happen.</summary>
    PaymentFailed = 5,

    /// <summary>A paid membership ends within the week (once per period).</summary>
    SubscriptionExpiring = 6,

    /// <summary>
    /// Written for one case by a person or for the admins: an admin's message or inbox reply, the backup alert.
    /// </summary>
    Custom = 7,

    // Optional: held back when the quota is nearly used, so the essential mail above always has room.

    /// <summary>Welcome, once an account's address is confirmed.</summary>
    Welcome = 8,

    /// <summary>Confirmation of a place on the early-access waitlist.</summary>
    WaitlistConfirmation = 9,

    /// <summary>A Pro checkout left unfinished.</summary>
    CheckoutReminder = 10,

    /// <summary>Tips after a failed transcription.</summary>
    TranscriptionTips = 11,

    /// <summary>The founder's customer-research note.</summary>
    Outreach = 12,

    // Essential again, added later (the numbers are stored).

    /// <summary>The six-digit code that sets up or opens Admin on a phone.</summary>
    AdminCode = 13,

    /// <summary>Security notice: a phone was set up for Admin.</summary>
    AdminPhoneAdded = 14,

    /// <summary>Security notice: a passkey was added to an admin account.</summary>
    AdminPasskeyAdded = 15,

    // Optional again.

    /// <summary>A seasonal Pro offer (Halloween, Christmas): marketing mail, held by the quota like outreach.</summary>
    Offer = 16,

    /// <summary>
    /// The support assistant asking whether our answer to a complaint sorted it out, and when the conversation closes if
    /// we hear nothing: optional, held by the quota (the note in the chat goes regardless).
    /// </summary>
    SupportFollowUp = 17,

    /// <summary>A personal follow-up an admin sent from the console's Advisor (Claude's draft, read and sent by a person): optional, held by the quota.</summary>
    AdvisorFollowUp = 18,

    // Essential, but a stranger can cause one, so each has a ceiling of its own (EmailBudget).

    /// <summary>The account deletion page's confirmation link, and the notice that the account is gone.</summary>
    AccountDeletion = 19,

    /// <summary>
    /// "Support needs you" and "Feedback needs you": the assistant handing a customer over to the admins. At most
    /// <c>EmailBudget.AdminNoticesPerDay</c> a day; the console and the phones are told every time regardless.
    /// </summary>
    AdminNotice = 20,

    /// <summary>
    /// The admins' security mail: a sign-in from a new device to confirm, the routes being probed, an account locked by
    /// wrong passwords, an account secured. A stranger can cause some, so at most <c>EmailBudget.AdminSecurityPerDay</c> a day.
    /// </summary>
    AdminSecurity = 21,

    // Optional again.

    /// <summary>
    /// A template from the console's email library sent to everyone ("Send to everyone": the 1,000 users note, the
    /// Christmas emails): marketing mail, held by the quota like offers.
    /// </summary>
    Announcement = 22,

    // Essential account mail again (an account's own security notice, as a reset link is).

    /// <summary>A notice to the account's own inbox that its security settings changed (security codes now also go to WhatsApp).</summary>
    SecurityNotice = 23,

    /// <summary>
    /// The console's status alerts: a service down or unhealthy, and back. Sent to every admin at the highest priority
    /// (<c>X-Priority: 1</c>); essential, at most <c>EmailBudget.AdminStatusPerDay</c> a day.
    /// </summary>
    AdminStatus = 24,

    /// <summary>The six-digit code a signed-in account is emailed before its password can be changed: account mail.</summary>
    PasswordChangeCode = 25,
}
