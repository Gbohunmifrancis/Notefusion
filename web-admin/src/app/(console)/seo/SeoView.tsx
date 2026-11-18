"use client";

import { keepPreviousData, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";

import { getSeoInsights } from "@/api/endpoints";
import type { AiVisits, SeoInsights, SeoPage, SeoQuery, SeoSearch, SeoTotals } from "@/api/types";
import { Section } from "@/components/analytics/Section";
import { MetricRow } from "@/components/insights/Charts";
import { PageHeader } from "@/components/PageHeader";
import { EmptyView, StateView } from "@/components/StateView";
import { Button } from "@/components/ui/button";
import { formatCount, formatDayLong, formatDayShort, formatInstantDateTime, formatPercent } from "@/lib/format";

/* Search & AI: what Google Search shows the site for over its last 28 complete days against the 28 before (Search
 * Console, read with the Google Play service account and kept six hours on the server), the searches just past page one
 * that are worth a better page, the pages losing and gaining clicks, and the visits AI assistants sent (our own visit
 * records, by the referring site or ChatGPT's utm_source). */

const OFFSET_MINUTES = 60;
const SITE = "https://notefusion.studio";

/** "https://notefusion.studio/hymns/x" → "/hymns/x"; anything else as it is. */
const pathOf = (page: string | null) => (page ? (page.startsWith(SITE) ? page.slice(SITE.length) || "/" : page) : "—");

const signed = (n: number) => (n > 0 ? `+${formatCount(n)}` : n < 0 ? `−${formatCount(-n)}` : "±0");
const position = (p: number | null) => (p == null || p === 0 ? "—" : p.toFixed(1));

/** How a count moved, as a note under it, and whether that is good. */
function moved(now: number, before: number | undefined): { note: string; tone?: "up" | "down" } {
  if (before == null) return { note: "" };
  const diff = now - before;
  const share = before > 0 ? ` (${diff >= 0 ? "+" : "−"}${formatPercent(Math.abs(diff) / before, 0)})` : "";
  return { note: `${signed(diff)}${share} on the 28 days before`, ...(diff !== 0 ? { tone: diff > 0 ? "up" : "down" } : {}) };
}

export function SeoView() {
  const client = useQueryClient();
  const [rereading, setRereading] = useState(false);
  const state = useQuery({
    queryKey: ["seo-insights"],
    queryFn: ({ signal }) => getSeoInsights(false, signal),
    placeholderData: keepPreviousData,
  });

  async function readAgain() {
    setRereading(true);
    try {
      client.setQueryData(["seo-insights"], await getSeoInsights(true));
    } finally {
      setRereading(false);
    }
  }

  return (
    <div className="animate-fade-in space-y-5">
      <PageHeader
        title="Search & AI"
        subtitle="What people search to find us, the searches close to page one, pages on the move, and visits from AI assistants."
        breadcrumb={["Dashboard", "Search & AI"]}
        actions={
          <Button variant="outline" size="sm" onClick={readAgain} disabled={rereading}>
            {rereading ? "Reading Google…" : "Read Google again"}
          </Button>
        }
      />
      <StateView state={state} loadingLabel="Reading Search Console">
        {(d) => <SeoBody d={d} />}
      </StateView>
    </div>
  );
}

function SeoBody({ d }: { d: SeoInsights }) {
  return (
    <div className="space-y-8">
      <SearchPart s={d.search} />
      <AiPart ai={d.ai} />
    </div>
  );
}

function SearchPart({ s }: { s: SeoSearch }) {
  if (!s.connected) {
    return (
      <Section id="google" title="Google Search" description="Search Console has not answered.">
        <div className="nf-panel space-y-2 p-4 text-sm">
          <p className="font-medium text-foreground">{s.problem}</p>
          <p className="text-muted-foreground">
            The API reads Search Console with the Google Play service account. In Search Console, open the notefusion.studio
            property, Settings › Users and permissions, and add that account&apos;s email as a Restricted user. Then press Read
            Google again.
          </p>
        </div>
      </Section>
    );
  }
  const now = s.now as SeoTotals;
  const before = s.before ?? undefined;
  const clicks = moved(now.clicks, before?.clicks);
  const impressions = moved(now.impressions, before?.impressions);
  return (
    <>
      <Section
        id="google"
        title="Google Search"
        description={`${formatDayLong(s.from)} to ${formatDayLong(s.to)} (Google's latest full day), against ${formatDayShort(s.beforeFrom)} to ${formatDayShort(s.beforeTo)}. Read ${formatInstantDateTime(s.readAtUtc, OFFSET_MINUTES)}.`}
      >
        <MetricRow
          items={[
            { label: "Clicks", value: formatCount(now.clicks), note: clicks.note, tone: clicks.tone, info: "Times someone clicked through to the site from Google Search." },
            { label: "Impressions", value: formatCount(now.impressions), note: impressions.note, tone: impressions.tone, info: "Times a page of ours was shown in Google's results." },
            {
              label: "Click-through rate",
              value: formatPercent(now.ctr, 1),
              note: before ? `${formatPercent(before.ctr, 1)} the 28 days before` : null,
              info: "Clicks over impressions.",
            },
            {
              label: "Average position",
              value: position(now.position),
              note: before ? `${position(before.position)} the 28 days before` : null,
              ...(before && now.position !== before.position ? { tone: now.position < before.position ? ("up" as const) : ("down" as const) } : {}),
              info: "Where our pages sat in the results on average, 1 being first. Lower is better.",
            },
          ]}
        />
      </Section>
      <Section
        id="near"
        title="Close to page one"
        description="Searches we are shown for at positions 8 to 20, most shown first. A better page for one of these is the quickest way to more clicks."
      >
        <QueryTable rows={s.nearPageOne} empty="No search sits just past page one with 10 or more impressions." />
      </Section>
      <Section id="top" title="Top searches" description="The searches that brought the most clicks.">
        <QueryTable rows={s.topQueries} empty="No clicks from Google Search in these 28 days." />
      </Section>
      <div className="grid gap-8 lg:grid-cols-2">
        <Section id="losing" title="Pages losing clicks" description="Fewer clicks than the 28 days before, the biggest fall first.">
          <PageTable rows={s.losing} empty="No page lost clicks." />
        </Section>
        <Section id="gaining" title="Pages gaining clicks" description="More clicks than the 28 days before, the biggest rise first.">
          <PageTable rows={s.gaining} empty="No page gained clicks." />
        </Section>
      </div>
    </>
  );
}

function QueryTable({ rows, empty }: { rows: SeoQuery[]; empty: string }) {
  if (rows.length === 0) return <EmptyView message={empty} />;
  return (
    <div className="nf-panel overflow-x-auto p-3">
      <table className="w-full text-left text-xs">
        <thead className="text-muted-foreground">
          <tr>
            <th className="py-2 font-medium">Search</th>
            <th className="py-2 font-medium">Our page</th>
            <th className="py-2 text-right font-medium">Shown</th>
            <th className="py-2 text-right font-medium">Position</th>
            <th className="py-2 text-right font-medium">Clicks</th>
          </tr>
        </thead>
        <tbody className="divide-y divide-border">
          {rows.map((q) => (
            <tr key={q.query}>
              <td className="py-1.5 font-medium text-foreground">{q.query}</td>
              <td className="max-w-[16rem] truncate py-1.5 text-muted-foreground">
                {q.page ? (
                  <a href={q.page} target="_blank" rel="noreferrer" className="hover:text-brand">
                    {pathOf(q.page)}
                  </a>
                ) : (
                  "—"
                )}
              </td>
              <td className="py-1.5 text-right tabular-nums">{formatCount(q.impressions)}</td>
              <td className="py-1.5 text-right tabular-nums">
                {position(q.position)}
                {q.positionBefore != null && <span className="ml-1 text-muted-foreground">(was {position(q.positionBefore)})</span>}
              </td>
              <td className="py-1.5 text-right tabular-nums">
                {formatCount(q.clicks)}
                <span className="ml-1 text-muted-foreground">({signed(q.clicks - q.clicksBefore)})</span>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function PageTable({ rows, empty }: { rows: SeoPage[]; empty: string }) {
  if (rows.length === 0) return <EmptyView message={empty} />;
  return (
    <div className="nf-panel overflow-x-auto p-3">
      <table className="w-full text-left text-xs">
        <thead className="text-muted-foreground">
          <tr>
            <th className="py-2 font-medium">Page</th>
            <th className="py-2 text-right font-medium">Clicks</th>
            <th className="py-2 text-right font-medium">Before</th>
            <th className="py-2 text-right font-medium">Position</th>
          </tr>
        </thead>
        <tbody className="divide-y divide-border">
          {rows.map((p) => (
            <tr key={p.page}>
              <td className="max-w-[18rem] truncate py-1.5">
                <a href={p.page} target="_blank" rel="noreferrer" className="font-medium text-foreground hover:text-brand">
                  {pathOf(p.page)}
                </a>
              </td>
              <td className="py-1.5 text-right tabular-nums">{formatCount(p.clicks)}</td>
              <td className="py-1.5 text-right tabular-nums text-muted-foreground">{formatCount(p.clicksBefore)}</td>
              <td className="py-1.5 text-right tabular-nums">
                {position(p.position)}
                {p.positionBefore != null && <span className="ml-1 text-muted-foreground">(was {position(p.positionBefore)})</span>}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function AiPart({ ai }: { ai: AiVisits }) {
  const visits = moved(ai.visits, ai.visitsBefore);
  return (
    <Section
      id="ai"
      title="Visits from AI assistants"
      description={`${formatDayLong(ai.from)} to ${formatDayLong(ai.to)}: visits that came from ChatGPT, Perplexity, Claude, Gemini, Copilot and the like, by the site they came from or the tag ChatGPT adds to its links. Our own browsers are left out.`}
    >
      <div className="space-y-4">
        <MetricRow
          items={[
            { label: "Visits", value: formatCount(ai.visits), note: visits.note, tone: visits.tone, info: "Browser tab sessions that arrived from an AI assistant." },
            { label: "Visitors", value: formatCount(ai.visitors), info: "Different browsers among those visits." },
          ]}
        />
        {ai.assistants.length === 0 ? (
          <EmptyView message="No visit came from an AI assistant in these 56 days" hint="The guides and llms-full.txt are what assistants quote; listings elsewhere are what get us named." />
        ) : (
          <div className="grid gap-4 lg:grid-cols-2">
            <div className="nf-panel overflow-x-auto p-3">
              <table className="w-full text-left text-xs">
                <thead className="text-muted-foreground">
                  <tr>
                    <th className="py-2 font-medium">Assistant</th>
                    <th className="py-2 text-right font-medium">Visits</th>
                    <th className="py-2 text-right font-medium">28 days before</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-border">
                  {ai.assistants.map((a) => (
                    <tr key={a.assistant}>
                      <td className="py-1.5 font-medium text-foreground">{a.assistant}</td>
                      <td className="py-1.5 text-right tabular-nums">{formatCount(a.visits)}</td>
                      <td className="py-1.5 text-right tabular-nums text-muted-foreground">{formatCount(a.visitsBefore)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div className="nf-panel overflow-x-auto p-3">
              <table className="w-full text-left text-xs">
                <thead className="text-muted-foreground">
                  <tr>
                    <th className="py-2 font-medium">Page they landed on</th>
                    <th className="py-2 text-right font-medium">Visits</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-border">
                  {ai.landing.map((p) => (
                    <tr key={p.path}>
                      <td className="max-w-[18rem] truncate py-1.5">
                        <a href={SITE + p.path} target="_blank" rel="noreferrer" className="text-foreground hover:text-brand">
                          {p.path}
                        </a>
                      </td>
                      <td className="py-1.5 text-right tabular-nums">{formatCount(p.visits)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        )}
      </div>
    </Section>
  );
}
