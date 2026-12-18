"use client";

import { keepPreviousData, useQuery, useQueryClient } from "@tanstack/react-query";
import {
  AlertTriangle,
  ArchiveRestore,
  ArrowLeft,
  Gavel,
  CalendarPlus,
  Gift,
  KeyRound,
  Mail,
  MessageSquare,
  MessageSquareOff,
  Route,
  ShieldCheck,
  Snowflake,
  ShieldOff,
  TimerReset,
  Undo2,
  UserCheck,
  UserX,
  XCircle,
  type LucideIcon,
  Eye,
  EyeOff,
} from "lucide-react";
import Link from "next/link";
import { useState, type ReactNode } from "react";
import { toast } from "sonner";
import { SendEmailDialog } from "@/components/SendEmailDialog";

import {
  blockNotes,
  clearNotesPause,
  endSubscription,
  extendSubscription,
  getJourney,
  getNotesFlags,
  getAutoSuspensions,
  getSameDeviceAccounts,
  getUserReferrals,
  getTranscriptionLog,
  getUserAccount,
  giftPro,
  reactivateUser,
  resetTrialQuota,
  restoreAccount,
  revokePro,
  sendPasswordReset,
  setInternalAccount,
  setLegalHold,
  setReferralFreeze,
  setUserRole,
  suspendUser,
  unblockNotes,
} from "@/api/endpoints";
import type {
  AdminUserDetail,
  GiftDuration,
  SubscriptionStatus,
} from "@/api/types";
import { JourneyTimeline } from "@/components/activity/JourneyTimeline";
import { TranscriptionLogTable } from "@/components/activity/TranscriptionLogTable";
import { Avatar } from "@/components/Avatar";
import { Badge, type BadgeTone } from "@/components/Badge";
import { Card } from "@/components/Card";
import { ConfirmDialog, type ConfirmRequest } from "@/components/ConfirmDialog";
import { blockNotesRequest, clearNotesPauseRequest, unblockNotesRequest } from "@/components/NotesRequests";
import { PageHeader } from "@/components/PageHeader";
import { Pager } from "@/components/Pager";
import { LoadingView, StateView } from "@/components/StateView";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";
import { allowanceOf } from "@/lib/allowance";
import { auditMeta } from "@/lib/audit";
import { useAuth } from "@/lib/auth";
import {
  UNKNOWN,
  addDays,
  formatCount,
  formatInstantDate,
  formatInstantDateTime,
  formatMoney,
  reportingToday,
} from "@/lib/format";
import { PAYMENT_TONES } from "@/lib/payments";
import { getReportingOffset } from "@/lib/reporting";
import { TBODY, TD, TH } from "@/lib/tableClasses";
import { CountryCode } from "@/components/CountryFlag";

/**
 * How long an access token that was already handed out stays valid. It mirrors
 * `AuthSettings.AccessTokenMinutes`, and it is written into the copy for suspension and for demoting
 * an admin because both actions are often read as instant and neither is.
 */
const ACCESS_TOKEN_WINDOW = "up to 60 minutes";

const SUBSCRIPTION_TONES: Record<SubscriptionStatus, BadgeTone> = {
  Active: "success",
  PastDue: "danger",
  Canceled: "warning",
  Expired: "neutral",
};

/**
 * Turns a mutation into the `onConfirm` the dialog wants: perform it, say what happened, and drop
 * the cached account so it is re-read from the server. Re-reading rather than patching state locally
 * is deliberate — the server decided what actually changed, and a gift also moves the subscription,
 * the audit trail and possibly the role in one go.
 */
type Perform = (
  message: string,
  work: (note: string | undefined) => Promise<void>,
) => (note: string | undefined) => Promise<void>;

type Ask = (request: ConfirmRequest) => void;

interface PanelProps {
  user: AdminUserDetail;
  offset: number;
  ask: Ask;
  perform: Perform;
}

/** Shared metrics for the operator buttons: shorter than shadcn's default and a tighter icon gap. */
const ACTION = "h-9 gap-1.5 text-[13px] font-semibold";

const TONES: Record<
  "default" | "danger" | "quiet",
  { variant: "default" | "outline"; className: string }
> = {
  default: { variant: "default", className: "" },
  quiet: { variant: "outline", className: "" },
  // Not shadcn's `destructive`, which is a filled red: two of the three buttons in the subscription
  // row are destructive, and filling both would make the panel shout. An outline in danger colours
  // reads as the same warning at the volume the rest of the console speaks at. The dark overrides
  // are needed because `outline` re-colours its own border and hover above the plain ones.
  danger: {
    variant: "outline",
    className:
      "border-danger/40 text-danger-deep hover:bg-danger/10 hover:text-danger-deep dark:border-danger/40 dark:hover:bg-danger/10",
  },
};

/**
 * An operator action. `blockedBy` both disables the button and states the reason, because a greyed
 * control with no explanation is indistinguishable from a broken one — and the reasons here are
 * things the operator can act on ("extend instead of gifting again").
 */
function ActionButton({
  label,
  icon: Icon,
  tone = "default",
  blockedBy,
  onClick,
}: {
  label: string;
  icon: LucideIcon;
  tone?: "default" | "danger" | "quiet" | undefined;
  blockedBy?: string | undefined;
  onClick: () => void;
}) {
  const skin = TONES[tone];

  return (
    // A disabled button takes no pointer events — right, but it also means no native tooltip. The
    // reason has to hang off a wrapper that still receives the pointer. `BlockedNotes` prints every
    // reason under the row regardless; this is for whoever hovers the greyed control instead.
    <span
      className={blockedBy ? "inline-flex cursor-not-allowed" : "inline-flex"}
      {...(blockedBy ? { title: blockedBy } : {})}
    >
      <Button
        type="button"
        variant={skin.variant}
        onClick={onClick}
        disabled={Boolean(blockedBy)}
        className={`${ACTION} ${skin.className}`}
      >
        <Icon className="size-3.5" aria-hidden="true" />
        {label}
      </Button>
    </span>
  );
}

/** The reasons behind whatever is disabled, spelled out under the row rather than only in a tooltip. */
function BlockedNotes({ reasons }: { reasons: readonly string[] }) {
  if (reasons.length === 0) return null;
  return (
    <ul className="mt-3 space-y-1 text-xs text-faint">
      {reasons.map((reason) => (
        <li key={reason} className="flex gap-1.5">
          <span aria-hidden="true">·</span>
          <span>{reason}</span>
        </li>
      ))}
    </ul>
  );
}

function Field({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div className="min-w-0">
      <dt className="text-[11px] font-medium uppercase tracking-wide text-faint">{label}</dt>
      <dd className="mt-1 break-words text-[13px] text-foreground">{children}</dd>
    </div>
  );
}

/**
 * The distinct reasons among a set of maybe-blocked actions. Deduplicated because three of the four
 * subscription actions are blocked by the same fact when there is no subscription, and repeating one
 * sentence three times reads as three separate problems.
 */
const distinct = (reasons: (string | undefined)[]) => [
  ...new Set(reasons.filter((reason): reason is string => Boolean(reason))),
];

/* ── Identity ─────────────────────────────────────────────────────────────── */

function IdentityCard({ user, offset }: { user: AdminUserDetail; offset: number }) {
  return (
    <Card title="Account">
      <div className="mb-5 flex items-center gap-3.5 border-b border-border-light pb-5">
        <Avatar name={user.fullName} src={user.profilePictureUrl} size={48} />
        <div className="min-w-0">
          <p className="truncate text-heading font-semibold text-foreground">{user.fullName}</p>
          <p className="truncate text-[13px] text-muted-foreground">{user.email}</p>
        </div>
      </div>

      <dl className="grid gap-4 sm:grid-cols-2 lg:grid-cols-3">
        <Field label="Role">
          <Badge>{user.role}</Badge>
        </Field>
        <Field label="Status">
          <span className="flex flex-wrap gap-1">
            {user.closedAtUtc ? (
              <Badge tone="danger">Closed</Badge>
            ) : user.isActive ? (
              <Badge tone="success">Active</Badge>
            ) : (
              <Badge tone="danger">Suspended</Badge>
            )}
            {user.legalHoldAtUtc && <Badge tone="danger">Legal hold</Badge>}
          </span>
        </Field>
        <Field label="Sign-in">
          <span className="flex flex-wrap gap-1">
            {user.hasGoogle && <Badge>Google</Badge>}
            {user.hasPassword && <Badge>Password</Badge>}
            {!user.hasGoogle && !user.hasPassword && <Badge tone="danger">No method</Badge>}
          </span>
        </Field>
        <Field label="Phone">{user.phoneNumber ?? UNKNOWN}</Field>
        <Field label="Country">{user.country ? <CountryCode code={user.country} /> : UNKNOWN}</Field>
        <Field label="Inbox">
          <span
            className="break-all"
            title="The mailbox this address delivers to. Every account on one inbox shares the free transcriptions"
          >
            {user.canonicalEmail ?? UNKNOWN}
          </span>
          {(user.sharedMailboxAccounts ?? 0) > 0 && (
            <span className="ml-1.5 text-xs text-muted-foreground">
              shared with {formatCount(user.sharedMailboxAccounts ?? 0)} other{" "}
              {user.sharedMailboxAccounts === 1 ? "account" : "accounts"}
            </span>
          )}
        </Field>
        <Field label="Joined">{formatInstantDate(user.createdAt, offset)}</Field>
        <Field label="Last sign-in">{formatInstantDateTime(user.lastLoginAt, offset)}</Field>
        <Field label="Lockout">
          {/* A failed-login lockout, not a suspension. They stop a sign-in the same way and are
              lifted differently, so the page never collapses them into one word. */}
          {user.lockoutEndAt ? (
            <span className="text-danger-deep">
              Locked until {formatInstantDateTime(user.lockoutEndAt, offset)}
            </span>
          ) : (
            "None"
          )}
        </Field>
        <Field label="Transcriptions">
          <span title="Every transcription that produced a result, saved or not: finished jobs, free previews claimed at sign-up, and sheets saved before jobs were recorded">
            {formatCount(user.transcriptionCount)}
          </span>
          <span className="ml-1.5 text-xs text-muted-foreground">
            {formatCount(user.savedTranscriptionCount)} saved
            {user.failedTranscriptionCount > 0 && ` · ${formatCount(user.failedTranscriptionCount)} failed`}
          </span>
        </Field>
        <Field label="Charged">
          <span title="Jobs that spent an allowance: a free one, a bought one, a Pro song or the free link preview. Compare this, not Transcriptions, with the quota">
            {formatCount(user.chargedTranscriptionCount ?? 0)}
          </span>
        </Field>
        <Field label="Free used this week">
          {formatCount(user.trialGenerationsUsed)} of {formatCount(user.trialGenerationsTotal)}
          <span className="ml-1.5 text-xs text-muted-foreground">
            {formatCount(user.boughtTranscriptionsUsed ?? 0)} of {formatCount(user.boughtTranscriptionsTotal ?? 0)} extra (bought or earned)
            {" · "}
            {formatCount(user.songPreviewsUsed ?? 0)} link preview
          </span>
        </Field>
      </dl>
    </Card>
  );
}

/* ── Subscription ─────────────────────────────────────────────────────────── */

const NO_SUBSCRIPTION = "This account has no subscription yet — gifting one creates it.";
const ALREADY_ENDED = "This subscription has already ended.";

const DURATION_LABELS: Record<GiftDuration, string> = {
  monthly: "one month",
  yearly: "one year",
  lifetime: "lifetime",
};

function SubscriptionPanel({
  user,
  offset,
  ask,
  perform,
  isSelf,
}: PanelProps & { isSelf: boolean }) {
  const [duration, setDuration] = useState<GiftDuration>("monthly");
  const [newEnd, setNewEnd] = useState("");
  const sub = user.subscription;

  // An extension has to land after the period it is extending. When the period already lapsed,
  // "after today" is the real floor — moving the end to last week would extend nothing.
  const today = reportingToday(offset);
  const currentEnd = sub?.currentPeriodEndUtc?.slice(0, 10) ?? today;
  const minEnd = addDays(currentEnd > today ? currentEnd : today, 1);

  // Separation of duties, and it comes first in each reason below: an operator looking at their own
  // account should be told they are the wrong person to do this, not that the dates do not line up.
  const selfBlock = isSelf
    ? "You cannot change your own subscription. Ask another administrator, so the trail has two names in it."
    : undefined;

  const giftBlocked =
    selfBlock ??
    (sub?.isActive
      ? "Pro is already active. Extend the current period instead of granting a second one."
      : undefined);

  const revokeBlocked =
    selfBlock ??
    (!sub
      ? NO_SUBSCRIPTION
      : !sub.isActive
        ? ALREADY_ENDED
        : !sub.isGift
          ? "This subscription was paid for. Ending paid access is a separate, separately confirmed action."
          : undefined);

  const extendBlocked =
    selfBlock ??
    (!sub
      ? NO_SUBSCRIPTION
      : sub.isLifetime
        ? "Lifetime access has no end date to move."
        : !newEnd
          ? "Pick a new end date first."
          : undefined);

  const endBlocked =
    selfBlock ?? (!sub ? NO_SUBSCRIPTION : !sub.isActive ? ALREADY_ENDED : undefined);

  return (
    <Card
      title="Subscription"
      hint="A gift records a real plan with no payment provider, so it never appears as revenue."
    >
      {sub ? (
        <dl className="grid gap-4 border-b border-border-light pb-5 sm:grid-cols-2 lg:grid-cols-3">
          <Field label="Plan">
            {sub.planName ?? sub.planCode ?? UNKNOWN}
            {sub.planCode && (
              <span className="ml-1.5 font-mono text-[11px] text-faint">{sub.planCode}</span>
            )}
          </Field>
          <Field label="Status">
            <Badge tone={SUBSCRIPTION_TONES[sub.status]}>{sub.status}</Badge>
          </Field>
          <Field label="Access now">
            {sub.isActive ? <Badge tone="success">Pro unlocked</Badge> : <Badge>No access</Badge>}
          </Field>
          <Field label="Source">
            {sub.isGift ? (
              <Badge tone="premium" title="Granted by an operator — no payment was taken">
                Gift
              </Badge>
            ) : (
              `Paid via ${sub.provider ?? UNKNOWN}`
            )}
          </Field>
          <Field label="Period started">
            {formatInstantDate(sub.currentPeriodStartUtc, offset)}
          </Field>
          <Field label="Ends">
            {/* Lifetime is stored as a far-future sentinel the API nulls out. Printing "31 Dec 9999"
                would be technically true and useless. */}
            {sub.isLifetime
              ? "Never — lifetime"
              : formatInstantDateTime(sub.currentPeriodEndUtc, offset)}
          </Field>
          {sub.canceledAtUtc && (
            <Field label="Cancelled">{formatInstantDateTime(sub.canceledAtUtc, offset)}</Field>
          )}
        </dl>
      ) : (
        <p className="border-b border-border-light pb-5 text-[13px] text-muted-foreground">
          No subscription on this account. They are on the free tier, with{" "}
          {formatCount(user.trialGenerationsUsed)} of {formatCount(user.trialGenerationsTotal)} free
          generations used this week (back Friday 18:00 WAT).
        </p>
      )}

      <div className="mt-5 flex flex-wrap items-center gap-2">
        <Select value={duration} onValueChange={(next) => setDuration(next as GiftDuration)}>
          <SelectTrigger aria-label="Gift duration" className="rounded-sm text-[13px]">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            <SelectItem value="monthly">1 month</SelectItem>
            <SelectItem value="yearly">1 year</SelectItem>
            <SelectItem value="lifetime">Lifetime</SelectItem>
          </SelectContent>
        </Select>
        <ActionButton
          label="Gift Pro"
          icon={Gift}
          blockedBy={giftBlocked}
          onClick={() =>
            ask({
              title: "Gift Pro access",
              body: (
                <>
                  <p>
                    Grants{" "}
                    <span className="font-semibold text-foreground">
                      {DURATION_LABELS[duration]}
                    </span>{" "}
                    of Pro to <span className="font-semibold text-foreground">{user.email}</span> at
                    no charge.
                  </p>
                  <p>
                    No payment is recorded, so this never counts as revenue. It is written to the
                    audit trail against your account.
                  </p>
                </>
              ),
              confirmLabel: "Grant Pro",
              noteLabel: "Why (optional)",
              onConfirm: perform("Pro access granted.", (note) => giftPro(user.id, duration, note)),
            })
          }
        />

        <ActionButton
          label="Revoke gift"
          icon={Undo2}
          tone="quiet"
          blockedBy={revokeBlocked}
          onClick={() =>
            ask({
              title: "Revoke the gift",
              body: (
                <>
                  <p>
                    Ends the granted Pro access for{" "}
                    <span className="font-semibold text-foreground">{user.email}</span> immediately.
                    Their saved transcriptions are untouched; only the Pro entitlement stops.
                  </p>
                  <p>Nothing was charged, so nothing is refunded. You can gift again afterwards.</p>
                </>
              ),
              confirmLabel: "Revoke",
              confirmIdentity: true,
              tone: "danger",
              noteLabel: "Why (optional)",
              onConfirm: perform("Gifted Pro revoked.", (note) => revokePro(user.id, note)),
            })
          }
        />
      </div>

      <div className="mt-2 flex flex-wrap items-center gap-2">
        {/* `w-auto` because shadcn's input is full-width, which would push the button onto its own
            row; the 16px text below `md` is shadcn's own, and it is what stops iOS zooming on
            focus. */}
        <Input
          type="date"
          value={newEnd}
          min={minEnd}
          onChange={(event) => setNewEnd(event.target.value)}
          aria-label="New end date"
          className="w-auto rounded-sm md:text-[13px]"
        />
        <ActionButton
          label="Extend"
          icon={CalendarPlus}
          tone="quiet"
          blockedBy={extendBlocked}
          onClick={() =>
            ask({
              title: "Extend the subscription",
              body: (
                <p>
                  Access for <span className="font-semibold text-foreground">{user.email}</span> will
                  run until{" "}
                  <span className="font-semibold text-foreground">
                    {formatInstantDate(`${newEnd}T23:59:59Z`, 0)}, 23:59 UTC
                  </span>
                  . Billing is not touched — this moves the end of the current period and takes no
                  payment.
                </p>
              ),
              confirmLabel: "Extend",
              noteLabel: "Why (optional)",
              onConfirm: perform("Subscription extended.", (note) =>
                extendSubscription(user.id, `${newEnd}T23:59:59Z`, note),
              ),
            })
          }
        />

        <ActionButton
          label="End now"
          icon={XCircle}
          tone="danger"
          blockedBy={endBlocked}
          onClick={() =>
            ask({
              title: "End the subscription now",
              body: (
                <>
                  <p>
                    Cuts Pro access for{" "}
                    <span className="font-semibold text-foreground">{user.email}</span> immediately,
                    whether it was paid for or gifted.
                  </p>
                  <p className="font-semibold text-foreground">
                    No refund is issued. If they paid for the remaining period, refund it in the
                    provider&apos;s dashboard separately.
                  </p>
                </>
              ),
              confirmLabel: "End access",
              confirmIdentity: true,
              tone: "danger",
              typeToConfirm: user.email,
              noteLabel: "Why (optional)",
              onConfirm: perform("Subscription ended.", (note) => endSubscription(user.id, note)),
            })
          }
        />
      </div>

      <BlockedNotes reasons={distinct([giftBlocked, revokeBlocked, extendBlocked, endBlocked])} />
    </Card>
  );
}

/* ── Account lifecycle ────────────────────────────────────────────────────── */

function LifecyclePanel({
  user,
  ask,
  perform,
  isSelf,
  onOpenEmail,
}: Omit<PanelProps, "offset"> & { isSelf: boolean; onOpenEmail: () => void }) {
  const isAdmin = user.role === "Admin";

  // The server refuses both of these on your own account. Blocking them here as well is not
  // redundant: it says why before the click, instead of after a 400.
  const selfBlock = isSelf
    ? "You cannot suspend your own account or change your own role."
    : undefined;

  return (
    <Card
      title="Account actions"
      hint="Every one of these is written to the audit trail against your account."
    >
      <div className="flex flex-wrap items-center gap-2">
        <ActionButton
          label="Send email"
          icon={Mail}
          tone="default"
          onClick={onOpenEmail}
        />

        {user.closedAtUtc ? (
          <ActionButton
            label="Restore account"
            icon={ArchiveRestore}
            onClick={() =>
              ask({
                title: "Restore this closed account",
                body: (
                  <>
                    <p>
                      <span className="font-semibold text-foreground">{user.email}</span> closed this account.
                      Restoring it opens it again with everything as it was: the library, the membership and the
                      history. Only an admin can do this, and only before it is erased.
                    </p>
                    <p>They sign in afresh on every device: the sessions ended when it closed stay ended.</p>
                  </>
                ),
                confirmLabel: "Restore account",
                confirmIdentity: true,
                noteLabel: "Why (who asked)",
                onConfirm: perform("Account restored.", (note) => restoreAccount(user.id, note)),
              })
            }
          />
        ) : user.isActive ? (
          <ActionButton
            label="Suspend"
            icon={UserX}
            tone="danger"
            blockedBy={selfBlock}
            onClick={() =>
              ask({
                title: "Suspend this account",
                body: (
                  <>
                    <p>
                      <span className="font-semibold text-foreground">{user.email}</span> will be
                      blocked from signing in, and every refresh token they hold is revoked.
                    </p>
                    <p>
                      An access token already issued keeps working until it expires —{" "}
                      <span className="font-semibold text-foreground">{ACCESS_TOKEN_WINDOW}</span>.
                      This is not an instant cut-off, and if that matters, wait out the window before
                      confirming anything else.
                    </p>
                    <p>
                      Nothing is deleted — their transcriptions and their subscription are untouched.
                      Reactivating lets them sign in again, but the revoked tokens stay revoked, so
                      every device signs in once more.
                    </p>
                  </>
                ),
                confirmLabel: "Suspend account",
                confirmIdentity: true,
                tone: "danger",
                typeToConfirm: user.email,
                noteLabel: "Why (optional)",
                onConfirm: perform("Account suspended.", (note) => suspendUser(user.id, note)),
              })
            }
          />
        ) : (
          <ActionButton
            label="Reactivate"
            icon={UserCheck}
            onClick={() =>
              ask({
                title: "Reactivate this account",
                body: (
                  <p>
                    <span className="font-semibold text-foreground">{user.email}</span> will be able
                    to sign in again. They will need to sign in fresh: the refresh tokens revoked on
                    suspension are not restored.
                  </p>
                ),
                confirmLabel: "Reactivate",
                noteLabel: "Why (optional)",
                onConfirm: perform("Account reactivated.", (note) => reactivateUser(user.id, note)),
              })
            }
          />
        )}

        {user.legalHoldAtUtc ? (
          <ActionButton
            label="Lift legal hold"
            icon={Gavel}
            tone="quiet"
            onClick={() =>
              ask({
                title: "Lift the legal hold",
                body: (
                  <p>
                    The hold placed for “{user.legalHoldReason}” comes off. {user.closedAtUtc
                      ? "This account is closed, so it is erased once its 30 days have passed, on the next run if they already have."
                      : "The account is open, so nothing else changes."}
                  </p>
                ),
                confirmLabel: "Lift hold",
                confirmIdentity: true,
                tone: "danger",
                noteLabel: "Why (optional)",
                onConfirm: perform("Legal hold lifted.", (note) => setLegalHold(user.id, false, note)),
              })
            }
          />
        ) : (
          <ActionButton
            label="Legal hold"
            icon={Gavel}
            tone="quiet"
            onClick={() =>
              ask({
                title: "Place a legal hold",
                body: (
                  <>
                    <p>
                      While held, <span className="font-semibold text-foreground">{user.email}</span> and all
                      its data are never erased, even if the owner closes the account. Use it for a request from
                      the police, a court or a regulator.
                    </p>
                    <p>The owner is not told. Lift it once the request is dealt with.</p>
                  </>
                ),
                confirmLabel: "Place hold",
                confirmIdentity: true,
                tone: "danger",
                noteLabel: "Who asked, and their reference",
                noteRequired: true,
                onConfirm: perform("Legal hold placed.", (note) => setLegalHold(user.id, true, note)),
              })
            }
          />
        )}

        <ActionButton
          label="Send reset link"
          icon={KeyRound}
          tone="quiet"
          onClick={() =>
            ask({
              title: "Send a password-reset link",
              body: (
                <>
                  <p>
                    Emails a reset link to{" "}
                    <span className="font-semibold text-foreground">{user.email}</span>. The
                    destination is fixed by server configuration, so this cannot send a token
                    anywhere else.
                  </p>
                  {!user.hasPassword && (
                    <p>
                      This account signs in with Google and has no password. The link lets them set
                    one; it does not remove Google sign-in.
                    </p>
                  )}
                </>
              ),
              confirmLabel: "Send reset link",
              noteLabel: "Why (optional)",
              onConfirm: perform("Reset link sent.", (note) => sendPasswordReset(user.id, note)),
            })
          }
        />

        {user.trialGenerationsUsed > 0 && (
          <ActionButton
            label="Reset trial quota"
            icon={Undo2}
            tone="quiet"
            onClick={() =>
              ask({
                title: "Reset trial quota",
                body: (
                  <p>
                    Reset free trial generations used for{" "}
                    <span className="font-semibold text-foreground">{user.email}</span>?
                    Their trial count will be reset to 0, restoring their free transcription quota.
                  </p>
                ),
                confirmLabel: "Reset quota",
                noteLabel: "Why (optional)",
                onConfirm: perform("Trial quota reset.", async (note) => {
                  await resetTrialQuota(user.id, note);
                }),
              })
            }
          />
        )}

        {/* Team and test accounts stay out of the numbers; an admin always does, so the toggle is for the rest. */}
        {!isAdmin && (
          <ActionButton
            label={user.isInternal ? "Count in analytics" : "Mark as team/test account"}
            icon={user.isInternal ? Eye : EyeOff}
            tone="quiet"
            onClick={() =>
              ask({
                title: user.isInternal ? "Count this account in analytics" : "Leave this account out of analytics",
                body: user.isInternal ? (
                  <p>
                    <span className="font-semibold text-foreground">{user.email}</span> will be counted as a customer again:
                    in the overview, Insights, the Users list, the live notices and every chart.
                  </p>
                ) : (
                  <p>
                    <span className="font-semibold text-foreground">{user.email}</span> is the team&apos;s own or a test
                    account. It disappears from the overview, Insights, the Users list (unless you show the team), the
                    live notices and every chart, along with its browser&apos;s website visits. The account itself is not
                    touched.
                  </p>
                ),
                confirmLabel: user.isInternal ? "Count it" : "Leave it out",
                noteLabel: "Why (optional)",
                onConfirm: perform(
                  user.isInternal ? "Counted in analytics again." : "Left out of analytics.",
                  (note) => setInternalAccount(user.id, !user.isInternal, note),
                ),
              })
            }
          />
        )}

        <ActionButton
          label={isAdmin ? "Demote from admin" : "Make admin"}
          icon={isAdmin ? ShieldOff : ShieldCheck}
          tone={isAdmin ? "danger" : "quiet"}
          blockedBy={selfBlock}
          onClick={() =>
            ask({
              title: isAdmin ? "Remove admin access" : "Grant admin access",
              body: isAdmin ? (
                <>
                  <p>
                    <span className="font-semibold text-foreground">{user.email}</span> loses access
                    to this console and to every admin endpoint.
                  </p>
                  <p>
                    The change takes effect on their next access token, so a signed-in session keeps
                    admin powers for{" "}
                    <span className="font-semibold text-foreground">{ACCESS_TOKEN_WINDOW}</span>.
                  </p>
                </>
              ) : (
                <>
                  <p>
                    <span className="font-semibold text-foreground">{user.email}</span> gains full
                    access to this console: every account&apos;s personal data, and every action on
                    this page.
                  </p>
                  <p>They must sign out and back in before the new role is in their token.</p>
                </>
              ),
              confirmLabel: isAdmin ? "Remove admin" : "Grant admin",
              confirmIdentity: true,
              tone: "danger",
              typeToConfirm: user.email,
              noteLabel: "Why (optional)",
              onConfirm: perform(
                isAdmin ? "Admin access removed." : "Admin access granted.",
                (note) => setUserRole(user.id, isAdmin ? "user" : "admin", note),
              ),
            })
          }
        />
      </div>

      <BlockedNotes reasons={distinct([selfBlock])} />
    </Card>
  );
}

/* ── Notes ────────────────────────────────────────────────────────────────── */

/**
 * Notes, the in-app assistant, on this account: blocked or paused, and how many of its requests Claude declined. Read off
 * the Notes page's own list (an account it does not name is neither); the words are read there, never here.
 */
function NotesCard({ user, ask, perform }: Omit<PanelProps, "offset">) {
  const offset = getReportingOffset();
  const state = useQuery({ queryKey: ["notes-flags"], queryFn: ({ signal }) => getNotesFlags(signal) });
  const flag = state.data?.find((f) => f.userId === user.id) ?? null;
  const who = user.email;

  return (
    <Card title="Notes" hint="The in-app assistant. Blocked, the account cannot send Notes a message; it still reads and deletes its conversations.">
      {state.data === undefined ? (
        state.isError ? (
          <p className="text-[13px] text-muted-foreground">Couldn’t read whether Notes is blocked or paused here.</p>
        ) : (
          <LoadingView label="Reading Notes" shape="text" rows={2} className="py-1" />
        )
      ) : (
        <div className="space-y-3">
          <div className="flex flex-wrap items-center gap-2 text-[13px]">
            {flag?.blocked && <Badge tone="danger">Blocked</Badge>}
            {flag?.paused && <Badge tone="warning">Paused</Badge>}
            <span className="text-foreground">
              {flag?.paused && flag.pausedUntilUtc
                ? `Paused until ${formatInstantDateTime(flag.pausedUntilUtc, offset)}`
                : flag?.blocked
                  ? "Notes is switched off on this account"
                  : "Not blocked or paused"}
            </span>
          </div>
          {flag?.blocked && flag.reason && (
            <p className="text-xs text-muted-foreground [overflow-wrap:anywhere]">Why: {flag.reason}</p>
          )}
          {flag && flag.declined30d > 0 && (
            <p className="text-xs text-muted-foreground">
              Claude declined {formatCount(flag.declined24h)} of its requests in 24 hours, {formatCount(flag.declined30d)} in 30
              days.{" "}
              <Link href="/notes" className="font-medium text-brand hover:underline">
                Read them on the Notes page
              </Link>
            </p>
          )}
          <div className="flex flex-wrap items-center gap-2">
            {flag?.blocked ? (
              <ActionButton
                label="Unblock Notes"
                icon={MessageSquare}
                onClick={() => {
                  const run = perform("Notes is on again for this account.", () => unblockNotes(user.id));
                  ask(unblockNotesRequest(who, flag.paused, () => run(undefined)));
                }}
              />
            ) : (
              <ActionButton
                label="Block Notes"
                icon={MessageSquareOff}
                tone="danger"
                onClick={() => {
                  const run = perform("Notes is switched off for this account.", (note) => blockNotes(user.id, note ?? ""));
                  ask(blockNotesRequest(who, (reason) => run(reason)));
                }}
              />
            )}
            {flag?.paused && (
              <ActionButton
                label="Clear pause"
                icon={TimerReset}
                tone="quiet"
                onClick={() => {
                  const run = perform("Pause cleared.", () => clearNotesPause(user.id));
                  ask(clearNotesPauseRequest(who, () => run(undefined)));
                }}
              />
            )}
          </div>
        </div>
      )}
    </Card>
  );
}

/**
 * Why the server suspended this account by itself (`AutoSuspend`: a second account on a used device or inbox, or a flood
 * of transcriptions), under the suspended banner. Reactivate lets it back in, and it is never suspended again for that.
 */
function AutoSuspensionNote({ userId }: { userId: string }) {
  const offset = getReportingOffset();
  const state = useQuery({ queryKey: ["user-auto-suspensions", userId], queryFn: ({ signal }) => getAutoSuspensions(userId, signal) });
  const latest = state.data?.[0];
  if (!latest) return null;
  return (
    <span className="mt-1.5 block">
      Suspended automatically {formatInstantDateTime(latest.suspendedAtUtc, offset)}: {latest.evidence}
      {latest.otherUserId && (
        <>
          {" "}
          <Link href={`/users/${latest.otherUserId}`} className="font-medium underline">
            Open {latest.otherName || "the other account"}
          </Link>
          .
        </>
      )}{" "}
      Reactivate lets it back in, and it is not suspended again for this.
    </span>
  );
}

/**
 * Other accounts seen on this account's phone or browser (`SharedDeviceFlag`): at sign-up, a sign-in, a transcription or
 * the app's and website's events. Shown only when there are some, as one person making accounts for more free use is
 * the commonest reason; a family sharing a phone is the other. Each can be suspended here, or all of them with this
 * one in a single confirmation: the alert for a new account on a used device opens this page.
 */
function SameDeviceCard({ user, ask, perform }: Omit<PanelProps, "offset">) {
  const offset = getReportingOffset();
  const state = useQuery({ queryKey: ["user-same-device", user.id], queryFn: ({ signal }) => getSameDeviceAccounts(user.id, signal) });
  const others = state.data ?? [];
  if (others.length === 0) return null;

  const thisActive = user.isActive && !user.closedAtUtc;
  const toSuspend = [
    ...(thisActive ? [{ id: user.id, name: user.fullName || user.email }] : []),
    ...others.filter((o) => o.status === "active").map((o) => ({ id: o.userId, name: o.fullName || o.email })),
  ];

  const suspendOne = (id: string, name: string, email: string) =>
    ask({
      title: `Suspend ${name}`,
      body: (
        <p>
          <span className="font-semibold text-foreground">{email}</span> will not be able to sign in, and every session it
          has open is ended. Nothing is deleted; Reactivate on its page lets it back in.
        </p>
      ),
      confirmLabel: "Suspend account",
      confirmIdentity: true,
      tone: "danger",
      noteLabel: "Why (optional)",
      onConfirm: perform("Account suspended.", (note) => suspendUser(id, note ?? "Same device")),
    });

  const suspendAll = () =>
    ask({
      title: `Suspend all ${toSuspend.length} accounts`,
      body: (
        <>
          <p>These accounts will not be able to sign in, and every session they have open is ended:</p>
          <ul className="list-disc pl-5">
            {toSuspend.map((a) => (
              <li key={a.id} className="font-semibold text-foreground">
                {a.name}
              </li>
            ))}
          </ul>
          <p>Nothing is deleted; Reactivate on each account's page lets it back in.</p>
        </>
      ),
      confirmLabel: `Suspend ${toSuspend.length} accounts`,
      confirmIdentity: true,
      tone: "danger",
      noteLabel: "Why (optional)",
      onConfirm: perform(`${toSuspend.length} accounts suspended.`, async (note) => {
        // One after another inside the minute the confirmation is fresh for; a refusal stops here and the dialog says why.
        for (const a of toSuspend) await suspendUser(a.id, note ?? "Same device");
      }),
    });

  return (
    <Card
      title="Same device"
      hint="Accounts seen on this account's phone or browser. Often one person making more accounts for more free transcriptions; sometimes a family sharing a phone."
    >
      <ul className="divide-y divide-border rounded-md border border-warning/40 text-[13px]">
        {others.map((o) => (
          <li key={o.userId} className="flex flex-col gap-1 px-3 py-2 sm:flex-row sm:items-center sm:justify-between">
            <div className="min-w-0">
              <Link href={`/users/${o.userId}`} className="font-medium text-foreground hover:underline">
                {o.fullName || o.email}
              </Link>
              <div className="text-xs text-muted-foreground [overflow-wrap:anywhere]">
                {o.email} · joined {formatInstantDateTime(o.joinedAtUtc, offset)}
              </div>
            </div>
            <div className="flex flex-wrap items-center gap-1.5 sm:justify-end">
              {o.sameName && <Badge tone="warning">Same name</Badge>}
              <Badge>{o.newer ? "Made after this one" : "Made before this one"}</Badge>
              {o.status === "active" ? (
                <Button
                  type="button"
                  variant="outline"
                  className={`${ACTION} ${TONES.danger.className}`}
                  onClick={() => suspendOne(o.userId, o.fullName || o.email, o.email)}
                >
                  <UserX className="size-3.5" aria-hidden="true" />
                  Suspend
                </Button>
              ) : (
                <Badge tone="danger">{o.status === "closed" ? "Closed" : "Suspended"}</Badge>
              )}
            </div>
          </li>
        ))}
      </ul>
      {toSuspend.length > 1 && (
        <div className="mt-3 flex justify-end">
          <Button type="button" variant="outline" className={`${ACTION} ${TONES.danger.className}`} onClick={suspendAll}>
            <UserX className="size-3.5" aria-hidden="true" />
            Suspend all {toSuspend.length}
            {thisActive ? ", this one included" : ""}
          </Button>
        </div>
      )}
    </Card>
  );
}

/** What an invited account's freeze reason may run to (`User.ReferralFrozenReasonMaxLength`). */
const REFERRAL_REASON_MAX = 300;

/**
 * Invites: the account's code, whether it is frozen and why, who invited it, and the people it invited, each counted or
 * with the checks it is waiting on (`ReferralChecks`). Freezing the code stops every invite of it counting.
 */
function ReferralsCard({ user, ask, perform }: Omit<PanelProps, "offset">) {
  const offset = getReportingOffset();
  const state = useQuery({ queryKey: ["user-referrals", user.id], queryFn: ({ signal }) => getUserReferrals(user.id, signal) });
  const r = state.data;

  return (
    <Card
      title="Invites"
      hint={`Every ${r?.peoplePerWeek ?? 10} invited people who count earn a free week of Pro. An invite counts after 7 days, once the account is real: verified, a finished transcription, seen on two days, a phone or browser of its own.`}
    >
      {r === undefined ? (
        state.isError ? (
          <p className="text-[13px] text-muted-foreground">Couldn’t read this account’s invites.</p>
        ) : (
          <LoadingView label="Reading invites" shape="text" rows={2} className="py-1" />
        )
      ) : (
        <div className="space-y-3">
          <div className="flex flex-wrap items-center gap-2 text-[13px]">
            {r.frozenAtUtc && <Badge tone="danger">Frozen</Badge>}
            <span className="text-foreground">
              Code <span className="font-mono">{r.code ?? "none yet"}</span> · {formatCount(r.invitedCount)} invited,{" "}
              {formatCount(r.countedCount)} counted, {formatCount(r.waitingCount)} waiting · {formatCount(r.weeksPaid)}{" "}
              {r.weeksPaid === 1 ? "week" : "weeks"} of Pro earned
            </span>
          </div>
          {r.frozenAtUtc && (
            <p className="text-xs text-muted-foreground [overflow-wrap:anywhere]">
              Frozen {formatInstantDateTime(r.frozenAtUtc, offset)}: {r.frozenReason}
            </p>
          )}
          {r.invitedById && (
            <p className="text-xs text-muted-foreground">
              Invited by{" "}
              <Link href={`/users/${r.invitedById}`} className="font-medium text-brand hover:underline">
                {r.invitedByName ?? "another account"}
              </Link>
            </p>
          )}
          {r.invited.length > 0 && (
            <ul className="divide-y divide-border rounded-md border border-border text-[13px]">
              {r.invited.map((p) => (
                <li key={p.id} className="flex flex-col gap-1 px-3 py-2 sm:flex-row sm:items-start sm:justify-between">
                  <div className="min-w-0">
                    <Link href={`/users/${p.id}`} className="font-medium text-foreground hover:underline">
                      {p.fullName || p.email}
                    </Link>
                    <div className="text-xs text-muted-foreground [overflow-wrap:anywhere]">
                      {p.email} · joined {formatInstantDateTime(p.joinedAtUtc, offset)}
                    </div>
                  </div>
                  <div className="text-xs sm:max-w-[55%] sm:text-right">
                    {p.countedAtUtc ? (
                      <Badge tone="success">Counted</Badge>
                    ) : (
                      <span className="text-muted-foreground">{p.reasons.map((x) => x.words).join(" · ")}</span>
                    )}
                  </div>
                </li>
              ))}
            </ul>
          )}
          <div className="flex flex-wrap items-center gap-2">
            {r.frozenAtUtc ? (
              <ActionButton
                label="Unfreeze code"
                icon={Snowflake}
                onClick={() =>
                  ask({
                    title: "Unfreeze this invite code",
                    body: <p>Its invites can count again once each passes the checks. Nothing frozen is paid back.</p>,
                    confirmLabel: "Unfreeze",
                    confirmIdentity: true,
                    onConfirm: perform("Invite code unfrozen.", () => setReferralFreeze(user.id, false)),
                  })
                }
              />
            ) : (
              <ActionButton
                label="Freeze code"
                icon={Snowflake}
                tone="danger"
                onClick={() =>
                  ask({
                    title: "Freeze this invite code",
                    body: (
                      <>
                        <p>
                          Nobody new can sign up with <span className="font-semibold text-foreground">{user.email}</span>’s
                          code, and none of its invites counts towards a week of Pro or the choir month while it is frozen.
                        </p>
                        <p>Weeks already earned are kept. The account is told its invite rewards are paused.</p>
                      </>
                    ),
                    confirmLabel: "Freeze",
                    tone: "danger",
                    confirmIdentity: true,
                    noteLabel: "Why",
                    noteRequired: true,
                    noteMaxLength: REFERRAL_REASON_MAX,
                    onConfirm: perform("Invite code frozen.", (note) => setReferralFreeze(user.id, true, note ?? "")),
                  })
                }
              />
            )}
          </div>
        </div>
      )}
    </Card>
  );
}

/* ── Histories ────────────────────────────────────────────────────────────── */

function PaymentsCard({ user, offset }: { user: AdminUserDetail; offset: number }) {
  return (
    <Card
      title="Payments"
      hint="Attempts, not just successes. Newest 20 — this is a support view, not an export."
      bleed
    >
      {user.payments.length === 0 ? (
        <p className="px-5 pb-5 text-[13px] text-muted-foreground">
          No payment has ever been attempted on this account.
        </p>
      ) : (
        <div className="border-t border-border">
          <Table className="min-w-[46rem]">
            <TableHeader>
              <TableRow className="hover:bg-transparent">
                <TableHead className={TH}>When</TableHead>
                <TableHead className={TH}>Reference</TableHead>
                <TableHead className={TH}>Plan</TableHead>
                <TableHead className={TH}>Provider</TableHead>
                <TableHead className={TH}>Status</TableHead>
                <TableHead className={`${TH} text-right`}>Amount</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody className={TBODY}>
              {user.payments.map((payment) => (
                <TableRow key={payment.id}>
                  <TableCell className={TD}>
                    {formatInstantDateTime(payment.createdAtUtc, offset)}
                  </TableCell>
                  <TableCell className={TD}>
                    <span className="font-mono text-[11.5px] text-foreground">
                      {payment.reference}
                    </span>
                    {payment.providerReference && (
                      <p className="font-mono text-[11px] text-faint">
                        {payment.providerReference}
                      </p>
                    )}
                  </TableCell>
                  <TableCell className={TD}>{payment.planName ?? UNKNOWN}</TableCell>
                  <TableCell className={TD}>{payment.provider}</TableCell>
                  {/* Wraps, because a provider's failure reason is a sentence. */}
                  <TableCell className={`${TD} whitespace-normal`}>
                    <Badge tone={PAYMENT_TONES[payment.status]}>{payment.status}</Badge>
                    {payment.failureReason && (
                      <p className="mt-1 max-w-[18rem] text-[11px] text-danger-deep">
                        {payment.failureReason}
                      </p>
                    )}
                  </TableCell>
                  <TableCell className={`${TD} text-right tabular-nums text-foreground`}>
                    {formatMoney(payment.amountMinor, payment.currency)}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      )}
    </Card>
  );
}

function LedgerCard({ user, offset }: { user: AdminUserDetail; offset: number }) {
  return (
    <Card
      title="Ledger"
      hint="Money recognised against this account. A gift writes nothing here, by design."
      bleed
    >
      {user.ledger.length === 0 ? (
        <p className="px-5 pb-5 text-[13px] text-muted-foreground">No ledger entries.</p>
      ) : (
        <div className="border-t border-border">
          <Table className="min-w-[38rem]">
            <TableHeader>
              <TableRow className="hover:bg-transparent">
                <TableHead className={TH}>When</TableHead>
                <TableHead className={TH}>Reason</TableHead>
                <TableHead className={TH}>Description</TableHead>
                <TableHead className={`${TH} text-right`}>Amount</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody className={TBODY}>
              {user.ledger.map((entry) => (
                <TableRow key={entry.id}>
                  <TableCell className={TD}>
                    {formatInstantDateTime(entry.createdAtUtc, offset)}
                  </TableCell>
                  <TableCell className={TD}>
                    <Badge tone={entry.reason === "Refund" ? "warning" : "neutral"}>
                      {entry.reason === "SubscriptionCharge" ? "Charge" : "Refund"}
                    </Badge>
                  </TableCell>
                  <TableCell className={`${TD} whitespace-normal`}>{entry.description}</TableCell>
                  <TableCell className={`${TD} text-right tabular-nums text-foreground`}>
                    {/* The stored amount is always positive; the direction carries the sign. */}
                    {entry.direction === "Credit" ? "+" : "−"}
                    {formatMoney(entry.amountMinor, entry.currency)}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      )}
    </Card>
  );
}

function RecentActionsCard({ user, offset }: { user: AdminUserDetail; offset: number }) {
  return (
    <Card
      title="Operator actions on this account"
      hint="Newest 20."
      bleed
      action={
        <Link
          href={`/audit-log?target=${user.id}`}
          className="text-xs font-semibold text-brand transition hover:opacity-80"
        >
          Full audit trail →
        </Link>
      }
    >
      {user.recentActions.length === 0 ? (
        <p className="px-5 pb-5 text-[13px] text-muted-foreground">
          No operator has acted on this account.
        </p>
      ) : (
        <div className="border-t border-border">
          <Table className="min-w-[44rem]">
            <TableHeader>
              <TableRow className="hover:bg-transparent">
                <TableHead className={TH}>When</TableHead>
                <TableHead className={TH}>Action</TableHead>
                <TableHead className={TH}>By</TableHead>
                <TableHead className={TH}>IP</TableHead>
                <TableHead className={TH}>Detail</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody className={TBODY}>
              {user.recentActions.map((row) => {
                const meta = auditMeta(row.action);
                return (
                  <TableRow key={row.id}>
                    <TableCell className={TD}>
                      {formatInstantDateTime(row.occurredAtUtc, offset)}
                    </TableCell>
                    <TableCell className={TD}>
                      <Badge tone={meta.tone}>{meta.label}</Badge>
                    </TableCell>
                    <TableCell className={TD}>{row.actorEmail}</TableCell>
                    <TableCell className={TD}>
                      <span className="font-mono text-[11.5px]">{row.ipAddress ?? UNKNOWN}</span>
                    </TableCell>
                    {/* A summary plus a note is prose, and shadcn's cell is nowrap by default. */}
                    <TableCell className={`${TD} whitespace-normal`}>
                      <p className="text-foreground">{row.summary}</p>
                      {row.note && <p className="mt-0.5 italic text-faint">“{row.note}”</p>}
                    </TableCell>
                  </TableRow>
                );
              })}
            </TableBody>
          </Table>
        </div>
      )}
    </Card>
  );
}

function TranscriptionsCard({ user, offset }: { user: AdminUserDetail; offset: number }) {
  const rows = user.recentTranscriptions ?? [];
  return (
    <Card
      title="Recent transcriptions"
      hint="Newest transcriptions generated by this user."
      bleed
    >
      {rows.length === 0 ? (
        <p className="px-5 pb-5 text-[13px] text-muted-foreground">
          No transcriptions created yet.
        </p>
      ) : (
        <div className="border-t border-border">
          <Table className="min-w-[46rem]">
            <TableHeader>
              <TableRow className="hover:bg-transparent">
                <TableHead className={TH}>When</TableHead>
                <TableHead className={TH}>Title</TableHead>
                <TableHead className={TH}>Key</TableHead>
                <TableHead className={TH}>Tempo</TableHead>
                <TableHead className={TH}>Confidence</TableHead>
                <TableHead className={TH}>Paid by</TableHead>
                <TableHead className={`${TH} text-right`}>Status</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody className={TBODY}>
              {rows.map((t) => (
                <TableRow key={t.id}>
                  <TableCell className={TD}>
                    {formatInstantDateTime(t.createdAtUtc, offset)}
                  </TableCell>
                  <TableCell className={`${TD} font-medium text-foreground`}>
                    {t.title || "Untitled"}
                  </TableCell>
                  <TableCell className={TD}>{t.key || "—"}</TableCell>
                  <TableCell className={TD}>{t.tempoBpm > 0 ? `${t.tempoBpm} BPM` : "—"}</TableCell>
                  <TableCell className={TD}>{Math.round(t.overallConfidence * 100)}%</TableCell>
                  <TableCell className={TD}>
                    {(() => {
                      const allowance = allowanceOf(t.allowance);
                      return allowance ? (
                        <Badge tone={allowance.tone} title={allowance.hint}>
                          {allowance.label}
                        </Badge>
                      ) : (
                        "—"
                      );
                    })()}
                  </TableCell>
                  <TableCell className={`${TD} text-right`}>
                    <Badge
                      tone={
                        t.status.toLowerCase() === "completed"
                          ? "success"
                          : t.status.toLowerCase() === "failed"
                          ? "danger"
                          : "neutral"
                      }
                    >
                      {t.status}
                    </Badge>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      )}
    </Card>
  );
}

/** Every transcription this account asked for, saved or not, from the activity log. */
function ActivityLogCard({ userId, offset }: { userId: string; offset: number }) {
  const [page, setPage] = useState(1);
  const state = useQuery({
    queryKey: ["activity-log", "user", userId, page],
    queryFn: ({ signal }) => getTranscriptionLog(page, 10, { userId }, signal),
    placeholderData: keepPreviousData,
  });
  const s = state.data?.summary;
  return (
    <Card
      title="Everything transcribed"
      hint={
        s
          ? `${s.total} asked for · ${s.saved} saved · ${s.failed + s.refused} failed or refused, including free previews before signing up`
          : "Saved or not, including free previews before signing up"
      }
      bleed
    >
      <StateView
        state={state}
        isEmpty={(d) => d.page.items.length === 0}
        emptyMessage="Nothing transcribed yet"
        loadingLabel="Loading transcriptions"
      >
        {(d) => (
          <div className="border-t border-border">
            <TranscriptionLogTable rows={d.page.items} offset={offset} showUser={false} />
            <Pager
              page={d.page.page}
              pageSize={d.page.pageSize}
              totalCount={d.page.totalCount}
              totalPages={d.page.totalPages}
              busy={state.isFetching}
              onPage={setPage}
            />
          </div>
        )}
      </StateView>
    </Card>
  );
}

/** The newest of this account's journey; the full one is its own page. */
function JourneyCard({ userId, offset }: { userId: string; offset: number }) {
  const state = useQuery({
    queryKey: ["journey", { userId }, "30", "card"],
    queryFn: ({ signal }) => getJourney({ userId }, 30, signal),
  });
  return (
    <Card
      title="Journey (last 30 days)"
      hint="Pages, clicks, app actions, uploads and payments, from every browser and device seen signed in as this account"
      action={
        <Button asChild variant="outline" className={ACTION}>
          <Link href={`/activity/journey?userId=${userId}`}>Full journey</Link>
        </Button>
      }
      bleed
    >
      <StateView state={state} loadingLabel="Loading journey">
        {(j) => <JourneyTimeline items={j.items} offset={offset} limit={40} />}
      </StateView>
    </Card>
  );
}

/* ── Page ─────────────────────────────────────────────────────────────────── */

export function UserDetailView({ id }: { id: string }) {
  const auth = useAuth();
  const queryClient = useQueryClient();

  const state = useQuery({
    queryKey: ["user", id],
    queryFn: ({ signal }) => getUserAccount(id, signal),
  });

  const [confirm, setConfirm] = useState<ConfirmRequest | null>(null);
  const [emailOpen, setEmailOpen] = useState(false);

  const offset = getReportingOffset();

  const perform: Perform = (message, work) => async (note) => {
    // A throw propagates on purpose: the dialog keeps itself open and shows the server's own
    // message, which is where the real explanation lives ("that is the last administrator").
    await work(note);
    toast.success(message);
    // Every panel here and every list that named this account is now stale — one gift moves the
    // subscription, the plan badge in the accounts table, the audit trail and the overview's
    // counts at once. Rather than enumerate those keys and miss one, drop the whole cache; it
    // holds a handful of small aggregates. Not awaited, so the dialog closes as it always did.
    void queryClient.invalidateQueries();
  };

  const user = state.data;

  return (
    <div className="animate-fade-in space-y-5">
      <PageHeader
        title={user?.fullName ?? "Account"}
        breadcrumb={["Dashboard", "Users", user?.email ?? "…"]}
        actions={
          <div className="flex items-center gap-2">
            <Button
              type="button"
              variant="default"
              className={ACTION}
              onClick={() => setEmailOpen(true)}
            >
              <Mail className="size-3.5" aria-hidden="true" />
              Send email
            </Button>
            <Button asChild variant="outline" className={ACTION}>
              <Link href={`/activity/journey?userId=${id}`}>
                <Route className="size-3.5" aria-hidden="true" />
                Journey
              </Link>
            </Button>
            <Button asChild variant="outline" className={ACTION}>
              <Link href="/users">
                <ArrowLeft className="size-3.5" aria-hidden="true" />
                All users
              </Link>
            </Button>
          </div>
        }
      />

      <StateView state={state} loadingLabel="Loading account">
        {(loaded) => (
          <div className="space-y-5">
            {loaded.closedAtUtc && (
              <p
                className="flex items-start gap-2.5 rounded-md border border-danger/30 bg-danger/10 px-4 py-3 text-[13px] text-danger-deep"
                role="status"
              >
                <AlertTriangle className="mt-[1px] size-4 shrink-0" aria-hidden="true" />
                <span>
                  The owner closed this account on {formatInstantDateTime(loaded.closedAtUtc, offset)}. It cannot sign
                  in, and its links no longer open.{" "}
                  {loaded.legalHoldAtUtc
                    ? "A legal hold keeps it: it is not erased until the hold is lifted."
                    : `It is erased on ${formatInstantDateTime(loaded.eraseAtUtc ?? loaded.closedAtUtc, offset)} unless you restore it or place a legal hold.`}
                </span>
              </p>
            )}
            {loaded.legalHoldAtUtc && (
              <p
                className="flex items-start gap-2.5 rounded-md border border-border bg-muted px-4 py-3 text-[13px]"
                role="status"
              >
                <Gavel className="mt-[1px] size-4 shrink-0" aria-hidden="true" />
                <span>
                  Legal hold since {formatInstantDateTime(loaded.legalHoldAtUtc, offset)}: {loaded.legalHoldReason}
                </span>
              </p>
            )}
            {!loaded.isActive && !loaded.closedAtUtc && (
              <p
                className="flex items-start gap-2.5 rounded-md border border-danger/30 bg-danger/10 px-4 py-3 text-[13px] text-danger-deep"
                role="status"
              >
                <AlertTriangle className="mt-[1px] size-4 shrink-0" aria-hidden="true" />
                <span>
                  This account is suspended. It cannot sign in or refresh a session, and its refresh
                  tokens were revoked.
                  <AutoSuspensionNote userId={loaded.id} />
                </span>
              </p>
            )}

            <SameDeviceCard user={loaded} ask={setConfirm} perform={perform} />
            <IdentityCard user={loaded} offset={offset} />

            <div className="grid gap-5 xl:grid-cols-2">
              <SubscriptionPanel
                user={loaded}
                offset={offset}
                ask={setConfirm}
                perform={perform}
                isSelf={loaded.id === auth.user?.id}
              />
              <LifecyclePanel
                user={loaded}
                ask={setConfirm}
                perform={perform}
                isSelf={loaded.id === auth.user?.id}
                onOpenEmail={() => setEmailOpen(true)}
              />
            </div>

            <NotesCard user={loaded} ask={setConfirm} perform={perform} />
            <ReferralsCard user={loaded} ask={setConfirm} perform={perform} />
            <PaymentsCard user={loaded} offset={offset} />
            <JourneyCard userId={loaded.id} offset={offset} />
            <ActivityLogCard userId={loaded.id} offset={offset} />
            <TranscriptionsCard user={loaded} offset={offset} />
            <LedgerCard user={loaded} offset={offset} />
            <RecentActionsCard user={loaded} offset={offset} />
          </div>
        )}
      </StateView>

      <ConfirmDialog request={confirm} onClose={() => setConfirm(null)} />

      {user && (
        <SendEmailDialog
          open={emailOpen}
          onOpenChange={setEmailOpen}
          targetUser={user}
          onSuccess={() => {
            void queryClient.invalidateQueries();
          }}
        />
      )}
    </div>
  );
}
