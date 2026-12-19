/**
 * Wire types for the admin API.
 *
 * These mirror the C# DTOs exactly (`src/NoteFusion.Application/Analytics/Dtos/AnalyticsDtos.cs`,
 * `Admin/Dtos/AdminDtos.cs`, `Admin/Dtos/PaymentOpsDtos.cs`, `Admin/Dtos/SystemHealthDtos.cs` and
 * `Auth/Dtos/AuthResponses.cs`). The wire contract is camelCase. Change one side and change the
 * other in the same commit.
 *
 * **Enum casing is not uniform, and the difference is load-bearing.** `Program.cs` registers a
 * `JsonStringEnumConverter(JsonNamingPolicy.CamelCase)`, so a property whose C# type is an enum
 * travels as camelCase — that is every enum this client *sends* (`"monthly"`, `"admin"`). But the
 * DTOs above declare their enum-ish fields as `string` and fill them with `.ToString()`, which the
 * converter never sees, so everything this client *receives* is PascalCase (`"Active"`,
 * `"Completed"`, `"GiftPro"`). The health statuses are the exception: they are hand-written
 * lowercase literals, not `.ToString()` output.
 *
 * The overview payload still carries no subscribed / paid / free-tier counters. Not for want of a
 * schema — the billing tables exist — but because those are windowed counters and a subscription
 * count belongs to an instant. The live figures are on the health payload, stated as a snapshot.
 */

/** The C# `ApiError` envelope returned for every non-2xx result. */
export interface ApiErrorBody {
  code: string;
  message: string;
  details?: Record<string, string[]> | null;
}

export interface AuthUser {
  id: string;
  fullName: string;
  email: string;
  /** `UserRole` as a string: "User" | "Admin". */
  role: string;
}

/**
 * `MyProfileDto` from `GET /api/me` — the signed-in operator's own account.
 *
 * The console reads it for one thing: the avatar the shell shows. `AuthUser` above cannot carry
 * the picture, because it is the mobile client's login payload too.
 */
export interface MyProfile {
  id: string;
  fullName: string;
  email: string;
  role: string;
  profilePictureUrl: string | null;
  hasPassword: boolean;
  createdAt: string;
}

export interface LoginResponse {
  accessToken: string;
  refreshToken: string;
  /** Access token lifetime in seconds. */
  expiresIn: number;
  user: AuthUser;
}

export interface TokenPairResponse {
  accessToken: string;
  refreshToken: string;
  expiresIn: number;
}

/** `PasskeyDto` from `/api/auth/passkeys`: one of the signed-in admin's passkeys. */
export interface Passkey {
  id: string;
  name: string;
  createdAtUtc: string;
  lastUsedAtUtc: string | null;
}

/** An open console pass (`AdminPhoneSessionDto`): sent back as `X-Admin-Session` on admin calls. */
export interface ConsoleSession {
  session: string;
  expiresAtUtc: string;
}

/** A remembered browser's token (`POST /api/admin/console-lock/trust`). */
export interface ConsoleTrust {
  token: string;
  expiresAtUtc: string;
}

/** A browser the console remembers, for Settings. */
/** A code a phone is waiting for (Settings › Admin on a phone): what it is for and until when it works. */
export interface AdminPhoneCode {
  purpose: "setup" | "unlock";
  code: string;
  expiresAtUtc: string;
}

export interface TrustedBrowser {
  id: string;
  label: string;
  createdAtUtc: string;
  lastUsedAtUtc: string;
  expiresAtUtc: string;
  thisBrowser: boolean;
}

export interface UserMetrics {
  totalUsers: number;
  newUsers: number;
  newUsersPrevious: number;
  activeUsers: number;
  activeUsersPrevious: number;
  /** Accounts with a linked Google identity. Not a general email-verification count. */
  googleVerifiedUsers: number;
  passwordOnlyUsers: number;
  lockedOutUsers: number;
  deactivatedUsers: number;
  /** Accounts seen since local midnight (reporting time). */
  activeToday?: number;
}

/** Who is online now and which transcriptions just started (GET /api/admin/analytics/live). */
export interface LiveUser {
  id: string;
  fullName: string;
  email: string;
  country: string | null;
  seenAtUtc: string;
}
export interface LiveJob {
  jobId: string;
  userId: string | null;
  fullName: string | null;
  email: string | null;
  /** "recording" | "song link" | "song upload" */
  kind: string;
  /** A free preview on the website: no account, so no name. */
  preview: boolean;
  finished: boolean;
  startedAtUtc: string;
}
/** A payment that went through in the last few minutes (Verified or Completed). */
export interface LivePayment {
  id: string;
  userId: string;
  fullName: string | null;
  email: string | null;
  amountMinor: number;
  currency: string;
  planName: string;
  paidAtUtc: string;
}
export interface LiveActivity {
  serverTimeUtc: string;
  online: LiveUser[];
  transcribing: LiveJob[];
  /** Absent from an API older than the cash-register alert. */
  payments?: LivePayment[];
}

export interface TranscriptionMetrics {
  totalSaved: number;
  totalSavedPrevious: number;
  /** Transcriptions that produced a result in the window, saved or not. */
  totalTranscribed: number;
  totalTranscribedPrevious: number;
  succeededCount: number;
  failedCount: number;
  inFlightCount: number;
  /** Null when nothing reached a terminal state. Null is not 0 — render it as unknown. */
  successRate: number | null;
  /** Null when nothing succeeded. */
  averageConfidence: number | null;
  /**
   * Total size of stored MusicXML across all transcriptions, in bytes. Audio is deleted per job,
   * so this is the whole stored footprint, not a proxy. Always a number (0 on an empty library).
   */
  storedBytes: number;
  /** Jobs in the window whose tune was recognised as a hymn in the library. Absent from an older API. */
  hymnMatchesOffered?: number;
  /** Sheets saved in the window as a hymn's hymnbook version (the offer taken). Absent from an older API. */
  hymnVersionsSaved?: number;
}

export interface DailyCount {
  /** A reporting-local calendar date, "YYYY-MM-DD". Already shifted by the server. */
  date: string;
  count: number;
}

export interface CategoryCount {
  label: string;
  count: number;
}

export interface RetentionCohort {
  /** Monday-anchored reporting-local week start, "YYYY-MM-DD". */
  cohortStart: string;
  cohortSize: number;
  /** Users who signed in on a later day than they registered. */
  returnedCount: number;
  /** Null for an empty cohort. */
  retentionRate: number | null;
}

/**
 * One entry in the recent-activity feed. Every item is a real recorded event, not a
 * reconstruction — `login` reflects an account's latest sign-in only, since no earlier
 * ones are stored.
 */
export interface ActivityItem {
  /** "signup" | "transcription" | "transcription_failed" | "payment" | "feedback" | "share". */
  kind: string;
  title: string;
  subtitle: string | null;
  /** ISO-8601 UTC instant. */
  occurredAtUtc: string;
  userId?: string | null;
  email?: string | null;
  country?: string | null;
  /** What happened, as a phrase after the name: "transcribed a song link". */
  detail?: string | null;
}

/**
 * The website's acquisition funnel for the window. Every stage is a count of rows the API keeps —
 * preview jobs, accounts stamped with a source, claims, saved sheets, share tokens, subscriptions —
 * so each number traces to a table rather than to an event stream that does not exist.
 */
export interface WebFunnel {
  previews: number;
  previewsPrevious: number;
  /** Distinct browsers that previewed; a floor on visitors who tried it. */
  previewDevices: number;
  previewsSucceeded: number;
  webSignups: number;
  webSignupsPrevious: number;
  /** Web sign-ups that claimed a preview — the ones the try-it-free box earned. */
  signupsFromPreview: number;
  webSignupsWhoSaved: number;
  sharesCreated: number;
  /** Opens of public links, all time: the API keeps a counter per sheet, not a view log. */
  shareViews: number;
  /** Subscriptions started in the window by accounts that signed up on the web. */
  webProConversions: number;
  previewsPerDay: DailyCount[];
}

/** One action a signed-in web account took, for the "what web users do" feed. */
export interface WebActionItem {
  userId: string;
  fullName: string;
  email: string;
  /** The action's name as the web app reported it, e.g. "Saved sheet". */
  action: string;
  /** The page it happened on. */
  path: string;
  occurredAtUtc: string;
}

/**
 * What the website's own tracker recorded for the window: page views, visitors, clicks and the
 * actions taken in the web app. Every figure is a count over `web_events` rows, which the browser
 * posts in batches to `POST api/web/events`.
 */
export interface WebTraffic {
  pageviews: number;
  pageviewsPrevious: number;
  /** Distinct browsers (the tracker's random visitor id) that viewed a page. */
  visitors: number;
  visitorsPrevious: number;
  /** Distinct tab sessions that viewed a page. */
  sessions: number;
  /** Links and buttons clicked. */
  clicks: number;
  /** Clicks on anything that leads to the sign-up form. */
  signupClicks: number;
  /** Named actions taken in the web app, signed in or as a guest. */
  actions: number;
  /** Distinct accounts that took at least one action in the web app. */
  activeWebUsers: number;
  pageviewsPerDay: DailyCount[];
  topPages: CategoryCount[];
  /** "Direct" when the browser sent no referrer. */
  topReferrers: CategoryCount[];
  topClicks: CategoryCount[];
  /** Page views by device: Mobile or Desktop, from the viewport width. */
  devices: CategoryCount[];
  topActions: CategoryCount[];
  /** The newest actions by signed-in accounts, newest first. */
  recentActions: WebActionItem[];
}

export interface AnalyticsOverview {
  fromUtc: string;
  toUtc: string;
  /** Offset the server bucketed days in. 60 = West Africa Time. */
  reportingOffsetMinutes: number;
  users: UserMetrics;
  transcriptions: TranscriptionMetrics;
  signupsPerDay: DailyCount[];
  transcriptionsPerDay: DailyCount[];
  signupMethods: CategoryCount[];
  devicePlatforms: CategoryCount[];
  topKeys: CategoryCount[];
  retention: RetentionCohort[];
  recentActivity: ActivityItem[];
  /** Accounts by the client that created them: Web, Mobile, or Unknown (older accounts). */
  signupSources: CategoryCount[];
  webFunnel: WebFunnel;
  /** Page views, visitors, clicks and web-app actions from the site's own tracker. */
  webTraffic: WebTraffic;
  /** Who has Pro now, what came in and went out in the window, and how songs are used. */
  membership: Membership;
}

/** An amount in one currency's minor units. Currencies are never added together. */
export interface CurrencyAmount {
  currency: string;
  amountMinor: number;
}

/**
 * Pro membership. Every payment is a one-off for one period, so `monthlyRunRate` is what the running
 * memberships are worth per month (yearly at a twelfth), not a charge that will happen by itself.
 */
export interface Membership {
  activeMembers: number;
  paidMembers: number;
  giftedMembers: number;
  /** Of the active members, how many hold lifetime access. */
  lifetimeMembers: number;
  newMembers: number;
  /** Memberships whose paid time ran out in the window without a new payment. */
  lapsedMembers: number;
  revenue: CurrencyAmount[];
  monthlyRunRate: CurrencyAmount[];
  membersByPlan: CategoryCount[];
  songsUsedThisMonth: number;
  /** Accounts that have used the whole monthly song allowance. */
  membersOutOfSongs: number;
  /**
   * Choirs whose plan is running. Each is one paid member (its director) in the counts above, in
   * `membersByPlan` under the choir plan's name, and in the run-rate at the choir plan's price, once.
   */
  activeChoirs: number;
  /** Singers in those choirs: Pro through a seat, so not counted as members above. */
  choirSingers: number;
}

export interface AdminUserRow {
  id: string;
  fullName: string;
  email: string;
  /** The account's avatar, or null when it has none — the console draws initials instead. */
  profilePictureUrl: string | null;
  role: string;
  isActive: boolean;
  hasGoogle: boolean;
  hasPassword: boolean;
  createdAt: string;
  lastLoginAt: string | null;
  /** The last signed-in request (or the last sign-in, for accounts not seen since presence was recorded). */
  lastSeenAtUtc?: string | null;
  /** Seen within the last five minutes, decided by the API. */
  isOnline?: boolean;
  /** An admin or a team/test account; listed only when the team is asked for. */
  isInternal?: boolean;
  country: string | null;
  /** Every transcription that produced a result, saved or not (finished jobs, claimed previews, older saved sheets). */
  transcriptionCount: number;
  /** Sheets in the library now. */
  savedTranscriptionCount: number;
  /** Transcriptions that ended without a result. */
  failedTranscriptionCount: number;
  /** Pro unlocked right now, decided server-side by status and period window together. */
  hasProAccess: boolean;
  /**
   * That access came from an operator's grant. Only meaningful while `hasProAccess` is true —
   * false on an account with no access at all, which is not the same claim as "they paid".
   */
  isGiftedPro: boolean;
  /** Leads or sings in a choir whose plan is running. */
  inChoir?: boolean;
  /** Flagged on a phone or browser another account used (either the newer or the older of the pair). */
  sameDevice?: boolean;
}

export interface PagedResult<T> {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

/* ── Admin operations ─────────────────────────────────────────────────────── */

/**
 * `AdminAuditAction` as its C# member name — PascalCase, because the DTO field is a string filled
 * by `.ToString()`. This is also the value the audit-log filter sends back up: MVC binds
 * query-string enums case-insensitively, so the same literal works in both directions.
 */
export type AuditAction =
  | "GiftPro"
  | "RevokePro"
  | "ExtendSubscription"
  | "EndSubscription"
  | "SuspendUser"
  | "ReactivateUser"
  | "CreateUser"
  | "SendPasswordReset"
  | "ChangeRole"
  | "ReconcilePayment"
  | "SendEmail"
  | "ResetTrialQuota"
  | "SetAnnouncement"
  | "PublishBlogPost"
  | "UnpublishBlogPost"
  | "ArchiveBlogPost"
  | "DeleteBlogPost"
  | "GenerateBlogDrafts"
  | "AddPasskey"
  | "RemovePasskey"
  | "PasskeySignIn"
  | "SetFeatureFlag"
  | "SetUpAdminPhone"
  | "CreateOffer"
  | "UpdateOffer"
  | "SetOfferEnabled"
  | "SendOffer"
  | "ReadNotesDeclined"
  | "BlockNotes"
  | "UnblockNotes"
  | "ClearNotesPause"
  | "SecureAdminAccount"
  | "BlockAddress"
  | "RestoreAccount"
  | "PlaceLegalHold"
  | "LiftLegalHold"
  | "EndAdminSession"
  | "SignOutAdminEverywhere"
  | "ExportAnalytics"
  | "SendBroadcast"
  | "StopBroadcast"
  | "FreezeReferrals"
  | "UnfreezeReferrals"
  | "SetConsoleOwner"
  | "ChangeOwnPassword"
  | "RetryWebhook"
  | "DismissWebhook"
  | "UpdateChoirLead"
  | "MarkPaymentIncomplete"
  | "ReadWhatsAppMessages"
  | "SendWhatsAppMessage"
  | "BlockWhatsAppNumber"
  | "UnblockWhatsAppNumber"
  | "SetWhatsAppControls";

/** An account its owner closed (kept 30 days, then erased) or one under a legal hold. */
export interface ClosedAccount {
  id: string;
  fullName: string;
  email: string;
  closedAtUtc: string | null;
  eraseAtUtc: string | null;
  legalHoldAtUtc: string | null;
  legalHoldReason: string | null;
}

/**
 * One line of the audit trail. The emails are stored snapshots rather than joins, so a row still
 * names its actor after that admin's account is gone.
 */
export interface AuditLogRow {
  id: string;
  actorUserId: string;
  actorEmail: string;
  action: AuditAction;
  targetUserId: string | null;
  targetEmail: string | null;
  /** Null when the address could not be established. Render "—", never a loopback. */
  ipAddress: string | null;
  /** The sentence the handler wrote when it performed the action. */
  summary: string;
  /** The operator's own reason, when they gave one. */
  note: string | null;
  occurredAtUtc: string;
}

/** `SubscriptionStatus.ToString()`. */
export type SubscriptionStatus = "Active" | "PastDue" | "Canceled" | "Expired";

/** `PaymentProvider.ToString()`. Null on a gift, because no gateway was involved. */
export type PaymentProviderName = "Paystack" | "Flutterwave" | "Bachs" | "Squad" | "GooglePlay";

export interface AdminSubscription {
  id: string;
  planCode: string | null;
  planName: string | null;
  status: SubscriptionStatus;
  /** Pro unlocked right now: status and period window read together, computed by the API. */
  isActive: boolean;
  isGift: boolean;
  isLifetime: boolean;
  provider: PaymentProviderName | null;
  currentPeriodStartUtc: string;
  /** Null for lifetime access — the column holds a far-future sentinel the client must not print. */
  currentPeriodEndUtc: string | null;
  canceledAtUtc: string | null;
  createdAtUtc: string;
}

/** `PaymentStatus.ToString()`. Attempts are kept, so failures appear here too. */
export type PaymentStatus =
  | "Pending"
  | "Processing"
  | "Verified"
  | "Completed"
  | "Failed";

export interface AdminPayment {
  id: string;
  reference: string;
  providerReference: string | null;
  provider: PaymentProviderName;
  status: PaymentStatus;
  /** Minor units of `currency` — kobo for NGN, cents for USD. */
  amountMinor: number;
  currency: string;
  planName: string | null;
  failureReason: string | null;
  createdAtUtc: string;
}

/** `LedgerDirection.ToString()`. Carries the sign; the stored amount is always positive. */
export type LedgerDirection = "Credit" | "Debit";

/** `LedgerEntryReason.ToString()`. */
/** `LedgerEntryReason.ToString()`: a membership charge, a refund, or one song bought. */
export type LedgerReason = "SubscriptionCharge" | "Refund" | "TranscriptionPurchase";

export interface AdminLedgerEntry {
  id: string;
  direction: LedgerDirection;
  reason: LedgerReason;
  amountMinor: number;
  currency: string;
  description: string;
  createdAtUtc: string;
}

/**
 * Everything the console shows about one account. The three histories are capped at 20 rows each,
 * newest first — a support view, not an export.
 */
export interface AdminUserDetail {
  /** A team or test account, left out of analytics (admins always are). */
  isInternal?: boolean;
  lastSeenAtUtc?: string | null;
  id: string;
  fullName: string;
  email: string;
  phoneNumber: string | null;
  profilePictureUrl: string | null;
  role: string;
  isActive: boolean;
  hasGoogle: boolean;
  hasPassword: boolean;
  country: string | null;
  createdAt: string;
  lastLoginAt: string | null;
  /**
   * When a failed-login lockout lifts, or null when there is none. Distinct from suspension: both
   * stop a sign-in and they are fixed differently.
   */
  lockoutEndAt: string | null;
  /** Every transcription that produced a result, saved or not (finished jobs, claimed previews, older saved sheets). */
  transcriptionCount: number;
  /** Sheets in the library now. */
  savedTranscriptionCount: number;
  /** Transcriptions that ended without a result. */
  failedTranscriptionCount: number;
  /** Free ones this account was charged this week (since Friday 18:00 WAT; bought ones are counted apart). */
  trialGenerationsUsed: number;
  trialGenerationsTotal: number;
  /** One-song purchases spent or held by a running job, and fulfilled ever. */
  boughtTranscriptionsUsed: number;
  boughtTranscriptionsTotal: number;
  /** The free one-minute link preview, if this account was charged it. */
  songPreviewsUsed: number;
  /** Jobs that spent an allowance (free, bought, Pro song or the link preview): the number to compare with the quota. */
  chargedTranscriptionCount: number;
  /** The inbox the address delivers to (aliases such as you+1@gmail.com share one). Absent from older APIs. */
  canonicalEmail?: string | null;
  /** Other accounts on the same inbox, which share this account's free transcriptions. */
  sharedMailboxAccounts?: number;
  /** When the owner closed the account (null while open). Kept 30 days, in which only an admin can restore it. */
  closedAtUtc?: string | null;
  /** When a closed account is erased, unless a legal hold keeps it. */
  eraseAtUtc?: string | null;
  /** When an admin placed a legal hold (null when none): never erased while held. */
  legalHoldAtUtc?: string | null;
  legalHoldReason?: string | null;
  /** Null when the account has never had one, gifted or paid. */
  subscription: AdminSubscription | null;
  payments: AdminPayment[];
  ledger: AdminLedgerEntry[];
  recentActions: AuditLogRow[];
  recentTranscriptions?: AdminTranscriptionSummary[];
}

export interface AdminTranscriptionSummary {
  id: string;
  title: string;
  key: string;
  tempoBpm: number;
  overallConfidence: number;
  status: string;
  createdAtUtc: string;
  /** What paid for it (`lib/allowance`); null for a sheet with no job behind it. */
  allowance?: string | null;
}

export interface AdminTranscriptionRow {
  id: string;
  userId: string;
  userEmail: string;
  title: string;
  key: string;
  tempoBpm: number;
  timeSignature: string;
  overallConfidence: number;
  status: string;
  createdAtUtc: string;
}

/**
 * Saved sheets' dohs against the engine's, over the last `days` (C# KeyCorrectionsDto, counts only):
 * how many had the doh changed, how many were offered other dohs, and how many of the changed ones
 * kept one of those.
 */
export interface KeyCorrections {
  days: number;
  sheets: number;
  dohChanged: number;
  offered: number;
  changedToAnOfferedDoh: number;
}

/* ── Payments & reconciliation ────────────────────────────────────────────── */

/** `WebhookStatus.ToString()` — the inbox row's processing state, not the payment's. */
export type WebhookStatus = "Received" | "Processed" | "Failed" | "Dismissed";

/** What became of a parked webhook the console retried or dismissed. */
export interface AdminWebhookActionResult {
  id: string;
  status: WebhookStatus;
  message: string;
}

/**
 * One payment attempt as the reconciliation table lists it: every account's attempts in one list,
 * where `AdminPayment` above is the same row inside a single account's page.
 *
 * The email and name ride on the row because the question this table answers is "whose payment is
 * stuck", which a user id cannot answer without a request per line. Both are `""` when the account
 * has since been deleted — no foreign key ties a payment to a user, so the row outlives it.
 */
export interface AdminPaymentRow {
  id: string;
  userId: string;
  userEmail: string;
  userFullName: string;
  reference: string;
  providerReference: string | null;
  provider: PaymentProviderName;
  status: PaymentStatus;
  /** Minor units of `currency` — cents for USD, kobo for NGN. */
  amountMinor: number;
  currency: string;
  planName: string | null;
  failureReason: string | null;
  /**
   * Still `Processing` past the grace window — exactly what the background sweep picks up. Computed
   * server-side from the same window the worker reads, so the page cannot disagree with it.
   */
  isStuck: boolean;
  createdAtUtc: string;
  updatedAtUtc: string;
  /** Set when an admin marked the checkout incomplete (closed as unpaid on the provider's word); shown as "Incomplete". */
  closedByAdminAtUtc?: string | null;
}

/**
 * One payment in full. `initiateRaw` / `verifyRaw` are the gateway's own words — the evidence in a
 * dispute — and this is the only route that returns them.
 */
export interface AdminPaymentDetail {
  payment: AdminPaymentRow;
  /** Two rows sharing this key are one initiation retried, not two charges. */
  idempotencyKey: string;
  checkoutUrl: string | null;
  initiateRaw: string | null;
  verifyRaw: string | null;
  ledger: AdminLedgerEntry[];
  webhookEvents: AdminWebhookEventRow[];
}

/**
 * One row of the webhook inbox — the record that makes provider callbacks exactly-once. The payload
 * is deliberately absent: it is a whole request body per line. Fetch one event to read it.
 */
export interface AdminWebhookEventRow {
  id: string;
  provider: PaymentProviderName;
  providerEventId: string;
  eventType: string;
  paymentReference: string | null;
  /** Resolved from the reference. Null when the callback named nothing of ours. */
  paymentTransactionId: string | null;
  status: WebhookStatus;
  processAttempts: number;
  lastError: string | null;
  receivedAtUtc: string;
  lastAttemptAtUtc: string | null;
  processedAtUtc: string | null;
}

export interface AdminWebhookEventDetail {
  event: AdminWebhookEventRow;
  /** The provider's request body, verbatim — the field that explains a parked event. */
  payload: string;
}

/** One ledger movement across all accounts. `AdminLedgerEntry` is the same row within one account. */
export interface AdminLedgerRow {
  id: string;
  userId: string;
  userEmail: string;
  paymentTransactionId: string;
  paymentReference: string | null;
  direction: LedgerDirection;
  reason: LedgerReason;
  amountMinor: number;
  currency: string;
  description: string;
  createdAtUtc: string;
}

/**
 * The reconciliation snapshot: what state the money is in, and what the workers will do about it.
 *
 * `graceWindowMinutes` and `sweepIntervalMinutes` come down with the counts so the page can say
 * what "overdue" means instead of printing a number the reader has to take on trust.
 */
export interface PaymentOpsSummary {
  pendingCount: number;
  processingCount: number;
  /**
   * Money moved, entitlement never written. Should be zero, and it does not self-heal —
   * reconciliation only acts on `Processing`, so a row parked here needs a developer.
   */
  verifiedCount: number;
  completedCount: number;
  failedCount: number;
  /** `Processing` rows past the grace window — what the sweep would pick up right now. */
  stuckCount: number;
  /** When the oldest stuck payment was last touched. An instant, not an age: this page caches. */
  oldestStuckSinceUtc: string | null;
  webhooksAwaitingCount: number;
  webhooksProcessedCount: number;
  webhooksFailedCount: number;
  oldestAwaitingWebhookAtUtc: string | null;
  /** Money in. Gifts are absent by design: no payment, no entry. */
  creditedMinor: number;
  refundedMinor: number;
  netMinor: number;
  currency: string;
  graceWindowMinutes: number;
  sweepIntervalMinutes: number;
  mrrMinor: number;
  activeSubscribersCount: number;
  expiringInSevenDaysCount: number;
  /** Completed today (West Africa Time), one total per currency, never added across them. */
  paidToday?: CurrencyAmount[] | null;
  paidTodayCount?: number;
  /** Credits, refunds and net per currency, never added across them; the totals above are `currency`'s only. */
  ledgerByCurrency?: LedgerCurrencyTotals[] | null;
  /** Recurring revenue per currency (memberships that will renew); `mrrMinor` is `currency`'s only. */
  mrrByCurrency?: CurrencyAmount[] | null;
}

/** One currency's ledger totals in the payments summary. */
export interface LedgerCurrencyTotals {
  currency: string;
  creditedMinor: number;
  refundedMinor: number;
  netMinor: number;
}

export interface ClearStalePaymentsResult {
  clearedPendingCount: number;
  clearedProcessingCount: number;
  fulfilledCount: number;
}

export interface WorkerHeartbeat {
  workerName: string;
  lastRunUtc: string;
  durationMs: number;
  status: string;
  detail: string | null;
}

export interface SystemAnnouncement {
  id: string;
  message: string;
  severity: "info" | "warning" | "critical";
  isActive: boolean;
  expiresAtUtc: string | null;
  createdAtUtc: string;
  updatedAtUtc: string;
}

/**
 * `FeatureFlagDto` from `GET /api/admin/features` (and `PUT /api/admin/features/{key}`): a switch that changes
 * what everyone sees. `on` is the flag for everyone right now: switched on and before its last day is over.
 */
export interface FeatureFlag {
  /** "halloween" or "christmas" (listed in that order). One season is on at a time: turning one on switches the other off. */
  key: string;
  /** "Halloween season", "Christmas season". */
  name: string;
  /** The switch as an admin last set it. */
  enabled: boolean;
  on: boolean;
  /** On for admin accounts whatever the switch says. */
  adminPreview: boolean;
  /** yyyy-mm-dd, West Africa Time: the last day it is on (off from the midnight after). Null: on until switched off. */
  autoOffAt: string | null;
  autoOffAtUtc: string | null;
  /** Switched on, but past its last day. */
  switchedItselfOff: boolean;
  /** yyyy-mm-dd: the next 6 January (Halloween: 1 November), for the date field when none is set or the set one has passed. */
  suggestedAutoOffAt: string;
  /** Null when it has never been changed. */
  updatedAtUtc: string | null;
  updatedByEmail: string | null;
}

/** `PUT /api/admin/features/{key}`: any of these; what is left out stays as it is. */
export interface FeatureFlagChange {
  enabled?: boolean;
  adminPreview?: boolean;
  /** False: no switch-off date (on until switched off). */
  autoOff?: boolean;
  /** yyyy-mm-dd: the last day it is on. */
  autoOffAt?: string;
}

/**
 * What an operator-triggered reconciliation did. The command is idempotent and reports "nothing to
 * do" as success, so `changed` is the difference between "the provider confirmed it" and "this was
 * already settled" — both successes, and the operator needs to know which.
 */
export interface AdminReconcileResult {
  paymentTransactionId: string;
  previousStatus: PaymentStatus;
  status: PaymentStatus;
  changed: boolean;
  /** A sentence written server-side for the operator, ready to show as-is. */
  outcome: string;
}

/* ── System health ────────────────────────────────────────────────────────── */

/**
 * Lowercase, unlike every other enum-ish field here: these are hand-written literals in
 * `GetSystemHealthQuery`, not `.ToString()` output.
 */
export type HealthStatus = "healthy" | "degraded" | "down";

export interface HealthPanel {
  name: string;
  status: HealthStatus;
  /** Null when the tier is unreachable — a failed probe has no response time. */
  latencyMs: number | null;
  /** The one line an operator needs. Null when there is nothing to say, not "OK". */
  detail: string | null;
}

/** Submissions, not successes — the API never persists a job's outcome. */
export interface ActivityStats {
  jobsLast24Hours: number;
  jobsLast7Days: number;
}

export interface SubscriptionHealth {
  activeCount: number;
  giftedCount: number;
  /** Excludes lifetime access, which never expires. */
  expiringWithinSevenDays: number;
  pastDueCount: number;
}

export interface SystemHealth {
  /** The worst of the three panels: down beats degraded beats healthy. */
  status: HealthStatus;
  checkedAtUtc: string;
  database: HealthPanel;
  transcriptionWorker: HealthPanel;
  webhookBacklog: HealthPanel;
  activity: ActivityStats;
  subscriptions: SubscriptionHealth;
  /**
   * Tiers this stack does not have, each with the reason. Rendered as prose: a panel that reads
   * "—" forever looks like a broken metric rather than an absent tier.
   */
  notMonitored: string[];
  workerHeartbeats?: WorkerHeartbeat[];
  /** Outside the rollup above. Null when the database (where the backups record their runs) is down. */
  backups?: BackupStatus | null;
  /** The email plan's capped windows, shortest first; empty when no cap is set, null when the database is down. */
  emailUsage?: EmailWindowUsage[] | null;
  /** Phones the API can reach and the admins' payment alerts (the phone admin's Push panel). */
  push?: PushHealth | null;
}

/** C# `PushHealthDto`: phones registered for push, the admin phones payment alerts go to, and the last alert. */
export interface PushHealth {
  phonesRegistered: number;
  android: number;
  ios: number;
  adminAlertPhones: number;
  lastPaymentAlertAtUtc: string | null;
  lastPaymentAlertDevices: number;
  lastPaymentAlertAccepted: number;
  refusedLast24h: number;
  /** Pushes of every kind whose fate Expo's receipts gave in the last 24 h (since the API started, if sooner). */
  receiptsLast24h: number;
  /** Of those, the ones Expo, Google or Apple refused. */
  notDeliveredLast24h: number;
  /** The latest refusal as a sentence to act on, or null. */
  lastProblem: string | null;
  lastProblemAtUtc: string | null;
}

/** One capped window of the email plan (`EmailBudget`): mail of every kind the provider accepted in it. */
export interface EmailWindowUsage {
  /** "day" = the last 24 hours, "week" = the last 7 days, "month" = the last 31 days. */
  window: "day" | "week" | "month";
  sent: number;
  limit: number;
  /** From this count optional mail (welcome, tips, reminders, outreach) waits; essential mail always sends. */
  optionalCeiling: number;
  /**
   * While transactional mail goes through Cloudflare and marketing mail through Resend: which of the two this window
   * counts. Absent while one provider carries everything.
   */
  stream?: "transactional" | "promotional" | null;
}

/**
 * The backups (ops/backup, docs/BACKUP_AND_MIGRATION.md), as `BackupHealth` reads the rows the backup
 * container writes. `off` means never run here, or a missing setting (the summary names it).
 */
export type BackupHealthStatus = HealthStatus | "off";

export interface BackupRun {
  finishedAtUtc: string;
  ok: boolean;
  sizeBytes: number | null;
  /** A dump read back from the bucket and matched; a drill that passed every check. */
  verified: boolean;
  detail: string | null;
}

export interface BackupStatus {
  status: BackupHealthStatus;
  /** "Last database backup 3 h ago · 412 MB · verified", or what is wrong. */
  summary: string;
  lastDump: BackupRun | null;
  lastVerifiedDump: BackupRun | null;
  lastBaseBackup: BackupRun | null;
  /** When a WAL segment last reached the bucket: the edge of point-in-time recovery. */
  walArchivedAtUtc: string | null;
  lastWalReport: BackupRun | null;
  lastFiles: BackupRun | null;
  lastCheck: BackupRun | null;
  lastMirror: BackupRun | null;
  lastDrill: BackupRun | null;
  drillUrl: string | null;
  /** Plain sentences, worst first; the same list the backup alert sends. */
  problems: string[];
}

/* ── Mutation bodies ──────────────────────────────────────────────────────── */

/**
 * `BillingInterval` as the API deserialises it — camelCase, because `GiftBody.Duration` is a real
 * enum and the camelCase converter applies on the way in.
 */
export type GiftDuration = "monthly" | "yearly" | "lifetime";

/** `UserRole`, same rule as `GiftDuration`. */
export type RoleName = "user" | "admin";

export interface AdminWaitlistRow {
  id: string;
  email: string;
  fullName: string | null;
  role: string | null;
  source: string | null;
  createdAtUtc: string;
  isInvited: boolean;
  invitedAtUtc: string | null;
}

// ── Inbox (received emails via Resend inbound route) ────────────────────────────────────────────

export interface InboxEmailSummary {
  id: string;
  subject: string;
  from: string;
  to: string;
  receivedAt: string;
  hasAttachments: boolean;
}

export interface InboxEmailDetail {
  id: string;
  subject: string;
  from: string;
  to: string;
  receivedAt: string;
  htmlBody: string | null;
  textBody: string | null;
  hasAttachments: boolean;
}

export interface InboxAttachment {
  id: string;
  filename: string;
  contentType: string;
  sizeBytes: number;
  downloadUrl: string;
}

export interface InboxPage {
  items: InboxEmailSummary[];
  total: number;
  page: number;
  pageSize: number;
  totalPages: number;
}

// ── Sent mail (what the app sent, from Resend's log) ───────────────────────────────────────────────

/** Resend's latest event for a sent email ("delivered", "opened", "bounced"…); null before it has one. */
export interface SentEmailSummary {
  id: string;
  /** A sign-in code in it is masked. */
  subject: string;
  from: string;
  to: string;
  sentAt: string;
  status: string | null;
}

export interface SentEmailDetail extends SentEmailSummary {
  htmlBody: string | null;
  textBody: string | null;
  /** It holds a code or a one-time link: the server sends no body. */
  bodyWithheld: boolean;
}

export interface SentPage {
  items: SentEmailSummary[];
  total: number;
  page: number;
  pageSize: number;
  totalPages: number;
}

/* ── Activity: transcription log, journeys, checkout funnel ───────────────── */

export type TranscriptionLogStatus = "submitted" | "refused" | "done" | "failed";

/** One transcription asked for, saved or not (C# TranscriptionLogRowDto). */
export interface TranscriptionLogRow {
  id: string;
  jobId: string | null;
  createdAtUtc: string;
  /** "account" or "preview" (the website's anonymous try-it-free). */
  origin: string;
  /** "web", "app" or "unknown". */
  client: string;
  /** "upload", "song", "score" or "link". */
  kind: string;
  mode: string;
  fileName: string | null;
  contentType: string | null;
  sizeBytes: number | null;
  linkUrl: string | null;
  songTitle: string | null;
  songArtist: string | null;
  keyRequested: string | null;
  tempoRequested: number | null;
  timeSignatureRequested: string | null;
  startSeconds: number | null;
  endSeconds: number | null;
  status: TranscriptionLogStatus;
  failureReason: string | null;
  finishedAtUtc: string | null;
  audioSeconds: number | null;
  detectedKey: string | null;
  detectedTempo: number | null;
  noteCount: number | null;
  confidence: number | null;
  usedStorePreview: boolean;
  saved: boolean;
  userId: string | null;
  userName: string | null;
  userEmail: string | null;
  deviceHash: string | null;
  /** The step it stopped at (parse, resolve, metadata, search, download, decode, separation, transcription; gate,
   *  request or worker for this API's own refusals), and the reason's code. Null before steps were kept. */
  failureStage?: string | null;
  failureCode?: string | null;
  /** What paid for it (`lib/allowance`); null with no job behind it (a refusal, a preview). */
  allowance?: string | null;
}

/** Failed and refused transcriptions by the step and reason they stopped at. */
export interface FailureStop {
  stage: string;
  code: string;
  count: number;
}

export interface TranscriptionLogSummary {
  total: number;
  done: number;
  failed: number;
  refused: number;
  running: number;
  saved: number;
  storePreviews: number;
  totalBytes: number;
  /** Most first; missing from an older API. */
  stops?: FailureStop[] | null;
}

export interface TranscriptionLogPage {
  page: PagedResult<TranscriptionLogRow>;
  summary: TranscriptionLogSummary;
}

export interface TranscriptionLogFilters {
  search?: string | undefined;
  origin?: string | undefined;
  kind?: string | undefined;
  status?: string | undefined;
  client?: string | undefined;
  saved?: boolean | undefined;
  userId?: string | undefined;
  device?: string | undefined;
}

export type JourneyItemType =
  | "pageview" | "click" | "action" | "transcription" | "payment" | "signup" | "app" | "activity" | "login";

export interface JourneyItem {
  atUtc: string;
  type: JourneyItemType;
  title: string;
  detail: string | null;
  path: string | null;
  sessionId: string | null;
  device: string | null;
  tone: "ok" | "warn" | "error";
  refId: string | null;
}

export interface Journey {
  userId: string | null;
  userName: string | null;
  userEmail: string | null;
  fromUtc: string;
  toUtc: string;
  visitorIds: string[];
  deviceHashes: string[];
  /** For a device or browser: the accounts it has been seen signed in as. */
  otherAccounts: string[];
  sessions: number;
  pageviews: number;
  transcriptions: number;
  payments: number;
  truncated: boolean;
  items: JourneyItem[];
}

export interface JourneySubject {
  userId?: string | undefined;
  device?: string | undefined;
  visitor?: string | undefined;
}

export interface CheckoutStep {
  step: string;
  description: string;
  sessions: number;
  events: number;
}

export interface CheckoutProblem {
  atUtc: string;
  /** "browser" (the tracker's report) or "provider" (a failed payment row). */
  source: string;
  problem: string;
  detail: string | null;
  userId: string | null;
  userName: string | null;
  userEmail: string | null;
  visitorId: string | null;
  reference: string | null;
}

export interface CheckoutFunnel {
  fromUtc: string;
  toUtc: string;
  steps: CheckoutStep[];
  errorCodes: CategoryCount[];
  paymentsByStatus: CategoryCount[];
  paymentsByProvider: CategoryCount[];
  failureReasons: CategoryCount[];
  pageErrors: CategoryCount[];
  recentProblems: CheckoutProblem[];
}

/** `login` is every sign-in; `activity` what the server saw an account do; `app` the phone app; `action` the website. */
export type FeedKind = "signup" | "login" | "transcription" | "saved" | "payment" | "activity" | "app" | "action";

/** One entry in the full user activity feed (C# FeedItemDto). */
export interface FeedItem {
  atUtc: string;
  kind: FeedKind;
  title: string;
  detail: string | null;
  tone: "ok" | "warn" | "error";
  userId: string | null;
  userName: string | null;
  userEmail: string | null;
  country: string | null;
}

/* ── Engagement and feedback ─────────────────────────────────────────────── */

export interface EngagedUser {
  userId: string;
  fullName: string;
  email: string;
  country: string | null;
  isPro: boolean;
  transcriptions: number;
  saved: number;
  activeDays: number;
  webSessions: number;
  lastActiveUtc: string;
  /** Transcriptions ×3 + active days ×2 + saved sheets: the leaderboard's order. */
  score: number;
  /** Of those transcriptions, the ones that spent an allowance (free, bought, Pro song or the link preview). */
  charged: number;
}

export interface Engagement {
  fromUtc: string;
  toUtc: string;
  activeUsers: number;
  newActiveUsers: number;
  returningActiveUsers: number;
  dau: number;
  wau: number;
  mau: number;
  averageDau: number;
  /** Average DAU over MAU, 0–1. */
  stickiness: number | null;
  dailyActiveUsers: DailyCount[];
  topUsers: EngagedUser[];
  usersByTranscriptions: CategoryCount[];
  transcriptionsByHour: CategoryCount[];
  transcriptionsByWeekday: CategoryCount[];
  transcriptionsByClient: CategoryCount[];
  transcriptionsByKind: CategoryCount[];
}

export type FeedbackKind = "feedback" | "rating" | "rating_dismissed" | "heard_about" | "transcription";

export interface FeedbackRow {
  id: string;
  createdAtUtc: string;
  kind: FeedbackKind;
  rating: number | null;
  /** A feedback message's category, what was off about a transcription, or the "heard about us" source. */
  category: string | null;
  message: string | null;
  client: string;
  appVersion: string | null;
  screen: string | null;
  userId: string;
  userName: string | null;
  userEmail: string | null;
  /** The transcription job a "transcription" verdict is about. */
  jobId?: string | null;
  /** Where it was sent from: "Android app", "iOS app", "Web · Chrome on Android" (older rows: "Phone app" or "Web"). */
  platform?: string | null;
  /** The feedback assistant's reply went into the person's chat (Support). */
  assistantReplied?: boolean;
  /** The assistant judged it needs a person, and the admins were emailed why. */
  assistantNeedsYou?: boolean;
  assistantWhy?: string | null;
}

export interface FeedbackSummary {
  averageRating: number | null;
  ratings: number;
  dismissals: number;
  /** "5" down to "1". */
  ratingDistribution: CategoryCount[];
  heardAboutAnswers: number;
  heardAbout: CategoryCount[];
  feedbackMessages: number;
  feedbackByCategory: CategoryCount[];
  /** Verdicts asked under every result: "spot on", "close", "off". */
  transcriptionVerdicts?: number;
  transcriptionDistribution?: CategoryCount[] | null;
  /** What was off, for "close" and "off" verdicts that said. */
  transcriptionIssues?: CategoryCount[] | null;
}

/* ── Insights (GET /api/admin/analytics/insights) ───────────────────────── */
export interface InsightsKpis {
  accounts: number;
  newAccounts: number;
  activeAccounts: number;
  transcriptions: number;
  paidConversions: number;
  medianSessionMinutes: number | null;
  medianMinutesToFirstTranscription: number | null;
  successRate: number | null;
}
export interface DailyActive { date: string; new: number; returning: number }
export interface DailySignups { date: string; web: number; app: number }
export interface DailyTranscriptions { date: string; recording: number; songLink: number; songUpload: number; preview: number; failed: number }
export interface CountryRow { country: string; accounts: number; active: number; transcriptions: number; pro: number }
export interface FunnelStep { step: string; count: number }
export interface HeatCell { weekday: number; hour: number; count: number }
export interface RetentionRow { cohortStart: string; size: number; weeks: (number | null)[] }
export interface JobDuration { kind: string; count: number; medianSeconds: number | null; p90Seconds: number | null }
export interface Insights {
  fromUtc: string;
  toUtc: string;
  reportingOffsetMinutes: number;
  filters: { countries: CategoryCount[]; country: string | null; platform: string | null; plan: string | null };
  kpis: InsightsKpis;
  dailyActive: DailyActive[];
  dailySignups: DailySignups[];
  dailyTranscriptions: DailyTranscriptions[];
  countries: CountryRow[];
  funnel: FunnelStep[];
  sessionLengths: CategoryCount[];
  timeToFirstTranscription: CategoryCount[];
  heatmap: HeatCell[];
  retention: RetentionRow[];
  jobDurations: JobDuration[];
}

/* ── Practice (GET /api/admin/analytics/practice) ───────────────────────────
 * Mirrors the C# PracticeAnalyticsDtos. Takes and reminders are counted on the singer's own calendar day
 * ("YYYY-MM-DD"); badges on the reporting day. Every rate is 0–1 and null when its denominator is empty. */

export interface PracticeHeadline {
  /** Singers with at least one marked take on a day in the window. */
  practisers: number;
  practisersPrevious: number;
  /** Of them, singers whose first marked take ever was in the window. */
  newPractisers: number;
  /** Practisers on the window's last day, its last 7 days and its last 30 days. */
  dau: number;
  wau: number;
  mau: number;
  averageDau: number;
  takes: number;
  takesPrevious: number;
  drills: number;
  parts: number;
  practiserDays: number;
  takesPerPractiserDay: number | null;
  averageScore: number | null;
  /** XP earned, each singer's day held to the daily cap. */
  xpEarned: number;
  /** "Playful", "Focused", "Not chosen": the window's practisers by the track chosen now. */
  practisersByTrack: CategoryCount[];
}

export interface PracticeDaily {
  date: string;
  practisers: number;
  drills: number;
  parts: number;
  xp: number;
  unitsCompleted: number;
  gradesCompleted: number;
  badgesEarned: number;
  /** Streaks of two days or more that ended this day. */
  streaksBroken: number;
  freezesUsed: number;
}

export interface PracticeCohort {
  /** Monday of the week of the singers' first marked take. */
  weekStart: string;
  singers: number;
  d1: number | null;
  d7: number | null;
  d30: number | null;
  eligibleD1: number;
  eligibleD7: number;
  eligibleD30: number;
}

export interface WeeklyReturn {
  weekStart: string;
  practisersActive: number;
  practisersBack: number;
  othersActive: number;
  othersBack: number;
}

export interface PracticeRetention {
  cohorts: PracticeCohort[];
  weeks: WeeklyReturn[];
  practiserWeeks: number;
  practiserWeeksBack: number;
  practiserRate: number | null;
  otherWeeks: number;
  otherWeeksBack: number;
  otherRate: number | null;
}

export interface StreakLeader {
  userId: string;
  fullName: string;
  email: string;
  current: number;
  best: number;
  lastPractised: string;
}

export interface PracticeStreaks {
  asOf: string;
  /** Labels "0", "1", "2–3", "4–7", "8–29", "30+". */
  current: CategoryCount[];
  freezesUsed: number;
  streaksBroken: number;
  longest: StreakLeader[];
}

export interface PathUnitStat {
  code: string;
  unitNumber: number;
  title: string;
  reached: number;
  completed: number;
  takes: number;
  passRate: number | null;
  retryRate: number | null;
  stepBackRate: number | null;
  averageScore: number | null;
}

export interface PathGradeStat {
  tier: number;
  label: string;
  reached: number;
  completed: number;
  takes: number;
  averageScore: number | null;
  units: PathUnitStat[];
}

export type PracticeTrackName = "none" | "playful" | "focused";

export interface PathTrackStat {
  track: PracticeTrackName;
  singers: number;
  takes: number;
  grades: PathGradeStat[];
}

export interface PracticeAllowance {
  freeLimit: number;
  proLimit: number;
  drillSingers: number;
  hitLimit: number;
  hitFreeLimit: number;
  hitProLimit: number;
  limitDays: number;
  freeHitters: number;
  freeHittersDecided: number;
  bought: number;
  boughtMembership: number;
  boughtSingle: number;
  conversionRate: number | null;
}

/** The C# PracticeReminderKind, camelCase on the wire like every enum. */
export type PracticeReminderKindName =
  | "ordinary"
  | "streakAtRisk"
  | "freezeReady"
  | "lastChance"
  | "streakLost"
  | "learningWaiting"
  | "final";

export interface ReminderKindStat {
  kind: PracticeReminderKindName;
  sent: number;
  failed: number;
  practisedWithin2h: number;
  practisedSameDay: number;
  within2hRate: number | null;
  sameDayRate: number | null;
}

export interface ReminderDay {
  date: string;
  ordinary: number;
  streakAtRisk: number;
  freezeReady: number;
  lastChance: number;
  streakLost: number;
  learningWaiting: number;
  final: number;
  failed: number;
}

export interface PracticeRemindersAnalytics {
  sent: number;
  failed: number;
  pending: number;
  accountsReminded: number;
  practisedWithin2h: number;
  practisedSameDay: number;
  kinds: ReminderKindStat[];
  daily: ReminderDay[];
  /** A snapshot of now: the switch keeps no history. */
  remindersOff: number;
  remindersApplicable: number;
  finalSent: number;
  finalCameBack: number;
  phones: number;
  phonesOnServerReminders: number;
}

export interface PracticeBadgeStat {
  code: string;
  title: string;
  earnedInWindow: number;
  earnedAllTime: number;
}

export interface PracticePrizeStat {
  key: string;
  granted: number;
}

export interface PracticeAnalytics {
  fromUtc: string;
  toUtc: string;
  reportingOffsetMinutes: number;
  firstDay: string;
  lastDay: string;
  headline: PracticeHeadline;
  daily: PracticeDaily[];
  retention: PracticeRetention;
  streaks: PracticeStreaks;
  path: PathTrackStat[];
  allowance: PracticeAllowance;
  reminders: PracticeRemindersAnalytics;
  badges: PracticeBadgeStat[];
  prizes: PracticePrizeStat[];
  prizeAccounts: number;
}

/* ── Practice reminder log (GET /api/admin/practice-reminders) ──────────────
 * Mirrors the C# PracticeReminderOverviewDto: whether the sweep is sending, and its newest claim rows. */

export interface PracticeReminderRow {
  id: string;
  userId: string;
  fullName: string | null;
  email: string | null;
  localDate: string;
  slot: "daily" | "lastChance";
  kind: PracticeReminderKindName;
  streak: number;
  title: string;
  body: string;
  sound: boolean;
  status: "pending" | "sent" | "failed";
  devices: number;
  attempts: number;
  error: string | null;
  createdAtUtc: string;
  sentAtUtc: string | null;
}

export interface PracticeReminderOverview {
  enabled: boolean;
  sentLast24Hours: number;
  accountsLast7Days: number;
  kinds: { kind: PracticeReminderKindName; sent: number; failed: number }[];
  recent: PracticeReminderRow[];
}

/* ── Growth (GET /api/admin/analytics/growth) ───────────────────────────────
 * Mirrors the C# GrowthDtos. */

export interface EndingMembership {
  userId: string;
  fullName: string;
  email: string;
  kind: "pro" | "choir";
  plan: string;
  /** False for a Pro gift from the console. */
  paid: boolean;
  endsAtUtc: string;
}

export interface Renewals {
  graceDays: number;
  endingIn7Days: number;
  endingIn30Days: number;
  /** "Pro, paid", "Pro, gift", "Choir". */
  endingIn30DaysByKind: CategoryCount[];
  endingSoon: EndingMembership[];
  dueInWindow: number;
  renewedEarly: number;
  renewedLate: number;
  lapsed: number;
  deciding: number;
  renewalRate: number | null;
}

export type PriceSetName = "naira" | "regional" | "standard" | "unknown";

export interface PriceSetFunnel {
  set: PriceSetName;
  signedUp: number;
  transcribed: number;
  reachedFreeLimit: number;
  startedCheckout: number;
  paid: number;
  paidRate: number | null;
  medianDaysToPay: number | null;
}

export interface KindHealth {
  kind: "recording" | "song" | "link" | "preview";
  started: number;
  succeeded: number;
  failed: number;
  running: number;
  failureRate: number | null;
}

export interface TranscriptionHealth {
  byKind: KindHealth[];
  linkAttempts: number;
  linkRefused: number;
  linkFailed: number;
  linkProblems: CategoryCount[];
}

export interface AppBuildRow {
  build: number;
  phones: number;
  recent: number;
  android: number;
  ios: number;
  serverReminders: number;
}

export interface AppVersions {
  latestBuild: number;
  phones: number;
  recent: number;
  onLatestBuild: number;
  serverReminders: number;
  builds: AppBuildRow[];
}

/** The answers to "What stopped you?" after a checkout came back unpaid (C# `CheckoutExitReason`). */
export type CheckoutExitReason = "currency" | "cardDeclined" | "slow" | "tooExpensive" | "justLooking" | "somethingElse";

export type CheckoutExitProvider = "all" | "bachs" | "paystack";

/** One checkout opened and not paid, with the person behind it (C# `UnpaidCheckoutDto`). */
export interface UnpaidCheckout {
  paymentId: string;
  userId: string;
  /** Null when the account has been deleted (its payment record stays). */
  name: string | null;
  email: string | null;
  /** "bachs", "paystack", "flutterwave" or "googleplay". */
  provider: string;
  planName: string | null;
  amountMinor: number;
  currency: string;
  openedAtUtc: string;
  /** Pending (open or never paid), processing (money on its way) or failed (closed). */
  status: "pending" | "processing" | "failed";
  /** What the provider's page saw; null when it was never read. */
  attempt: "none" | "declined" | "transferStarted" | null;
  client: "phone" | "web";
  /** The app or website reported coming back from the page without paying. */
  cameBack: boolean;
  secondsOpen: number | null;
  reason: CheckoutExitReason | null;
  note: string | null;
  answeredAtUtc: string | null;
  /** When the account next completed a payment, at or after this checkout. */
  paidLaterAtUtc: string | null;
}

/** The Unpaid checkouts page (C# `UnpaidCheckoutsDto`). */
export interface UnpaidCheckouts {
  fromUtc: string;
  toUtc: string;
  reportingOffsetMinutes: number;
  quickSeconds: number;
  /** Unpaid checkouts in the window; at most 200 are listed. */
  total: number;
  rows: UnpaidCheckout[];
}

/** One provider's checkouts in the window and why they ended unpaid (C# `CheckoutExitSliceDto`). */
export interface CheckoutExitSlice {
  provider: CheckoutExitProvider;
  /** Checkouts whose payment page was handed out. */
  opened: number;
  /** Of them, the client reported coming back without paying. */
  cameBackUnpaid: number;
  /** Of those, answered "What stopped you?". */
  answered: number;
  /** Of the opened, paid and fulfilled. */
  paid: number;
  /** Of the opened, money on its way (verified, or a transfer under way). */
  confirming: number;
  /** Every reason in order, zeros included. */
  reasons: { reason: CheckoutExitReason; count: number }[];
  /** Came back unpaid, no attempt, open under `quickSeconds`. */
  closedQuickly: number;
  /** Came back unpaid with a failed charge on record. */
  declined: number;
  /** Came back unpaid, no attempt, open `quickSeconds` or more. */
  leftAfterLooking: number;
  /** Came back with a transfer under way (never asked). */
  transferStarted: number;
}

/** A "Something else" note: the words, the provider and when; never the account. */
export interface CheckoutExitNote {
  answeredAtUtc: string;
  /** "bachs" or "paystack". */
  provider: string;
  note: string;
}

export interface CheckoutExits {
  quickSeconds: number;
  providers: CheckoutExitSlice[];
  notes: CheckoutExitNote[];
}

export interface Growth {
  fromUtc: string;
  toUtc: string;
  reportingOffsetMinutes: number;
  renewals: Renewals;
  freeToPaid: PriceSetFunnel[];
  transcriptions: TranscriptionHealth;
  appVersions: AppVersions;
  /** Why checkouts end unpaid, by provider. */
  checkoutExits: CheckoutExits;
  /** The trial's funnel: accounts whose first trial transcription started in the window. */
  trial: TrialFunnel;
  /** The ads test: the window's sign-ups in the group shown ads and the comparison group. */
  ads: AdsTest;
}

/** GrowthDtos.AdsGroupDto: one half of the ads test. */
export interface AdsGroup {
  signedUp: number;
  spentTrial: number;
  activeLast7Days: number;
  paid: number;
  paidMembership: number;
  paidRate: number | null;
  sawAds: number;
  impressions: number;
}

/** GrowthDtos.AdsTestDto. */
export interface AdsTest {
  enabled: boolean;
  sharePercent: number;
  shown: AdsGroup;
  notShown: AdsGroup;
}

/** GrowthDtos.TrialFunnelDto: each step after `started` is a subset of it, ever since. */
export interface TrialFunnel {
  trialTranscriptions: number;
  lowAccuracyPasses: number;
  signedUp: number;
  signedUpStartedTrial: number;
  started: number;
  countedOne: number;
  usedBoth: number;
  cameBack: number;
  tappedLocked: number;
  openedCheckout: number;
  paid: number;
  paidMembership: number;
  paidSong: number;
  paidRate: number | null;
  medianDaysToPay: number | null;
  waivedJobs: number;
  waivedAccounts: number;
  waivedAtCap: number;
  failedTrialJobs: number;
}

/* ── Sessions (board k-sessions) ─────────────────────────────────────────── */

/** Whose a recording is, looked up in our own accounts from the id the app gave Sentry. */
export interface SessionPerson {
  id: string;
  name: string;
  email: string;
}

export interface SessionRecording {
  id: string;
  /** The Sentry project's slug, handed back to fetch the video. */
  project: string;
  startedAt: string;
  durationSeconds: number;
  /** A piece arrived in the last 90 seconds: the session is still going. */
  recordingNow: boolean;
  errorCount: number;
  person: SessionPerson | null;
  device: string | null;
  os: string | null;
  /** "43". */
  build: string | null;
  /** The screens it went through, in order. */
  screens: string[];
}

export interface SessionRecordingsPage {
  items: SessionRecording[];
  nextCursor: string | null;
}

/** A video piece on the recording's own clock. */
export interface SessionVideo {
  segmentId: number;
  startMs: number;
  durationMs: number;
}

export type SessionStepKind = "screen" | "tap" | "request" | "app" | "note";

export interface SessionStep {
  atMs: number;
  kind: SessionStepKind;
  text: string;
}

export interface SessionError {
  id: string;
  atMs: number;
  title: string;
  /** Innermost first, "at fn (file:line)". */
  frames: string[];
}

export interface SessionRecordingDetail {
  recording: SessionRecording;
  videos: SessionVideo[];
  steps: SessionStep[];
  errors: SessionError[];
  sentryUrl: string;
}

export type SessionSource = "Phone" | "API" | "Worker" | "Web";

export interface SessionIssue {
  id: string;
  title: string;
  /** The code it happened in. */
  where: string;
  source: SessionSource | string;
  count: number;
  people: number;
  firstSeen: string;
  lastSeen: string;
  sentryUrl: string;
}

// ── Listen from anywhere (GET /api/admin/analytics/listen; mirrors ListenAnalyticsDto) ─────────────

export interface ListenSummary {
  people: number;
  proPeople: number;
  takesStarted: number;
  takesSent: number;
  takesUnsent: number;
  transcriptions: number;
  transcriptionsFailed: number;
  transcriptionsPending: number;
  reminders: number;
  stoppedFromReminder: number;
  endedByThemselves: number;
  averageSentSeconds: number;
  captureBlocked: number;
  buttonHidden: number;
  noticeDismissed: number;
  noticeHidden: number;
  buySongTaps: number;
}

/** One way in (`bubble`, `notification`, `tile`) or source (`room`, `phone`). */
export interface ListenBreakdown {
  key: string;
  started: number;
  sent: number;
  people: number;
}

/** How takes ended (`sent` of them sent), or why one could not start. */
export interface ListenCount {
  key: string;
  count: number;
  sent: number;
}

export interface ListenSettings {
  buttonOn: number;
  notificationOn: number;
  tileAdded: number;
  phoneSound: number;
  proLockTaps: number;
  proLockPeople: number;
  upgradedAfterLock: number;
}

export interface ListenDay {
  /** "2026-10-22", a reporting day (WAT). */
  date: string;
  started: number;
  sent: number;
  people: number;
}

export interface ListenAnalytics {
  fromUtc: string;
  toUtc: string;
  summary: ListenSummary;
  byEntry: ListenBreakdown[];
  bySource: ListenBreakdown[];
  /** "Listen for": what the takes that ended were sent as (`melody`, `poly`, `chords`). */
  byKind: ListenBreakdown[];
  endings: ListenCount[];
  refusals: ListenCount[];
  settings: ListenSettings;
  days: ListenDay[];
}

// ── Music (GET /api/admin/analytics/music; mirrors MusicAnalyticsDto) ───────────────────────────────

export interface MusicDay {
  /** "2026-12-09", a reporting day (WAT). */
  date: string;
  songs: number;
  grooves: number;
  failed: number;
}

export interface MusicCount {
  id: string;
  count: number;
}

export interface MusicFailure {
  code: string;
  count: number;
}

export interface MusicAnalytics {
  fromUtc: string;
  toUtc: string;
  days: MusicDay[];
  /** Songs by style preset id ("custom" for typed styles). */
  byPreset: MusicCount[];
  byLanguage: MusicCount[];
  /** Grooves by feel id. */
  byFeel: MusicCount[];
  failures: MusicFailure[];
  songs: number;
  grooves: number;
  generations: number;
  creditsSpent: number;
  trialSongs: number;
  proSongs: number;
  /** 0 to 1; null while no song has finished. */
  meanConfidence: number | null;
}

// ── Notes (GET /api/admin/analytics/assistant; mirrors AssistantAnalyticsDto) ──────────────────────

export interface NotesCount {
  key: string;
  count: number;
}

export interface NotesDay {
  date: string;
  conversations: number;
  answered: number;
  failed: number;
  freeCredits: number;
  proCredits: number;
  boughtCredits: number;
  packs: number;
}

export interface NotesAnalytics {
  fromUtc: string;
  toUtc: string;
  conversations: number;
  turnsAnswered: number;
  turnsFailed: number;
  creditsCharged: number;
  packsBought: number;
  costUsd: number;
  /** Cost over credits charged; null when none were charged. */
  costPerCreditUsd: number | null;
  /** What the cost leaves out (the summaries of long conversations). */
  costNote: string;
  failures: NotesCount[];
  tools: NotesCount[];
  proposals: { offered: number; applied: number; dismissed: number };
  days: NotesDay[];
}

// ── Notes misuse (`/api/admin/assistant`; mirrors AssistantFlagDto and AssistantDeclinedDto) ──────────

/** An account on the Notes page's "Needs a look": names and counts only, never words. */
export interface NotesFlag {
  userId: string;
  name: string;
  email: string;
  /** Requests Claude declined in the last 24 hours (a cleared pause does not take them off this count). */
  declined24h: number;
  declined30d: number;
  lastDeclinedAtUtc: string | null;
  /** Paused now, as the send reads it (never an admin): until `pausedUntilUtc`. */
  paused: boolean;
  pausedUntilUtc: string | null;
  blocked: boolean;
  /** The admin's reason, while blocked. */
  reason: string | null;
}

/**
 * One request Claude declined (`GET …/flags/{userId}/declined`, a fresh unlock, audited): when, the words asked and when its
 * conversation was started. `removed` (and `text` null) when its owner deleted the conversation. Never an answer or a title.
 */
export interface NotesDeclined {
  turnId: string;
  atUtc: string;
  conversationStartedAtUtc: string;
  text: string | null;
  removed: boolean;
}

// ── Live support (`/api/admin/support`) ─────────────────────────────────────────────────────────────────────────────

export interface SupportMessage {
  id: string;
  fromAdmin: boolean;
  adminName: string | null;
  body: string;
  createdAtUtc: string;
  /** Written by the NoteFusion assistant (an answer while no one was in, or a check-in), not a person. */
  automatic?: boolean;
  /** The picture it carries (its size; the bytes from `getSupportPicture`), when it has one; `body` may then be "". */
  picture?: { width: number; height: number } | null;
  /** The other side has read it: for ours, the customer has had the chat open since; for theirs, an admin opened the thread. */
  seen?: boolean;
}

/**
 * C# `AdminAttentionDto`: videos waiting to be posted, feedback to answer, mail and payments since the caller last looked,
 * payments that need a look and webhooks that failed.
 */
export interface AdminAttention {
  socialReady: number;
  feedbackNew: number;
  mailNew: number;
  /** Payments that went through since this admin last opened Payments. Absent from an older API. */
  paymentsNew?: number;
  /** Paid with no Pro, and checkouts stuck: counted until put right. */
  paymentsNeedLook?: number;
  /** Payment webhooks that failed for good. */
  webhooksFailed?: number;
  /** The newest of `paymentsNew` (at most 5), in the admin push's words. */
  payments?: AttentionPayment[];
  /** What is down right now (the transcriber, payments not applied, backups, a worker's failed run); empty while all is well. */
  health?: HealthProblem[];
  /** The people the unread brief listed to follow up (at least 1 while one is unread). Absent from an older API. */
  advisorNew?: number;
  /** The Advisor's newest brief, while this admin has not opened the Advisor since it was written (≤ 2 days old). */
  advisor?: AdvisorDigest | null;
}

/** C# `HealthProblemDto`: one thing down, as the bell says it. */
export interface HealthProblem {
  key: string;
  title: string;
  detail: string;
}

/** C# `AttentionPaymentDto`: one payment as the bell says it ("₦7,500 · Pro Monthly" / "Ada Obi just paid. …"). */
export interface AttentionPayment {
  id: string;
  title: string;
  body: string;
  paidAtUtc: string;
}

/** C# `AdvisorDigestDto`: what the console's entry card says of an unread brief. */
export interface AdvisorDigest {
  briefAtUtc: string;
  headline: string;
  summary: string;
  actions: { title: string; why: string; impact: "high" | "medium" | "low"; area: string }[];
  followUpCount: number;
  followUpNames: string[];
}

export interface SupportRow {
  id: string;
  userId: string | null;
  name: string;
  email: string | null;
  /** "site" (the website), "web" (the web app) or "app" (the phone). */
  source: string;
  lastMessage: string | null;
  lastFromAdmin: boolean;
  lastMessageAtUtc: string;
  unread: boolean;
  closed: boolean;
}

/** POST /api/admin/support/conversations/{id}/draft: Claude's draft reply and what to check first (mirrors SupportDraftDto). */
export interface SupportDraft {
  reply: string;
  notes: string;
}

export interface SupportThread {
  id: string;
  userId: string | null;
  name: string;
  email: string | null;
  source: string;
  path: string | null;
  isPro: boolean;
  country: string | null;
  createdAtUtc: string;
  closed: boolean;
  messages: SupportMessage[];
  /** Their chat is open and in sight now. */
  customerOnline?: boolean;
  /** The last time they had the chat open; null before the first. */
  customerLastSeenAtUtc?: string | null;
}

// ── Hymns recognised (GET /api/admin/analytics/hymns; mirrors RecognisedHymnsDto) ─────────────

export interface RecognisedHymnRow {
  slug: string;
  title: string;
  /** "score": its hymnbook version was offered; "incipit": named and linked only. */
  kind: string;
  url: string;
  times: number;
  accounts: number;
  kept: number;
  lastAtUtc: string;
}

export interface HymnRecognition {
  atUtc: string;
  slug: string;
  title: string;
  kind: string;
  confidence: number;
  userId: string;
  email: string;
  kept: boolean;
}

export interface RecognisedHymns {
  fromUtc: string;
  toUtc: string;
  includesInternal: boolean;
  finished: number;
  recognised: number;
  accounts: number;
  kept: number;
  hymns: RecognisedHymnRow[];
  recent: HymnRecognition[];
}

/** GET /api/admin/engine/feedback: what owners said and corrected, and the engine's tuned settings (EngineTuner.cs). */
export interface EngineSetting {
  name: string;
  label: string;
  value: number;
  previous: number;
  default: number;
  min: number;
  max: number;
  samples: number;
  reason: string | null;
  updatedAtUtc: string | null;
}

export interface EngineFeedback {
  days: number;
  verdicts: { total: number; spotOn: number; close: number; off: number; issues: Record<string, number> };
  corrections: {
    looked: number;
    dohChanged: number;
    dohChangedToOffered: number;
    dohAsked: number;
    meterChanged: number;
    tempoChanged: number;
    notesEdited: number;
    hymnTaken: number;
    /** The same notes, all moved: the owner moved the bar line (Move the bar line). */
    barLineMoved?: number;
  };
  settings: EngineSetting[];
}

/** GET /api/admin/engine/samples: recordings people gave (Help improve NoteFusion) and called off or close; no names. */
export interface EngineSampleSheet {
  key: string;
  timeSignature: string;
  tempo: number;
  notes: { pitch: number; startBeat: number; beats: number }[];
}

export interface EngineSample {
  id: string;
  createdAtUtc: string;
  verdict: number | null;
  issue: string | null;
  contentType: string;
  bytes: number;
  heard: EngineSampleSheet | null;
  kept: EngineSampleSheet | null;
}

// ── Search (GET /api/admin/analytics/seo; mirrors SeoInsightsDto) ─────────────────────────────

export interface SeoTotals {
  clicks: number;
  impressions: number;
  /** Clicks over impressions, 0–1. */
  ctr: number;
  /** The average position shown at (1 = first). */
  position: number;
}

export interface SeoQuery {
  query: string;
  /** The page Google showed most for it, when known. */
  page: string | null;
  clicks: number;
  clicksBefore: number;
  impressions: number;
  position: number;
  /** Null when it was not shown in the 28 days before. */
  positionBefore: number | null;
}

export interface SeoPage {
  page: string;
  clicks: number;
  clicksBefore: number;
  impressions: number;
  position: number;
  positionBefore: number | null;
}

export interface SeoSearch {
  /** Search Console answered; when false, `problem` says why and the lists are empty. */
  connected: boolean;
  problem: string | null;
  from: string;
  to: string;
  beforeFrom: string;
  beforeTo: string;
  now: SeoTotals | null;
  before: SeoTotals | null;
  topQueries: SeoQuery[];
  nearPageOne: SeoQuery[];
  losing: SeoPage[];
  gaining: SeoPage[];
  readAtUtc: string;
}

export interface AiSource {
  assistant: string;
  visits: number;
  visitsBefore: number;
}

export interface AiVisits {
  from: string;
  to: string;
  visits: number;
  visitsBefore: number;
  visitors: number;
  assistants: AiSource[];
  landing: { path: string; visits: number }[];
}

export interface SeoInsights {
  search: SeoSearch;
  ai: AiVisits;
}

/** Analytics › Export for AI (`GET /api/admin/analytics/export`): one section of the document and whether it was read. */
export interface AnalyticsExportSection {
  key: string;
  title: string;
  ok: boolean;
  error?: string | null;
}

/** Every analytics page's aggregates for the window as one Markdown document under the LLM preamble. No personal data. */
export interface AnalyticsExport {
  markdown: string;
  generatedAtUtc: string;
  fromUtc: string;
  toUtc: string;
  days: number;
  bytes: number;
  sections: AnalyticsExportSection[];
}

/** One admin session (`GET /api/admin/security/sessions`): a sign-in to an admin account and the tokens it was given. */
export interface AdminSession {
  id: string;
  device: string;
  /** "web" or "app". */
  client: string | null;
  /** password, passkey, google, email_code. */
  method: string;
  /** The full address it signed in from; null when unreadable or forgotten after 90 days. */
  ipAddress: string | null;
  city: string | null;
  region: string | null;
  country: string | null;
  network: string | null;
  /** Where it is has not been looked up yet (a moment after the sign-in). */
  placePending: boolean;
  startedAtUtc: string;
  lastSeenAtUtc: string;
  /** The session this console is signed in with. */
  current: boolean;
  /** Its address is blocked from the admin routes and admin accounts now. */
  addressBlocked: boolean;
  endedAtUtc: string | null;
  endReason: string | null;
  endedBy: string | null;
  /** The device as exactly as the user agent and the client's hint say it; absent for older sessions. */
  deviceDetail?: string | null;
}

export interface AdminAccountSessions {
  id: string;
  fullName: string;
  email: string;
  profilePictureUrl: string | null;
  status: "Active" | "Suspended" | "Closed" | "Locked";
  isYou: boolean;
  lastSignInAtUtc: string | null;
  lastSignInMethod: string | null;
  lastSeenAtUtc: string | null;
  open: AdminSession[];
  ended: AdminSession[];
}

/** GET /api/admin/security/console-owner: "Only my account can open the console". */
export interface ConsoleOwner {
  on: boolean;
  /** The server's environment turns the rule off (ADMIN_OWNER_ONLY=false), so the owner is kept but not enforced. */
  overridden: boolean;
  ownerId: string | null;
  ownerName: string | null;
  isYou: boolean;
}

export interface AdminSecurity {
  admins: AdminAccountSessions[];
  nowUtc: string;
}

/** GET /api/admin/whatsapp: the WhatsApp page. Numbers and kinds only, never a message's words or a secret. */
export interface WhatsAppAnalytics {
  /** On, with every secret present. */
  ready: boolean;
  /** The switch alone (WhatsApp__Enabled). */
  enabled: boolean;
  readyTemplateSet: boolean;
  reminderTemplateSet: boolean;
  totals: { contacts: number; linked: number; optedOut: number; remindersOn: number; blocked?: number };
  /** The bot's console switches (PUT /api/admin/whatsapp/controls); absent from an older API. */
  controls?: WhatsAppSwitches | null;
  /** The last 14 UTC days, oldest first. */
  days: { date: string; in: number; out: number }[];
  jobs: { started: number; replied: number; failed: number; skipped: number; waiting: number };
  templatesSent: number;
  partTracksSent: number;
  hymnLookups: number;
  remindersSent: number;
  topFailures: { code: string; count: number }[];
  recent: WhatsAppConversation[];
  /** The chat's replies of the 14 days by who wrote them; capsReached = "that's all for today" lines sent. Never their words. */
  chat: { replies: number; byClaude: number; byGemini: number; byRules: number; capsReached: number };
  /**
   * What WhatsApp's limits held back in the 14 days: a recording while the last was still being written, an unlinked
   * number's try past the day's previews, part tracks past the number's or account's day, links refused (too many
   * numbers on an account, a number moving between accounts), messages past the hourly cap. Counts only.
   */
  limits?: { stillWriting: number; previewsBusy: number; partTracks: number; linksRefused: number; hourlyCap: number };
  /**
   * Sheets played back as voice notes in the 14 days: sent, "hear it played with Pro" lines to locked sheets, too long
   * for a voice note, renders that failed, asks past the day's playbacks. Counts only.
   */
  playbacks?: { sent: number; locked: number; tooLong: number; failed: number; dayUsed: number };
}

export interface WhatsAppConversation {
  contactId: string;
  name: string | null;
  /** "+234 •••• 1234", or null when Meta gave no number. */
  number: string | null;
  linked: boolean;
  optedOut: boolean;
  lastKind: string | null;
  lastDirection: "in" | "out" | null;
  lastAtUtc: string | null;
}

/** The WhatsApp bot's console switches; with nothing saved, all on. */
export interface WhatsAppSwitches {
  /** Answer people at all (STOP and START are always kept). */
  answerMessages: boolean;
  /** Claude or Gemini write chat replies; off, only the fixed replies. */
  chatReplies: boolean;
  /** Practice reminders on WhatsApp. */
  reminders: boolean;
  updatedAtUtc: string | null;
  updatedByEmail: string | null;
}

/** GET /api/admin/whatsapp/contacts: a contact, its number masked. */
export interface WhatsAppContactRow {
  id: string;
  name: string | null;
  number: string | null;
  userId: string | null;
  accountName: string | null;
  accountEmail: string | null;
  optedOut: boolean;
  blocked: boolean;
  blockedReason: string | null;
  blockedAtUtc: string | null;
  /** Within 24 hours of their last message: a message may be written to them now. */
  inWindow: boolean;
  wantsReminders: boolean;
  messages: number;
  lastInboundAtUtc: string | null;
  createdAtUtc: string;
}

export type WhatsAppContactFilter = "all" | "window" | "linked" | "blocked" | "stopped";

export interface WhatsAppThreadMessage {
  id: string;
  direction: "in" | "out";
  kind: string;
  /** Their words or caption, or an admin's message; null for the bot's own replies, whose words are never kept. */
  text: string | null;
  mimeType: string | null;
  fileName: string | null;
  isVoice: boolean;
  status: string;
  error: string | null;
  hasJob: boolean;
  atUtc: string;
}

/** GET /api/admin/whatsapp/contacts/{id}/messages (fresh unlock, audited). */
export interface WhatsAppThread {
  contact: WhatsAppContactRow;
  messages: WhatsAppThreadMessage[];
  truncated: boolean;
}

/** GET /api/admin/activity/insights. */
export interface ActivityInsights {
  fromUtc: string;
  toUtc: string;
  actions: number;
  people: number;
  phoneActions: number;
  webActions: number;
  previousActions: number;
  previousPeople: number;
  /** One per West Africa day of the window. */
  daily: { date: string; actions: number; people: number }[];
  /** 24 counts, hour 0 to 23 West Africa Time. */
  byHour: number[];
  topActions: { name: string; title: string; count: number; people: number; where: "phone" | "web" | "both" }[];
  screens: CategoryCount[];
  topPeople: {
    userId: string;
    name: string | null;
    email: string | null;
    country: string | null;
    actions: number;
    activeDays: number;
    lastAtUtc: string;
    topAction: string | null;
  }[];
  truncated: boolean;
}

/** The feed's filters (GET /api/admin/activity/feed). */
export interface ActivityFeedFilters {
  search?: string;
  userId?: string;
  /** yyyy-MM-dd, West Africa Time. */
  from?: string;
  to?: string;
  client?: "phone" | "web";
}

/** `GET /api/admin/users/{id}/same-device`: another account flagged on this account's phone or browser. */
export interface AdminSameDeviceAccount {
  userId: string;
  fullName: string;
  email: string;
  joinedAtUtc: string;
  sameName: boolean;
  /** That account was made after this one. */
  newer: boolean;
  detectedAtUtc: string;
  status: "active" | "suspended" | "closed";
}

/** `GET /api/admin/users/{id}/auto-suspensions`: why the server suspended this account by itself (`AutoSuspend`). */
export interface AdminAutoSuspension {
  reason: "same-device" | "same-inbox" | "jobs-account" | "jobs-device" | string;
  evidence: string;
  /** The account it was matched with (the older one on the device or inbox, or the device's first). */
  otherUserId: string | null;
  otherName: string | null;
  suspendedAtUtc: string;
}

/** One reason an invited account does not count (yet) towards its referrer (`ReferralChecks`). */
export interface AdminReferralReason {
  code: string;
  words: string;
}

export interface AdminInvitedAccount {
  id: string;
  fullName: string;
  email: string;
  joinedAtUtc: string;
  countedAtUtc: string | null;
  countsFromUtc: string;
  reasons: AdminReferralReason[];
}

/** `GET /api/admin/users/{id}/referrals`: the account's code, its freeze, who invited it and whom it invited. */
export interface AdminReferrals {
  code: string | null;
  frozenAtUtc: string | null;
  frozenReason: string | null;
  invitedById: string | null;
  invitedByName: string | null;
  invitedCount: number;
  countedCount: number;
  waitingCount: number;
  weeksPaid: number;
  peoplePerWeek: number;
  invited: AdminInvitedAccount[];
}

/* ------------------------------------------------------------------ Status page */

/** A service's state: `off` is not set up here, `unknown` could not be looked at this time. */
export type ServiceState = "healthy" | "degraded" | "down" | "off" | "unknown";

export interface ServiceStatusRow {
  key: string;
  name: string;
  status: ServiceState;
  detail: string;
  latencyMs: number | null;
  /** When the open incident began, while one is open. */
  badSinceUtc: string | null;
  /** The share of the last 7 days it was not down; null for a service that is off. */
  uptime7Days: number | null;
}

export interface ServiceStatusGroup {
  name: string;
  status: ServiceState;
  services: ServiceStatusRow[];
}

export interface ServiceIncident {
  id: string;
  serviceName: string;
  status: "down" | "degraded";
  startedAtUtc: string;
  endedAtUtc: string | null;
  detail: string;
  lastDetail: string;
}

export interface ServiceStatus {
  status: ServiceState;
  enabled: boolean;
  intervalSeconds: number;
  checkedAtUtc: string | null;
  /** How many admins the alert emails go to. */
  adminsAlerted: number;
  groups: ServiceStatusGroup[];
  incidents: ServiceIncident[];
}

export interface StatusTestAlert {
  sentTo: string;
  phones: number;
}
