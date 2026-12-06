"use client";

import { useQuery, useQueryClient } from "@tanstack/react-query";
import { ArrowLeft, CheckCircle2, ExternalLink, Globe, ImagePlus, Loader2, MessageCircle, RotateCcw, Send, Smartphone, Sparkles, X } from "lucide-react";
import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { type FormEvent, type KeyboardEvent, useEffect, useRef, useState } from "react";
import { toast } from "sonner";

import { ApiError } from "@/api/client";
import {
  draftSupportReply,
  getSupportInbox,
  getSupportPicture,
  getSupportThread,
  replySupport,
  replySupportWithPicture,
  sendSupportTyping,
  setSupportClosed,
} from "@/api/endpoints";
import type { SupportMessage, SupportRow, SupportThread } from "@/api/types";
import { PageHeader } from "@/components/PageHeader";
import { EmptyView, ErrorView, LoadingView } from "@/components/StateView";
import { Button } from "@/components/ui/button";
import { formatInstantDateTime, formatRelative } from "@/lib/format";
import { lastSeen, linkParts } from "@/lib/chatText";
import { followLiveFeed, followSupportTyping } from "@/lib/liveFeed";
import { getReportingOffset } from "@/lib/reporting";
import { cn } from "@/lib/utils";
import { CountryCode } from "@/components/CountryFlag";

const SOURCES: Record<string, string> = { site: "Website", web: "Web app", app: "Phone" };

/** What the API takes; anything else is refused there too (it reads the bytes, not the name or type). */
const PICTURE_TYPES = ["image/jpeg", "image/png", "image/webp"];
const PICTURE_MAX_BYTES = 5 * 1024 * 1024;

/** How long "typing…" shows after the customer's last note (their chat sends one every 3 s while they type). */
const TYPING_SHOWN_MS = 6_000;
/** Our own notes to their chat, at most this often while the reply box is typed in. */
const TYPING_EVERY_MS = 3_000;

/**
 * Live support: every customer thread (the website's chat, the web app's and the phone's), unread first, and the open
 * thread with a reply box. Both follow the live feed's `support` event, so a customer's message shows the moment it is
 * sent; an answer reaches their open chat at once, or their phone and web app by push.
 */
export function SupportView() {
  const params = useSearchParams();
  const router = useRouter();
  const queryClient = useQueryClient();
  const selected = params.get("c");

  const inbox = useQuery({ queryKey: ["support-inbox"], queryFn: ({ signal }) => getSupportInbox(signal) });
  const thread = useQuery({
    queryKey: ["support-thread", selected],
    queryFn: ({ signal }) => getSupportThread(selected!, signal),
    enabled: selected !== null,
  });

  useEffect(
    () =>
      followLiveFeed(() => {
        void queryClient.invalidateQueries({ queryKey: ["support-inbox"] });
        void queryClient.invalidateQueries({ queryKey: ["support-thread"] });
        void queryClient.invalidateQueries({ queryKey: ["support-unread"] });
      }, "support"),
    [queryClient],
  );

  // Customers typing, by thread: shown for a few seconds after each note, gone when their message lands.
  const [typing, setTyping] = useState<Record<string, number>>({});
  useEffect(
    () =>
      followSupportTyping((id) => {
        setTyping((t) => ({ ...t, [id]: Date.now() + TYPING_SHOWN_MS }));
        setTimeout(() => setTyping((t) => (t[id] !== undefined && t[id] <= Date.now() ? omit(t, id) : t)), TYPING_SHOWN_MS + 50);
      }),
    [],
  );
  const landed = selected ? thread.data?.messages.length : undefined;
  useEffect(() => {
    if (selected) setTyping((t) => (t[selected] !== undefined ? omit(t, selected) : t));
  }, [selected, landed]);
  const isTyping = (id: string) => (typing[id] ?? 0) > Date.now();

  const open = (id: string | null) => router.replace(id ? `/support?c=${id}` : "/support", { scroll: false });

  return (
    <>
      <PageHeader title="Support" subtitle="Customers’ messages from the website, the web app and the phone, live." breadcrumb={["Dashboard", "Support"]} />
      <div className="grid min-h-[60dvh] gap-4 lg:grid-cols-[minmax(260px,340px)_1fr]">
        <section className={cn("nf-panel overflow-hidden", selected && "hidden lg:block")} aria-label="Conversations">
          {inbox.isPending ? (
            <LoadingView label="Loading conversations" />
          ) : inbox.isError ? (
            <ErrorView error={inbox.error} onRetry={() => void inbox.refetch()} />
          ) : inbox.data.length === 0 ? (
            <EmptyView message="No conversations yet" hint="Messages from the chat button on the website, the web app and the phone land here." icon={MessageCircle} />
          ) : (
            <ul className="divide-y divide-border">
              {inbox.data.map((row) => (
                <ConversationRow key={row.id} row={row} active={row.id === selected} typing={isTyping(row.id)} onOpen={() => open(row.id)} />
              ))}
            </ul>
          )}
        </section>

        <section className={cn("nf-panel flex min-h-[60dvh] flex-col", !selected && "hidden lg:flex")} aria-label="Conversation">
          {!selected ? (
            <EmptyView message="Pick a conversation" hint="New messages show here as they are sent." icon={MessageCircle} />
          ) : thread.isPending ? (
            <LoadingView label="Loading the conversation" />
          ) : thread.isError ? (
            <ErrorView error={thread.error} onRetry={() => void thread.refetch()} />
          ) : (
            <Thread thread={thread.data} customerTyping={isTyping(thread.data.id)} onBack={() => open(null)} />
          )}
        </section>
      </div>
    </>
  );
}

function omit(t: Record<string, number>, id: string): Record<string, number> {
  const { [id]: _gone, ...rest } = t;
  return rest;
}

/** A message's words with its web addresses as links that open in a new tab (http and https only). */
function Linked({ text, onBlue }: { text: string; onBlue: boolean }) {
  return (
    <>
      {linkParts(text).map((part, i) =>
        part.href ? (
          <a
            key={i}
            href={part.href}
            target="_blank"
            rel="noopener noreferrer nofollow ugc"
            className={cn("break-all underline underline-offset-2", onBlue ? "text-white" : "text-brand")}
          >
            {part.text}
          </a>
        ) : (
          <span key={i}>{part.text}</span>
        ),
      )}
    </>
  );
}

function ConversationRow({ row, active, typing, onOpen }: { row: SupportRow; active: boolean; typing: boolean; onOpen: () => void }) {
  return (
    <li>
      <button
        type="button"
        onClick={onOpen}
        className={cn(
          "flex w-full flex-col gap-1 px-4 py-3 text-left transition-colors hover:bg-sidebar-accent",
          active && "bg-sidebar-accent",
          row.closed && "opacity-60",
        )}
      >
        <span className="flex items-center gap-2">
          {row.unread && <span className="size-2 shrink-0 rounded-full bg-brand" aria-label="Unread" />}
          <span className={cn("truncate text-[13.5px] text-foreground", row.unread ? "font-semibold" : "font-medium")}>{row.name}</span>
          <span className="ml-auto shrink-0 text-[11.5px] text-faint">{formatRelative(row.lastMessageAtUtc, Date.now())}</span>
        </span>
        <span className={cn("truncate text-[12.5px]", typing ? "font-medium text-brand" : "text-muted-foreground")}>
          {typing ? "typing…" : (
            <>
              {row.lastFromAdmin && "You: "}
              {row.lastMessage ?? ""}
            </>
          )}
        </span>
        <span className="text-[11px] text-faint">
          {SOURCES[row.source] ?? row.source}
          {row.closed && " · Closed"}
        </span>
      </button>
    </li>
  );
}

function Thread({ thread, customerTyping, onBack }: { thread: SupportThread; customerTyping: boolean; onBack: () => void }) {
  const queryClient = useQueryClient();
  const [draft, setDraft] = useState("");
  const [sending, setSending] = useState(false);
  const [drafting, setDrafting] = useState(false);
  const [notes, setNotes] = useState("");
  const [picture, setPicture] = useState<{ file: File; url: string } | null>(null);
  const fileInput = useRef<HTMLInputElement | null>(null);
  const typedAt = useRef(0);
  const end = useRef<HTMLDivElement | null>(null);
  const last = thread.messages[thread.messages.length - 1];
  const awaitingReply = !!last && !last.fromAdmin;

  useEffect(() => {
    end.current?.scrollIntoView({ block: "end" });
  }, [thread.messages.length, customerTyping]);

  /** Their open chat shows "… is typing", told at most every 3 s while the reply box is typed in. */
  function typed(next: string) {
    setDraft(next);
    const now = Date.now();
    if (!next.trim() || now - typedAt.current < TYPING_EVERY_MS) return;
    typedAt.current = now;
    sendSupportTyping(thread.id).catch(() => {});
  }

  const refresh = () => {
    void queryClient.invalidateQueries({ queryKey: ["support-thread", thread.id] });
    void queryClient.invalidateQueries({ queryKey: ["support-inbox"] });
  };

  useEffect(() => () => {
    if (picture) URL.revokeObjectURL(picture.url);
  }, [picture]);

  function choose(file: File | null) {
    if (!file) return setPicture(null);
    if (!PICTURE_TYPES.includes(file.type)) return void toast.error("Send a JPEG, PNG or WebP picture.");
    if (file.size > PICTURE_MAX_BYTES) return void toast.error("That picture is over 5 MB.");
    setPicture({ file, url: URL.createObjectURL(file) });
  }

  async function send(event?: FormEvent) {
    event?.preventDefault();
    const body = draft.trim();
    if ((!body && !picture) || sending) return;
    setSending(true);
    try {
      if (picture) await replySupportWithPicture(thread.id, picture.file, body);
      else await replySupport(thread.id, body);
      setDraft("");
      setNotes("");
      setPicture(null);
      refresh();
    } catch (err) {
      toast.error(err instanceof ApiError ? err.message : "Couldn’t send that. Try again.");
    } finally {
      setSending(false);
    }
  }

  /** Claude's draft goes into the reply box to be read, edited and sent; what to check first shows above it. */
  async function draftReply() {
    if (drafting) return;
    setDrafting(true);
    try {
      const d = await draftSupportReply(thread.id);
      setDraft(d.reply);
      setNotes(d.notes);
    } catch (err) {
      toast.error(err instanceof ApiError ? err.message : "Couldn’t draft a reply. Try again.");
    } finally {
      setDrafting(false);
    }
  }

  function onKey(event: KeyboardEvent<HTMLTextAreaElement>) {
    if (event.key === "Enter" && !event.shiftKey) {
      event.preventDefault();
      void send();
    }
  }

  async function toggleClosed() {
    try {
      await setSupportClosed(thread.id, !thread.closed);
      refresh();
    } catch {
      toast.error("Couldn’t change that. Try again.");
    }
  }

  const offset = getReportingOffset();
  return (
    <>
      <header className="flex flex-wrap items-center gap-3 border-b border-border px-4 py-3">
        <Button variant="ghost" size="sm" className="lg:hidden" onClick={onBack} aria-label="Back to conversations">
          <ArrowLeft className="size-4" aria-hidden />
        </Button>
        <div className="min-w-0 flex-1">
          <p className="truncate text-[14px] font-semibold text-foreground">
            {thread.name}
            {thread.isPro && <span className="ml-2 rounded-[5px] bg-brand/10 px-1.5 py-px text-[10.5px] font-medium text-brand-deep">Pro</span>}
          </p>
          <p className="flex flex-wrap items-center gap-x-2 text-[12px] text-muted-foreground">
            {thread.source === "app" ? <Smartphone className="size-3.5" aria-hidden /> : <Globe className="size-3.5" aria-hidden />}
            {SOURCES[thread.source] ?? thread.source}
            {thread.path && <span className="truncate">· {thread.path}</span>}
            {thread.country && <span>· <CountryCode code={thread.country} /></span>}
            {thread.email && <a className="underline" href={`mailto:${thread.email}`}>{thread.email}</a>}
          </p>
          <Presence thread={thread} typing={customerTyping} />
        </div>
        {thread.userId && (
          <Button asChild variant="ghost" size="sm">
            <Link href={`/users/${thread.userId}`}>
              Account <ExternalLink className="size-3.5" aria-hidden />
            </Link>
          </Button>
        )}
        <Button variant="ghost" size="sm" onClick={() => void toggleClosed()}>
          {thread.closed ? <RotateCcw className="size-4" aria-hidden /> : <CheckCircle2 className="size-4" aria-hidden />}
          {thread.closed ? "Reopen" : "Close"}
        </Button>
      </header>

      <div className="flex-1 space-y-3 overflow-y-auto px-4 py-4" aria-live="polite">
        {thread.messages.map((m) => (
          <div key={m.id} className={cn("flex", m.fromAdmin ? "justify-end" : "justify-start")}>
            <div
              className={cn(
                "max-w-[80%] rounded-[12px] px-3 py-2 text-[13.5px] leading-relaxed whitespace-pre-wrap",
                m.automatic
                  ? "border border-dashed border-brand/60 bg-brand/10 text-foreground"
                  : m.fromAdmin
                    ? "bg-brand text-white"
                    : "bg-sidebar-accent text-foreground",
              )}
            >
              {m.picture && <MessagePicture message={m} />}
              <Linked text={m.body} onBlue={m.fromAdmin && !m.automatic} />
              <p className={cn("mt-1 text-[11px]", m.fromAdmin && !m.automatic ? "text-white/75" : "text-faint")}>
                {m.automatic ? "Assistant, sent automatically · " : m.fromAdmin && m.adminName ? `${m.adminName} · ` : ""}
                {formatInstantDateTime(m.createdAtUtc, offset)}
                {m.fromAdmin && <span className={cn(m.seen && "font-semibold")}>{m.seen ? " · Seen" : " · Sent"}</span>}
              </p>
            </div>
          </div>
        ))}
        {customerTyping && (
          <div className="flex justify-start" aria-live="polite">
            <div className="flex items-center gap-1 rounded-[12px] bg-sidebar-accent px-3 py-3" aria-label={`${thread.name} is typing`}>
              {[0, 1, 2].map((i) => (
                <span
                  key={i}
                  className="size-1.5 rounded-full bg-muted-foreground motion-safe:animate-bounce"
                  style={{ animationDelay: `${i * 150}ms` }}
                />
              ))}
            </div>
          </div>
        )}
        <div ref={end} />
      </div>

      {notes && (
        <p className="border-t border-border bg-sidebar-accent/60 px-3 py-2 text-[12.5px] text-muted-foreground">
          <span className="font-medium text-foreground">Check first:</span> {notes}
        </p>
      )}
      {picture && (
        <div className="flex items-center gap-3 border-t border-border px-3 py-2">
          {/* eslint-disable-next-line @next/next/no-img-element -- a local preview, not a page image */}
          <img src={picture.url} alt="The picture to send" className="size-12 rounded-[6px] object-cover" />
          <span className="min-w-0 flex-1 truncate text-[12.5px] text-muted-foreground">{picture.file.name}</span>
          <Button type="button" variant="ghost" size="sm" onClick={() => setPicture(null)} aria-label="Remove the picture">
            <X className="size-4" aria-hidden />
          </Button>
        </div>
      )}
      <form onSubmit={(e) => void send(e)} className="flex items-end gap-2 border-t border-border p-3">
        <input
          ref={fileInput}
          type="file"
          accept={PICTURE_TYPES.join(",")}
          hidden
          onChange={(e) => {
            choose(e.target.files?.[0] ?? null);
            e.target.value = "";
          }}
        />
        <Button type="button" variant="ghost" onClick={() => fileInput.current?.click()} aria-label="Add a picture" title="Add a picture (JPEG, PNG or WebP, up to 5 MB)">
          <ImagePlus className="size-4" aria-hidden />
        </Button>
        <Button
          type="button"
          variant="ghost"
          disabled={drafting || !awaitingReply}
          onClick={() => void draftReply()}
          aria-label="Draft a reply with Claude"
          title={awaitingReply ? "Draft a reply from the thread and the account" : "They haven’t written since the last reply"}
        >
          {drafting ? <Loader2 className="size-4 animate-spin" aria-hidden /> : <Sparkles className="size-4" aria-hidden />}
          Draft
        </Button>
        <label htmlFor="support-reply" className="sr-only">Reply</label>
        <textarea
          id="support-reply"
          value={draft}
          onChange={(e) => typed(e.target.value)}
          onKeyDown={onKey}
          rows={2}
          maxLength={2000}
          placeholder={thread.userId ? "Reply (they get a notification if the chat is closed)" : "Reply"}
          className="min-h-11 flex-1 resize-none rounded-[8px] border border-border bg-background px-3 py-2 text-[14px] text-foreground outline-none focus:border-brand"
        />
        <Button type="submit" disabled={sending || (draft.trim() === "" && !picture)} aria-label="Send reply">
          {sending ? <Loader2 className="size-4 animate-spin" aria-hidden /> : <Send className="size-4" aria-hidden />}
          Send
        </Button>
      </form>
    </>
  );
}

/**
 * A message's picture, read through the API (an <img> cannot send the console's token) into a blob for this page alone;
 * its place held at its own shape while it loads. Clicking opens it full size.
 */
function MessagePicture({ message }: { message: SupportMessage }) {
  const picture = useQuery({
    queryKey: ["support-picture", message.id],
    queryFn: async ({ signal }) => URL.createObjectURL(await getSupportPicture(message.id, signal)),
    staleTime: Infinity,
    gcTime: 10 * 60_000,
  });
  const size = message.picture!;
  if (picture.isError) return <p className="mb-1 text-[12px] italic opacity-75">This picture couldn’t be loaded.</p>;
  return (
    <a href={picture.data} target="_blank" rel="noopener" className="mb-1 block overflow-hidden rounded-[8px] bg-black/5" aria-label="Open the picture full size">
      {/* eslint-disable-next-line @next/next/no-img-element -- the API's own JPEG, from a blob */}
      <img
        src={picture.data}
        alt={message.fromAdmin ? "A picture sent to the customer" : "A picture the customer sent"}
        width={size.width}
        height={size.height}
        className="block h-auto max-h-[360px] w-[280px] max-w-full object-contain"
      />
    </a>
  );
}

/** Whether the customer has the chat open now (and typing), or when they last had it open. */
function Presence({ thread, typing }: { thread: SupportThread; typing: boolean }) {
  const said = typing ? "Typing…" : lastSeen(thread.customerOnline, thread.customerLastSeenAtUtc);
  if (!said) return null;
  const online = typing || !!thread.customerOnline;
  return (
    <p className={cn("flex items-center gap-1.5 text-[12px]", online ? "text-foreground" : "text-muted-foreground")}>
      {online && <span className="size-2 rounded-full bg-emerald-500" aria-hidden />}
      {said}
    </p>
  );
}
