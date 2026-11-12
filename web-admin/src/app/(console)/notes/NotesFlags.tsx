"use client";

import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Eye, MessageSquare, MessageSquareOff, TimerReset } from "lucide-react";
import Link from "next/link";
import { useEffect, useState } from "react";
import { toast } from "sonner";

import { blockNotes, clearNotesPause, getNotesDeclined, getNotesFlags, unblockNotes } from "@/api/endpoints";
import type { NotesDeclined, NotesFlag } from "@/api/types";
import { Badge } from "@/components/Badge";
import { Card } from "@/components/Card";
import { ConfirmDialog, type ConfirmRequest } from "@/components/ConfirmDialog";
import {
  blockNotesRequest,
  clearNotesPauseRequest,
  readDeclinedRequest,
  unblockNotesRequest,
} from "@/components/NotesRequests";
import { StateView } from "@/components/StateView";
import { Button } from "@/components/ui/button";
import { getLockState, subscribe } from "@/lib/adminLock";
import { formatCount, formatInstantDate, formatInstantDateTime, formatRelative } from "@/lib/format";
import { getReportingOffset } from "@/lib/reporting";

/*
 * Notes misuse: the accounts Claude declined requests from in the last 30 days, and any Notes is switched off on. Names
 * and counts only; the words of the declined requests are read one account at a time, after confirming it is you, and
 * each read is in the audit log. Nothing read is kept: hidden, it is gone from the page, and it hides itself after
 * two minutes or the moment the console locks, so words are never left on an unattended screen.
 */

/** How long the declined requests' words stay on screen once read. */
const SHOWN_FOR_MS = 2 * 60_000;

const BUTTON = "min-h-11 gap-1.5 sm:min-h-9";
const DANGER = "border-danger/40 text-danger-deep hover:bg-danger/10 hover:text-danger-deep";

export function NotesFlags() {
  const queryClient = useQueryClient();
  const state = useQuery({ queryKey: ["notes-flags"], queryFn: ({ signal }) => getNotesFlags(signal) });
  const [confirm, setConfirm] = useState<ConfirmRequest | null>(null);
  const [read, setRead] = useState<{ userId: string; rows: NotesDeclined[] } | null>(null);

  useEffect(() => {
    if (!read) return;
    const timer = setTimeout(() => setRead(null), SHOWN_FOR_MS);
    const unsubscribe = subscribe(() => {
      if (getLockState().locked) setRead(null);
    });
    return () => {
      clearTimeout(timer);
      unsubscribe();
    };
  }, [read]);

  const done = (message: string) => {
    toast.success(message);
    void queryClient.invalidateQueries({ queryKey: ["notes-flags"] });
  };

  return (
    <Card
      title="Needs a look"
      hint="Accounts Claude declined requests from in the last 30 days, and any Notes is switched off on. Notes pauses an account by itself when Claude declines too many of its requests in 24 hours (Assistant__DeclinedPausesAt), never an admin's."
    >
      <StateView state={state} loadingLabel="Loading who needs a look">
        {(rows) =>
          rows.length === 0 ? (
            <p className="text-[13px] text-muted-foreground">No one: Claude declined no requests in the last 30 days.</p>
          ) : (
            <ul className="divide-y">
              {rows.map((f) => (
                <FlagRow
                  key={f.userId}
                  flag={f}
                  declined={read?.userId === f.userId ? read.rows : null}
                  onHide={() => setRead(null)}
                  ask={setConfirm}
                  onRead={async () => setRead({ userId: f.userId, rows: await getNotesDeclined(f.userId) })}
                  done={done}
                />
              ))}
            </ul>
          )
        }
      </StateView>
      <ConfirmDialog request={confirm} onClose={() => setConfirm(null)} />
    </Card>
  );
}

function FlagRow({
  flag: f,
  declined,
  onHide,
  ask,
  onRead,
  done,
}: {
  flag: NotesFlag;
  /** The declined requests, while they are shown. */
  declined: NotesDeclined[] | null;
  onHide: () => void;
  ask: (request: ConfirmRequest) => void;
  onRead: () => Promise<void>;
  done: (message: string) => void;
}) {
  const offset = getReportingOffset();
  const who = f.name || f.email;
  const until = f.paused && f.pausedUntilUtc ? formatInstantDateTime(f.pausedUntilUtc, offset) : null;

  return (
    <li className="py-3 first:pt-0 last:pb-0">
      <div className="flex flex-col gap-2 sm:flex-row sm:items-start sm:gap-4">
        <div className="min-w-0 flex-1">
          <div className="flex flex-wrap items-center gap-2">
            <Link href={`/users/${f.userId}`} className="truncate font-semibold text-foreground hover:text-brand">
              {who}
            </Link>
            {f.paused && <Badge tone="warning">Paused</Badge>}
            {f.blocked && <Badge tone="danger">Blocked</Badge>}
          </div>
          {f.name && <p className="truncate text-xs text-muted-foreground">{f.email}</p>}
          <p className="mt-1 text-[13px] text-foreground">
            {formatCount(f.declined24h)} declined in 24 h · {formatCount(f.declined30d)} in 30 days
            {f.lastDeclinedAtUtc && (
              <span className="text-muted-foreground"> · last {formatRelative(f.lastDeclinedAtUtc, Date.now())}</span>
            )}
          </p>
          {until && <p className="mt-0.5 text-xs text-muted-foreground">Paused until {until}</p>}
          {f.blocked && f.reason && (
            <p className="mt-0.5 text-xs text-muted-foreground [overflow-wrap:anywhere]">Blocked: {f.reason}</p>
          )}
        </div>
        <div className="flex shrink-0 flex-wrap gap-2">
          {declined ? (
            <Button size="sm" variant="ghost" className={BUTTON} onClick={onHide}>
              Hide
            </Button>
          ) : (
            <Button
              size="sm"
              variant="outline"
              className={BUTTON}
              disabled={f.declined30d === 0}
              onClick={() => ask(readDeclinedRequest(who, onRead))}
            >
              <Eye aria-hidden />
              View declined
            </Button>
          )}
          {f.blocked ? (
            <Button
              size="sm"
              variant="outline"
              className={BUTTON}
              onClick={() =>
                ask(
                  unblockNotesRequest(who, f.paused, async () => {
                    await unblockNotes(f.userId);
                    done("Notes is on again for this account.");
                  }),
                )
              }
            >
              <MessageSquare aria-hidden />
              Unblock
            </Button>
          ) : (
            <Button
              size="sm"
              variant="outline"
              className={`${BUTTON} ${DANGER}`}
              onClick={() =>
                ask(
                  blockNotesRequest(who, async (reason) => {
                    await blockNotes(f.userId, reason);
                    done("Notes is switched off for this account.");
                  }),
                )
              }
            >
              <MessageSquareOff aria-hidden />
              Block
            </Button>
          )}
          {f.paused && (
            <Button
              size="sm"
              variant="outline"
              className={BUTTON}
              onClick={() =>
                ask(
                  clearNotesPauseRequest(who, async () => {
                    await clearNotesPause(f.userId);
                    done("Pause cleared.");
                  }),
                )
              }
            >
              <TimerReset aria-hidden />
              Clear pause
            </Button>
          )}
        </div>
      </div>
      {declined && <DeclinedList rows={declined} offset={offset} />}
    </li>
  );
}

/** The requests Claude declined, newest first: their words, or that the member deleted the conversation. */
function DeclinedList({ rows, offset }: { rows: NotesDeclined[]; offset: number }) {
  if (rows.length === 0) {
    return <p className="mt-3 text-[13px] text-muted-foreground">No requests declined in the last 30 days.</p>;
  }
  return (
    <>
      <ol className="mt-3 space-y-2">
        {rows.map((d) => (
          <li key={d.turnId} className="rounded-[8px] border border-border px-3 py-2.5">
            <p className="text-[11px] text-muted-foreground">
              {formatInstantDateTime(d.atUtc, offset)} · conversation started{" "}
              {formatInstantDate(d.conversationStartedAtUtc, offset)}
            </p>
            {d.removed ? (
              <p className="mt-1 text-[13px] italic text-muted-foreground">Removed by the member</p>
            ) : (
              <p className="mt-1 whitespace-pre-wrap text-[13px] text-foreground [overflow-wrap:anywhere]">{d.text ?? ""}</p>
            )}
          </li>
        ))}
      </ol>
      <p className="mt-2 text-[11px] text-muted-foreground">Hidden again after 2 minutes, or when the console locks.</p>
    </>
  );
}
