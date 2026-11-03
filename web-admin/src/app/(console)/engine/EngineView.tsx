"use client";

import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { useState } from "react";

import { getEngineFeedback } from "@/api/endpoints";
import type { EngineFeedback, EngineSetting } from "@/api/types";
import { Section, Takeaway } from "@/components/analytics/Section";
import { MetricRow, RankedBars } from "@/components/insights/Charts";
import { PageHeader } from "@/components/PageHeader";
import { EmptyView, StateView } from "@/components/StateView";
import { formatCount, formatPercent, UNKNOWN } from "@/lib/format";

/* The engine's feedback loop: what owners said of their results ("How did this transcription come out?", web and phone),
 * what they corrected on the sheets they looked at (the doh, the meter, the tempo, notes, the hymnbook version), and the
 * settings the engine tunes from them once a day (EngineTuner.cs), each with why it stands where it does. */

const ISSUE_LABELS: Record<string, string> = {
  notes: "Wrong notes",
  key: "Wrong doh",
  rhythm: "Rhythm or timing",
  missing: "Notes missing",
  other: "Something else",
};
const DAYS = [7, 30, 90] as const;
const rate = (num: number, den: number) => (den > 0 ? formatPercent(num / den, 0) : UNKNOWN);

export function EngineView() {
  const [days, setDays] = useState<(typeof DAYS)[number]>(30);
  const state = useQuery({
    queryKey: ["engine-feedback", days],
    queryFn: ({ signal }) => getEngineFeedback(days, signal),
    placeholderData: keepPreviousData,
  });
  return (
    <div className="animate-fade-in space-y-5">
      <PageHeader
        title="Engine feedback"
        subtitle="What people said of their transcriptions and what they corrected, and the settings the engine tunes from it once a day."
        breadcrumb={["Dashboard", "Engine feedback"]}
      />
      <div className="flex flex-wrap items-center gap-2 nf-panel p-3" role="group" aria-label="Period">
        {DAYS.map((d) => (
          <button
            key={d}
            type="button"
            onClick={() => setDays(d)}
            aria-pressed={days === d}
            className={`min-h-9 rounded-md px-3 text-xs font-medium ${days === d ? "bg-brand/15 text-brand" : "text-muted-foreground hover:bg-muted"}`}
          >
            Last {d} days
          </button>
        ))}
        {state.isFetching && <span className="text-xs text-muted-foreground">Updating…</span>}
      </div>
      <StateView state={state} loadingLabel="Loading engine feedback">
        {(d) =>
          d.verdicts.total === 0 && d.corrections.looked === 0 ? (
            <div className="space-y-8">
              <EmptyView message="No verdicts or corrections in these days" hint="They come from the result screen's question and from sheets people open and edit." />
              <SettingsSection settings={d.settings} />
            </div>
          ) : (
            <Body d={d} />
          )
        }
      </StateView>
    </div>
  );
}

function Body({ d }: { d: EngineFeedback }) {
  const v = d.verdicts;
  const c = d.corrections;
  const issues = Object.entries(v.issues)
    .map(([key, count]) => ({ label: ISSUE_LABELS[key] ?? key, count }))
    .sort((a, b) => b.count - a.count);
  return (
    <div className="space-y-8">
      <Section id="verdicts" title="What people said" description='"How did this transcription come out?" under every result, on the web and the phone. One answer per person and job.'>
        <MetricRow
          items={[
            { label: "Answers", value: formatCount(v.total) },
            { label: "Spot on", value: formatCount(v.spotOn), share: rate(v.spotOn, v.total) },
            { label: "Close", value: formatCount(v.close), share: rate(v.close, v.total) },
            { label: "Off", value: formatCount(v.off), share: rate(v.off, v.total) },
          ]}
        />
        <div className="mt-4 nf-panel p-4">
          <p className="mb-2 text-xs font-medium text-muted-foreground">What was off (Close and Off)</p>
          <RankedBars rows={issues} empty="No one has said what was off yet" />
        </div>
      </Section>

      <Section
        id="corrections"
        title="What people corrected"
        description="Sheets their owners opened, against what the engine first wrote. A sheet filed automatically and never opened is left out."
      >
        <MetricRow
          items={[
            { label: "Sheets looked at", value: formatCount(c.looked) },
            {
              label: "Doh changed",
              value: formatCount(c.dohChanged),
              share: rate(c.dohChanged, c.looked),
              note: `${formatCount(c.dohChangedToOffered)} to a doh the "which doh?" question offered`,
            },
            { label: "Asked \"which doh?\"", value: formatCount(c.dohAsked), share: rate(c.dohAsked, c.looked) },
            { label: "Notes edited", value: formatCount(c.notesEdited), share: rate(c.notesEdited, c.looked) },
            { label: "Meter changed", value: formatCount(c.meterChanged), share: rate(c.meterChanged, c.looked) },
            { label: "Tempo changed", value: formatCount(c.tempoChanged), share: rate(c.tempoChanged, c.looked) },
            { label: "Hymnbook version taken", value: formatCount(c.hymnTaken), share: rate(c.hymnTaken, c.looked) },
          ]}
        />
      </Section>

      <SettingsSection settings={d.settings} />
    </div>
  );
}

function SettingsSection({ settings }: { settings: EngineSetting[] }) {
  return (
    <Section
      id="settings"
      title="What the engine tunes itself"
      description="Once a day, from the last 30 days of answers and corrections. Each setting moves at most one step a day, never past its limits, and holds until 30 results are in."
    >
      <div className="grid gap-3 md:grid-cols-2">
        {settings.map((s) => (
          <div key={s.name} className="nf-panel p-4">
            <p className="text-xs font-medium text-muted-foreground">{s.label}</p>
            <p className="mt-1 font-mono text-2xl">
              {s.value.toFixed(2)}
              {s.previous !== s.value && (
                <span className="ml-2 text-xs text-muted-foreground">
                  was {s.previous.toFixed(2)}
                </span>
              )}
            </p>
            <p className="mt-1 text-[11px] text-muted-foreground">
              Starts at {s.default.toFixed(2)} · limits {s.min.toFixed(2)}–{s.max.toFixed(2)} · read from {formatCount(s.samples)} results
              {s.updatedAtUtc ? ` · ${new Date(s.updatedAtUtc).toLocaleString()}` : " · not tuned yet"}
            </p>
            {s.reason && <Takeaway>{s.reason}</Takeaway>}
          </div>
        ))}
      </div>
    </Section>
  );
}
