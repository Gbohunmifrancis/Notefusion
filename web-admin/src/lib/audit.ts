import type { AuditAction } from "@/api/types";
import type { BadgeTone } from "@/components/Badge";

/**
 * Display metadata for the audit actions, in one place because two pages render the same pills and
 * the audit-log filter has to offer exactly the set the server accepts.
 *
 * The keys are the C# enum member names as they arrive on the wire, and they are also what the
 * filter sends back up — MVC binds query-string enums case-insensitively, so the same literal works
 * in both directions and there is no second spelling to keep in step.
 *
 * Tones are read as "did this take something away": revoking, ending and suspending are losses to
 * the account and are the rows an operator scans a page for.
 */
export const AUDIT_ACTIONS: readonly { value: AuditAction; label: string; tone: BadgeTone }[] = [
  { value: "GiftPro", label: "Gift Pro", tone: "premium" },
  { value: "RevokePro", label: "Revoke Pro", tone: "danger" },
  { value: "ExtendSubscription", label: "Extend subscription", tone: "blue" },
  { value: "EndSubscription", label: "End subscription", tone: "danger" },
  { value: "SuspendUser", label: "Suspend", tone: "danger" },
  { value: "ReactivateUser", label: "Reactivate", tone: "success" },
  { value: "CreateUser", label: "Create account", tone: "blue" },
  { value: "SendPasswordReset", label: "Send reset link", tone: "neutral" },
  { value: "ChangeRole", label: "Change role", tone: "warning" },
  // Takes nothing away — it asks a gateway what happened and writes down the answer — but it is the
  // one row here that can hand out access, so it reads as a change rather than as neutral.
  { value: "ReconcilePayment", label: "Reconcile payment", tone: "blue" },
  { value: "SendEmail", label: "Send email", tone: "blue" },
  { value: "PublishBlogPost", label: "Publish blog post", tone: "success" },
  { value: "UnpublishBlogPost", label: "Unpublish blog post", tone: "warning" },
  { value: "ArchiveBlogPost", label: "Archive blog post", tone: "neutral" },
  { value: "DeleteBlogPost", label: "Delete blog post", tone: "danger" },
  { value: "GenerateBlogDrafts", label: "Generate blog drafts", tone: "blue" },
  { value: "AddPasskey", label: "Add passkey", tone: "blue" },
  { value: "RemovePasskey", label: "Remove passkey", tone: "warning" },
  { value: "PasskeySignIn", label: "Passkey sign-in", tone: "neutral" },
  // Changes what everyone sees (the Christmas season), so it reads as a change.
  { value: "SetFeatureFlag", label: "Feature flag", tone: "blue" },
  { value: "SetUpAdminPhone", label: "Phone set up for Admin", tone: "blue" },
  // Money › Offers: a price everyone on dollars sees, and the email that tells them.
  { value: "CreateOffer", label: "Create offer", tone: "neutral" },
  { value: "UpdateOffer", label: "Change offer", tone: "neutral" },
  { value: "SetOfferEnabled", label: "Offer on/off", tone: "blue" },
  { value: "SendOffer", label: "Send offer email", tone: "blue" },
  // Notes misuse: reading a member's declined requests is the row that makes the read accountable.
  { value: "ReadNotesDeclined", label: "Read declined Notes messages", tone: "warning" },
  { value: "BlockNotes", label: "Block Notes", tone: "danger" },
  { value: "UnblockNotes", label: "Unblock Notes", tone: "success" },
  { value: "ClearNotesPause", label: "Clear Notes pause", tone: "blue" },
  // Admin security, from the emailed links: "not me" on a sign-in, and an address blocked for probing.
  { value: "SecureAdminAccount", label: "Secure admin account", tone: "danger" },
  { value: "BlockAddress", label: "Block an address", tone: "danger" },
  // The Security page: one admin session ended, or every one of an admin account.
  { value: "EndAdminSession", label: "End an admin session", tone: "warning" },
  { value: "SignOutAdminEverywhere", label: "Sign an admin out everywhere", tone: "danger" },
  // A closed account: restored within its 30 days, or held for the authorities.
  { value: "RestoreAccount", label: "Restore account", tone: "success" },
  { value: "PlaceLegalHold", label: "Place legal hold", tone: "danger" },
  { value: "LiftLegalHold", label: "Lift legal hold", tone: "blue" },
  // Analytics › Export for AI: the aggregates went out of the console as one document.
  { value: "ExportAnalytics", label: "Export analytics for AI", tone: "neutral" },
  // Mail › Send to everyone: a template from the email library queued for every account, or stopped.
  { value: "SendBroadcast", label: "Send an email to everyone", tone: "warning" },
  { value: "StopBroadcast", label: "Stop an email to everyone", tone: "neutral" },
  // An account's invite code frozen (its invites stop counting) or let go again.
  { value: "FreezeReferrals", label: "Freeze invite code", tone: "danger" },
  { value: "UnfreezeReferrals", label: "Unfreeze invite code", tone: "blue" },
  // Settings: "Only my account can open the console" turned on or off.
  { value: "SetConsoleOwner", label: "Console owner", tone: "warning" },
  // Settings: an admin changed their own password, behind a fresh unlock.
  { value: "ChangeOwnPassword", label: "Changed own password", tone: "warning" },
  { value: "RetryWebhook", label: "Retried a webhook", tone: "neutral" },
  { value: "DismissWebhook", label: "Dismissed a webhook", tone: "warning" },
  // Money › Choir leads: a lead's status or notes changed (nothing is sent from there).
  { value: "UpdateChoirLead", label: "Choir lead", tone: "neutral" },
  // Payments: a checkout still waiting closed as unpaid, on the provider's word.
  { value: "MarkPaymentIncomplete", label: "Mark payment incomplete", tone: "warning" },
  // WhatsApp: a conversation read, a message written, a number blocked or let back, the bot's switches.
  { value: "ReadWhatsAppMessages", label: "Read WhatsApp messages", tone: "neutral" },
  { value: "SendWhatsAppMessage", label: "Send a WhatsApp message", tone: "blue" },
  { value: "BlockWhatsAppNumber", label: "Block a WhatsApp number", tone: "danger" },
  { value: "UnblockWhatsAppNumber", label: "Unblock a WhatsApp number", tone: "success" },
  { value: "SetWhatsAppControls", label: "WhatsApp switches", tone: "warning" },
];

const BY_VALUE = new Map(AUDIT_ACTIONS.map((entry) => [entry.value, entry]));

/**
 * The action's label and tone. Falls back to the raw wire value rather than to "Unknown", so a
 * member added to the C# enum before this table is updated still reads as itself on the page.
 */
export function auditMeta(action: string): { label: string; tone: BadgeTone } {
  return BY_VALUE.get(action as AuditAction) ?? { label: action, tone: "neutral" };
}
