"use client";

import { useMutation } from "@tanstack/react-query";
import { Check, CircleAlert, Copy, Download, FileText, Loader2, ShieldCheck } from "lucide-react";
import { useState } from "react";
import { toast } from "sonner";

import { getAnalyticsExport } from "@/api/endpoints";
import type { AnalyticsExport } from "@/api/types";
import { Section } from "@/components/analytics/Section";
import { PageHeader } from "@/components/PageHeader";
import { Segmented } from "@/components/Segmented";
import { ErrorView } from "@/components/StateView";
import { Button } from "@/components/ui/button";
import { formatBytes, formatCount, formatInstantDateTime } from "@/lib/format";

/* Export for AI: every analytics page's aggregates for 7, 28 or 90 days as one Markdown document, under a preamble that
 * tells ChatGPT, Claude or Gemini what NoteFusion is, how to read the numbers, and what to recommend (blog posts, Play
 * custom store listings, the month's decisions). Built on the server from the pages' own queries, aggregates only, and
 * each build is in the audit log. Downloaded or copied from here; nothing is sent anywhere by the console. */

const OFFSET_MINUTES = 60;
const PREVIEW_CHARS = 6000;

type Days = "7" | "28" | "90";
const WINDOWS: { value: Days; label: string }[] = [
  { value: "7", label: "7 days" },
  { value: "28", label: "28 days" },
  { value: "90", label: "90 days" },
];

/** "notefusion-analytics-2026-11-23.md", by the day it was built (UTC), as the server names its download. */
const fileName = (e: AnalyticsExport) => `notefusion-analytics-${e.generatedAtUtc.slice(0, 10)}.md`;

function download(e: AnalyticsExport) {
  const url = URL.createObjectURL(new Blob([e.markdown], { type: "text/markdown;charset=utf-8" }));
  const link = document.createElement("a");
  link.href = url;
  link.download = fileName(e);
  document.body.appendChild(link);
  link.click();
  link.remove();
  URL.revokeObjectURL(url);
}

export function ExportView() {
  const [days, setDays] = useState<Days>("28");
  const [copied, setCopied] = useState(false);
  const build = useMutation({ mutationFn: (d: Days) => getAnalyticsExport(Number(d) as 7 | 28 | 90) });
  const e = build.data;

  async function copyAll() {
    if (!e) return;
    try {
      await navigator.clipboard.writeText(e.markdown);
      setCopied(true);
      toast.success("Copied. Paste it into ChatGPT, Claude or Gemini.");
      window.setTimeout(() => setCopied(false), 2000);
    } catch {
      toast.error("The browser would not copy it. Download the file instead.");
    }
  }

  return (
    <div className="animate-fade-in space-y-5">
      <PageHeader
        title="Export for AI"
        subtitle="Every analytics page in one Markdown document, with a ready prompt: hand it to ChatGPT, Claude or Gemini for blog posts to write, Play store listings and the month's decisions."
        breadcrumb={["Dashboard", "Export for AI"]}
      />

      <div className="nf-panel flex flex-wrap items-center gap-3 p-4">
        <Segmented options={WINDOWS} value={days} onChange={setDays} label="Window" />
        <Button onClick={() => build.mutate(days)} disabled={build.isPending}>
          {build.isPending ? <Loader2 className="animate-spin" aria-hidden="true" /> : <FileText aria-hidden="true" />}
          {build.isPending ? "Building…" : "Build export"}
        </Button>
        <p className="flex items-center gap-1.5 text-xs text-muted-foreground">
          <ShieldCheck size={14} aria-hidden="true" />
          Aggregates only: no names, email addresses, account ids or anything a person typed.
        </p>
      </div>

      {build.isError && <ErrorView error={build.error} onRetry={() => build.mutate(days)} retrying={build.isPending} />}

      {e && (
        <>
          <Section
            id="export"
            title={`The last ${e.days} days`}
            description={`Built ${formatInstantDateTime(e.generatedAtUtc, OFFSET_MINUTES)} (West Africa Time). ${formatBytes(e.bytes)}, about ${formatCount(Math.round(e.bytes / 4))} tokens.`}
            action={
              <div className="flex flex-wrap gap-2">
                <Button variant="outline" size="sm" onClick={() => download(e)}>
                  <Download aria-hidden="true" />
                  Download .md
                </Button>
                <Button variant="outline" size="sm" onClick={copyAll}>
                  {copied ? <Check aria-hidden="true" /> : <Copy aria-hidden="true" />}
                  {copied ? "Copied" : "Copy all"}
                </Button>
              </div>
            }
          >
            <ul className="grid gap-1.5 sm:grid-cols-2 lg:grid-cols-3">
              {e.sections.map((s) => (
                <li key={s.key} className="flex items-start gap-2 text-sm">
                  {s.ok ? (
                    <Check size={16} aria-hidden="true" className="mt-0.5 shrink-0 text-success" />
                  ) : (
                    <CircleAlert size={16} aria-hidden="true" className="mt-0.5 shrink-0 text-warning" />
                  )}
                  <span className="min-w-0">
                    <span className="text-foreground">{s.title}</span>
                    {!s.ok && <span className="block text-xs text-muted-foreground">Not available: {s.error ?? "unknown"}</span>}
                  </span>
                </li>
              ))}
            </ul>
          </Section>

          <Section
            id="preview"
            title="Preview"
            description={
              e.markdown.length > PREVIEW_CHARS
                ? `The first ${formatCount(PREVIEW_CHARS)} of ${formatCount(e.markdown.length)} characters. Download or copy for the whole document.`
                : "The whole document."
            }
          >
            <textarea
              readOnly
              aria-label="Export preview"
              value={e.markdown.slice(0, PREVIEW_CHARS)}
              className="nf-panel h-[60dvh] w-full resize-y p-3 font-mono text-xs leading-relaxed text-foreground"
            />
          </Section>
        </>
      )}
    </div>
  );
}
