"use client";

import { useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { BellRing, RefreshCw } from "lucide-react";

import { getServiceStatus, sendStatusTestAlert } from "@/api/endpoints";
import type { ServiceIncident, ServiceState, ServiceStatus, ServiceStatusRow } from "@/api/types";
import { Card } from "@/components/Card";
import { PageHeader } from "@/components/PageHeader";
import { StateView } from "@/components/StateView";
import { Button } from "@/components/ui/button";
import { formatInstantDateTime, formatRelative } from "@/lib/format";
import { getReportingOffset } from "@/lib/reporting";

const LABELS: Record<ServiceState, string> = {
  healthy: "Working",
  degraded: "Unhealthy",
  down: "Down",
  off: "Not set up",
  unknown: "Not checked",
};

const SKINS: Record<ServiceState, { dot: string; text: string; wash: string }> = {
  healthy: { dot: "bg-success", text: "text-success-deep", wash: "border-success/30 bg-success/10" },
  degraded: { dot: "bg-warning", text: "text-warning-deep", wash: "border-warning/30 bg-warning/10" },
  down: { dot: "bg-danger", text: "text-danger-deep", wash: "border-danger/30 bg-danger/10" },
  off: { dot: "bg-muted-foreground/40", text: "text-muted-foreground", wash: "border-border bg-muted/40" },
  unknown: { dot: "bg-muted-foreground/60", text: "text-muted-foreground", wash: "border-border bg-muted/40" },
};

const SUMMARIES: Record<ServiceState, string> = {
  healthy: "Every service answered the way it should.",
  degraded: "Something is answering, but not the way it should. It's marked below.",
  down: "Something isn't answering at all. It's marked below, and the admins have been emailed.",
  off: "Nothing to watch yet.",
  unknown: "Some services couldn't be looked at this time.",
};

function Dot({ status }: { status: ServiceState }) {
  return <span aria-hidden className={`inline-block size-2.5 shrink-0 rounded-full ${SKINS[status].dot}`} />;
}

function uptime(value: number | null): string {
  if (value == null) return "";
  if (value >= 0.99995) return "100%";
  return `${(Math.floor(value * 10000) / 100).toFixed(2)}%`;
}

function Row({ row, now }: { row: ServiceStatusRow; now: number }) {
  return (
    <li className="flex items-start gap-3 py-3">
      <span className="pt-1.5">
        <Dot status={row.status} />
      </span>
      <div className="min-w-0 flex-1">
        <div className="flex flex-wrap items-baseline justify-between gap-x-3 gap-y-0.5">
          <p className="text-[14px] font-medium text-foreground">{row.name}</p>
          <p className={`text-[13px] font-medium ${SKINS[row.status].text}`}>
            {LABELS[row.status]}
            {row.badSinceUtc ? ` · for ${formatRelative(row.badSinceUtc, now).replace(/ ago$/, "")}` : ""}
          </p>
        </div>
        <p className="mt-0.5 break-words text-[13px] leading-relaxed text-muted-foreground">{row.detail}</p>
        {row.uptime7Days != null ? (
          <p className="mt-0.5 text-[12px] text-muted-foreground">Up {uptime(row.uptime7Days)} of the last 7 days</p>
        ) : null}
      </div>
    </li>
  );
}

function Incident({ incident, offset }: { incident: ServiceIncident; offset: number }) {
  const open = incident.endedAtUtc == null;
  return (
    <li className="flex items-start gap-3 py-3">
      <span className="pt-1.5">
        <Dot status={open ? incident.status : "healthy"} />
      </span>
      <div className="min-w-0 flex-1">
        <p className="text-[14px] font-medium text-foreground">
          {incident.serviceName} {incident.status === "down" ? "down" : "unhealthy"}
          {open ? " · still going" : ""}
        </p>
        <p className="text-[12px] text-muted-foreground">
          {formatInstantDateTime(incident.startedAtUtc, offset)}
          {incident.endedAtUtc ? ` to ${formatInstantDateTime(incident.endedAtUtc, offset)}` : ""}
        </p>
        <p className="mt-0.5 break-words text-[13px] leading-relaxed text-muted-foreground">
          {open ? incident.lastDetail : incident.detail}
        </p>
      </div>
    </li>
  );
}

export function StatusView() {
  const client = useQueryClient();
  const [note, setNote] = useState<string | null>(null);

  const state = useQuery({
    queryKey: ["service-status"],
    queryFn: ({ signal }) => getServiceStatus(false, signal),
    refetchInterval: 30_000,
    staleTime: 0,
  });

  const checkNow = useMutation({
    mutationFn: () => getServiceStatus(true),
    onSuccess: (data) => client.setQueryData<ServiceStatus>(["service-status"], data),
  });

  const test = useMutation({
    mutationFn: sendStatusTestAlert,
    onSuccess: (r) =>
      setNote(`A test alert went to ${r.sentTo}${r.phones > 0 ? ` and ${r.phones} phone${r.phones === 1 ? "" : "s"}` : ""}.`),
    onError: (e: unknown) => setNote(e instanceof Error ? e.message : "The test alert didn't go."),
  });

  const offset = getReportingOffset();
  const now = Date.now();

  return (
    <div className="space-y-5">
      <PageHeader
        title="Status"
        subtitle="Every server, website and outside service NoteFusion depends on, looked at each minute. When one goes down or unhealthy, every admin is emailed at the highest priority, and again when it's back."
        breadcrumb={["System", "Status"]}
        actions={
          <div className="flex flex-wrap gap-2">
            <Button variant="outline" size="sm" onClick={() => test.mutate()} disabled={test.isPending}>
              <BellRing className="size-4" /> Send a test alert
            </Button>
            <Button size="sm" onClick={() => checkNow.mutate()} disabled={checkNow.isPending}>
              <RefreshCw className={`size-4 ${checkNow.isPending ? "animate-spin" : ""}`} /> Check now
            </Button>
          </div>
        }
      />

      {note ? <p className="text-[13px] text-muted-foreground">{note}</p> : null}

      <StateView state={state} loadingLabel="Looking at every service">
        {(status) => (
          <div className="space-y-5">
            <div className={`flex items-start gap-3 rounded-xl border px-4 py-3 ${SKINS[status.status].wash}`}>
              <span className="pt-1.5">
                <Dot status={status.status} />
              </span>
              <div className="min-w-0">
                <p className={`text-[15px] font-semibold ${SKINS[status.status].text}`}>
                  {status.status === "healthy" ? "All services working" : LABELS[status.status]}
                </p>
                <p className="text-[13px] text-muted-foreground">
                  {SUMMARIES[status.status]}{" "}
                  {status.checkedAtUtc ? `Last looked ${formatRelative(status.checkedAtUtc, now)}.` : ""}
                  {status.enabled
                    ? ` Alerts go to ${status.adminsAlerted} admin${status.adminsAlerted === 1 ? "" : "s"}.`
                    : " The minute's looks are off (Status__Enabled), so no alert is sent."}
                </p>
              </div>
            </div>

            <div className="grid gap-5 lg:grid-cols-2">
              {status.groups.map((group) => (
                <Card key={group.name} title={group.name}>
                  <ul className="divide-y divide-border">
                    {group.services.map((row) => (
                      <Row key={row.key} row={row} now={now} />
                    ))}
                  </ul>
                </Card>
              ))}
            </div>

            <Card title="Incidents in the last 7 days">
              {status.incidents.length === 0 ? (
                <p className="py-2 text-[13px] text-muted-foreground">None. Nothing has been down or unhealthy this week.</p>
              ) : (
                <ul className="divide-y divide-border">
                  {status.incidents.map((incident) => (
                    <Incident key={incident.id} incident={incident} offset={offset} />
                  ))}
                </ul>
              )}
            </Card>
          </div>
        )}
      </StateView>
    </div>
  );
}
