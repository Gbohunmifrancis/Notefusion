"use client";

import { useQuery, useQueryClient } from "@tanstack/react-query";
import {
  Bell,
  CheckCheck,
  CreditCard,
  HeartPulse,
  Inbox,
  Lightbulb,
  Megaphone,
  MessageSquareHeart,
  MessagesSquare,
  TriangleAlert,
  Webhook,
} from "lucide-react";
import { useRouter } from "next/navigation";
import { useEffect, useRef, useState } from "react";

import { getAdminAttention, getSupportUnread, markAdminSeen } from "@/api/endpoints";
import { formatRelative } from "@/lib/format";

interface NotificationItem {
  id: string;
  title: string;
  body: string;
  /** When it happened, for news; work waiting has none. */
  time?: string;
  icon: typeof Bell;
  /** Amber for something wrong, green for money in. */
  tone?: "warn" | "money";
  to: string;
}

function plural(n: number, one: string, many: string): string {
  return `${n} ${n === 1 ? one : many}`;
}

/**
 * The bell: what wants this admin, from the same reads as the nav's badges (`GET /api/admin/attention` and Support's
 * unread), so it is never a guess. What is down first, and only while it is (the transcriber, payments not applied,
 * backups, a worker's failed run), then payments since they last opened Payments one by one (in the payment push's words),
 * then what waits: payments that need a look, failed webhooks, support chats, feedback to answer, new mail, the Advisor's
 * brief and videos ready to post. Nothing else (no "all is well" line, no sign-ins). "Mark read" clears the news (payments, feedback,
 * mail, the brief) as opening those pages does; work stays until it is done.
 */
export function NotificationBell() {
  const [open, setOpen] = useState(false);
  const containerRef = useRef<HTMLDivElement>(null);
  const router = useRouter();
  const queryClient = useQueryClient();

  // The same queries (and cache) as the nav's badges, which keep them live.
  const attention = useQuery({
    queryKey: ["admin-attention"],
    queryFn: ({ signal }) => getAdminAttention(signal),
    refetchInterval: 120_000,
  });
  const support = useQuery({ queryKey: ["support-unread"], queryFn: ({ signal }) => getSupportUnread(signal) });

  useEffect(() => {
    if (!open) return;
    function handlePointerDown(event: MouseEvent) {
      if (containerRef.current && !containerRef.current.contains(event.target as Node)) setOpen(false);
    }
    function handleKeyDown(event: KeyboardEvent) {
      if (event.key === "Escape") setOpen(false);
    }
    document.addEventListener("mousedown", handlePointerDown);
    document.addEventListener("keydown", handleKeyDown);
    return () => {
      document.removeEventListener("mousedown", handlePointerDown);
      document.removeEventListener("keydown", handleKeyDown);
    };
  }, [open]);

  const a = attention.data;
  const now = Date.now();
  const items: NotificationItem[] = [];

  // Something down comes first, and only then: there is no "all is well" line.
  for (const problem of a?.health ?? []) {
    items.push({ id: `health-${problem.key}`, title: problem.title, body: problem.detail, icon: HeartPulse, tone: "warn", to: "/health" });
  }
  for (const p of a?.payments ?? []) {
    items.push({ id: `payment-${p.id}`, title: p.title, body: p.body, time: formatRelative(p.paidAtUtc, now), icon: CreditCard, tone: "money", to: `/payments/${p.id}` });
  }
  const morePayments = (a?.paymentsNew ?? 0) - (a?.payments?.length ?? 0);
  if (morePayments > 0) {
    items.push({ id: "payments-more", title: `${plural(morePayments, "more payment", "more payments")}`, body: "Since you last opened Payments.", icon: CreditCard, tone: "money", to: "/payments" });
  }
  if (a?.paymentsNeedLook) {
    items.push({
      id: "payments-need-look",
      title: `${plural(a.paymentsNeedLook, "payment needs", "payments need")} a look`,
      body: "Paid with no Pro, or a checkout stuck. Reconcile puts it right.",
      icon: TriangleAlert,
      tone: "warn",
      to: "/payments?show=needs-look",
    });
  }
  if (a?.webhooksFailed) {
    items.push({
      id: "webhooks-failed",
      title: `${plural(a.webhooksFailed, "webhook", "webhooks")} failed`,
      body: "A payment provider's notice that could not be processed.",
      icon: Webhook,
      tone: "warn",
      to: "/webhooks?show=failed",
    });
  }
  if (support.data) {
    items.push({ id: "support", title: `${plural(support.data, "support chat", "support chats")} waiting`, body: "Someone wrote and hasn't been read yet.", icon: MessagesSquare, to: "/support" });
  }
  if (a?.feedbackNew) {
    items.push({ id: "feedback", title: `${plural(a.feedbackNew, "piece", "pieces")} of feedback to answer`, body: "Since you last opened Feedback.", icon: MessageSquareHeart, to: "/feedback" });
  }
  if (a?.mailNew) {
    items.push({ id: "mail", title: `${plural(a.mailNew, "new email", "new emails")}`, body: "Since you last opened Mail.", icon: Inbox, to: "/inbox" });
  }
  if (a?.advisor) {
    items.push({ id: "advisor", title: "Today's brief", body: a.advisor.headline, time: formatRelative(a.advisor.briefAtUtc, now), icon: Lightbulb, to: "/advisor" });
  }
  if (a?.socialReady) {
    items.push({ id: "social", title: `${plural(a.socialReady, "video", "videos")} ready to post`, body: "Waiting on the Social page or in TikTok's inbox.", icon: Megaphone, to: "/social" });
  }

  const total =
    (a?.health?.length ?? 0) +
    (a?.paymentsNew ?? 0) +
    (a?.paymentsNeedLook ?? 0) +
    (a?.webhooksFailed ?? 0) +
    (support.data ?? 0) +
    (a?.feedbackNew ?? 0) +
    (a?.mailNew ?? 0) +
    (a?.advisor ? 1 : 0) +
    (a?.socialReady ?? 0);
  const news = Boolean(a?.paymentsNew || a?.feedbackNew || a?.mailNew || a?.advisor);

  async function markRead() {
    const areas = [
      ...(a?.paymentsNew ? (["payments"] as const) : []),
      ...(a?.feedbackNew ? (["feedback"] as const) : []),
      ...(a?.mailNew ? (["mail"] as const) : []),
      ...(a?.advisor ? (["advisor"] as const) : []),
    ];
    await Promise.allSettled(areas.map((area) => markAdminSeen(area)));
    void queryClient.invalidateQueries({ queryKey: ["admin-attention"] });
  }

  function go(item: NotificationItem) {
    setOpen(false);
    router.push(item.to);
  }

  return (
    <div ref={containerRef} className="relative">
      <button
        type="button"
        onClick={() => setOpen((prev) => !prev)}
        className="relative flex size-8 items-center justify-center rounded-[8px] text-muted-foreground transition-colors hover:bg-accent hover:text-foreground"
        aria-label={total > 0 ? `Notifications, ${total} waiting` : "Notifications"}
        aria-expanded={open}
      >
        <Bell size={16} aria-hidden="true" />
        {total > 0 && (
          <span className="absolute -right-0.5 -top-0.5 flex h-5 min-w-5 items-center justify-center rounded-full bg-red-500 px-1 text-[10px] font-bold text-white ring-2 ring-background">
            {total > 99 ? "99+" : total}
          </span>
        )}
      </button>

      {open && (
        <div className="absolute right-0 top-full z-50 mt-3 w-80 rounded-[10px] border border-border bg-popover shadow-lg animate-in fade-in sm:w-96">
          <div className="flex items-center justify-between border-b border-border px-4 py-3">
            <div className="flex items-center gap-2">
              <h3 className="text-sm font-semibold text-foreground">Notifications</h3>
              {total > 0 ? (
                <span className="rounded-full bg-red-50 px-2 py-0.5 text-xs font-semibold text-red-600 dark:bg-red-950/60 dark:text-red-400">
                  {total > 99 ? "99+" : total}
                </span>
              ) : (
                <span className="rounded-full bg-slate-100 px-2 py-0.5 text-xs font-medium text-slate-500 dark:bg-slate-800 dark:text-slate-400">
                  Caught up
                </span>
              )}
            </div>
            {news && (
              <button
                type="button"
                onClick={() => void markRead()}
                className="flex items-center gap-1 text-xs font-medium text-blue-600 transition hover:text-blue-700 dark:text-blue-400 dark:hover:text-blue-300"
              >
                <CheckCheck size={14} aria-hidden="true" />
                <span>Mark read</span>
              </button>
            )}
          </div>

          {items.length === 0 ? (
            <p className="px-4 py-8 text-center text-xs text-muted-foreground">
              {attention.isError ? "Couldn’t check just now." : "Nothing needs you right now."}
            </p>
          ) : (
            <div className="max-h-[380px] divide-y divide-border overflow-y-auto">
              {items.map((item) => {
                const Icon = item.icon;
                const iconTone =
                  item.tone === "warn"
                    ? "text-amber-600 dark:text-amber-400"
                    : item.tone === "money"
                      ? "text-emerald-600 dark:text-emerald-400"
                      : "text-muted-foreground";
                return (
                  <button
                    key={item.id}
                    type="button"
                    onClick={() => go(item)}
                    className="flex w-full items-start gap-3 px-4 py-3 text-left transition-colors hover:bg-accent"
                  >
                    <Icon size={16} aria-hidden="true" className={`mt-0.5 shrink-0 ${iconTone}`} />
                    <div className="min-w-0 flex-1">
                      <p className="truncate text-xs font-semibold text-foreground">{item.title}</p>
                      <p className="mt-0.5 line-clamp-2 text-xs leading-relaxed text-muted-foreground">{item.body}</p>
                      {item.time && <p className="mt-1.5 text-[11px] font-medium text-faint">{item.time}</p>}
                    </div>
                  </button>
                );
              })}
            </div>
          )}
        </div>
      )}
    </div>
  );
}
