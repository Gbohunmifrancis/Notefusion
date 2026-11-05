"use client";

import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { Globe, Smartphone, Star } from "lucide-react";
import Link from "next/link";
import { useEffect, useState } from "react";

import { getFeedbackList, getFeedbackSummary } from "@/api/endpoints";
import type { CategoryCount, FeedbackRow, FeedbackSummary } from "@/api/types";
import { Badge } from "@/components/Badge";
import { Card } from "@/components/Card";
import { OutreachCard } from "@/components/OutreachCard";
import { PageHeader } from "@/components/PageHeader";
import { Pager } from "@/components/Pager";
import { Segmented } from "@/components/Segmented";
import { StateView } from "@/components/StateView";
import { formatInstantDateTime } from "@/lib/format";
import { getReportingOffset } from "@/lib/reporting";
import { useClampPage } from "@/lib/useClampPage";

/** The labels the apps show, for the codes they send. */
const SOURCES: Record<string, string> = {
  friend: "Friend or family",
  church: "Church or choir",
  whatsapp: "WhatsApp",
  instagram: "Instagram",
  tiktok: "TikTok",
  youtube: "YouTube",
  facebook: "Facebook",
  x: "X (Twitter)",
  google: "Google search",
  play_store: "Play Store",
  other: "Other",
};
const CATEGORIES: Record<string, string> = {
  bug: "Something's broken",
  idea: "Idea",
  accuracy: "Transcription accuracy",
  payments: "Payments",
  other: "Other",
};

/** What was off, for a transcription that was close or off. */
const ISSUES: Record<string, string> = {
  notes: "Wrong notes",
  key: "Wrong doh (key)",
  rhythm: "Rhythm or timing",
  missing: "Notes missing",
  other: "Something else",
};
const VERDICTS: Record<number, { label: string; tone: "success" | "warning" | "danger" }> = {
  5: { label: "Spot on", tone: "success" },
  3: { label: "Close", tone: "warning" },
  1: { label: "Off", tone: "danger" },
};

function Stars({ value }: { value: number }) {
  return (
    <span className="inline-flex gap-0.5" aria-label={`${value} of 5 stars`}>
      {[1, 2, 3, 4, 5].map((s) => (
        <Star key={s} className={`size-3.5 ${s <= value ? "fill-amber-400 text-amber-400" : "text-muted-foreground/40"}`} aria-hidden="true" />
      ))}
    </span>
  );
}

function Bars({ title, rows, labels, total }: { title: string; rows: CategoryCount[]; labels?: Record<string, string>; total: number }) {
  const top = Math.max(1, ...rows.map((r) => r.count));
  return (
    <Card title={title} hint={`${total} ${total === 1 ? "answer" : "answers"}`}>
      {total === 0 ? (
        <p className="text-[13px] text-muted-foreground">Nothing yet.</p>
      ) : (
        <ul className="space-y-2">
          {rows.map((r) => (
            <li key={r.label} className="text-xs">
              <div className="flex justify-between gap-2">
                <span className="text-foreground">{labels?.[r.label] ?? r.label}</span>
                <span className="tabular-nums text-muted-foreground">
                  {r.count} · {Math.round((r.count / Math.max(1, total)) * 100)}%
                </span>
              </div>
              <div className="mt-1 h-1.5 rounded-full bg-muted">
                <div className="h-1.5 rounded-full bg-brand" style={{ width: `${(r.count / top) * 100}%` }} />
              </div>
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}

function What({ row }: { row: FeedbackRow }) {
  switch (row.kind) {
    case "rating":
      return (
        <div>
          <Stars value={row.rating ?? 0} />
          {row.message && <p className="mt-1 text-[13px] text-foreground [overflow-wrap:anywhere]">{row.message}</p>}
        </div>
      );
    case "transcription": {
      const v = VERDICTS[row.rating ?? 0] ?? { label: "Close", tone: "warning" as const };
      return (
        <div>
          <span className="inline-flex flex-wrap items-center gap-1.5">
            <Badge tone={v.tone}>{v.label}</Badge>
            {row.category && <span className="text-[13px] text-foreground">{ISSUES[row.category] ?? row.category}</span>}
            {row.jobId && <span className="font-mono text-[11px] text-muted-foreground">{row.jobId}</span>}
          </span>
          {row.message && <p className="mt-1 text-[13px] text-foreground [overflow-wrap:anywhere]">{row.message}</p>}
        </div>
      );
    }
    case "rating_dismissed":
      return <span className="text-muted-foreground">Chose &ldquo;Not now&rdquo; on the rating prompt</span>;
    case "heard_about":
      return (
        <div>
          <span className="font-medium text-foreground">{SOURCES[row.category ?? "other"] ?? row.category}</span>
          {row.message && <span className="text-muted-foreground"> · {row.message}</span>}
        </div>
      );
    default:
      return (
        <div>
          <Badge>{CATEGORIES[row.category ?? "other"] ?? row.category ?? "Other"}</Badge>
          <p className="mt-1 whitespace-pre-wrap text-[13px] text-foreground [overflow-wrap:anywhere]">{row.message}</p>
        </div>
      );
  }
}

/**
 * One tab per kind of answer, never mixed: what someone wrote to us, how a transcription came out, the app's rating,
 * and where they heard about us are different questions with different readers.
 */
type Tab = "feedback" | "transcription" | "rating" | "heard_about";
type Client = "all" | "app" | "web";
const CLIENTS = [
  { value: "all", label: "Everywhere" },
  { value: "app", label: "Phone app" },
  { value: "web", label: "Web" },
] as const satisfies readonly { value: Client; label: string }[];

const TABS: { value: Tab; label: string; count: (s: FeedbackSummary) => number; title: string; empty: string }[] = [
  { value: "feedback", label: "Messages", count: (s) => s.feedbackMessages, title: "What people wrote to us", empty: "No messages yet" },
  { value: "transcription", label: "Transcriptions", count: (s) => s.transcriptionVerdicts ?? 0, title: "How their transcriptions came out", empty: "No verdicts yet" },
  { value: "rating", label: "App ratings", count: (s) => s.ratings, title: "The ratings they gave the app", empty: "No ratings yet" },
  { value: "heard_about", label: "Heard about us", count: (s) => s.heardAboutAnswers, title: "Where each person heard about us", empty: "No answers yet" },
];

/**
 * What the feedback assistant made of it: answered in the person's chat, and when it needs you, why (the same line the
 * "Feedback needs you" email carried). Nothing on rows it never looked at.
 */
function Assistant({ row }: { row: FeedbackRow }) {
  if (!row.assistantReplied && !row.assistantNeedsYou) return null;
  return (
    <p className="mt-1.5 flex flex-wrap items-center gap-1.5 text-[12px] text-muted-foreground">
      {row.assistantNeedsYou ? <Badge tone="warning">Needs you</Badge> : null}
      {row.assistantReplied ? <span>Answered by the assistant in their chat</span> : <span>Not answered yet</span>}
      {row.assistantNeedsYou && row.assistantWhy ? <span className="text-foreground"> · {row.assistantWhy}</span> : null}
    </p>
  );
}

/** Where it was sent from, plainly: the phone app or the web, and which. */
function Platform({ row }: { row: FeedbackRow }) {
  const web = row.client === "web";
  const Icon = web ? Globe : Smartphone;
  return (
    <span className="inline-flex items-center gap-1.5 text-[12px] text-foreground">
      <Icon className="size-3.5 shrink-0 text-muted-foreground" aria-hidden />
      <span>
        {row.platform ?? (web ? "Web" : "Phone app")}
        {!web && row.appVersion && <span className="text-muted-foreground"> {row.appVersion}</span>}
      </span>
    </span>
  );
}

function Summary({ tab, s }: { tab: Tab; s: FeedbackSummary }) {
  switch (tab) {
    case "feedback":
      return <Bars title="Messages by topic" rows={s.feedbackByCategory} labels={CATEGORIES} total={s.feedbackMessages} />;
    case "transcription":
      return (
        <div className="grid gap-5 lg:grid-cols-2">
          <Bars
            title="How transcriptions came out"
            rows={s.transcriptionDistribution ?? []}
            total={s.transcriptionVerdicts ?? 0}
            labels={{ "spot on": "Spot on", close: "Close", off: "Off" }}
          />
          <Bars
            title="What was off"
            rows={s.transcriptionIssues ?? []}
            labels={ISSUES}
            total={(s.transcriptionIssues ?? []).reduce((n, r) => n + r.count, 0)}
          />
        </div>
      );
    case "rating":
      return (
        <Card title="App rating" hint={`${s.ratings} ratings · ${s.dismissals} chose "Not now"`}>
          <div className="flex items-baseline gap-2">
            <span className="text-4xl font-bold tabular-nums text-foreground">{s.averageRating?.toFixed(1) ?? "—"}</span>
            <span className="text-sm text-muted-foreground">out of 5</span>
          </div>
          {s.averageRating != null && <Stars value={Math.round(s.averageRating)} />}
          <ul className="mt-4 max-w-md space-y-1.5">
            {s.ratingDistribution.map((r) => (
              <li key={r.label} className="grid grid-cols-[2rem_1fr_2rem] items-center gap-2 text-xs">
                <span className="inline-flex items-center gap-0.5 text-muted-foreground">{r.label}<Star size={14} aria-hidden="true" className="text-faint" /><span className="sr-only"> stars</span></span>
                <span className="h-2 rounded-full bg-muted">
                  <span className="block h-2 rounded-full bg-amber-400" style={{ width: `${(r.count / Math.max(1, s.ratings)) * 100}%` }} />
                </span>
                <span className="text-right tabular-nums text-foreground">{r.count}</span>
              </li>
            ))}
          </ul>
        </Card>
      );
    case "heard_about":
      return <Bars title="Where they heard about us" rows={s.heardAbout} labels={SOURCES} total={s.heardAboutAnswers} />;
  }
}

/** What users told us, one kind at a time: each answer with the person who gave it and the app or browser it came from. */
export function FeedbackView() {
  const [tab, setTab] = useState<Tab>("feedback");
  const [client, setClient] = useState<Client>("all");
  const [page, setPage] = useState(1);
  useEffect(() => setPage(1), [tab, client]);
  const offset = getReportingOffset();
  const current = TABS.find((t) => t.value === tab)!;

  const summary = useQuery({ queryKey: ["feedback-summary"], queryFn: ({ signal }) => getFeedbackSummary(signal) });
  const list = useQuery({
    queryKey: ["feedback-list", page, tab, client],
    queryFn: ({ signal }) => getFeedbackList(page, 25, tab, undefined, signal, client === "all" ? undefined : client),
    placeholderData: keepPreviousData,
  });
  useClampPage(page, list.data?.totalPages, setPage);

  return (
    <div className="animate-fade-in space-y-5">
      <PageHeader title="Feedback" breadcrumb={["Dashboard", "Feedback"]} />

      <div className="flex flex-wrap items-center gap-2" role="group" aria-label="What to show">
        {TABS.map((t) => {
          const n = summary.data ? t.count(summary.data) : null;
          const on = t.value === tab;
          return (
            <button
              key={t.value}
              type="button"
              aria-pressed={on}
              onClick={() => setTab(t.value)}
              className={`inline-flex min-h-9 items-center gap-2 rounded-[8px] border px-3 text-[13px] font-medium transition-colors ${
                on ? "border-brand bg-brand/10 text-brand-deep" : "border-border bg-background text-muted-foreground hover:text-foreground"
              }`}
            >
              {t.label}
              {n != null && <span className="tabular-nums text-[12px] opacity-80">{n}</span>}
            </button>
          );
        })}
      </div>

      <StateView state={summary} loadingLabel="Loading feedback summary">
        {(s) => <Summary tab={tab} s={s} />}
      </StateView>

      <Card
        title={current.title}
        hint="Newest first"
        action={<Segmented label="Sent from" options={CLIENTS} value={client} onChange={setClient} />}
        bleed
      >
        <StateView state={list} isEmpty={(d) => d.items.length === 0} emptyMessage={current.empty} loadingLabel="Loading feedback">
          {(d) => (
            <div className="border-t border-border">
              <div className="hidden grid-cols-[14rem_11rem_1fr] gap-4 px-5 py-2 text-[11px] font-medium uppercase tracking-wide text-muted-foreground sm:grid">
                <span>Who</span>
                <span>Sent from</span>
                <span>What they said</span>
              </div>
              <ul className="divide-y divide-border">
                {d.items.map((row) => (
                  <li key={row.id} className="grid gap-2 px-5 py-3 sm:grid-cols-[14rem_11rem_1fr] sm:gap-4">
                    <div className="min-w-0 text-xs">
                      <Link href={`/users/${row.userId}`} className="block truncate font-semibold text-foreground hover:text-brand">
                        {row.userName || row.userEmail}
                      </Link>
                      {row.userName && row.userEmail && <div className="truncate text-muted-foreground">{row.userEmail}</div>}
                      <div className="text-muted-foreground">{formatInstantDateTime(row.createdAtUtc, offset)}</div>
                    </div>
                    <div className="space-y-0.5">
                      <Platform row={row} />
                      {row.screen && <div className="text-[11px] text-muted-foreground">On {row.screen}</div>}
                    </div>
                    <What row={row} />
                    <Assistant row={row} />
                  </li>
                ))}
              </ul>
              <Pager
                page={d.page}
                pageSize={d.pageSize}
                totalCount={d.totalCount}
                totalPages={d.totalPages}
                busy={list.isFetching}
                onPage={setPage}
              />
            </div>
          )}
        </StateView>
      </Card>

      <OutreachCard />
    </div>
  );
}
