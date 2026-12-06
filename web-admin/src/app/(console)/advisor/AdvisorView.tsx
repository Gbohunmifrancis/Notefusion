"use client";

import { useQuery, useQueryClient } from "@tanstack/react-query";
import {
  ArrowDownRight,
  ArrowUpRight,
  ChevronRight,
  Loader2,
  Mail,
  RefreshCw,
  Send,
  Sparkles,
  TrendingUp,
  X,
} from "lucide-react";
import { useRouter } from "next/navigation";
import { useEffect, useMemo, useRef, useState } from "react";
import { toast } from "sonner";

import {
  dismissAdvisorAlert,
  getAdvisor,
  getAdvisorPerson,
  readAdvisorPerson,
  sendAdvisorFollowUp,
  writeAdvisorBrief,
  type Advisor,
  type AdvisorAlert,
  type AdvisorBrief,
  type AdvisorCta,
  type AdvisorPersonRow,
  type AdvisorReading,
  type AdvisorReason,
  type AdvisorStage,
} from "@/api/advisor";
import { ApiError } from "@/api/client";
import { Badge, type BadgeTone } from "@/components/Badge";
import { Card } from "@/components/Card";
import { ConfirmDialog, type ConfirmRequest } from "@/components/ConfirmDialog";
import { PageHeader } from "@/components/PageHeader";
import { StateView } from "@/components/StateView";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from "@/components/ui/sheet";
import { Textarea } from "@/components/ui/textarea";
import { formatCount, formatMoney, formatPercent, formatRelative } from "@/lib/format";
import { followLiveFeed } from "@/lib/liveFeed";
import { cn } from "@/lib/utils";

import { AskCard } from "./AdvisorAsk";
import { Drivers } from "./AdvisorDrivers";
import { CountryCode } from "@/components/CountryFlag";

/* The Advisor: the business read for the founder on a phone. Live numbers first, then Claude's brief, then the payment
 * forecast, then the people: who to write to and why (each with a ready email to read and send), who is likely to pay,
 * who may not buy again, and which sources bring paying people. The scores are the API's, worked out in code and checked
 * against what happened a month back; Claude explains and writes. Nothing is sent without a tap. */

const TABS = [
  { value: "follow", label: "Follow up" },
  { value: "likely", label: "Likely to pay" },
  { value: "risk", label: "At risk" },
  { value: "sources", label: "Sources" },
  { value: "drivers", label: "What drives paying" },
] as const;
type Tab = (typeof TABS)[number]["value"];

const REASONS: Record<AdvisorReason, { label: string; tone: BadgeTone }> = {
  renew: { label: "May not renew", tone: "warning" },
  lapsed: { label: "Lapsed", tone: "danger" },
  checkout: { label: "Left checkout", tone: "blue" },
  limit: { label: "Hit free limit", tone: "premium" },
  rescue: { label: "Having trouble", tone: "danger" },
  new: { label: "New, stuck", tone: "neutral" },
};

const STAGES: Record<AdvisorStage, string> = {
  member: "Member",
  member_ending: "Member, ending soon",
  lapsed: "Lapsed member",
  checkout_left: "Left a checkout",
  at_limit: "At the free limit",
  new: "New",
  active_free: "Active, free",
  quiet: "Quiet",
};

/** The page reads at most this often on the live feed's word (the API keeps its scored half a minute anyway). */
const FEED_REFRESH_MS = 30_000;
/** With no event at all, the page still reads this often while in sight. */
const SLOW_REFRESH_MS = 5 * 60_000;

const pct = (p: number | null | undefined) => (p == null ? "—" : `${Math.round(p * 100)}%`);

function money(list: { currency: string; amountMinor: number }[]): string {
  if (list.length === 0) return "—";
  return list.map((m) => formatMoney(m.amountMinor, m.currency)).join(" + ");
}

function day(iso: string): string {
  return new Date(iso).toLocaleDateString(undefined, { weekday: "short", day: "numeric", month: "short" });
}

function errorText(e: unknown): string {
  return e instanceof ApiError ? e.message : "That didn't work. Try again.";
}

export function AdvisorView() {
  const client = useQueryClient();
  const state = useQuery({
    queryKey: ["advisor"],
    queryFn: ({ signal }) => getAdvisor(signal),
    // The feed says when something changed; the timer is only for what changes with the clock (the forecast, "today
    // against a week ago"), and stops while the tab is hidden.
    refetchInterval: () => (typeof document !== "undefined" && document.hidden ? false : SLOW_REFRESH_MS),
  });
  // A sign-up, a job, a payment, someone online: read again, unless the tab is hidden, and at most once in
  // FEED_REFRESH_MS however many arrive: the first at once, the rest of a busy spell as one read when it is up.
  useEffect(() => {
    let last = 0;
    let waiting: number | null = null;
    const read = () => {
      waiting = null;
      if (document.hidden) return;
      last = Date.now();
      void client.invalidateQueries({ queryKey: ["advisor"] });
    };
    const stop = followLiveFeed(() => {
      if (document.hidden || waiting !== null) return;
      const since = Date.now() - last;
      if (since >= FEED_REFRESH_MS) read();
      else waiting = window.setTimeout(read, FEED_REFRESH_MS - since);
    });
    return () => {
      stop();
      if (waiting !== null) window.clearTimeout(waiting);
    };
  }, [client]);
  const [tab, setTab] = useState<Tab>("follow");
  const [open, setOpen] = useState<AdvisorPersonRow | null>(null);
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const t = window.setInterval(() => setNow(Date.now()), 30_000);
    return () => window.clearInterval(t);
  }, []);

  // Arriving for the week's decisions: bring the lists into view once the page has drawn.
  const lists = useRef<HTMLDivElement>(null);
  const [jump, setJump] = useState(false);
  const loaded = state.data !== undefined;
  useEffect(() => {
    if (!jump || !loaded) return;
    lists.current?.scrollIntoView({ block: "start" });
    lists.current?.querySelector('[aria-selected="true"]')?.scrollIntoView({ block: "nearest", inline: "center" });
    setJump(false);
  }, [jump, loaded]);

  /** Opens an account's sheet by its id: an alert's person is not always on one of the lists. */
  async function openPerson(userId: string) {
    const a = state.data;
    const listed = a && [...a.followUps, ...a.likelyToPay, ...a.atRisk].find((r) => r.userId === userId);
    if (listed) {
      setOpen(listed);
      return;
    }
    try {
      setOpen((await getAdvisorPerson(userId)).row);
    } catch (e) {
      toast.error(errorText(e));
    }
  }
  // A notification's tap lands on /advisor?person=<id> (open that person) or ?view=drivers (the week's decisions):
  // act on it once, then tidy the address.
  useEffect(() => {
    const query = new URLSearchParams(window.location.search);
    const person = query.get("person");
    const drivers = query.get("view") === "drivers";
    if (!person && !drivers) return;
    window.history.replaceState(null, "", window.location.pathname);
    if (drivers) {
      setTab("drivers");
      setJump(true);
    }
    if (person) void openPerson(person);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  return (
    <div className="mx-auto w-full max-w-5xl space-y-4 pb-24">
      <PageHeader
        title="Advisor"
        breadcrumb={["Dashboard", "Advisor"]}
        subtitle="Live numbers, who to write to, and what's likely next. Scores are worked out from each account's own history; Claude explains and drafts."
        actions={
          <Button
            variant="outline"
            size="sm"
            onClick={() => void state.refetch()}
            disabled={state.isFetching}
            aria-label="Refresh"
          >
            <RefreshCw className={cn(state.isFetching && "animate-spin")} />
            <span className="hidden sm:inline">Refresh</span>
          </Button>
        }
      />
      <StateView state={state} loadingLabel="Reading the business">
        {(a) => (
          <>
            <Alerts a={a} now={now} onPerson={(id) => void openPerson(id)} />
            <Pulse a={a} now={now} />
            <AskCard ai={a.ai.ready} asksLeft={Math.max(0, a.ai.asksPerDay - a.ai.asksToday)} now={now} />
            <div className="grid gap-4 lg:grid-cols-[1.4fr_1fr]">
              <BriefCard a={a} now={now} />
              <ForecastCard a={a} now={now} />
            </div>
            <div ref={lists} className="sticky top-0 z-10 -mx-4 scroll-mt-16 bg-background/95 px-4 py-2 backdrop-blur sm:static sm:mx-0 sm:px-0">
              <Pills
                label="List"
                value={tab}
                onChange={setTab}
                options={TABS.map((t) => ({
                  value: t.value,
                  label:
                    t.value === "follow"
                      ? `Follow up (${a.followUps.length})`
                      : t.value === "risk"
                        ? `At risk (${a.atRisk.length})`
                        : t.label,
                }))}
              />
            </div>
            {tab === "follow" && (
              <People
                rows={a.followUps}
                onOpen={setOpen}
                empty="No one to follow up with right now. People appear here when they leave a checkout, hit the free limit, have trouble, or may not renew."
              />
            )}
            {tab === "likely" && <People rows={a.likelyToPay} onOpen={setOpen} empty="No one stands out as likely to pay yet." />}
            {tab === "risk" && <People rows={a.atRisk} onOpen={setOpen} empty="No memberships end in the next 45 days." />}
            {tab === "sources" && <Sources a={a} />}
            {tab === "drivers" && <Drivers ai={a.ai.ready} asksLeft={Math.max(0, a.ai.asksPerDay - a.ai.asksToday)} now={now} />}
            <div className="grid gap-4 lg:grid-cols-2">
              <SentCard a={a} now={now} />
              <BacktestCard a={a} />
            </div>
          </>
        )}
      </StateView>
      <PersonSheet row={open} onClose={() => setOpen(null)} ai={state.data?.ai.ready ?? false} />
    </div>
  );
}

const ALERT_TONES: Record<AdvisorAlert["kind"], { label: string; tone: BadgeTone }> = {
  ready_to_pay: { label: "Ready to pay", tone: "success" },
  going_quiet: { label: "Going quiet", tone: "warning" },
  failure_spike: { label: "Failing", tone: "danger" },
  source_converts: { label: "Source", tone: "blue" },
};

/**
 * What the Advisor's watch raised by itself (every 15 minutes): each with what was seen, the next step, and one tap to
 * act on it or put it away. Nothing is drawn while there is none.
 */
function Alerts({ a, now, onPerson }: { a: Advisor; now: number; onPerson: (userId: string) => void }) {
  const client = useQueryClient();
  const router = useRouter();
  const [busy, setBusy] = useState<string | null>(null);
  const alerts = a.alerts ?? [];
  if (alerts.length === 0) return null;

  async function dismiss(id: string) {
    setBusy(id);
    try {
      await dismissAdvisorAlert(id);
      await Promise.all([
        client.invalidateQueries({ queryKey: ["advisor"] }),
        client.invalidateQueries({ queryKey: ["admin-attention"] }),
      ]);
    } catch (e) {
      toast.error(errorText(e));
    } finally {
      setBusy(null);
    }
  }

  return (
    <Card
      title="Needs you now"
      hint="Noticed by the Advisor's watch. Put one away when it's dealt with."
    >
      <ul className="divide-y">
        {alerts.map((alert) => {
          const tone = ALERT_TONES[alert.kind] ?? { label: "Alert", tone: "neutral" as BadgeTone };
          return (
            <li key={alert.id} className="flex flex-col gap-2 py-3 first:pt-0 last:pb-0 sm:flex-row sm:items-start sm:gap-4">
              <div className="min-w-0 flex-1">
                <div className="flex flex-wrap items-center gap-2">
                  <Badge tone={tone.tone}>{tone.label}</Badge>
                  <span className="font-medium">{alert.title}</span>
                  <span className="text-xs text-muted-foreground">{formatRelative(alert.createdAtUtc, now)}</span>
                </div>
                <p className="mt-1 text-sm">{alert.detail}</p>
                <p className="mt-1 text-sm text-muted-foreground">
                  {alert.nextStep}
                  {alert.drafted ? " A note is drafted and ready to send." : ""}
                </p>
              </div>
              <div className="flex shrink-0 gap-2">
                <Button
                  size="sm"
                  className="min-h-11 sm:min-h-9"
                  onClick={() => (alert.userId ? onPerson(alert.userId) : router.push(alert.url))}
                >
                  {alert.userId ? (alert.drafted ? "Open the note" : "Open") : "Look"}
                  <ChevronRight />
                </Button>
                <Button
                  size="sm"
                  variant="outline"
                  className="min-h-11 sm:min-h-9"
                  onClick={() => void dismiss(alert.id)}
                  disabled={busy === alert.id}
                  aria-label={`Put away: ${alert.title}`}
                >
                  {busy === alert.id ? <Loader2 className="animate-spin" /> : <X />}
                  <span className="sm:hidden">Put away</span>
                </Button>
              </div>
            </li>
          );
        })}
      </ul>
    </Card>
  );
}

/** A row of choices sized for a thumb (44 px), scrolling sideways when they do not fit. */
function Pills<T extends string>({
  options,
  value,
  onChange,
  label,
}: {
  options: { value: T; label: string }[];
  value: T;
  onChange: (v: T) => void;
  label: string;
}) {
  return (
    <div role="tablist" aria-label={label} className="flex gap-1.5 overflow-x-auto">
      {options.map((o) => (
        <button
          key={o.value}
          type="button"
          role="tab"
          aria-selected={o.value === value}
          onClick={() => onChange(o.value)}
          className={cn(
            "min-h-11 shrink-0 rounded-full border px-4 text-sm font-medium transition-colors",
            o.value === value
              ? "border-brand bg-brand text-white"
              : "border-border bg-card text-muted-foreground hover:text-foreground",
          )}
        >
          {o.label}
        </button>
      ))}
    </div>
  );
}

/** Today so far against the same hours a week ago; swipe sideways on a phone. */
function Pulse({ a, now }: { a: Advisor; now: number }) {
  const p = a.pulse;
  const tiles: { label: string; value: string; was?: number; is?: number; note?: string; live?: boolean }[] = [
    { label: "Online now", value: formatCount(p.onlineNow), note: `${formatCount(p.visitorsNow)} on the site`, live: true },
    { label: "Paid today", value: formatCount(p.paymentsToday), note: money(p.revenueToday) },
    { label: "Sign-ups today", value: formatCount(p.signupsToday), is: p.signupsToday, was: p.signupsLastWeek },
    { label: "Active today", value: formatCount(p.activeToday), is: p.activeToday, was: p.activeLastWeek },
    { label: "Transcriptions", value: formatCount(p.transcriptionsToday), is: p.transcriptionsToday, was: p.transcriptionsLastWeek },
    {
      label: "Paid, 7 days",
      value: formatCount(p.paymentsLast7Days),
      note: p.lastPaymentUtc ? `last ${formatRelative(p.lastPaymentUtc, now)}` : "none yet",
    },
  ];
  return (
    <div className="-mx-4 flex snap-x scroll-px-4 gap-2 overflow-x-auto px-4 pb-1 sm:mx-0 sm:grid sm:grid-cols-3 sm:overflow-visible sm:px-0 lg:grid-cols-6">
      {tiles.map((t) => {
        const up = t.is != null && t.was != null ? t.is - t.was : null;
        return (
          <div key={t.label} className="nf-panel min-w-[9.5rem] snap-start p-3 sm:min-w-0">
            <div className="flex items-center gap-1.5 text-[11px] text-muted-foreground">
              {t.live && <span className="size-1.5 animate-pulse rounded-full bg-success" aria-hidden />}
              {t.label}
            </div>
            <div className="mt-1 text-2xl font-bold tabular-nums tracking-tight">{t.value}</div>
            <div className="mt-0.5 flex items-center gap-1 text-[11px] text-muted-foreground">
              {up != null ? (
                <>
                  {up > 0 ? (
                    <ArrowUpRight className="size-3 text-success" />
                  ) : up < 0 ? (
                    <ArrowDownRight className="size-3 text-danger" />
                  ) : null}
                  {up === 0 ? "same as" : `${up > 0 ? "+" : ""}${up} vs`} last week
                </>
              ) : (
                t.note
              )}
            </div>
          </div>
        );
      })}
    </div>
  );
}

const TONE_DOT: Record<string, string> = { good: "bg-success", watch: "bg-warning", bad: "bg-danger" };
const IMPACT: Record<string, BadgeTone> = { high: "danger", medium: "warning", low: "neutral" };

function BriefCard({ a, now }: { a: Advisor; now: number }) {
  const client = useQueryClient();
  const [busy, setBusy] = useState(false);
  const [all, setAll] = useState(false);
  const brief: AdvisorBrief | null = a.brief;
  const left = Math.max(0, a.ai.asksPerDay - a.ai.asksToday);

  async function write() {
    setBusy(true);
    try {
      await writeAdvisorBrief();
      await client.invalidateQueries({ queryKey: ["advisor"] });
    } catch (e) {
      toast.error(errorText(e));
    } finally {
      setBusy(false);
    }
  }

  const action = (
    <Button size="sm" variant={brief ? "outline" : "default"} onClick={() => void write()} disabled={busy || !a.ai.ready || left === 0}>
      {busy ? <Loader2 className="animate-spin" /> : <Sparkles />}
      {brief ? "New brief" : "Write the brief"}
    </Button>
  );

  return (
    <Card
      title="Today's brief"
      hint={
        !a.ai.ready
          ? "Claude isn't set up (Anthropic__ApiKey)."
          : `${a.briefAtUtc ? `Written ${formatRelative(a.briefAtUtc, now)}` : "Written each morning at 07:00 Lagos"} · ${left} Claude ask${left === 1 ? "" : "s"} left today`
      }
      action={action}
    >
      {!brief ? (
        <p className="text-sm text-muted-foreground">
          {busy ? "Claude is reading the numbers… this takes up to a minute." : "No brief yet today."}
        </p>
      ) : (
        <div className="space-y-4">
          <div>
            <p className="text-lg font-semibold leading-snug">{brief.headline}</p>
            <p className="mt-1 text-sm text-muted-foreground">{brief.summary}</p>
          </div>
          <div>
            <h3 className="mb-2 text-xs font-semibold uppercase tracking-wide text-muted-foreground">Do this</h3>
            <ol className="space-y-2.5">
              {(all ? brief.actions : brief.actions.slice(0, 3)).map((x, i) => (
                <li key={i} className="flex gap-3">
                  <span className="mt-0.5 flex size-6 shrink-0 items-center justify-center rounded-full bg-brand/10 text-xs font-semibold text-brand-deep">
                    {i + 1}
                  </span>
                  <div className="min-w-0">
                    <div className="flex flex-wrap items-center gap-1.5">
                      <span className="text-sm font-medium">{x.title}</span>
                      <Badge tone={IMPACT[x.impact] ?? "neutral"}>{x.impact}</Badge>
                    </div>
                    <p className="mt-0.5 text-xs text-muted-foreground">{x.why}</p>
                  </div>
                </li>
              ))}
            </ol>
          </div>
          {all && (
            <>
              <div>
                <h3 className="mb-2 text-xs font-semibold uppercase tracking-wide text-muted-foreground">What the numbers show</h3>
                <ul className="space-y-2">
                  {brief.insights.map((x, i) => (
                    <li key={i} className="flex gap-2.5">
                      <span className={cn("mt-1.5 size-2 shrink-0 rounded-full", TONE_DOT[x.tone] ?? "bg-muted-foreground")} />
                      <div>
                        <div className="text-sm font-medium">{x.title}</div>
                        <p className="text-xs text-muted-foreground">{x.detail}</p>
                      </div>
                    </li>
                  ))}
                </ul>
              </div>
              {brief.predictions.length > 0 && (
                <div>
                  <h3 className="mb-2 text-xs font-semibold uppercase tracking-wide text-muted-foreground">Predictions</h3>
                  <ul className="space-y-2">
                    {brief.predictions.map((x, i) => (
                      <li key={i}>
                        <div className="flex flex-wrap items-center gap-1.5 text-sm font-medium">
                          <TrendingUp className="size-3.5 text-brand" />
                          {x.title}
                          <Badge>{`${x.confidence} confidence`}</Badge>
                        </div>
                        <p className="text-xs text-muted-foreground">{x.detail}</p>
                      </li>
                    ))}
                  </ul>
                </div>
              )}
            </>
          )}
          <Button variant="ghost" size="sm" className="w-full" onClick={() => setAll((v) => !v)}>
            {all
              ? "Show less"
              : `Show everything (${brief.insights.length} insight${brief.insights.length === 1 ? "" : "s"}, ${brief.predictions.length} prediction${brief.predictions.length === 1 ? "" : "s"})`}
          </Button>
        </div>
      )}
    </Card>
  );
}

function ForecastCard({ a, now }: { a: Advisor; now: number }) {
  const f = a.forecast;
  const max = Math.max(0.5, ...f.days.map((d) => d.expected));
  return (
    <Card
      title="Next payments"
      hint="Each member ending soon at their chance of buying again, and each likely payer at theirs."
    >
      <div className="space-y-4">
        <div>
          <div className="text-xs text-muted-foreground">Next payment likely by</div>
          <div className="text-2xl font-bold tracking-tight">{f.nextLikelyByUtc ? day(f.nextLikelyByUtc) : "Not within 30 days"}</div>
          <div className="mt-1 text-xs text-muted-foreground">
            {pct(f.chanceIn7Days)} chance of at least one in the next 7 days
          </div>
        </div>
        <div className="flex h-16 items-end gap-1" aria-label="Payments expected each day for the next two weeks">
          {f.days.map((d) => (
            <div key={d.dayUtc} className="flex flex-1 flex-col items-center gap-1" title={`${day(d.dayUtc)}: ${d.expected.toFixed(2)}`}>
              <div
                className="w-full rounded-t-[3px] bg-brand/70"
                style={{ height: `${Math.max(2, (d.expected / max) * 52)}px` }}
              />
            </div>
          ))}
        </div>
        <dl className="grid grid-cols-2 gap-3 text-sm">
          <div>
            <dt className="text-xs text-muted-foreground">Expected, 7 days</dt>
            <dd className="font-semibold tabular-nums">{f.expected7Days.toFixed(1)}</dd>
          </div>
          <div>
            <dt className="text-xs text-muted-foreground">Expected, 30 days</dt>
            <dd className="font-semibold tabular-nums">{f.expected30Days.toFixed(1)}</dd>
          </div>
          <div className="col-span-2">
            <dt className="text-xs text-muted-foreground">Likely revenue, 30 days</dt>
            <dd className="font-semibold tabular-nums">{money(f.expectedRevenue30Days)}</dd>
          </div>
          <div>
            <dt className="text-xs text-muted-foreground">Renewals due</dt>
            <dd className="font-semibold tabular-nums">
              {f.renewalsDue30Days} <span className="text-xs font-normal text-muted-foreground">(~{f.renewalsExpected30Days.toFixed(1)} buy again)</span>
            </dd>
          </div>
          <div>
            <dt className="text-xs text-muted-foreground">Renewal rate</dt>
            <dd className="font-semibold tabular-nums">{formatPercent(f.renewalRate, 0)}</dd>
          </div>
        </dl>
        <p className="border-t border-border pt-3 text-xs text-muted-foreground">
          {f.paidLast30Days} paid in the last 30 days
          {f.daysBetweenPayments != null &&
            (f.daysBetweenPayments <= 1 ? " · about one a day or more" : ` · about one every ${f.daysBetweenPayments} days`)}
          {f.lastPaymentUtc && ` · last ${formatRelative(f.lastPaymentUtc, now)}`}
        </p>
      </div>
    </Card>
  );
}

function People({ rows, onOpen, empty }: { rows: AdvisorPersonRow[]; onOpen: (r: AdvisorPersonRow) => void; empty: string }) {
  if (rows.length === 0) return <p className="nf-panel p-6 text-center text-sm text-muted-foreground">{empty}</p>;
  return (
    <ul className="space-y-2">
      {rows.map((r) => {
        const chance = r.renewChance ?? r.payChance;
        return (
          <li key={r.userId}>
            <button
              type="button"
              onClick={() => onOpen(r)}
              className="nf-panel flex w-full min-h-[64px] items-center gap-3 p-3 text-left transition-colors hover:bg-accent active:bg-accent"
            >
              <div className="flex size-11 shrink-0 flex-col items-center justify-center rounded-full bg-muted">
                <span className="text-sm font-bold tabular-nums leading-none">{pct(chance)}</span>
                <span className="mt-0.5 text-[9px] leading-none text-muted-foreground">{r.renewChance != null ? "renew" : "pay"}</span>
              </div>
              <div className="min-w-0 flex-1">
                <div className="flex flex-wrap items-center gap-1.5">
                  <span className="truncate text-sm font-semibold">{r.name}</span>
                  {r.reason && <Badge tone={REASONS[r.reason].tone}>{REASONS[r.reason].label}</Badge>}
                  {r.draftedAtUtc && <Badge tone="blue">Drafted</Badge>}
                  {r.emailOptedOut && <Badge>No emails</Badge>}
                </div>
                <p className="mt-0.5 line-clamp-2 text-xs text-muted-foreground">{r.why}</p>
                {r.painPoints[0] && r.painPoints[0] !== r.why && (
                  <p className="mt-0.5 line-clamp-1 text-[11px] text-warning-deep">{r.painPoints[0]}</p>
                )}
              </div>
              <ChevronRight className="size-4 shrink-0 text-muted-foreground" />
            </button>
          </li>
        );
      })}
    </ul>
  );
}

function Sources({ a }: { a: Advisor }) {
  const advice = new Map((a.brief?.sources ?? []).map((s) => [s.source.toLowerCase(), s.advice]));
  if (a.sources.length === 0)
    return <p className="nf-panel p-6 text-center text-sm text-muted-foreground">No sign-ups in the last 60 days yet.</p>;
  return (
    <div className="space-y-2">
      <p className="text-xs text-muted-foreground">
        Sign-ups in the last 60 days by where their browser first came from, and how far they got.
      </p>
      {a.sources.map((s) => (
        <div key={s.source} className="nf-panel p-3">
          <div className="flex items-baseline justify-between gap-2">
            <span className="truncate text-sm font-semibold">{s.source}</span>
            <span className="text-xs text-muted-foreground tabular-nums">{formatCount(s.visitors)} visitors</span>
          </div>
          <div className="mt-2 grid grid-cols-3 gap-2 text-center">
            {[
              { label: "Signed up", n: s.signups, rate: s.signupRate },
              { label: "Transcribed", n: s.transcribed, rate: s.signups ? s.transcribed / s.signups : null },
              { label: "Paid", n: s.paid, rate: s.paidRate },
            ].map((x) => (
              <div key={x.label} className="rounded-[8px] bg-muted px-1 py-1.5">
                <div className="text-base font-bold tabular-nums">{formatCount(x.n)}</div>
                <div className="text-[10px] text-muted-foreground">
                  {x.label}
                  {x.rate != null && ` · ${formatPercent(x.rate, 1)}`}
                </div>
              </div>
            ))}
          </div>
          {advice.get(s.source.toLowerCase()) && (
            <p className="mt-2 flex gap-1.5 text-xs">
              <Sparkles className="mt-0.5 size-3 shrink-0 text-brand" />
              {advice.get(s.source.toLowerCase())}
            </p>
          )}
        </div>
      ))}
    </div>
  );
}

function SentCard({ a, now }: { a: Advisor; now: number }) {
  return (
    <Card title="Follow-ups sent" hint="The last 60 days, and what each person did after.">
      {a.sent.length === 0 ? (
        <p className="text-sm text-muted-foreground">None yet.</p>
      ) : (
        <ul className="divide-y divide-border">
          {a.sent.map((s, i) => (
            <li key={i} className="flex items-center gap-2 py-2">
              <Mail className="size-4 shrink-0 text-muted-foreground" />
              <div className="min-w-0 flex-1">
                <div className="truncate text-sm">{s.name}: {s.subject}</div>
                <div className="text-[11px] text-muted-foreground">{formatRelative(s.sentAtUtc, now)}</div>
              </div>
              <Badge tone={s.paidSince ? "success" : s.cameBack ? "blue" : "neutral"}>
                {s.paidSince ? "Paid" : s.cameBack ? "Came back" : "Nothing yet"}
              </Badge>
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}

function BacktestCard({ a }: { a: Advisor }) {
  const b = a.backtest;
  return (
    <Card
      title="How the scores did"
      hint={`Scored as of ${day(b.asOfUtc)}, against the 30 days after.`}
      info="Every chance on this page is calibrated on this check: each band's chance is the share of people in that band a month back who actually paid, leaning on the raw score where a band has few people."
    >
      <div className="space-y-3 text-sm">
        <p>
          Of the <b>{b.top}</b> people scored most likely to pay, <b>{b.topPaid}</b> did ({pct(b.topRate)}), against{" "}
          {pct(b.baseRate)} of all {formatCount(b.scored)} scored.
        </p>
        <p>
          {b.renewalsDue === 0 ? (
            "No paid membership came up for renewal in that window yet."
          ) : (
            <>
              {b.renewed} of {b.renewalsDue} due memberships were bought again; the renewal chance called {b.renewalsCalledRight} of{" "}
              {b.renewalsDue} right.
            </>
          )}
        </p>
        <div className="space-y-1">
          {b.bands.map((band) => (
            <div key={band.low} className="flex items-center gap-2 text-xs">
              <span className="w-20 shrink-0 tabular-nums text-muted-foreground">
                {Math.round(band.low * 100)}–{Math.round(band.high * 100)}%
              </span>
              <div className="h-2 flex-1 overflow-hidden rounded-full bg-muted">
                <div className="h-full rounded-full bg-brand/70" style={{ width: `${Math.min(100, band.rate * 100)}%` }} />
              </div>
              <span className="w-24 shrink-0 text-right tabular-nums text-muted-foreground">
                {band.paid}/{band.people} → {pct(band.rate)}
              </span>
            </div>
          ))}
        </div>
      </div>
    </Card>
  );
}

/** One person: full screen on a phone. Their scores and why, Claude's reading, the email to send, what they did lately. */
function PersonSheet({ row, onClose, ai }: { row: AdvisorPersonRow | null; onClose: () => void; ai: boolean }) {
  const client = useQueryClient();
  const id = row?.userId ?? "";
  const person = useQuery({
    queryKey: ["advisor-person", id],
    queryFn: ({ signal }) => getAdvisorPerson(id, signal),
    enabled: Boolean(row),
  });
  const [reading, setReading] = useState<AdvisorReading | null>(null);
  const [reader, setReader] = useState(false);
  const [subject, setSubject] = useState("");
  const [body, setBody] = useState("");
  const [cta, setCta] = useState<AdvisorCta>("none");
  const [confirm, setConfirm] = useState<ConfirmRequest | null>(null);
  const now = useMemo(() => Date.now(), [row]);

  // A new person starts from their kept reading, if any.
  useEffect(() => {
    setReading(null);
    setSubject("");
    setBody("");
    setCta("none");
  }, [id]);
  useEffect(() => {
    const kept = person.data?.reading;
    if (kept && !reading) fill(kept);
  }, [person.data]);

  function fill(r: AdvisorReading) {
    setReading(r);
    setSubject(r.email.subject);
    setBody(r.email.paragraphs.join("\n\n"));
    setCta(r.email.cta);
  }

  async function read(fresh: boolean) {
    if (!row) return;
    setReader(true);
    try {
      fill(await readAdvisorPerson(row.userId, fresh));
      void client.invalidateQueries({ queryKey: ["advisor"] });
    } catch (e) {
      toast.error(errorText(e));
    } finally {
      setReader(false);
    }
  }

  const paragraphs = body.split(/\n\s*\n/).map((p) => p.trim()).filter(Boolean);
  const canSend = Boolean(row) && !row?.emailOptedOut && subject.trim().length > 0 && paragraphs.length > 0;

  function askSend() {
    if (!row) return;
    setConfirm({
      title: `Send to ${row.name}?`,
      body: (
        <div className="space-y-2 text-sm">
          <p>
            It goes to <b>{row.email}</b> from you, with replies to your inbox, as optional mail: it is held if today's
            sending limit is near.
          </p>
          <p className="rounded-[8px] bg-muted p-2 text-xs">
            <b>{subject.trim()}</b>
            <br />
            {paragraphs[0]}
          </p>
        </div>
      ),
      confirmLabel: "Send",
      onConfirm: async () => {
        await sendAdvisorFollowUp(row.userId, { reason: row.reason ?? row.stage, subject: subject.trim(), paragraphs, cta });
        toast.success(`Sent to ${row.name}`);
        void client.invalidateQueries({ queryKey: ["advisor"] });
        void client.invalidateQueries({ queryKey: ["advisor-person", row.userId] });
        onClose();
      },
    });
  }

  const p = person.data;
  return (
    <Sheet open={Boolean(row)} onOpenChange={(o) => !o && onClose()}>
      <SheetContent className="w-full gap-0 overflow-y-auto p-0 sm:max-w-lg">
        {row && (
          <>
            <SheetHeader className="border-b border-border pr-12">
              <SheetTitle className="text-lg">{row.name}</SheetTitle>
              <SheetDescription className="break-all">
                {row.email}
                {row.country && <> · <CountryCode code={row.country} /></>} · {STAGES[row.stage]}
              </SheetDescription>
            </SheetHeader>
            <div className="space-y-5 p-4 pb-28">
              <div className="grid grid-cols-2 gap-2">
                <div className="rounded-[10px] bg-muted p-3">
                  <div className="text-[11px] text-muted-foreground">{row.renewChance != null ? "Buys again" : "Pays in 30 days"}</div>
                  <div className="text-2xl font-bold tabular-nums">{pct(row.renewChance ?? row.payChance)}</div>
                </div>
                <div className="rounded-[10px] bg-muted p-3">
                  <div className="text-[11px] text-muted-foreground">Expected</div>
                  <div className="text-sm font-semibold">{row.expectedPayUtc ? day(row.expectedPayUtc) : "—"}</div>
                  <div className="text-[11px] text-muted-foreground">
                    {row.expectedAmountMinor && row.currency ? formatMoney(row.expectedAmountMinor, row.currency) : ""}
                  </div>
                </div>
              </div>

              {row.painPoints.length > 0 && (
                <section>
                  <h3 className="mb-1.5 text-xs font-semibold uppercase tracking-wide text-muted-foreground">In their way</h3>
                  <ul className="space-y-1 text-sm">
                    {row.painPoints.map((x) => (
                      <li key={x} className="flex gap-2">
                        <span className="mt-2 size-1.5 shrink-0 rounded-full bg-warning" />
                        {x}
                      </li>
                    ))}
                  </ul>
                </section>
              )}

              <section className="rounded-[12px] border border-brand/25 bg-brand/5 p-3">
                <div className="flex items-center justify-between gap-2">
                  <h3 className="flex items-center gap-1.5 text-sm font-semibold">
                    <Sparkles className="size-4 text-brand" /> Claude's reading
                  </h3>
                  {reading ? (
                    <Button size="xs" variant="ghost" onClick={() => void read(true)} disabled={reader || !ai}>
                      {reader ? <Loader2 className="animate-spin" /> : <RefreshCw />} Again
                    </Button>
                  ) : null}
                </div>
                {!reading ? (
                  <Button className="mt-3 h-11 w-full" onClick={() => void read(false)} disabled={reader || !ai}>
                    {reader ? <Loader2 className="animate-spin" /> : <Sparkles />}
                    {reader ? "Reading them…" : ai ? "Read them and draft an email" : "Claude isn't set up"}
                  </Button>
                ) : (
                  <div className="mt-2 space-y-2 text-sm">
                    <p>{reading.summary}</p>
                    {(reading.churnRead || reading.payRead) && (
                      <p className="text-muted-foreground">{reading.churnRead || reading.payRead}</p>
                    )}
                    <p>
                      <b>Next:</b> {reading.nextStep} <span className="text-muted-foreground">({reading.when})</span>
                    </p>
                    {reading.notes && (
                      <p className="rounded-[8px] bg-warning/10 p-2 text-xs text-warning-deep">Check first: {reading.notes}</p>
                    )}
                  </div>
                )}
              </section>

              {(reading || body) && (
                <section className="space-y-2">
                  <h3 className="text-xs font-semibold uppercase tracking-wide text-muted-foreground">
                    The email {reading && !reading.email.send && "(Claude suggests not writing yet)"}
                  </h3>
                  {row.emailOptedOut ? (
                    <p className="text-sm text-muted-foreground">They unsubscribed from our emails.</p>
                  ) : (
                    <>
                      <Input
                        value={subject}
                        onChange={(e) => setSubject(e.target.value)}
                        placeholder="Subject"
                        className="h-11 text-base sm:text-sm"
                        aria-label="Subject"
                      />
                      <p className="text-xs text-muted-foreground">Starts "Hi {row.name.split(" ")[0]}," and ends with your name.</p>
                      <Textarea
                        value={body}
                        onChange={(e) => setBody(e.target.value)}
                        rows={9}
                        className="text-base sm:text-sm"
                        aria-label="Message"
                      />
                      <Pills
                        label="Button"
                        value={cta}
                        onChange={setCta}
                        options={[
                          { value: "none", label: "No button" },
                          { value: "upgrade", label: "See the plans" },
                          { value: "app", label: "Open the app" },
                        ]}
                      />
                    </>
                  )}
                </section>
              )}

              {p && (
                <section>
                  <h3 className="mb-1.5 text-xs font-semibold uppercase tracking-wide text-muted-foreground">Why this score</h3>
                  <ul className="space-y-1">
                    {p.drivers.map((d) => (
                      <li key={d.label} className="flex items-center gap-2 text-xs">
                        <span className={cn("w-10 shrink-0 text-right tabular-nums font-medium", d.weight >= 0 ? "text-success-deep" : "text-danger-deep")}>
                          {d.weight >= 0 ? "+" : ""}
                          {d.weight.toFixed(1)}
                        </span>
                        <span>{d.label}</span>
                      </li>
                    ))}
                  </ul>
                  <dl className="mt-3 grid grid-cols-2 gap-2 text-xs">
                    <div><dt className="text-muted-foreground">Joined</dt><dd>{day(p.joinedUtc)} · {p.signupSource}</dd></div>
                    <div><dt className="text-muted-foreground">Active</dt><dd>{p.activeDays14} of 14 days</dd></div>
                    <div><dt className="text-muted-foreground">This month</dt><dd>{p.transcriptions30} transcriptions, {p.failed30} failed</dd></div>
                    <div><dt className="text-muted-foreground">Payments</dt><dd>{p.payments}</dd></div>
                    {p.membership && <div className="col-span-2"><dt className="text-muted-foreground">Membership</dt><dd>{p.membership}</dd></div>}
                  </dl>
                  {p.feedbackNotes.length > 0 && (
                    <div className="mt-3 space-y-1">
                      <div className="text-xs text-muted-foreground">They told us</div>
                      {p.feedbackNotes.map((n, i) => (
                        <blockquote key={i} className="border-l-2 border-border pl-2 text-xs italic">{n}</blockquote>
                      ))}
                    </div>
                  )}
                </section>
              )}

              {p && p.timeline.length > 0 && (
                <section>
                  <h3 className="mb-1.5 text-xs font-semibold uppercase tracking-wide text-muted-foreground">Lately</h3>
                  <ul className="space-y-1">
                    {p.timeline.map((t, i) => (
                      <li key={i} className="flex gap-2 text-xs">
                        <span className="w-16 shrink-0 text-muted-foreground">{formatRelative(t.atUtc, now)}</span>
                        <span className="min-w-0">{t.line}</span>
                      </li>
                    ))}
                  </ul>
                </section>
              )}

              {p && p.sent.length > 0 && (
                <section>
                  <h3 className="mb-1.5 text-xs font-semibold uppercase tracking-wide text-muted-foreground">Sent before</h3>
                  <ul className="space-y-1 text-xs">
                    {p.sent.map((s, i) => (
                      <li key={i}>
                        {formatRelative(s.sentAtUtc, now)}: “{s.subject}” · {s.paidSince ? "paid since" : s.cameBack ? "came back" : "nothing yet"}
                      </li>
                    ))}
                  </ul>
                </section>
              )}
            </div>
            {(reading || body) && !row.emailOptedOut && (
              <div className="sticky bottom-0 border-t border-border bg-background/95 p-3 backdrop-blur" style={{ paddingBottom: "max(0.75rem, env(safe-area-inset-bottom))" }}>
                <Button className="h-12 w-full text-base" onClick={askSend} disabled={!canSend}>
                  <Send /> Send to {row.name.split(" ")[0]}
                </Button>
              </div>
            )}
          </>
        )}
        <ConfirmDialog request={confirm} onClose={() => setConfirm(null)} />
      </SheetContent>
    </Sheet>
  );
}
