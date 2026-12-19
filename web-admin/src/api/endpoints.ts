import { query, request, requestBlob } from "@/api/client";
import type {
  TokenPairResponse,
  AdminAutoSuspension,
  AdminSameDeviceAccount,
  AdminReferrals,
  AdminSecurity,
  ConsoleOwner,
  ClosedAccount,
  EngineFeedback,
  EngineSample,
  AdminAttention,
  AdminLedgerRow,
  ConsoleTrust,
  SupportDraft,
  SupportMessage,
  SupportRow,
  SupportThread,
  AdminPhoneCode,
  TrustedBrowser,
  Insights,
  LiveActivity,
  AdminPaymentDetail,
  AdminPaymentRow,
  AdminReconcileResult,
  AdminTranscriptionRow,
  AdminUserDetail,
  AdminUserRow,
  AdminWaitlistRow,
  AdminWebhookActionResult,
  AdminWebhookEventDetail,
  AdminWebhookEventRow,
  KeyCorrections,
  AnalyticsOverview,
  CheckoutFunnel,
  Engagement,
  FeatureFlag,
  FeatureFlagChange,
  FeedbackKind,
  FeedbackRow,
  FeedbackSummary,
  FeedItem,
  FeedKind,
  Growth,
  PracticeAnalytics,
  PracticeReminderOverview,
  Journey,
  JourneySubject,
  AuditAction,
  AuditLogRow,
  ClearStalePaymentsResult,
  GiftDuration,
  InboxAttachment,
  InboxEmailDetail,
  InboxPage,
  SentEmailDetail,
  SentPage,
  LedgerDirection,
  LedgerReason,
  ConsoleSession,
  LoginResponse,
  MyProfile,
  PagedResult,
  Passkey,
  PaymentOpsSummary,
  PaymentProviderName,
  PaymentStatus,
  RoleName,
  SystemAnnouncement,
  SessionIssue,
  SessionRecordingDetail,
  SessionRecordingsPage,
  SessionSource,
  ServiceStatus,
  StatusTestAlert,
  SystemHealth,
  TranscriptionLogFilters,
  TranscriptionLogPage,
  WebhookStatus,
  ListenAnalytics,
  WhatsAppAnalytics,
  WhatsAppContactFilter,
  WhatsAppContactRow,
  WhatsAppSwitches,
  WhatsAppThread,
  WhatsAppThreadMessage,
  ActivityFeedFilters,
  ActivityInsights,
  MusicAnalytics,
  NotesAnalytics,
  NotesDeclined,
  NotesFlag,
  RecognisedHymns,
  SeoInsights,
  AnalyticsExport,
  UnpaidCheckouts,
} from "@/api/types";
import type { WebAuthnJson } from "@/lib/webauthn";

export const login = (email: string, password: string) =>
  request<LoginResponse>("/api/auth/login", {
    method: "POST",
    body: { email, password },
    anonymous: true,
  });

/** Best-effort revoke. A failure here still clears the local session. */
export const logout = (refreshToken: string) =>
  request<void>("/api/auth/logout", {
    method: "POST",
    body: { refreshToken },
    anonymous: true,
  });

/*
 * Passkeys (WebAuthn). Options and credentials travel as WebAuthn JSON; src/lib/webauthn.ts converts
 * them to and from what `navigator.credentials` speaks.
 */

/** Assertion options for a passkey sign-in. Anonymous: the browser offers whichever passkey it holds. */
export const getPasskeyLoginOptions = (signal?: AbortSignal) =>
  request<WebAuthnJson>("/api/auth/passkeys/login/options", {
    method: "POST",
    anonymous: true,
    ...(signal ? { signal } : {}),
  });

/** Signs in with a passkey: the same token pair as `login`, for admin accounts only. */
export const passkeyLogin = (credential: WebAuthnJson) =>
  request<LoginResponse>("/api/auth/passkeys/login", {
    method: "POST",
    body: { credential },
    anonymous: true,
  });

export const getPasskeys = (signal?: AbortSignal) =>
  request<Passkey[]>("/api/auth/passkeys", signal ? { signal } : {});

export const getPasskeyRegistrationOptions = () =>
  request<WebAuthnJson>("/api/auth/passkeys/register/options", { method: "POST" });

export const registerPasskey = (credential: WebAuthnJson, name: string) =>
  request<Passkey>("/api/auth/passkeys/register", { method: "POST", body: { credential, name } });

export const renamePasskey = (id: string, name: string) =>
  request<Passkey>(`/api/auth/passkeys/${encodeURIComponent(id)}`, {
    method: "PATCH",
    body: { name },
  });

export const deletePasskey = (id: string) =>
  request<void>(`/api/auth/passkeys/${encodeURIComponent(id)}`, { method: "DELETE" });

/*
 * The console lock (src/lib/adminLock.ts). Each unlock answers with a new pass, which also counts as
 * the fresh confirmation the destructive actions want for the next minute.
 */

/** Assertion options for unlocking with one of the admin's own passkeys. */
export const getConsoleUnlockOptions = () =>
  request<WebAuthnJson>("/api/admin/console-lock/passkey/options", { method: "POST" });

export const unlockConsoleWithPasskey = (credential: WebAuthnJson) =>
  request<ConsoleSession>("/api/admin/console-lock/passkey", { method: "POST", body: { credential } });

export const unlockConsoleWithPassword = (password: string) =>
  request<ConsoleSession>("/api/admin/console-lock/password", { method: "POST", body: { password } });

/** Remembers this browser: a token the console keeps to reopen itself without a passkey (wants a pass from the last minute). */
export const rememberConsoleBrowser = () =>
  request<ConsoleTrust>("/api/admin/console-lock/trust", { method: "POST" });

/** A remembered browser's token traded for a pass (never a fresh confirmation). */
export const openConsoleFromTrust = (token: string) =>
  request<ConsoleSession>("/api/admin/console-lock/trusted", { method: "POST", body: { token } });

/** Forgets this browser (signing out). */
export const forgetConsoleBrowser = (token: string) =>
  request<void>("/api/admin/console-lock/trust/forget", { method: "POST", body: { token } });

/** The admin's remembered browsers; `token` marks this one. */
export const getConsoleBrowsers = (token: string | null) =>
  request<TrustedBrowser[]>("/api/admin/console-lock/browsers", { method: "POST", body: { token } });

export const forgetConsoleBrowserById = (id: string) =>
  request<void>(`/api/admin/console-lock/browsers/${encodeURIComponent(id)}`, { method: "DELETE" });

/**
 * The codes this admin's phones are waiting for. With a passkey the code is never emailed: it is read here, and the
 * API asks for a fresh unlock first (the client's confirm prompt), so a phone joins only with the passkey.
 */
export const getAdminPhoneCodes = () => request<AdminPhoneCode[]>("/api/admin/phones/codes", { method: "POST" });

/** Ends a pass the console has let go of (5 minutes away, signing out). */
export const lockConsoleSession = (pass: string) =>
  request<void>("/api/admin/console-lock/lock", { method: "POST", adminPass: pass });

/**
 * The signed-in operator's own account. Not admin-gated — it is the same endpoint the app calls —
 * and the console wants it only for the avatar the shell shows, which the login payload cannot
 * carry without changing a contract the mobile client shares.
 */
export const getMyProfile = (signal?: AbortSignal) =>
  request<MyProfile>("/api/me", signal ? { signal } : {});

/** `from` and `to` are inclusive reporting-local dates, "YYYY-MM-DD". */
export interface InsightsFilter {
  from?: string | undefined;
  to?: string | undefined;
  country?: string | undefined;
  platform?: string | undefined;
  plan?: string | undefined;
}
export const getInsights = (f: InsightsFilter, signal?: AbortSignal) =>
  request<Insights>(`/api/admin/analytics/insights${query({ ...f })}`, signal ? { signal } : {});

export const getLiveActivity = (signal?: AbortSignal) =>
  request<LiveActivity>("/api/admin/analytics/live", signal ? { signal } : {});

export const getOverview = (from?: string, to?: string, signal?: AbortSignal) =>
  request<AnalyticsOverview>(
    `/api/admin/analytics/overview${query({ from, to })}`,
    signal ? { signal } : {},
  );

/** `isActive` omitted returns both; true is "can sign in", false is "suspended". `isOnline` filters active within 5m. */
export const getUsers = (
  page: number,
  pageSize: number,
  search?: string,
  isActive?: boolean,
  isOnline?: boolean,
  signal?: AbortSignal,
  /** "online" | "today" | "week" | "month" | "inactive". */
  lastSeen?: string,
  /** "lastSeen" lists the most recently seen first. */
  sort?: string,
  /** The list is customers only; true adds admins and team/test accounts. */
  includeInternal?: boolean,
) =>
  request<PagedResult<AdminUserRow>>(
    `/api/admin/analytics/users${query({ page, pageSize, search, isActive, isOnline, lastSeen, sort, includeInternal })}`,
    signal ? { signal } : {},
  );

export const getAdminTranscriptions = (
  page: number,
  pageSize: number,
  status?: string,
  search?: string,
  signal?: AbortSignal,
) =>
  request<PagedResult<AdminTranscriptionRow>>(
    `/api/admin/transcriptions${query({ page, pageSize, status, search })}`,
    signal ? { signal } : {},
  );

/** Saved sheets' dohs against the engine's: the doh correction rate behind the transcription quality. */
export const getEngineFeedback = (days = 30, signal?: AbortSignal) =>
  request<EngineFeedback>(`/api/admin/engine/feedback${query({ days })}`, signal ? { signal } : {});

export const getEngineSamples = (signal?: AbortSignal) =>
  request<EngineSample[]>("/api/admin/engine/samples", signal ? { signal } : {});

export const getEngineSampleAudio = (id: string, signal?: AbortSignal) =>
  requestBlob(`/api/admin/engine/samples/${encodeURIComponent(id)}/audio`, signal ? { signal } : {});

export const getKeyCorrections = (days = 30, signal?: AbortSignal) =>
  request<KeyCorrections>(`/api/admin/key-corrections${query({ days })}`, signal ? { signal } : {});

export const getWaitlist = (
  page: number,
  pageSize: number,
  search?: string,
  signal?: AbortSignal,
) =>
  request<PagedResult<AdminWaitlistRow>>(
    `/api/admin/waitlist${query({ page, pageSize, search })}`,
    signal ? { signal } : {},
  );

export const getUserAccount = (id: string, signal?: AbortSignal) =>
  request<AdminUserDetail>(`/api/admin/users/${id}`, signal ? { signal } : {});

/** The other accounts flagged on this account's phone or browser. */
export const getSameDeviceAccounts = (id: string, signal?: AbortSignal) =>
  request<AdminSameDeviceAccount[]>(`/api/admin/users/${id}/same-device`, signal ? { signal } : {});

/** Why the server suspended this account by itself, newest first; empty when it never did. */
export const getAutoSuspensions = (id: string, signal?: AbortSignal) =>
  request<AdminAutoSuspension[]>(`/api/admin/users/${id}/auto-suspensions`, signal ? { signal } : {});

export const getAuditLog = (
  page: number,
  pageSize: number,
  filters: { action?: AuditAction; targetUserId?: string; search?: string } = {},
  signal?: AbortSignal,
) =>
  request<PagedResult<AuditLogRow>>(
    `/api/admin/audit-log${query({ page, pageSize, ...filters })}`,
    signal ? { signal } : {},
  );

export const getHealth = (signal?: AbortSignal) =>
  request<SystemHealth>("/api/admin/health", signal ? { signal } : {});

/** The Status page: every service's last look (a new one when `fresh`), with the week's incidents. */
export const getServiceStatus = (fresh: boolean, signal?: AbortSignal) =>
  request<ServiceStatus>(`/api/admin/status${fresh ? "?fresh=true" : ""}`, signal ? { signal } : {});

/** The status email and pushes, to the asking admin alone. */
export const sendStatusTestAlert = () =>
  request<StatusTestAlert>("/api/admin/status/test", { method: "POST" });

/*
 * Payments and reconciliation. The reads are global — every account's attempts in one table — which
 * is what makes them answer "whose money is stuck" without knowing whose to look at first.
 */

/**
 * The counts, the balance, and the two windows the workers run on. Read this before the table: the
 * stuck count is what makes a filtered list worth opening, and `graceWindowMinutes` is what makes
 * the word "stuck" mean anything.
 */
export const getPaymentsSummary = (signal?: AbortSignal) =>
  request<PaymentOpsSummary>("/api/admin/payments/summary", signal ? { signal } : {});

/**
 * `stuckOnly` narrows to exactly what the sweep would pick up. `search` matches our reference, the
 * provider's, or the account's email — the three things a support ticket actually quotes.
 */
export const getPayments = (
  page: number,
  pageSize: number,
  filters: {
    status?: PaymentStatus;
    provider?: PaymentProviderName;
    stuckOnly?: boolean;
    /** Paid with no Pro (Verified) and stuck checkouts: the work list. */
    needsLook?: boolean;
    fromUtc?: string;
    toUtc?: string;
    search?: string;
  } = {},
  signal?: AbortSignal,
) =>
  request<PagedResult<AdminPaymentRow>>(
    `/api/admin/payments${query({ page, pageSize, ...filters })}`,
    signal ? { signal } : {},
  );

/** Adds the raw gateway payloads and everything the payment caused. Admin-only, like the rest. */
export const getPayment = (id: string, signal?: AbortSignal) =>
  request<AdminPaymentDetail>(`/api/admin/payments/${id}`, signal ? { signal } : {});

/**
 * Asks the provider what happened and applies the answer, ahead of the sweep.
 *
 * The one mutation here that returns a body rather than 204: the underlying command is idempotent
 * and reports "already settled" as plain success, so the answer is the only way to tell the console
 * which kind of success it got. Safe to repeat.
 */
/** Closes a checkout still waiting as incomplete (asks the provider first; a payment that did go through is credited). */
export const markPaymentIncomplete = (id: string, note?: string) =>
  request<AdminReconcileResult>(`/api/admin/payments/${id}/mark-incomplete`, {
    method: "POST",
    body: { note },
  });

export const reconcilePayment = (id: string, note?: string) =>
  request<AdminReconcileResult>(`/api/admin/payments/${id}/reconcile`, {
    method: "POST",
    body: { note },
  });

/**
 * The webhook inbox. `search` covers the provider event id, the event type and the payment
 * reference — deliberately not the payload, so a page of results is never a full-text scan of every
 * request body the gateways have ever sent.
 */
export const getWebhooks = (
  page: number,
  pageSize: number,
  filters: { status?: WebhookStatus; provider?: PaymentProviderName; search?: string } = {},
  signal?: AbortSignal,
) =>
  request<PagedResult<AdminWebhookEventRow>>(
    `/api/admin/webhooks${query({ page, pageSize, ...filters })}`,
    signal ? { signal } : {},
  );

/**
 * One stored callback, with the body the provider sent. There is no replay beside it: reconciling
 * the payment recovers the subscription whether or not the callback ever drains, so the payload is
 * here to explain why it did not, not to be re-run.
 */
export const getWebhook = (id: string, signal?: AbortSignal) =>
  request<AdminWebhookEventDetail>(`/api/admin/webhooks/${id}`, signal ? { signal } : {});

/** Back in the queue and tried at once; behind a fresh unlock. */
export const retryWebhook = (id: string) =>
  request<AdminWebhookActionResult>(`/api/admin/webhooks/${id}/retry`, { method: "POST" });

/** Put away as needing nothing, with the reason for the audit log; behind a fresh unlock. */
export const dismissWebhook = (id: string, note?: string) =>
  request<AdminWebhookActionResult>(`/api/admin/webhooks/${id}/dismiss`, { method: "POST", body: { note } });

/** Money in and money out across every account. Append-only: nothing on this page can change it. */
export const getLedger = (
  page: number,
  pageSize: number,
  filters: {
    direction?: LedgerDirection;
    reason?: LedgerReason;
    fromUtc?: string;
    toUtc?: string;
    search?: string;
  } = {},
  signal?: AbortSignal,
) =>
  request<PagedResult<AdminLedgerRow>>(
    `/api/admin/ledger${query({ page, pageSize, ...filters })}`,
    signal ? { signal } : {},
  );

/*
 * Account mutations. Every one is a POST that returns 204, so they resolve to undefined — `request`
 * already handles that. The target account is always in the route and never in the body, which
 * is what stops a body typo from acting on a different user than the page is showing.
 *
 * `note` is the operator's reason. It is optional on the wire, but the console asks for one on
 * anything destructive: the audit row is the only record of *why*, and the summary the handler
 * writes can only say what happened.
 */

const act = (id: string, action: string, body: Record<string, unknown>) =>
  request<void>(`/api/admin/users/${id}/${action}`, { method: "POST", body });

export const giftPro = (id: string, duration: GiftDuration, note?: string) =>
  act(id, "gift-pro", { duration, note });

/** Refused on a subscription somebody paid for — use `endSubscription` for that, deliberately. */
export const revokePro = (id: string, note?: string) => act(id, "revoke-pro", { note });

/** `newEndUtc` is an ISO instant; the server pins it to UTC and refuses a backwards move. */
export const extendSubscription = (id: string, newEndUtc: string, note?: string) =>
  act(id, "subscription/extend", { newEndUtc, note });

/** Cuts access now, paid or gifted, and refunds nothing. */
export const endSubscription = (id: string, note?: string) =>
  act(id, "subscription/end", { note });

/**
 * Blocks sign-in and refresh, and revokes every refresh token. An access token already issued
 * still works until it expires — the UI states that window rather than implying a cut-off.
 */
export const suspendUser = (id: string, note?: string) => act(id, "suspend", { note });

export const reactivateUser = (id: string, note?: string) => act(id, "reactivate", { note });

/** Opens an account its owner closed, within its 30 days (only an admin can). */
export const restoreAccount = (id: string, note?: string) => act(id, "restore", { note });

/** Places a legal hold (a reason is required) or lifts it: a held account is never erased. */
export const setLegalHold = (id: string, hold: boolean, reason?: string) => act(id, "legal-hold", { hold, reason });

/** The account's invites and the checks each invited account is waiting on. */
export const getUserReferrals = (id: string, signal?: AbortSignal) =>
  request<AdminReferrals>(`/api/admin/users/${id}/referrals`, signal ? { signal } : {});

/** Freeze (a reason is required) or unfreeze the account's invite code: frozen, none of its invites counts. */
export const setReferralFreeze = (id: string, freeze: boolean, reason?: string) =>
  act(id, "referrals/freeze", { freeze, reason });

/** Accounts their owners closed and accounts under a legal hold, newest first. */
export const getClosedAccounts = (signal?: AbortSignal) =>
  request<ClosedAccount[]>("/api/admin/accounts/closed", signal ? { signal } : {});

/** A team or test account is left out of every analytics figure and list (admins always are). */
export const setInternalAccount = (id: string, isInternal: boolean, note?: string) =>
  act(id, "internal", { isInternal, note });

/** Takes effect on the target's next access token, not immediately. */
export const setUserRole = (id: string, role: RoleName, note?: string) =>
  act(id, "role", { role, note });

export const sendPasswordReset = (id: string, note?: string) =>
  act(id, "send-password-reset", { note });

export interface SendUserEmailPayload {
  subject: string;
  heading?: string | undefined;
  bodyHtml: string;
  ctaText?: string | undefined;
  ctaUrl?: string | undefined;
  note?: string | undefined;
}

/** Sends a branded custom email to the target user, rendered with NoteFusion's template. */
export const sendUserEmail = (id: string, payload: SendUserEmailPayload) =>
  act(id, "email", payload as unknown as Record<string, unknown>);

// ── Inbox (received emails via Resend inbound route) ────────────────────────────────────────────

export const getInbox = (page: number, pageSize: number, signal?: AbortSignal) =>
  request<InboxPage>(`/api/admin/inbox${query({ page, pageSize })}`, signal ? { signal } : {});

export const getInboxEmail = (id: string, signal?: AbortSignal) =>
  request<InboxEmailDetail>(`/api/admin/inbox/${id}`, signal ? { signal } : {});

export const getInboxAttachments = (id: string, signal?: AbortSignal) =>
  request<InboxAttachment[]>(`/api/admin/inbox/${id}/attachments`, signal ? { signal } : {});

export const getSentMail = (page: number, pageSize: number, signal?: AbortSignal) =>
  request<SentPage>(`/api/admin/inbox/sent${query({ page, pageSize })}`, signal ? { signal } : {});

export const getSentEmail = (id: string, signal?: AbortSignal) =>
  request<SentEmailDetail>(`/api/admin/inbox/sent/${id}`, signal ? { signal } : {});

/** C# `ComposeEmailInfoDto`: the Write form's sending domain and a suggested From. */
export interface ComposeEmailInfo {
  domain: string;
  fromLocal: string;
  fromName: string;
}

/** C# `ComposeEmailResultDto`: the From it went from, how many copies went, and any address refused. */
export interface ComposeEmailResult {
  from: string;
  sent: number;
  failed: string[];
  /** A template only: accounts that turned email from us off, not written to. */
  skipped?: string[] | null;
}

export const getComposeEmailInfo = (signal?: AbortSignal) =>
  request<ComposeEmailInfo>("/api/admin/inbox/compose", signal ? { signal } : {});

/** A plain letter to anyone from a name at the sending domain (asks for a fresh unlock). */
export const composeEmail = (letter: {
  fromLocal: string;
  fromName: string;
  to: string[];
  subject: string;
  body: string;
  /** With a template from the email library: its key, the picture chosen (null for none) and the heading. */
  templateKey?: string;
  imageKey?: string | null;
  heading?: string;
}) =>
  request<ComposeEmailResult>("/api/admin/inbox/compose", { method: "POST", body: letter });

export const replyToEmail = (id: string, subject: string, bodyHtml: string) =>
  request<void>(`/api/admin/inbox/${id}/reply`, {
    method: "POST",
    body: { subject, bodyHtml },
  });

export const clearStalePayments = () =>
  request<ClearStalePaymentsResult>("/api/admin/payments/clear-stale", {
    method: "POST",
  });

export const resetTrialQuota = (id: string, note?: string) =>
  request<number>(`/api/admin/users/${id}/reset-trial`, {
    method: "POST",
    body: { note },
  });

export const getTranscriptions = (
  page: number,
  pageSize: number,
  filters: { status?: string; search?: string } = {},
  signal?: AbortSignal,
) =>
  request<PagedResult<AdminTranscriptionRow>>(
    `/api/admin/transcriptions${query({ page, pageSize, ...filters })}`,
    signal ? { signal } : {},
  );

export const getAnnouncement = (signal?: AbortSignal) =>
  request<SystemAnnouncement | null>("/api/admin/announcement", signal ? { signal } : {});

export const setAnnouncement = (payload: {
  message: string;
  severity?: "info" | "warning" | "critical";
  expiresAtUtc?: string | null;
}) =>
  request<SystemAnnouncement>("/api/admin/announcement", {
    method: "POST",
    body: payload,
  });

export const clearAnnouncement = () =>
  request<void>("/api/admin/announcement", {
    method: "DELETE",
  });

/* ── Feature flags ────────────────────────────────────────────────────────── */

/** Every switch that changes what everyone sees (the Christmas season), as it stands. */
export const getFeatureFlags = (signal?: AbortSignal) =>
  request<FeatureFlag[]>("/api/admin/features", signal ? { signal } : {});

/** Changes part of one flag; answers with the flag as it now stands. Written to the audit log. */
export const setFeatureFlag = (key: string, change: FeatureFlagChange) =>
  request<FeatureFlag>(`/api/admin/features/${encodeURIComponent(key)}`, {
    method: "PUT",
    body: change,
  });

/* ── Activity ─────────────────────────────────────────────────────────────── */

/** Every transcription asked for, saved or not, newest first. */
export const getTranscriptionLog = (
  page: number,
  pageSize: number,
  filters: TranscriptionLogFilters,
  signal?: AbortSignal,
) =>
  request<TranscriptionLogPage>(
    `/api/admin/activity/transcriptions${query({ page, pageSize, ...filters })}`,
    signal ? { signal } : {},
  );

/** One account's, device's or browser's pages, clicks, actions, transcriptions and payments. */
export const getJourney = (subject: JourneySubject, days: number, signal?: AbortSignal) =>
  request<Journey>(`/api/admin/activity/journey${query({ ...subject, days })}`, signal ? { signal } : {});

/** The full user activity feed behind the overview's "Recent activity" panel. */
export const getActivityFeed = (
  page: number,
  pageSize: number,
  kind?: FeedKind,
  signal?: AbortSignal,
  filters: ActivityFeedFilters = {},
) =>
  request<PagedResult<FeedItem>>(
    `/api/admin/activity/feed${query({ page, pageSize, kind, ...filters })}`,
    signal ? { signal } : {},
  );

/** The Activity page's Insights: what accounts did in the window against the one before. */
export const getActivityInsights = (from?: string, to?: string, client?: "phone" | "web", signal?: AbortSignal) =>
  request<ActivityInsights>(`/api/admin/activity/insights${query({ from, to, client })}`, signal ? { signal } : {});

/** The checkout funnel and its problems over a window. */
export const getCheckoutFunnel = (from?: string, to?: string, signal?: AbortSignal) =>
  request<CheckoutFunnel>(`/api/admin/activity/checkout${query({ from, to })}`, signal ? { signal } : {});

/* ── Engagement and feedback ─────────────────────────────────────────────── */

/* ── Practice and Growth ─────────────────────────────────────────────────── */

/** The Practice page: practisers, retention, streaks, the path, the drill allowance, reminders and badges. */
export const getPracticeAnalytics = (from?: string, to?: string, signal?: AbortSignal) =>
  request<PracticeAnalytics>(`/api/admin/analytics/practice${query({ from, to })}`, signal ? { signal } : {});

/** The reminder sweep's switch and its newest claim rows (what each reminder said, and how its send went). */
export const getPracticeReminderLog = (take = 30, signal?: AbortSignal) =>
  request<PracticeReminderOverview>(`/api/admin/practice-reminders${query({ take })}`, signal ? { signal } : {});

/** The Growth page: renewals, free-to-paid by price set, transcription failures by kind, app versions. */
export const getGrowth = (from?: string, to?: string, signal?: AbortSignal) =>
  request<Growth>(`/api/admin/analytics/growth${query({ from, to })}`, signal ? { signal } : {});

/** The Unpaid checkouts page: every checkout opened and not paid, with the person, what the page saw and their answer. */
export const getUnpaidCheckouts = (from?: string, to?: string, signal?: AbortSignal) =>
  request<UnpaidCheckouts>(`/api/admin/analytics/unpaid-checkouts${query({ from, to })}`, signal ? { signal } : {});

/** The Music page: songs and grooves a day, by style and language, failures, ElevenLabs credits, trial against Pro (aggregates only). */
export const getMusicAnalytics = (from?: string, to?: string, signal?: AbortSignal) =>
  request<MusicAnalytics>(`/api/admin/analytics/music${query({ from, to })}`, signal ? { signal } : {});

/** The Notes page: conversations, turns, credits, token cost and cost per credit over a window (numbers only). */
export const getNotesAnalytics = (from?: string, to?: string, signal?: AbortSignal) =>
  request<NotesAnalytics>(`/api/admin/analytics/assistant${query({ from, to })}`, signal ? { signal } : {});

/** The Notes page's "Needs a look": accounts with a request Claude declined in 30 days or a restriction, the paused first. */
export const getNotesFlags = (signal?: AbortSignal) =>
  request<NotesFlag[]>("/api/admin/assistant/flags", signal ? { signal } : {});

/** The words of only the requests Claude declined from one account (30 days, at most 50). A fresh unlock; audited. */
export const getNotesDeclined = (userId: string) =>
  request<NotesDeclined[]>(`/api/admin/assistant/flags/${encodeURIComponent(userId)}/declined`);

/** Switches Notes off on the account; `reason` 1 to 300 characters. A fresh unlock; audited. */
export const blockNotes = (userId: string, reason: string) =>
  request<void>(`/api/admin/assistant/users/${encodeURIComponent(userId)}/block`, { method: "PUT", body: { reason } });

/** Switches Notes back on for the account. A fresh unlock; audited. */
export const unblockNotes = (userId: string) =>
  request<void>(`/api/admin/assistant/users/${encodeURIComponent(userId)}/block`, { method: "DELETE" });

/** Clears the account's automatic pause: the requests declined until now no longer count. A fresh unlock; audited. */
export const clearNotesPause = (userId: string) =>
  request<void>(`/api/admin/assistant/users/${encodeURIComponent(userId)}/clear-pause`, { method: "POST" });

/** The Listen from anywhere page: takes, ways in, endings, reminders, settings and Pro locks over a window. */
export const getListenAnalytics = (from?: string, to?: string, signal?: AbortSignal) =>
  request<ListenAnalytics>(`/api/admin/analytics/listen${query({ from, to })}`, signal ? { signal } : {});

/** The WhatsApp page: set up or not, contacts, messages a day, what was sent and the latest conversations (masked). */
export const getWhatsAppAnalytics = (signal?: AbortSignal) =>
  request<WhatsAppAnalytics>("/api/admin/whatsapp", signal ? { signal } : {});

export const getWhatsAppContacts = (
  params: { search?: string; filter?: WhatsAppContactFilter; page?: number; pageSize?: number },
  signal?: AbortSignal,
) => request<PagedResult<WhatsAppContactRow>>(`/api/admin/whatsapp/contacts${query(params)}`, signal ? { signal } : {});

/** A conversation with the person's own words: behind a fresh unlock, each look in the audit log. */
export const getWhatsAppThread = (contactId: string, signal?: AbortSignal) =>
  request<WhatsAppThread>(`/api/admin/whatsapp/contacts/${contactId}/messages`, signal ? { signal } : {});

export const sendWhatsAppMessage = (contactId: string, text: string) =>
  request<WhatsAppThreadMessage>(`/api/admin/whatsapp/contacts/${contactId}/messages`, { method: "POST", body: { text } });

export const blockWhatsAppNumber = (contactId: string, reason: string) =>
  request<WhatsAppContactRow>(`/api/admin/whatsapp/contacts/${contactId}/block`, { method: "PUT", body: { reason } });

export const unblockWhatsAppNumber = (contactId: string) =>
  request<WhatsAppContactRow>(`/api/admin/whatsapp/contacts/${contactId}/block`, { method: "DELETE" });

export const setWhatsAppControls = (changes: Partial<Pick<WhatsAppSwitches, "answerMessages" | "chatReplies" | "reminders">>) =>
  request<WhatsAppSwitches>("/api/admin/whatsapp/controls", { method: "PUT", body: changes });

/** The Hymns recognised page: which hymns takes matched, how often, by whom, and how many kept the hymnbook version. */
export const getRecognisedHymns = (from?: string, to?: string, includeInternal?: boolean, signal?: AbortSignal) =>
  request<RecognisedHymns>(
    `/api/admin/analytics/hymns${query({ from, to, internal: includeInternal || undefined })}`,
    signal ? { signal } : {},
  );

/** The Search page: Google Search's last 28 days against the 28 before (kept six hours unless `fresh`), and AI assistants' visits. */
export const getSeoInsights = (fresh?: boolean, signal?: AbortSignal) =>
  request<SeoInsights>(`/api/admin/analytics/seo${query({ fresh: fresh || undefined })}`, signal ? { signal } : {});

/** Export for AI: the analytics of the last `days` days (7, 28 or 90) as one Markdown document, aggregates only (audited). */
export const getAnalyticsExport = (days: 7 | 28 | 90, signal?: AbortSignal) =>
  request<AnalyticsExport>(`/api/admin/analytics/export${query({ days })}`, signal ? { signal } : {});

/** The most active accounts and how engaged users were over a window. */
export const getEngagement =(from?: string, to?: string, top = 20, signal?: AbortSignal) =>
  request<Engagement>(`/api/admin/analytics/engagement${query({ from, to, top })}`, signal ? { signal } : {});

export const getFeedbackSummary = (signal?: AbortSignal) =>
  request<FeedbackSummary>("/api/admin/feedback/summary", signal ? { signal } : {});

export const getFeedbackList = (
  page: number, pageSize: number, kind?: FeedbackKind, userId?: string, signal?: AbortSignal, client?: "web" | "app",
) =>
  request<PagedResult<FeedbackRow>>(`/api/admin/feedback${query({ page, pageSize, kind, userId, client })}`, signal ? { signal } : {});


/* ── Sessions (board k-sessions) ─────────────────────────────────────────── */

/** The phone's Sentry recordings, newest first; `errors` keeps those that hit one; `cursor` is the page after. */
export const getSessionRecordings = (errors: boolean, cursor: string | null, signal?: AbortSignal) =>
  request<SessionRecordingsPage>(
    `/api/admin/sessions/recordings${query({ errors: errors || undefined, cursor })}`,
    signal ? { signal } : {},
  );

/** One recording: its video pieces, what happened, its errors and whose it is. */
export const getSessionRecording = (id: string, signal?: AbortSignal) =>
  request<SessionRecordingDetail>(`/api/admin/sessions/recordings/${encodeURIComponent(id)}`, signal ? { signal } : {});

/** One MP4 piece of a recording, as bytes (a <video> cannot send the console's headers itself). */
export const getSessionVideo = (id: string, project: string, segmentId: number) =>
  requestBlob(
    `/api/admin/sessions/recordings/${encodeURIComponent(id)}/videos/${segmentId}${query({ project })}`,
  );

/** Every project's unresolved errors of the last 7 days, most people first; `source` keeps one of them. */
export const getSessionErrors = (source: SessionSource | null, signal?: AbortSignal) =>
  request<SessionIssue[]>(`/api/admin/sessions/errors${query({ source })}`, signal ? { signal } : {});

/** The recording of an error's latest event, if it was recorded. */
export const getSessionErrorRecording = (issueId: string) =>
  request<{ recordingId: string | null }>(`/api/admin/sessions/errors/${encodeURIComponent(issueId)}/recording`);

// ── Live support ─────────────────────────────────────────────────────────────────────────────────────────────────

export const getSupportInbox = (signal?: AbortSignal) =>
  request<SupportRow[]>("/api/admin/support/conversations", signal ? { signal } : {});

export const getSupportUnread = (signal?: AbortSignal) => request<number>("/api/admin/support/unread", signal ? { signal } : {});

/** C# `AdminAttentionDto`: the nav's unread badges beside Support's. */
export const getAdminAttention = (signal?: AbortSignal) => request<AdminAttention>("/api/admin/attention", signal ? { signal } : {});

/** The caller opened Feedback, Mail or the Advisor: its badge clears. */
export const markAdminSeen = (area: "feedback" | "mail" | "advisor" | "payments") =>
  request<void>(`/api/admin/attention/${area}/seen`, { method: "POST" });

export const getSupportThread = (id: string, signal?: AbortSignal) =>
  request<SupportThread>(`/api/admin/support/conversations/${encodeURIComponent(id)}`, signal ? { signal } : {});

export const replySupport = (id: string, body: string) =>
  request<SupportMessage>(`/api/admin/support/conversations/${encodeURIComponent(id)}/messages`, { method: "POST", body: { body } });

/**
 * An answer carrying a picture (a JPEG, PNG or WebP of at most 5 MB), with optional words. The API reads the bytes for what
 * they are and keeps only a JPEG it makes of them.
 */
export const replySupportWithPicture = (id: string, picture: Blob, body: string) => {
  const form = new FormData();
  form.append("picture", picture, "picture.jpg");
  if (body) form.append("body", body);
  return request<SupportMessage>(`/api/admin/support/conversations/${encodeURIComponent(id)}/pictures`, { method: "POST", body: form });
};

/** The admin is typing an answer: the customer's open chat shows it. Call at most every 3 s while typing. */
export const sendSupportTyping = (id: string) =>
  request<void>(`/api/admin/support/conversations/${encodeURIComponent(id)}/typing`, { method: "POST" });

/** A message's picture: the API's own JPEG. */
export const getSupportPicture = (messageId: string, signal?: AbortSignal) =>
  requestBlob(`/api/admin/support/pictures/${encodeURIComponent(messageId)}`, signal ? { signal } : {});

/** Claude drafts the next reply from the thread and the account; nothing is sent or saved. */
export const draftSupportReply = (id: string) =>
  request<SupportDraft>(`/api/admin/support/conversations/${encodeURIComponent(id)}/draft`, { method: "POST" });

export const setSupportClosed = (id: string, closed: boolean) =>
  request<void>(`/api/admin/support/conversations/${encodeURIComponent(id)}/${closed ? "close" : "reopen"}`, { method: "POST" });

// ── Publishing studio (ArrangeMe) ─────────────────────────────────────────────

export type StudioFormat = "satb" | "easy_piano";
export type StudioStatus = "Draft" | "Reading" | "Read" | "Failed";

export interface StudioProjectSummary {
  id: string;
  title: string;
  artist: string;
  format: StudioFormat;
  status: StudioStatus;
  statusDetail: string | null;
  hasSheet: boolean;
  passesRules: boolean | null;
  updatedAtUtc: string;
}

export interface StudioCheck {
  id: string;
  ok: boolean;
  level: "must" | "should";
  label: string;
  detail: string;
}

export interface StudioSummary {
  key: string;
  timeSignature: string;
  tempo: number;
  pages: number;
  transposedBy: number;
  bytes: number;
  report: Record<string, unknown>;
}

export interface StudioProject {
  id: string;
  title: string;
  artist: string;
  writers: string;
  copyrightNotice: string;
  arranger: string;
  format: StudioFormat;
  lyrics: string;
  sourceUrl: string | null;
  sourceFileName: string | null;
  status: StudioStatus;
  statusDetail: string | null;
  reading: { key: string | null; timeSignature: string | null; tempo: number | null; notes: number; chords: number; seconds: number | null } | null;
  hasSheet: boolean;
  arrangedFormat: StudioFormat | null;
  arrangedAtUtc: string | null;
  checks: StudioCheck[] | null;
  summary: StudioSummary | null;
  description: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  /** How far the engine is through reading the song, 0–99 (0 while it waits its turn); only while it is being read. */
  readingPercent: number | null;
}

export interface StudioProjectFields {
  title: string;
  artist: string;
  writers: string;
  copyrightNotice: string;
  arranger: string;
  format: StudioFormat;
  lyrics: string;
}

export const getStudioProjects = (signal?: AbortSignal) =>
  request<StudioProjectSummary[]>("/api/admin/studio/projects", signal ? { signal } : {});

export const getStudioProject = (id: string, signal?: AbortSignal) =>
  request<StudioProject>(`/api/admin/studio/projects/${encodeURIComponent(id)}`, signal ? { signal } : {});

export const createStudioProject = (fields: StudioProjectFields) =>
  request<StudioProject>("/api/admin/studio/projects", { method: "POST", body: fields });

export const saveStudioProject = (id: string, fields: StudioProjectFields) =>
  request<StudioProject>(`/api/admin/studio/projects/${encodeURIComponent(id)}`, { method: "PUT", body: fields });

export const deleteStudioProject = (id: string) =>
  request<void>(`/api/admin/studio/projects/${encodeURIComponent(id)}`, { method: "DELETE" });

/** Reads the song on the engine's studio lane: a song link, or a recording of it. */
export function readStudioSong(id: string, source: { url: string } | { file: File }) {
  const form = new FormData();
  if ("url" in source) form.append("url", source.url);
  else form.append("audio", source.file, source.file.name);
  return request<StudioProject>(`/api/admin/studio/projects/${encodeURIComponent(id)}/read`, { method: "POST", body: form });
}

export const arrangeStudioSong = (id: string) =>
  request<StudioProject>(`/api/admin/studio/projects/${encodeURIComponent(id)}/arrange`, { method: "POST" });

export const getStudioFile = (id: string, kind: "pdf" | "musicxml", signal?: AbortSignal) =>
  requestBlob(`/api/admin/studio/projects/${encodeURIComponent(id)}/files/${kind}`, signal ? { signal } : {});

// ------------------------------------------------------------------------------------------- Security (admin sessions)

/** Every admin account, its sessions signed in now (this console's marked `current`) and those ended in the last 7 days. */
export const getAdminSessions = (signal?: AbortSignal) =>
  request<AdminSecurity>("/api/admin/security/sessions", signal ? { signal } : {});

/** Ends one session: its tokens are refused from its next request. A fresh unlock. */
export const endAdminSession = (id: string, reason?: string) =>
  request<void>(`/api/admin/security/sessions/${id}/end`, { method: "POST", body: { reason } });

/** Ends one session and blocks its address from the admin routes and admin accounts for 30 days. A fresh unlock. */
export const blockAdminSessionAddress = (id: string, reason?: string) =>
  request<void>(`/api/admin/security/sessions/${id}/block`, { method: "POST", body: { reason } });

/** Signs an admin account out on every device: every session and token ended at once. A fresh unlock. */
export const signOutAdminEverywhere = (userId: string, reason?: string) =>
  request<void>(`/api/admin/security/admins/${userId}/sign-out-everywhere`, { method: "POST", body: { reason } });

/** Locks an admin account down: every session ended, devices retired, the password reset by email. A fresh unlock. */
export const lockDownAdmin = (userId: string, sessionId?: string) =>
  request<void>(`/api/admin/security/admins/${userId}/lockdown`, { method: "POST", body: { sessionId: sessionId ?? null } });

/**
 * The caller's own password, changed behind a fresh unlock (the passkey, for an admin who has one). Every other session
 * ends; the pair that comes back is this console's.
 */
export const changeOwnPassword = (currentPassword: string, newPassword: string) =>
  request<TokenPairResponse>("/api/admin/security/password", { method: "POST", body: { currentPassword, newPassword } });

/** Whether only the caller's account may use the admin routes. */
export const getConsoleOwner = (signal?: AbortSignal) =>
  request<ConsoleOwner>("/api/admin/security/console-owner", signal ? { signal } : {});

/** On makes the caller the one account that may use the admin routes; off lets every admin in again. A fresh unlock. */
export const setConsoleOwner = (on: boolean) =>
  request<void>("/api/admin/security/console-owner", { method: "PUT", body: { on } });
