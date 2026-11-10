"use client";

import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Loader2, Sparkles } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";

import {
  getAdvisorDrivers,
  writeAdvisorDecisions,
  type AdvisorDriver,
  type AdvisorDrivers,
  type AdvisorOutcome,
  type AdvisorStrength,
} from "@/api/advisor";
import { ApiError } from "@/api/client";
import { Badge, type BadgeTone } from "@/components/Badge";
import { Card } from "@/components/Card";
import { StateView } from "@/components/StateView";
import { Button } from "@/components/ui/button";
import { formatCount, formatRelative } from "@/lib/format";
import { cn } from "@/lib/utils";

/* What drives paying: for everyone who joined 30 to 120 days ago, what they did in their first week against whether
 * they paid within 30 days and whether they came back. The API counts and tests it; Claude writes the week's decisions
 * on it. Differences, not causes: the page says so. */

const STRENGTH: Record<AdvisorStrength, { label: string; tone: BadgeTone }> = {
  clear: { label: "Clear", tone: "success" },
  likely: { label: "Likely", tone: "blue" },
  hint: { label: "A hint", tone: "warning" },
  none: { label: "No difference", tone: "neutral" },
  few: { label: "Too few to say", tone: "neutral" },
};

const CONFIDENCE: Record<string, BadgeTone> = { high: "success", medium: "blue", low: "neutral" };

const pct = (p: number | null) => (p == null ? "—" : p > 0 && p < 0.01 ? "<1%" : `${Math.round(p * 100)}%`);

function day(iso: string): string {
  return new Date(iso).toLocaleDateString(undefined, { day: "numeric", month: "short" });
}

/** "3.2× as often", "half as often": the lift in words a phone can read. */
function liftWords(d: AdvisorDriver): string | null {
  if (d.lift == null || d.direction === "same") return null;
  if (d.lift >= 1) return `${d.lift >= 10 ? Math.round(d.lift) : d.lift.toFixed(1)}× as often`;
  return d.lift === 0 ? "never" : `${Math.round(d.lift * 100)}% as often`;
}

export function Drivers({ ai, asksLeft, now }: { ai: boolean; asksLeft: number; now: number }) {
  const state = useQuery({ queryKey: ["advisor-drivers"], queryFn: ({ signal }) => getAdvisorDrivers(signal), staleTime: 10 * 60_000 });
  const [outcome, setOutcome] = useState<AdvisorOutcome["key"]>("paid");
  return (
    <StateView state={state} loadingLabel="Counting the first weeks">
      {(d) =>
        d.people === 0 ? (
          <p className="nf-panel p-6 text-center text-sm text-muted-foreground">
            No one joined between 30 and 120 days ago yet, so there is nothing to compare.
          </p>
        ) : (
          <div className="space-y-4">
            <DecisionsCard d={d} ai={ai} asksLeft={asksLeft} now={now} />
            <Table d={d} outcome={outcome} onOutcome={setOutcome} />
          </div>
        )
      }
    </StateView>
  );
}

function DecisionsCard({ d, ai, asksLeft, now }: { d: AdvisorDrivers; ai: boolean; asksLeft: number; now: number }) {
  const client = useQueryClient();
  const [busy, setBusy] = useState(false);
  const decisions = d.decisions;

  async function write() {
    setBusy(true);
    try {
      await writeAdvisorDecisions();
      await Promise.all([
        client.invalidateQueries({ queryKey: ["advisor-drivers"] }),
        client.invalidateQueries({ queryKey: ["advisor"] }),
      ]);
    } catch (e) {
      toast.error(e instanceof ApiError ? e.message : "That didn't work. Try again.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <Card
      title="This week's decisions"
      hint={
        !ai
          ? "Claude isn't set up (Anthropic__ApiKey)."
          : d.decisionsAtUtc
            ? `Written ${formatRelative(d.decisionsAtUtc, now)} · written again each week`
            : "Written once a week from the table below"
      }
      action={
        <Button size="sm" variant={decisions ? "outline" : "default"} onClick={() => void write()} disabled={busy || !ai || asksLeft === 0}>
          {busy ? <Loader2 className="animate-spin" /> : <Sparkles />}
          {decisions ? "Write again" : "Write them"}
        </Button>
      }
    >
      {!decisions ? (
        <p className="text-sm text-muted-foreground">
          {busy ? "Claude is reading the table… this takes up to a minute." : "Not written yet."}
        </p>
      ) : (
        <div className="space-y-4">
          <p className="text-lg font-semibold leading-snug">{decisions.headline}</p>
          <ol className="space-y-4">
            {decisions.decisions.map((x, i) => (
              <li key={i} className="flex gap-3">
                <span className="mt-0.5 flex size-6 shrink-0 items-center justify-center rounded-full bg-brand/10 text-xs font-semibold text-brand-deep">
                  {i + 1}
                </span>
                <div className="min-w-0 space-y-1">
                  <div className="flex flex-wrap items-center gap-1.5">
                    <span className="text-sm font-medium">{x.title}</span>
                    <Badge tone={CONFIDENCE[x.confidence] ?? "neutral"}>{`${x.confidence} confidence`}</Badge>
                  </div>
                  <p className="text-sm">{x.do}</p>
                  <p className="text-xs text-muted-foreground">{x.evidence}</p>
                  <p className="text-xs text-muted-foreground">
                    <span className="font-medium text-foreground">Watch:</span> {x.measure}
                  </p>
                </div>
              </li>
            ))}
          </ol>
          {decisions.cautions.length > 0 && (
            <ul className="space-y-1 border-t pt-3 text-xs text-muted-foreground">
              {decisions.cautions.map((c, i) => (
                <li key={i}>{c}</li>
              ))}
            </ul>
          )}
        </div>
      )}
    </Card>
  );
}

function Table({
  d,
  outcome,
  onOutcome,
}: {
  d: AdvisorDrivers;
  outcome: AdvisorOutcome["key"];
  onOutcome: (o: AdvisorOutcome["key"]) => void;
}) {
  const o = d.outcomes.find((x) => x.key === outcome) ?? d.outcomes[0];
  if (!o) return null;
  const verb = o.key === "paid" ? "paid" : "came back";
  const said = o.drivers.filter((x) => x.strength !== "few");
  const few = o.drivers.filter((x) => x.strength === "few");
  return (
    <Card
      title="What they did in their first week"
      hint={`${formatCount(d.people)} people who joined ${day(d.fromUtc)} to ${day(d.toUtc)}, each given 30 days. ${formatCount(o.got)} ${verb} (${pct(o.baseRate)}).`}
      info="For each thing, the people who did it in their first seven days are compared with those who did not. For paying, only what they did before opening the checkout they paid counts. The label is an exact test (Fisher's): Clear is under 1 chance in 100 of seeing the split by luck, Likely under 1 in 20, A hint under 3 in 20. These are differences, not causes: people who were always going to pay also do more. With about twenty things tested, one Likely can be chance."
    >
      <div role="tablist" aria-label="Outcome" className="mb-3 flex gap-1.5">
        {d.outcomes.map((x) => (
          <button
            key={x.key}
            type="button"
            role="tab"
            aria-selected={x.key === o.key}
            onClick={() => onOutcome(x.key)}
            className={cn(
              "min-h-11 rounded-full border px-4 text-sm font-medium transition-colors",
              x.key === o.key ? "border-brand bg-brand text-white" : "border-border bg-card text-muted-foreground hover:text-foreground",
            )}
          >
            {x.key === "paid" ? "Paying" : "Coming back"}
          </button>
        ))}
      </div>
      {said.length === 0 ? (
        <p className="text-sm text-muted-foreground">Every group is still too small to compare. This fills in as more people join.</p>
      ) : (
        <ul className="divide-y">
          {said.map((x) => (
            <Row key={x.key} d={x} verb={verb} />
          ))}
        </ul>
      )}
      {few.length > 0 && (
        <p className="mt-3 border-t pt-3 text-xs text-muted-foreground">
          Too few people on one side to say: {few.map((x) => `${x.label.toLowerCase()} (${formatCount(x.did)})`).join(", ")}.
        </p>
      )}
    </Card>
  );
}

function Row({ d, verb }: { d: AdvisorDriver; verb: string }) {
  const s = STRENGTH[d.strength];
  const lift = liftWords(d);
  const max = Math.max(d.rateWith ?? 0, d.rateWithout ?? 0, 0.0001);
  const firm = d.strength === "clear" || d.strength === "likely";
  return (
    <li className="py-3 first:pt-0 last:pb-0">
      <div className="flex flex-wrap items-center gap-x-2 gap-y-1">
        <span className="text-sm font-medium">{d.label}</span>
        <Badge tone={s.tone}>{s.label}</Badge>
        {lift && d.strength !== "none" && (
          <span className={cn("text-xs font-semibold tabular-nums", d.direction === "more" ? "text-emerald-600 dark:text-emerald-400" : "text-muted-foreground")}>
            {lift}
          </span>
        )}
      </div>
      <div className="mt-2 space-y-1">
        {[
          { label: `Did (${formatCount(d.did)})`, rate: d.rateWith, n: d.didGot, strong: true },
          { label: `Did not (${formatCount(d.didNot)})`, rate: d.rateWithout, n: d.didNotGot, strong: false },
        ].map((b) => (
          <div key={b.label} className="grid grid-cols-[7.5rem_1fr_5.5rem] items-center gap-2 text-xs">
            <span className="truncate text-muted-foreground">{b.label}</span>
            <span className="h-2 overflow-hidden rounded-full bg-muted">
              <span
                className={cn("block h-full rounded-full", b.strong ? "bg-brand" : "bg-muted-foreground/40")}
                style={{ width: `${Math.round(((b.rate ?? 0) / max) * 100)}%` }}
              />
            </span>
            <span className="text-right tabular-nums">
              {pct(b.rate)} <span className="text-muted-foreground">({formatCount(b.n)})</span>
            </span>
          </div>
        ))}
      </div>
      <p className="mt-1.5 text-xs text-muted-foreground">
        {pct(d.reach)} of people did this.
        {firm && d.direction === "more" && d.extra >= 1
          ? ` If the rest ${verb} at the same rate, about ${formatCount(Math.round(d.extra))} more would have.`
          : ""}
      </p>
    </li>
  );
}
