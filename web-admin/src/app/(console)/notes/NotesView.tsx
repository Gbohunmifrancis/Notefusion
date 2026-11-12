"use client";

import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { useState } from "react";

import { getNotesAnalytics } from "@/api/endpoints";
import type { NotesAnalytics } from "@/api/types";
import { ChartCard, DataTable, MetricRow, RankedBars, StackedDaily } from "@/components/insights/Charts";
import { PageHeader } from "@/components/PageHeader";
import { RangePicker, type Range } from "@/components/RangePicker";
import { EmptyView, StateView } from "@/components/StateView";
import { useChartPalette } from "@/lib/chart";
import { addDays, formatCount, reportingToday, UNKNOWN } from "@/lib/format";

import { NotesFlags } from "./NotesFlags";

/* Notes, the in-app assistant: who needs a look (NotesFlags), then how much it is used, what it costs per credit and where
 * it fails. The numbers read nothing of what was said: the one thing people asked that is ever shown here is a request
 * Claude declined, read one account at a time behind a fresh unlock, and never what Notes answered. */

/** The API's reporting day is West Africa Time, as on the console's other pages. */
const OFFSET_MINUTES = 60;

/** The spec's target: Claude's cost for one credit. Above it the headline turns amber. */
const TARGET_USD_PER_CREDIT = 0.03;

const usd = (value: number, digits = 2) => `$${value.toFixed(digits)}`;

export function NotesView() {
  const [range, setRange] = useState<Range | null>(null);
  const state = useQuery({
    queryKey: ["notes-analytics", range?.from, range?.to],
    queryFn: ({ signal }) => getNotesAnalytics(range?.from, range?.to, signal),
    placeholderData: keepPreviousData,
  });
  const picker: Range = range ?? { from: addDays(reportingToday(OFFSET_MINUTES), -29), to: reportingToday(OFFSET_MINUTES) };

  return (
    <div className="animate-fade-in space-y-5">
      <PageHeader
        title="Notes"
        subtitle="The in-app assistant: who needs a look, then conversations, credits, what Claude costs per credit, failures, tools and proposed edits."
        breadcrumb={["Dashboard", "Notes"]}
      />
      <NotesFlags />
      <div className="flex flex-wrap items-center gap-3 nf-panel p-3">
        <RangePicker value={picker} offsetMinutes={OFFSET_MINUTES} onChange={setRange} />
        {state.isFetching && <span className="text-xs text-muted-foreground">Updating…</span>}
      </div>
      <StateView state={state} loadingLabel="Loading Notes">
        {(d) =>
          d.conversations === 0 && d.turnsAnswered === 0 && d.turnsFailed === 0 ? (
            <EmptyView message="No one has used Notes in these dates" hint="It is on for admins once Assistant__Enabled is set." />
          ) : (
            <NotesBody d={d} />
          )
        }
      </StateView>
    </div>
  );
}

function NotesBody({ d }: { d: NotesAnalytics }) {
  const c = useChartPalette();
  const over = d.costPerCreditUsd !== null && d.costPerCreditUsd > TARGET_USD_PER_CREDIT;
  const failRate = d.turnsAnswered + d.turnsFailed > 0 ? d.turnsFailed / (d.turnsAnswered + d.turnsFailed) : null;
  return (
    <div className="space-y-6">
      <MetricRow
        items={[
          {
            label: "Cost per credit",
            value: d.costPerCreditUsd === null ? UNKNOWN : usd(d.costPerCreditUsd, 4),
            warn: over,
            note: over ? `Above the ${usd(TARGET_USD_PER_CREDIT)} target` : `Target ${usd(TARGET_USD_PER_CREDIT)}`,
            info: `Claude's token cost over the credits charged in these dates. ${d.costNote}`,
          },
          { label: "Claude cost", value: usd(d.costUsd), info: "Tokens times the configured prices, failed turns included." },
          { label: "Credits charged", value: formatCount(d.creditsCharged), info: "Credits charged on answered turns, deleted conversations included." },
          { label: "Conversations", value: formatCount(d.conversations), info: "Conversations started in these dates." },
          {
            label: "Turns answered",
            value: formatCount(d.turnsAnswered),
            note: `${formatCount(d.turnsFailed)} failed${failRate === null ? "" : ` (${Math.round(failRate * 100)}%)`}`,
          },
          { label: "Packs bought", value: formatCount(d.packsBought), info: "Credit packs bought in these dates." },
        ]}
      />
      <ChartCard
        title="Credits by day"
        info="Credits charged each reporting day (WAT), by the pool that paid."
        legend={[
          { label: "Pro", color: c.series5[0]! },
          { label: "Free", color: c.series5[1]! },
          { label: "Bought", color: c.series5[2]! },
        ]}
        table={
          <DataTable
            head={["Day", "Conversations", "Answered", "Failed", "Pro", "Free", "Bought", "Packs"]}
            rows={d.days.map((x) => [x.date, x.conversations, x.answered, x.failed, x.proCredits, x.freeCredits, x.boughtCredits, x.packs])}
          />
        }
      >
        <StackedDaily
          data={d.days.map((x) => ({ date: x.date, pro: x.proCredits, free: x.freeCredits, bought: x.boughtCredits }))}
          series={[
            { key: "pro", label: "Pro" },
            { key: "free", label: "Free" },
            { key: "bought", label: "Bought" },
          ]}
          unit="credits"
        />
      </ChartCard>
      <div className="grid gap-4 lg:grid-cols-3">
        <ChartCard
          title="Failures"
          info="Failed turns by error code."
          table={<DataTable head={["Code", "Turns"]} rows={d.failures.map((f) => [f.key, f.count])} />}
        >
          <RankedBars rows={d.failures.map((f) => ({ label: f.key, count: f.count }))} colorIndex={1} empty="No failed turns" />
        </ChartCard>
        <ChartCard
          title="Tools used"
          info="How often each tool was called across turns."
          table={<DataTable head={["Tool", "Calls"]} rows={d.tools.map((t) => [t.key, t.count])} />}
        >
          <RankedBars rows={d.tools.map((t) => ({ label: t.key, count: t.count }))} empty="No tools used" />
        </ChartCard>
        <ChartCard
          title="Proposed edits"
          info="Edits Notes offered to a saved sheet and what the owner did."
          table={
            <DataTable
              head={["Status", "Proposals"]}
              rows={[["Offered", d.proposals.offered], ["Applied", d.proposals.applied], ["Dismissed", d.proposals.dismissed]]}
            />
          }
        >
          <RankedBars
            rows={[
              { label: "Offered", count: d.proposals.offered },
              { label: "Applied", count: d.proposals.applied },
              { label: "Dismissed", count: d.proposals.dismissed },
            ]}
            total={d.proposals.offered}
            colorIndex={3}
          />
        </ChartCard>
      </div>
      <p className="text-[11px] text-muted-foreground">{d.costNote}</p>
    </div>
  );
}
