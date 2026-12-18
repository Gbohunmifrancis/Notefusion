"use client";

import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Ban, ChevronDown, LockKeyhole, LogOut, MapPin, Monitor, Network, Smartphone } from "lucide-react";
import { useEffect, useState, type ReactNode } from "react";
import { toast } from "sonner";

import {
  blockAdminSessionAddress,
  endAdminSession,
  getAdminSessions,
  lockDownAdmin,
  signOutAdminEverywhere,
} from "@/api/endpoints";
import type { AdminAccountSessions, AdminSession } from "@/api/types";
import { Avatar } from "@/components/Avatar";
import { Badge, type BadgeTone } from "@/components/Badge";
import { ConfirmDialog, type ConfirmRequest } from "@/components/ConfirmDialog";
import { PageHeader } from "@/components/PageHeader";
import { StateView } from "@/components/StateView";
import { Button } from "@/components/ui/button";
import { formatInstantDateTime, formatRelative } from "@/lib/format";
import { followLiveFeed } from "@/lib/liveFeed";
import { getReportingOffset } from "@/lib/reporting";

const QUERY_KEY = ["admin-security-sessions"] as const;

const METHOD: Record<string, string> = {
  password: "Password",
  passkey: "Passkey",
  google: "Google",
  email_code: "Emailed code",
};

const STATUS_TONE: Record<AdminAccountSessions["status"], BadgeTone> = {
  Active: "success",
  Locked: "warning",
  Suspended: "danger",
  Closed: "neutral",
};

/** "Lagos, Lagos, Nigeria", the parts that are known. */
function placeOf(s: AdminSession): string | null {
  const parts = [s.city, s.region, s.country].filter((p): p is string => Boolean(p));
  // geojs names a city's region after it ("Lagos, Lagos"): said once.
  const unique = parts.filter((p, i) => parts.indexOf(p) === i);
  return unique.length > 0 ? unique.join(", ") : null;
}

/**
 * System › Security: who is signed in to the admin accounts, from where, and the ways to put an intruder out. One card
 * per admin (this console's own first): each signed-in session with its device, full address, the place and network it
 * appears to be on, when it signed in and was last seen, and End session / Block address; the card's Sign out
 * everywhere and Lock down. Every action is confirmed and asks for a fresh unlock (the server refuses it otherwise),
 * and each is in the audit log. Kept live by the feed's `security` notice (a sign-in, its place, an end) and read again
 * every minute while in sight, so "last seen" moves.
 */
export function SecurityView() {
  const queryClient = useQueryClient();
  const state = useQuery({
    queryKey: QUERY_KEY,
    queryFn: ({ signal }) => getAdminSessions(signal),
    refetchInterval: 60_000,
  });
  const [confirm, setConfirm] = useState<ConfirmRequest | null>(null);

  useEffect(
    () => followLiveFeed(() => void queryClient.invalidateQueries({ queryKey: QUERY_KEY }), "security"),
    [queryClient],
  );

  const perform = (done: string, run: (note: string | undefined) => Promise<void>) => async (note: string | undefined) => {
    await run(note);
    toast.success(done);
    await queryClient.invalidateQueries({ queryKey: QUERY_KEY });
  };

  const actions: SessionActions = {
    end: (admin, s) =>
      setConfirm({
        title: "End this session?",
        body: (
          <>
            <p>
              <span className="font-semibold text-foreground">{s.deviceDetail ?? s.device}</span>
              {s.ipAddress ? ` from ${s.ipAddress}` : ""} on {admin.fullName}&apos;s account is signed out now. Its
              next request is refused, whatever token it holds.
            </p>
            {s.current && <p className="font-semibold text-foreground">This is the session you are using: you will be signed out.</p>}
          </>
        ),
        confirmLabel: "End session",
        tone: "danger",
        confirmIdentity: true,
        noteLabel: "Why (optional)",
        onConfirm: perform("Session ended.", (note) => endAdminSession(s.id, note)),
      }),
    block: (admin, s) =>
      setConfirm({
        title: "End this session and block its address?",
        body: (
          <>
            <p>
              <span className="font-semibold text-foreground">{s.deviceDetail ?? s.device}</span> on {admin.fullName}&apos;s account is
              signed out now, and <span className="font-mono text-foreground">{s.ipAddress}</span> can&apos;t reach the
              admin routes or any admin account for 30 days.
            </p>
            <p>Members using that address are not affected.</p>
          </>
        ),
        confirmLabel: "End and block",
        tone: "danger",
        confirmIdentity: true,
        noteLabel: "Why (optional)",
        onConfirm: perform("Session ended and address blocked.", (note) => blockAdminSessionAddress(s.id, note)),
      }),
  };

  const signOutEverywhere = (admin: AdminAccountSessions) =>
    setConfirm({
      title: `Sign ${admin.isYou ? "yourself" : admin.fullName} out everywhere?`,
      body: (
        <>
          <p>
            Every session of <span className="font-semibold text-foreground">{admin.email}</span> ends now, on every
            device, and every token it holds is refused at once. Signing in again works as usual.
          </p>
          {admin.isYou && <p className="font-semibold text-foreground">That includes this console: you will be signed out.</p>}
        </>
      ),
      confirmLabel: "Sign out everywhere",
      tone: "danger",
      confirmIdentity: true,
      noteLabel: "Why (optional)",
      onConfirm: perform("Signed out everywhere.", (note) => signOutAdminEverywhere(admin.id, note)),
    });

  const lockDown = (admin: AdminAccountSessions) =>
    setConfirm({
      title: `Lock down ${admin.isYou ? "your" : `${admin.fullName}'s`} account?`,
      body: (
        <>
          <p>For an account you think someone else is in:</p>
          <ul className="list-disc space-y-1 pl-5">
            <li>Every session is signed out, on every device, at once.</li>
            <li>Remembered browsers and phone keys are retired.</li>
            <li>
              The password is replaced; a link to choose a new one goes to{" "}
              <span className="font-semibold text-foreground">{admin.email}</span>.
            </li>
            <li>Every admin is told by email, console and phone.</li>
          </ul>
          <p>They get back in with their own passkey, or the reset link.</p>
        </>
      ),
      confirmLabel: "Lock down",
      tone: "danger",
      typeToConfirm: admin.email,
      confirmIdentity: true,
      onConfirm: perform("Account locked down.", () => lockDownAdmin(admin.id)),
    });

  return (
    <div className="animate-fade-in space-y-6">
      <PageHeader
        title="Security"
        subtitle="Who is signed in to the admin accounts, from where, and the way to put someone out."
        breadcrumb={["Dashboard", "System", "Security"]}
      />
      <StateView
        state={state}
        loadingLabel="Loading sessions"
        isEmpty={(data) => data.admins.length === 0}
        emptyMessage="No admin accounts"
      >
        {(data) => (
          <div className="space-y-4">
            {data.admins.map((admin) => (
              <AdminCard
                key={admin.id}
                admin={admin}
                nowMs={new Date(data.nowUtc).getTime()}
                actions={actions}
                onSignOutEverywhere={() => signOutEverywhere(admin)}
                onLockDown={() => lockDown(admin)}
              />
            ))}
            <p className="text-[12px] text-muted-foreground">
              Places and networks are looked up from the address a moment after each sign-in and may be approximate. The
              address and place are kept 90 days.
            </p>
          </div>
        )}
      </StateView>
      <ConfirmDialog request={confirm} onClose={() => setConfirm(null)} />
    </div>
  );
}

interface SessionActions {
  end: (admin: AdminAccountSessions, s: AdminSession) => void;
  block: (admin: AdminAccountSessions, s: AdminSession) => void;
}

function AdminCard({
  admin,
  nowMs,
  actions,
  onSignOutEverywhere,
  onLockDown,
}: {
  admin: AdminAccountSessions;
  nowMs: number;
  actions: SessionActions;
  onSignOutEverywhere: () => void;
  onLockDown: () => void;
}) {
  const offset = getReportingOffset();
  return (
    <section className="min-w-0 rounded-[12px] border border-border bg-card shadow-xs">
      <header className="flex flex-wrap items-start gap-3 p-4 sm:p-5">
        <Avatar name={admin.fullName} src={admin.profilePictureUrl} size={40} />
        <div className="min-w-0 flex-1">
          <div className="flex flex-wrap items-center gap-2">
            <h2 className="truncate text-[15px] font-semibold text-foreground">{admin.fullName}</h2>
            {admin.isYou && <Badge tone="blue">You</Badge>}
            <Badge tone={STATUS_TONE[admin.status]}>{admin.status}</Badge>
          </div>
          <p className="truncate text-[12.5px] text-muted-foreground">{admin.email}</p>
          <p className="mt-0.5 text-[12px] text-muted-foreground">
            {admin.open.length === 0
              ? "Not signed in anywhere"
              : `Signed in on ${admin.open.length} ${admin.open.length === 1 ? "device" : "devices"}`}
            {admin.lastSignInAtUtc &&
              ` · last sign-in ${formatInstantDateTime(admin.lastSignInAtUtc, offset)}${
                admin.lastSignInMethod ? ` (${METHOD[admin.lastSignInMethod] ?? admin.lastSignInMethod})` : ""
              }`}
          </p>
        </div>
        <div className="flex w-full gap-2 sm:w-auto">
          <Button variant="outline" size="sm" className="min-h-11 flex-1 sm:min-h-9 sm:flex-none" onClick={onSignOutEverywhere}>
            <LogOut className="size-4" aria-hidden />
            Sign out everywhere
          </Button>
          <Button variant="destructive" size="sm" className="min-h-11 flex-1 sm:min-h-9 sm:flex-none" onClick={onLockDown}>
            <LockKeyhole className="size-4" aria-hidden />
            Lock down
          </Button>
        </div>
      </header>

      {admin.open.length > 0 && (
        <ul className="divide-y divide-border border-t border-border">
          {admin.open.map((s) => (
            <SessionRow key={s.id} session={s} nowMs={nowMs} offset={offset}>
              <div className="flex gap-2">
                <Button
                  variant="outline"
                  size="sm"
                  className="min-h-11 flex-1 sm:min-h-9 sm:flex-none"
                  onClick={() => actions.end(admin, s)}
                >
                  <LogOut className="size-4" aria-hidden />
                  End session
                </Button>
                {!s.current && s.ipAddress && !s.addressBlocked && (
                  <Button
                    variant="outline"
                    size="sm"
                    className="min-h-11 flex-1 text-danger-deep sm:min-h-9 sm:flex-none"
                    onClick={() => actions.block(admin, s)}
                  >
                    <Ban className="size-4" aria-hidden />
                    Block address
                  </Button>
                )}
              </div>
            </SessionRow>
          ))}
        </ul>
      )}

      {admin.ended.length > 0 && (
        <details className="group border-t border-border">
          <summary className="flex min-h-11 cursor-pointer list-none items-center gap-2 px-4 text-[13px] font-medium text-muted-foreground sm:px-5 [&::-webkit-details-marker]:hidden">
            <ChevronDown className="size-4 transition-transform group-open:rotate-180" aria-hidden />
            Ended in the last 7 days ({admin.ended.length})
          </summary>
          <ul className="divide-y divide-border border-t border-border">
            {admin.ended.map((s) => (
              <SessionRow key={s.id} session={s} nowMs={nowMs} offset={offset} />
            ))}
          </ul>
        </details>
      )}
    </section>
  );
}

function SessionRow({
  session: s,
  nowMs,
  offset,
  children,
}: {
  session: AdminSession;
  nowMs: number;
  offset: number;
  children?: ReactNode;
}) {
  const place = placeOf(s);
  const DeviceIcon = s.client === "app" ? Smartphone : Monitor;
  return (
    <li className="flex flex-col gap-3 px-4 py-3.5 sm:flex-row sm:items-start sm:px-5">
      <DeviceIcon className="mt-0.5 hidden size-4 shrink-0 text-muted-foreground sm:block" aria-hidden />
      <div className="min-w-0 flex-1 space-y-1">
        <div className="flex flex-wrap items-center gap-2">
          <p className="min-w-0 break-words text-[13.5px] font-medium text-foreground">{s.deviceDetail ?? s.device}</p>
          <span className="text-[12px] text-muted-foreground">{METHOD[s.method] ?? s.method}</span>
          {s.current && <Badge tone="blue">This session</Badge>}
          {s.addressBlocked && <Badge tone="danger">Address blocked</Badge>}
        </div>
        <p className="flex flex-wrap items-center gap-x-3 gap-y-1 text-[12.5px] text-muted-foreground">
          <span className="font-mono text-foreground select-all">{s.ipAddress ?? "Address not kept"}</span>
          <span className="inline-flex min-w-0 items-center gap-1">
            <MapPin className="size-3.5 shrink-0" aria-hidden />
            {place ?? (s.placePending && s.ipAddress ? "Looking up…" : "Place unknown")}
          </span>
          {s.network && (
            <span className="inline-flex min-w-0 items-center gap-1 break-words">
              <Network className="size-3.5 shrink-0" aria-hidden />
              {s.network}
            </span>
          )}
        </p>
        <p className="text-[12px] text-muted-foreground">
          Signed in {formatInstantDateTime(s.startedAtUtc, offset)}
          {s.endedAtUtc
            ? ` · ended ${formatInstantDateTime(s.endedAtUtc, offset)}${s.endReason ? ` · ${s.endReason}` : ""}${
                s.endedBy ? ` (by ${s.endedBy})` : ""
              }`
            : ` · last seen ${formatRelative(s.lastSeenAtUtc, nowMs)}`}
        </p>
      </div>
      {children}
    </li>
  );
}
