"use client";

import { keepPreviousData, useQuery } from "@tanstack/react-query";
import Link from "next/link";
import { useState } from "react";

import { getActivityInsights } from "@/api/endpoints";
import type { ActivityInsights } from "@/api/types";
import { Avatar } from "@/components/Avatar";
import { Badge } from "@/components/Badge";
import { BreakdownList } from "@/components/BreakdownList";
import { Card } from "@/components/Card";
import { DailyChart } from "@/components/DailyChart";
import { RangePicker, type Range } from "@/components/RangePicker";
import { Segmented } from "@/components/Segmented";
import { StatStrip, StatTile } from "@/components/StatStrip";
import { StateView } from "@/components/StateView";
import { addDays, changeAgainst, formatCount, formatRelative, reportingToday } from "@/lib/format";
import { getReportingOffset } from "@/lib/reporting";
import { CountryCode } from "@/components/CountryFlag";

/* What customers did in a window, against the one before: how many actions and people, phone against web, a day at a
 * time, the hours they are about (West Africa Time), what they do most, the phone screens they open and who is most
 * active. Read off the same rows as the feed (`GET /api/admin/activity/insights`), admins and the team left out. */

type Client = "all" | "phone" | "web";

const WHERE: Record<ActivityInsights["topActions"][number]["where"], { label: string; tone: "blue" | "neutral" | "premium" }> = {
  phone: { label: "Phone", tone: "blue" },
  web: { label: "Web", tone: "neutral" },
  both: { label: "Both", tone: "premium" },
};

/** The hour bars: 24 columns, the busiest full height, labelled every three hours. */
function Hours({ byHour }: { byHour: number[] }) {
  const top = Math.max(1, ...byHour);
  const busiest = byHour.indexOf(Math.max(...byHour));
  return (
    <div>
      <div className="flex h-36 items-end gap-[3px]" role="img" aria-label={`Busiest hour ${busiest}:00 West Africa Time`}>
        {byHour.map((count, hour) => (
          <div key={hour} className="group relative flex h-full flex-1 items-end">
            <div
              className={`w-full rounded-t-[3px] transition-colors ${hour === busiest ? "bg-primary" : "bg-primary/35 group-hover:bg-primary/60"}`}
              style={{ height: `${Math.max(2, (count / top) * 100)}%` }}
            />
            <span className="pointer-events-none absolute -top-7 left-1/2 z-10 hidden -translate-x-1/2 whitespace-nowrap rounded-md border border-border bg-popover px-1.5 py-0.5 text-[11px] tabular-nums text-foreground shadow-sm group-hover:block">
              {String(hour).padStart(2, "0")}:00 · {formatCount(count)}
            </span>
          </div>
        ))}
      </div>
      <div className="mt-1.5 flex text-[10.5px] tabular-nums text-faint">
        {byHour.map((_, hour) => (
          <span key={hour} className="flex-1 text-center">
            {hour % 3 === 0 ? String(hour).padStart(2, "0") : ""}
          </span>
        ))}
      </div>
      <p className="mt-2 text-[12px] text-muted-foreground">
        Busiest at {String(busiest).padStart(2, "0")}:00 West Africa Time.
      </p>
    </div>
  );
}

function TopActions({ d }: { d: ActivityInsights }) {
  const top = Math.max(1, ...d.topActions.map((a) => a.count));
  if (d.topActions.length === 0) return <p className="text-sm text-muted-foreground">Nothing recorded in this window.</p>;
  return (
    <ol className="space-y-2.5">
      {d.topActions.map((a) => (
        <li key={a.name}>
          <div className="flex items-baseline justify-between gap-3">
            <span className="min-w-0 truncate text-[13px] font-medium text-foreground" title={a.name}>
              {a.title}
            </span>
            <span className="shrink-0 text-[12px] tabular-nums text-muted-foreground">
              <span className="font-semibold text-foreground">{formatCount(a.count)}</span> · {formatCount(a.people)}{" "}
              {a.people === 1 ? "person" : "people"}
            </span>
          </div>
          <div className="mt-1 flex items-center gap-2">
            <div className="h-1.5 flex-1 overflow-hidden rounded-full bg-muted">
              <div className="h-full rounded-full bg-primary/70" style={{ width: `${(a.count / top) * 100}%` }} />
            </div>
            <Badge tone={WHERE[a.where].tone}>{WHERE[a.where].label}</Badge>
          </div>
        </li>
      ))}
    </ol>
  );
}

function TopPeople({ d }: { d: ActivityInsights }) {
  const now = Date.now();
  if (d.topPeople.length === 0) return <p className="px-5 pb-5 text-sm text-muted-foreground">Nobody in this window.</p>;
  return (
    <ul className="divide-y divide-border-light border-t border-border-light">
      {d.topPeople.map((p) => (
        <li key={p.userId} className="flex items-center gap-3 px-5 py-3">
          <Avatar name={p.name || p.email || "Account"} size={30} />
          <div className="min-w-0 flex-1">
            <Link href={`/users/${p.userId}`} className="block truncate text-[13px] font-medium text-foreground hover:text-brand">
              {p.name || p.email || "Account"}
            </Link>
            <p className="truncate text-[11.5px] text-faint">
              {p.country && <><CountryCode code={p.country} /> · </>}mostly {p.topAction ?? "—"} · last {formatRelative(p.lastAtUtc, now)}
            </p>
          </div>
          <div className="shrink-0 text-right">
            <p className="text-[13px] font-semibold tabular-nums text-foreground">{formatCount(p.actions)}</p>
            <p className="text-[11px] tabular-nums text-faint">
              {p.activeDays} {p.activeDays === 1 ? "day" : "days"}
            </p>
          </div>
          <div className="hidden shrink-0 flex-col items-end gap-0.5 text-[11.5px] sm:flex">
            <Link href={`/activity?tab=feed&userId=${p.userId}`} className="text-brand hover:underline">
              Their feed
            </Link>
            <Link href={`/activity/journey?userId=${p.userId}`} className="text-brand hover:underline">
              Journey
            </Link>
          </div>
        </li>
      ))}
    </ul>
  );
}

export function InsightsTab() {
  const offset = getReportingOffset();
  const today = reportingToday(offset);
  const [range, setRange] = useState<Range>({ from: addDays(today, -6), to: today });
  const [client, setClient] = useState<Client>("all");

  const state = useQuery({
    queryKey: ["activity-insights", range.from, range.to, client],
    queryFn: ({ signal }) => getActivityInsights(range.from, range.to, client === "all" ? undefined : client, signal),
    placeholderData: keepPreviousData,
  });

  return (
    <div className="space-y-5">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <p className="max-w-2xl text-[13px] text-muted-foreground">
          What customers did, against the same length of time before: every action the server, the phone app and the
          signed-in web app recorded. Up to 92 days.
        </p>
        <div className="flex flex-wrap items-center gap-2">
          <Segmented<Client>
            label="Where"
            options={[
              { value: "all", label: "All" },
              { value: "phone", label: "Phone" },
              { value: "web", label: "Web" },
            ]}
            value={client}
            onChange={setClient}
          />
          <RangePicker value={range} offsetMinutes={offset} onChange={setRange} />
        </div>
      </div>

      <StateView state={state} loadingLabel="Reading what people did">
        {(d) => {
          const perPerson = d.people === 0 ? 0 : d.actions / d.people;
          const before = d.previousPeople === 0 ? 0 : d.previousActions / d.previousPeople;
          const phoneShare = d.actions === 0 ? 0 : d.phoneActions / d.actions;
          return (
            <>
              {d.truncated && (
                <p className="rounded-md border border-warning/40 bg-warning/10 px-3.5 py-2.5 text-[12.5px] text-warning-deep">
                  This window holds more rows than are read at once; the figures count the newest ones. Pick fewer days.
                </p>
              )}
              <StatStrip>
                <StatTile
                  label="Actions"
                  value={formatCount(d.actions)}
                  change={changeAgainst(d.actions, d.previousActions)}
                  hint="Everything customers did: taps, saves, transcriptions, settings, checkouts. Background events (the app opened or put away) are left out."
                />
                <StatTile
                  label="People"
                  value={formatCount(d.people)}
                  change={changeAgainst(d.people, d.previousPeople)}
                  hint="Accounts that did at least one thing in the window."
                />
                <StatTile
                  label="Actions a person"
                  value={perPerson.toFixed(1)}
                  change={before > 0 ? changeAgainst(Math.round(perPerson * 10), Math.round(before * 10)) : null}
                  hint="How much each active person did on average: depth, not reach."
                />
                <StatTile
                  label="On the phone"
                  value={`${Math.round(phoneShare * 100)}%`}
                  sub={`${formatCount(d.phoneActions)} phone · ${formatCount(d.webActions)} web`}
                  hint="Share of the actions taken in the phone app; the rest were on the website's app."
                />
              </StatStrip>

              <div className="grid gap-5 xl:grid-cols-2">
                <DailyChart
                  title="Actions a day"
                  data={d.daily.map((day) => ({ date: day.date, count: day.actions }))}
                  unit="actions"
                />
                <DailyChart
                  title="People a day"
                  data={d.daily.map((day) => ({ date: day.date, count: day.people }))}
                  unit="people"
                />
              </div>

              <div className="grid gap-5 xl:grid-cols-2">
                <Card title="What people do most" hint="The commonest actions, each with how many people took it and where.">
                  <TopActions d={d} />
                </Card>
                <div className="space-y-5">
                  <Card title="When they are about" hint="Actions by hour of the day, West Africa Time.">
                    <Hours byHour={d.byHour} />
                  </Card>
                  {client !== "web" && (
                    <Card title="Phone screens opened" hint="The phone app's screens, most viewed first.">
                      {d.screens.length === 0 ? (
                        <p className="text-sm text-muted-foreground">No screen views in this window.</p>
                      ) : (
                        <BreakdownList data={d.screens} />
                      )}
                    </Card>
                  )}
                </div>
              </div>

              <Card title="Most active people" hint="Who did the most, on how many days, and what they did most." bleed>
                <TopPeople d={d} />
              </Card>
            </>
          );
        }}
      </StateView>
    </div>
  );
}
