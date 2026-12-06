"use client";

import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { FileText, Image as ImageIcon, Lock, Mic, RefreshCw, Search, Send, ShieldBan, ShieldCheck } from "lucide-react";
import Link from "next/link";
import { useEffect, useRef, useState } from "react";
import { toast } from "sonner";

import {
  blockWhatsAppNumber,
  getWhatsAppContacts,
  getWhatsAppThread,
  sendWhatsAppMessage,
  setWhatsAppControls,
  unblockWhatsAppNumber,
} from "@/api/endpoints";
import type {
  WhatsAppContactFilter,
  WhatsAppContactRow,
  WhatsAppSwitches,
  WhatsAppThreadMessage,
} from "@/api/types";
import { Badge } from "@/components/Badge";
import { Card } from "@/components/Card";
import { ConfirmDialog, type ConfirmRequest } from "@/components/ConfirmDialog";
import { Pager } from "@/components/Pager";
import { Segmented } from "@/components/Segmented";
import { LoadingView, StateView } from "@/components/StateView";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from "@/components/ui/sheet";
import { Switch } from "@/components/ui/switch";
import { Textarea } from "@/components/ui/textarea";
import { formatCount, formatInstantDateTime, formatRelative } from "@/lib/format";
import { haptic } from "@/lib/haptics";
import { cn } from "@/lib/utils";

/* The console's hand on the WhatsApp bot: its three switches, every contact, and a conversation read and answered.
 * Reading a conversation (the person's own words) and everything that changes something want a fresh unlock, and each
 * is in the audit log. The bot's own replies are never stored as words, so the thread shows what kind of thing went. */

const OFFSET_MINUTES = 60;
const REPLY_MAX = 1000;

const SWITCHES: { key: keyof Pick<WhatsAppSwitches, "answerMessages" | "chatReplies" | "reminders">; title: string; on: string; off: string }[] = [
  {
    key: "answerMessages",
    title: "Answer messages",
    on: "The bot answers everyone: hymns, transcriptions, chat. STOP and START always work.",
    off: "Paused: messages are kept and nothing is answered, except STOP and START.",
  },
  {
    key: "chatReplies",
    title: "AI chat replies",
    on: "Messages that are not a command, file, link or hymn get a reply written by Claude (or Gemini).",
    off: "Only the fixed replies in code. No message goes to Claude or Gemini.",
  },
  {
    key: "reminders",
    title: "Practice reminders",
    on: "People who asked get Doh's practice reminder on WhatsApp in their hour.",
    off: "No WhatsApp reminders are sent. People keep their setting for when it comes back.",
  },
];

/** The bot's switches. Each change wants a fresh unlock and is in the audit log. */
export function BotSwitches({ switches }: { switches: WhatsAppSwitches }) {
  const queryClient = useQueryClient();
  const [local, setLocal] = useState(switches);
  useEffect(() => setLocal(switches), [switches]);

  const save = useMutation({
    mutationFn: setWhatsAppControls,
    onMutate: (change) => setLocal((s) => ({ ...s, ...change })),
    onSuccess: (next) => {
      setLocal(next);
      toast.success("WhatsApp switches saved");
      void queryClient.invalidateQueries({ queryKey: ["whatsapp-analytics"] });
    },
    onError: (error) => {
      setLocal(switches);
      toast.error("Not saved", { description: error instanceof Error ? error.message : undefined });
    },
  });

  return (
    <Card
      title="Bot switches"
      hint={
        local.updatedAtUtc
          ? `Last changed ${formatInstantDateTime(local.updatedAtUtc, OFFSET_MINUTES)}${local.updatedByEmail ? ` by ${local.updatedByEmail}` : ""}.`
          : "Everything is on. Each change asks you to confirm it is you."
      }
    >
      <ul className="divide-y divide-border-light">
        {SWITCHES.map((s) => {
          const on = local[s.key];
          return (
            <li key={s.key} className="flex items-start justify-between gap-4 py-3 first:pt-0 last:pb-0">
              <div className="min-w-0">
                <p className="text-sm font-medium text-foreground">
                  {s.title}
                  {!on && (
                    <span className="ml-2 inline-block align-middle">
                      <Badge tone="warning">Off</Badge>
                    </span>
                  )}
                </p>
                <p className="mt-0.5 text-[12.5px] leading-relaxed text-muted-foreground">{on ? s.on : s.off}</p>
              </div>
              <Switch
                checked={on}
                disabled={save.isPending}
                aria-label={s.title}
                onCheckedChange={(checked) => {
                  haptic("tap");
                  save.mutate({ [s.key]: checked });
                }}
              />
            </li>
          );
        })}
      </ul>
    </Card>
  );
}

const FILTERS: { value: WhatsAppContactFilter; label: string }[] = [
  { value: "all", label: "All" },
  { value: "window", label: "Can write" },
  { value: "linked", label: "Linked" },
  { value: "blocked", label: "Blocked" },
  { value: "stopped", label: "Sent STOP" },
];

function ContactBadges({ c }: { c: WhatsAppContactRow }) {
  return (
    <div className="flex flex-wrap gap-1">
      {c.blocked && <Badge tone="danger">Blocked</Badge>}
      {c.optedOut && <Badge tone="warning">Sent STOP</Badge>}
      {!c.blocked && !c.optedOut && c.inWindow && <Badge tone="success">Can write</Badge>}
      {c.userId ? <Badge tone="blue">Linked</Badge> : <Badge>Not linked</Badge>}
    </div>
  );
}

/** Every contact, searchable, each opening its conversation. */
export function ContactsCard({ onOpen }: { onOpen: (contactId: string) => void }) {
  const [typed, setTyped] = useState("");
  const [search, setSearch] = useState("");
  const [filter, setFilter] = useState<WhatsAppContactFilter>("all");
  const [page, setPage] = useState(1);
  const now = Date.now();

  useEffect(() => {
    const timer = window.setTimeout(() => {
      setSearch(typed.trim());
      setPage(1);
    }, 300);
    return () => window.clearTimeout(timer);
  }, [typed]);

  const state = useQuery({
    queryKey: ["whatsapp-contacts", search, filter, page],
    queryFn: ({ signal }) => getWhatsAppContacts({ ...(search ? { search } : {}), filter, page, pageSize: 20 }, signal),
    placeholderData: keepPreviousData,
  });

  return (
    <Card
      title="Contacts"
      hint="Everyone who has written to the number, newest first. Open one to read and answer; each look is in the audit log."
      bleed
      fold={false}
    >
      <div className="flex flex-col gap-3 px-5 pb-4 sm:flex-row sm:items-center sm:justify-between">
        <label className="relative block w-full sm:max-w-xs">
          <Search className="pointer-events-none absolute left-3 top-1/2 size-4 -translate-y-1/2 text-faint" aria-hidden="true" />
          <span className="sr-only">Search contacts</span>
          <Input
            value={typed}
            onChange={(e) => setTyped(e.target.value)}
            placeholder="Name, number's digits or account"
            className="h-9 pl-9 text-[16px] sm:text-sm"
          />
        </label>
        <div className="-mx-1 overflow-x-auto px-1">
          <Segmented
            label="Which contacts"
            options={FILTERS}
            value={filter}
            onChange={(next) => {
              setFilter(next);
              setPage(1);
            }}
          />
        </div>
      </div>
      <StateView state={state} loadingLabel="Loading contacts">
        {(data) =>
          data.items.length === 0 ? (
            <p className="px-5 pb-5 text-sm text-muted-foreground">
              {search || filter !== "all" ? "No contact matches." : "Nobody has written yet."}
            </p>
          ) : (
            <>
              <ul className="divide-y divide-border-light border-t border-border-light">
                {data.items.map((c) => (
                  <li key={c.id}>
                    <button
                      type="button"
                      onClick={() => {
                        haptic("tap");
                        onOpen(c.id);
                      }}
                      className="flex w-full items-center gap-3 px-5 py-3 text-left transition-colors hover:bg-accent/60 focus-visible:bg-accent/60 focus-visible:outline-none"
                    >
                      <span
                        aria-hidden="true"
                        className="flex size-9 shrink-0 items-center justify-center rounded-full bg-[#25D366]/12 text-[13px] font-semibold text-[#128C7E] dark:text-[#5BE38E]"
                      >
                        {(c.name || "W").trim().charAt(0).toUpperCase()}
                      </span>
                      <span className="min-w-0 flex-1">
                        <span className="block truncate text-sm font-medium text-foreground">
                          {c.name || "WhatsApp user"}
                          {c.accountName && <span className="ml-1.5 font-normal text-faint">· {c.accountName}</span>}
                        </span>
                        <span className="block truncate text-[12px] tabular-nums text-faint">
                          {c.number ?? "Username only"} · {formatCount(c.messages)} messages
                          {c.lastInboundAtUtc ? ` · last wrote ${formatRelative(c.lastInboundAtUtc, now)}` : ""}
                        </span>
                      </span>
                      <span className="hidden shrink-0 sm:block">
                        <ContactBadges c={c} />
                      </span>
                    </button>
                  </li>
                ))}
              </ul>
              <Pager
                page={data.page}
                pageSize={data.pageSize}
                totalCount={data.totalCount}
                totalPages={data.totalPages}
                busy={state.isFetching}
                onPage={setPage}
              />
            </>
          )
        }
      </StateView>
    </Card>
  );
}

/** What the bot sent, in the console's words (the words themselves are never kept). */
const OUT_KINDS: Record<string, string> = {
  admin: "From the team",
  welcome: "Welcome",
  help: "Help",
  link: "Account link",
  writing: "Writing it",
  sheet: "Sheet",
  sheet_pdf: "Sheet PDF",
  hymn: "Hymn",
  hymn_none: "No hymn found",
  hymn_match: "Hymn book version",
  hymn_pdf: "Hymn PDF",
  part_track: "Part track",
  playback: "Playback",
  ready_template: "Ready (template)",
  reminder: "Reminder",
  reminder_template: "Reminder (template)",
  refused: "Refused",
  job_failed: "Job failed",
  slow_down: "Slow down",
  chat_claude: "Chat reply (Claude)",
  chat_gemini: "Chat reply (Gemini)",
  chat_rules: "Chat reply (rules)",
  chat_limit: "Day's chat limit",
};

function MediaLine({ m }: { m: WhatsAppThreadMessage }) {
  const Icon = m.isVoice || m.kind === "audio" ? Mic : m.kind === "image" ? ImageIcon : FileText;
  const what = m.isVoice ? "Voice note" : m.kind === "audio" ? "Audio" : m.kind === "image" ? "Photo" : m.kind === "document" ? "Document" : null;
  if (!what) return null;
  return (
    <span className="flex items-center gap-1.5 text-[12.5px] font-medium">
      <Icon className="size-3.5" aria-hidden="true" />
      {what}
      {m.fileName && <span className="truncate font-normal opacity-75">{m.fileName}</span>}
    </span>
  );
}

function Bubble({ m }: { m: WhatsAppThreadMessage }) {
  const mine = m.direction === "out";
  const fromTeam = m.kind === "admin";
  return (
    <li className={cn("flex", mine ? "justify-end" : "justify-start")}>
      <div
        className={cn(
          "max-w-[85%] rounded-[14px] px-3 py-2 text-[13.5px] leading-relaxed shadow-xs",
          mine
            ? fromTeam
              ? "rounded-br-[4px] bg-primary text-primary-foreground"
              : "rounded-br-[4px] border border-border-light bg-muted/60 text-muted-foreground"
            : "rounded-bl-[4px] border border-border bg-card text-foreground",
        )}
      >
        {mine && !fromTeam ? (
          <p className="text-[12.5px] italic">
            Bot sent: {OUT_KINDS[m.kind] ?? m.kind}
            {m.hasJob ? " · transcription" : ""}
          </p>
        ) : (
          <>
            <MediaLine m={m} />
            {m.text ? <p className="whitespace-pre-wrap break-words">{m.text}</p> : null}
            {!m.text && m.kind === "text" && <p className="italic opacity-70">(no words)</p>}
            {!m.text && !["text", "audio", "image", "document"].includes(m.kind) && <p className="italic opacity-70">{m.kind}</p>}
          </>
        )}
        <p className={cn("mt-1 text-[10.5px] tabular-nums", mine && fromTeam ? "text-primary-foreground/75" : "text-faint")}>
          {formatInstantDateTime(m.atUtc, OFFSET_MINUTES)}
          {m.hasJob && m.direction === "in" ? " · transcribed" : ""}
          {m.error ? ` · not answered: ${m.error}` : ""}
        </p>
      </div>
    </li>
  );
}

/** A conversation in a side sheet: the person's words, what the bot sent, a reply box inside the 24-hour window, and Block. */
export function ConversationSheet({ contactId, onClose }: { contactId: string | null; onClose: () => void }) {
  const queryClient = useQueryClient();
  const [text, setText] = useState("");
  const [confirm, setConfirm] = useState<ConfirmRequest | null>(null);
  const endRef = useRef<HTMLDivElement>(null);

  const state = useQuery({
    queryKey: ["whatsapp-thread", contactId],
    queryFn: ({ signal }) => getWhatsAppThread(contactId!, signal),
    enabled: contactId !== null,
    // Every read is audited, so the thread is read when opened and on Refresh, never on a timer.
    refetchOnWindowFocus: false,
    staleTime: Infinity,
    gcTime: 0,
    retry: false,
  });

  useEffect(() => {
    setText("");
  }, [contactId]);

  useEffect(() => {
    if (state.data) endRef.current?.scrollIntoView({ block: "end" });
  }, [state.data]);

  const refreshAll = () => {
    void queryClient.invalidateQueries({ queryKey: ["whatsapp-contacts"] });
    void queryClient.invalidateQueries({ queryKey: ["whatsapp-analytics"] });
  };

  const send = useMutation({
    mutationFn: (words: string) => sendWhatsAppMessage(contactId!, words),
    onSuccess: (message) => {
      setText("");
      haptic("success");
      toast.success("Sent on WhatsApp");
      queryClient.setQueryData(["whatsapp-thread", contactId], (old: typeof state.data) =>
        old ? { ...old, messages: [...old.messages, message] } : old,
      );
      refreshAll();
    },
    onError: (error) => toast.error("Not sent", { description: error instanceof Error ? error.message : undefined }),
  });

  const contact = state.data?.contact;

  const askBlock = () =>
    contact &&
    setConfirm({
      title: "Block this number",
      tone: "danger",
      body: (
        <>
          <p>
            The bot stops answering <span className="font-semibold text-foreground">{contact.name || contact.number || "this contact"}</span>{" "}
            and sends them nothing: no replies, sheets, reminders or codes. Their messages are still kept.
          </p>
          <p>They are not told. You can unblock them here at any time.</p>
        </>
      ),
      confirmLabel: "Block",
      noteLabel: "Why (kept with the block and in the audit log)",
      noteRequired: true,
      noteMaxLength: 300,
      confirmIdentity: true,
      onConfirm: async (note) => {
        await blockWhatsAppNumber(contact.id, note ?? "");
        toast.success("Number blocked");
        void state.refetch();
        refreshAll();
      },
    });

  const askUnblock = () =>
    contact &&
    setConfirm({
      title: "Unblock this number",
      body: <p>The bot answers them again from their next message.</p>,
      confirmLabel: "Unblock",
      confirmIdentity: true,
      onConfirm: async () => {
        await unblockWhatsAppNumber(contact.id);
        toast.success("Number unblocked");
        void state.refetch();
        refreshAll();
      },
    });

  const trimmed = text.trim();
  const canWrite = contact && !contact.blocked && !contact.optedOut && contact.inWindow;

  return (
    <Sheet open={contactId !== null} onOpenChange={(open) => !open && onClose()}>
      <SheetContent className="flex w-full flex-col gap-0 p-0 sm:max-w-lg">
        <SheetHeader className="border-b border-border px-5 pb-4 pt-5">
          <SheetTitle className="pr-8">{contact ? contact.name || "WhatsApp user" : "Conversation"}</SheetTitle>
          <SheetDescription asChild>
            <div className="space-y-2">
              {contact ? (
                <>
                  <p className="tabular-nums">
                    {contact.number ?? "Username only"}
                    {contact.userId && (
                      <>
                        {" · "}
                        <Link href={`/users/${contact.userId}`} className="text-brand hover:underline">
                          {contact.accountName || contact.accountEmail || "Account"}
                        </Link>
                      </>
                    )}
                  </p>
                  <ContactBadges c={contact} />
                </>
              ) : (
                <p className="flex items-center gap-1.5">
                  <Lock className="size-3.5" aria-hidden="true" /> Their words are shown after you confirm it is you; each look is in the audit log.
                </p>
              )}
            </div>
          </SheetDescription>
          {contact && (
            <div className="mt-3 flex flex-wrap gap-2">
              <Button type="button" variant="outline" size="sm" onClick={() => void state.refetch()} disabled={state.isFetching}>
                <RefreshCw className={cn("size-3.5", state.isFetching && "animate-spin")} aria-hidden="true" />
                Refresh
              </Button>
              {contact.blocked ? (
                <Button type="button" variant="outline" size="sm" onClick={askUnblock}>
                  <ShieldCheck className="size-3.5" aria-hidden="true" />
                  Unblock
                </Button>
              ) : (
                <Button type="button" variant="outline" size="sm" onClick={askBlock} className="text-destructive hover:text-destructive">
                  <ShieldBan className="size-3.5" aria-hidden="true" />
                  Block
                </Button>
              )}
            </div>
          )}
        </SheetHeader>

        <div className="min-h-0 flex-1 overflow-y-auto bg-muted/30 px-4 py-4">
          {state.isPending ? (
            <LoadingView label="Loading the conversation" rows={6} />
          ) : (
            <StateView state={state} loadingLabel="Loading the conversation">
              {(thread) => (
                <>
                  {thread.truncated && (
                    <p className="mb-3 text-center text-[11.5px] text-faint">Showing the latest 200 messages.</p>
                  )}
                  {thread.messages.length === 0 ? (
                    <p className="text-center text-sm text-muted-foreground">No messages kept.</p>
                  ) : (
                    <ul className="space-y-2">
                      {thread.messages.map((m) => (
                        <Bubble key={m.id} m={m} />
                      ))}
                    </ul>
                  )}
                  <div ref={endRef} />
                </>
              )}
            </StateView>
          )}
        </div>

        {contact && (
          <div className="border-t border-border bg-card px-4 py-3">
            {contact.blocked ? (
              <p className="text-[12.5px] text-muted-foreground">
                Blocked{contact.blockedAtUtc ? ` ${formatInstantDateTime(contact.blockedAtUtc, OFFSET_MINUTES)}` : ""}
                {contact.blockedReason ? `: ${contact.blockedReason}` : ""}. Unblock to write to them.
              </p>
            ) : contact.optedOut ? (
              <p className="text-[12.5px] text-muted-foreground">They sent STOP. Nothing can be sent until they send START.</p>
            ) : !contact.inWindow ? (
              <p className="text-[12.5px] text-muted-foreground">
                Their last message was more than 24 hours ago, so WhatsApp only lets us write once they message again.
              </p>
            ) : (
              <form
                onSubmit={(e) => {
                  e.preventDefault();
                  if (trimmed && !send.isPending) send.mutate(trimmed);
                }}
                className="flex items-end gap-2"
              >
                <label className="min-w-0 flex-1">
                  <span className="sr-only">Message</span>
                  <Textarea
                    value={text}
                    onChange={(e) => setText(e.target.value.slice(0, REPLY_MAX))}
                    onKeyDown={(e) => {
                      if (e.key === "Enter" && (e.metaKey || e.ctrlKey)) {
                        e.preventDefault();
                        if (trimmed && !send.isPending) send.mutate(trimmed);
                      }
                    }}
                    rows={2}
                    placeholder="Write as NoteFusion…"
                    className="max-h-40 min-h-[44px] resize-none text-[16px] sm:text-sm"
                  />
                  <span className="mt-1 block text-[11px] text-faint">
                    Sent from the bot's number as you write it. {text.length}/{REPLY_MAX}
                  </span>
                </label>
                <Button type="submit" disabled={!canWrite || !trimmed || send.isPending} className="mb-5 h-11 gap-1.5">
                  <Send className="size-4" aria-hidden="true" />
                  Send
                </Button>
              </form>
            )}
          </div>
        )}
      </SheetContent>
      <ConfirmDialog request={confirm} onClose={() => setConfirm(null)} />
    </Sheet>
  );
}
