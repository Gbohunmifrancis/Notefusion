"use client";

import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { useState } from "react";

import { getMusicAnalytics } from "@/api/endpoints";
import type { MusicAnalytics, MusicCount } from "@/api/types";
import { Section, SectionNav } from "@/components/analytics/Section";
import { ChartCard, DataTable, MetricRow, RankedBars, StackedDaily } from "@/components/insights/Charts";
import { PageHeader } from "@/components/PageHeader";
import { RangePicker, type Range } from "@/components/RangePicker";
import { EmptyView, StateView } from "@/components/StateView";
import { useChartPalette } from "@/lib/chart";
import { addDays, formatCount, formatPercent, reportingToday, UNKNOWN } from "@/lib/format";

/* Music: songs members have ElevenLabs write and the practice grooves made for saved sheets. Counted off the song and groove
 * rows alone: never a person's words, idea or style text. Credits are what the rows record being sent (2,292 a generation). */

const SECTIONS = [
  { id: "use", label: "Use" },
  { id: "asked", label: "What is asked for" },
  { id: "failures", label: "Failures" },
] as const;

/** The API's reporting day is West Africa Time, as on the console's other pages. */
const OFFSET_MINUTES = 60;

const LANGUAGE_LABELS: Record<string, string> = { en: "English", yo: "Yorùbá" };

const words = (id: string) => id.replace(/[-_]/g, " ");
const rows = (list: MusicCount[], labels: Record<string, string> = {}) =>
  list.map((c) => ({ label: labels[c.id] ?? words(c.id), count: c.count }));

export function MusicView() {
  const [range, setRange] = useState<Range | null>(null);
  const state = useQuery({
    queryKey: ["music", range?.from, range?.to],
    queryFn: ({ signal }) => getMusicAnalytics(range?.from, range?.to, signal),
    placeholderData: keepPreviousData,
  });
  const picker: Range = range ?? { from: addDays(reportingToday(OFFSET_MINUTES), -29), to: reportingToday(OFFSET_MINUTES) };

  return (
    <div className="animate-fade-in space-y-5">
      <PageHeader
        title="Music"
        subtitle="Songs written and practice grooves made: how many a day, in which styles, what failed, and the ElevenLabs credits spent."
        breadcrumb={["Dashboard", "Music"]}
      />
      <div className="flex flex-wrap items-center gap-3 nf-panel p-3">
        <RangePicker value={picker} offsetMinutes={OFFSET_MINUTES} onChange={setRange} />
        <span className="text-[11px] text-muted-foreground">Numbers only: what people wrote is never shown here.</span>
        {state.isFetching && <span className="text-xs text-muted-foreground">Updating…</span>}
      </div>
      <SectionNav sections={SECTIONS} />
      <StateView state={state} loadingLabel="Loading Music">
        {(d) =>
          d.songs === 0 && d.grooves === 0 ? (
            <EmptyView message="No songs or grooves were asked for in these dates" hint="They appear once Music is switched on and members use it." />
          ) : (
            <div className="space-y-8">
              <UseSection d={d} />
              <AskedSection d={d} />
              <FailuresSection d={d} />
            </div>
          )
        }
      </StateView>
    </div>
  );
}

function UseSection({ d }: { d: MusicAnalytics }) {
  const c = useChartPalette();
  const failed = d.failures.reduce((n, f) => n + f.count, 0);
  return (
    <Section
      id="use"
      title="Use"
      description="Songs and grooves asked for each reporting day (WAT). Credits are read from how far each row got, so a failed one still counts if it reached ElevenLabs."
    >
      <MetricRow
        items={[
          { label: "Songs", value: formatCount(d.songs), note: `${formatCount(d.proSongs)} Pro · ${formatCount(d.trialSongs)} trial`, info: "Songs asked for in these dates. Pro and trial are the owner's membership now (the rows do not record which it was): anyone not on Pro is counted as the free try." },
          { label: "Grooves", value: formatCount(d.grooves), info: "Practice grooves asked for in these dates." },
          { label: "Credits spent", value: formatCount(d.creditsSpent), note: `${formatCount(d.generations)} generations`, info: "ElevenLabs credits at 2,292 a generation, for each generation the rows show was sent: a song's compose (two when refused and tried again) and a groove's (two when it came back off tempo twice). A groove's second loop that then fitted leaves no trace, so this is a close estimate." },
          { label: "Failed", value: formatCount(failed), share: failed ? formatPercent(failed / (d.songs + d.grooves), 0) : null, info: "Songs and grooves that ended failed." },
          { label: "Mean confidence", value: d.meanConfidence == null ? UNKNOWN : formatPercent(d.meanConfidence, 0), info: "The mean confidence of the sheets finished songs were read into." },
        ]}
      />
      <ChartCard
        title="Songs and grooves by day"
        info="Songs and grooves asked for each reporting day (WAT)."
        legend={[
          { label: "Songs", color: c.series5[0]! },
          { label: "Grooves", color: c.series5[1]! },
        ]}
        table={<DataTable head={["Day", "Songs", "Grooves", "Failed"]} rows={d.days.map((x) => [x.date, x.songs, x.grooves, x.failed])} />}
      >
        <StackedDaily
          data={d.days}
          series={[
            { key: "songs", label: "Songs" },
            { key: "grooves", label: "Grooves" },
          ]}
          unit="asked"
        />
      </ChartCard>
    </Section>
  );
}

function AskedSection({ d }: { d: MusicAnalytics }) {
  return (
    <Section id="asked" title="What is asked for" description="Style presets and languages of the songs, and the feels of the grooves. A typed style shows as custom; its words are never kept here.">
      <div className="grid gap-4 lg:grid-cols-3">
        <ChartCard title="Song styles" table={<DataTable head={["Style", "Songs"]} rows={d.byPreset.map((x) => [words(x.id), x.count])} />}>
          <RankedBars rows={rows(d.byPreset)} empty="No songs in these dates" />
        </ChartCard>
        <ChartCard title="Languages" table={<DataTable head={["Language", "Songs"]} rows={d.byLanguage.map((x) => [LANGUAGE_LABELS[x.id] ?? x.id, x.count])} />}>
          <RankedBars rows={rows(d.byLanguage, LANGUAGE_LABELS)} colorIndex={2} empty="No songs in these dates" />
        </ChartCard>
        <ChartCard title="Groove feels" table={<DataTable head={["Feel", "Grooves"]} rows={d.byFeel.map((x) => [words(x.id), x.count])} />}>
          <RankedBars rows={rows(d.byFeel)} colorIndex={4} empty="No grooves in these dates" />
        </ChartCard>
      </div>
    </Section>
  );
}

function FailuresSection({ d }: { d: MusicAnalytics }) {
  return (
    <Section id="failures" title="Failures" description="Why songs and grooves ended failed, by the code each gave.">
      <ChartCard title="Failures by code" table={<DataTable head={["Code", "Count"]} rows={d.failures.map((x) => [x.code, x.count])} />}>
        <RankedBars rows={d.failures.map((f) => ({ label: f.code, count: f.count }))} colorIndex={3} empty="Nothing failed in these dates" />
      </ChartCard>
    </Section>
  );
}
