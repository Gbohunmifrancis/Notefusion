"use client";

import { useQuery } from "@tanstack/react-query";
import { Lightbulb, X } from "lucide-react";
import Link from "next/link";
import { usePathname } from "next/navigation";
import { useEffect, useState } from "react";

import { getAdminAttention } from "@/api/endpoints";
import { Badge, type BadgeTone } from "@/components/Badge";
import { Button } from "@/components/ui/button";
import { cn } from "@/lib/utils";

/**
 * The Advisor's brief comes to the admin: a card on entering the console (and the moment a new brief is written, by the
 * live `attention` notice) while there is one they have not read, anywhere but on the Advisor itself. Its headline, the
 * first actions and who is waiting to be written to. "Open the Advisor" reads it (the page marks it seen, clearing the
 * badge); "Not now" hides it for this tab only, so the next visit to the console shows it again until it is read.
 * It shares the nav badges' query, so it costs no request of its own.
 */
const HIDDEN = "nf.advisor.cardHidden";
const IMPACT: Record<string, BadgeTone> = { high: "danger", medium: "warning", low: "neutral" };

function hiddenFor(): string | null {
  try {
    return sessionStorage.getItem(HIDDEN);
  } catch {
    return null;
  }
}

export function AdvisorBriefCard() {
  const pathname = usePathname() ?? "/";
  const attention = useQuery({
    queryKey: ["admin-attention"],
    queryFn: ({ signal }) => getAdminAttention(signal),
    refetchInterval: 120_000,
  });
  const brief = attention.data?.advisor ?? null;
  const [hidden, setHidden] = useState<string | null>(null);
  const [shown, setShown] = useState(false);
  useEffect(() => setHidden(hiddenFor()), []);
  const onAdvisor = pathname === "/advisor" || pathname.startsWith("/advisor/");
  const open = Boolean(brief) && !onAdvisor && hidden !== brief?.briefAtUtc;
  // Slides in a moment after the console draws, so it reads as news rather than part of the page.
  useEffect(() => {
    if (!open) {
      setShown(false);
      return;
    }
    const t = window.setTimeout(() => setShown(true), 600);
    return () => window.clearTimeout(t);
  }, [open]);

  if (!brief || !open) return null;

  function later() {
    if (!brief) return;
    try {
      sessionStorage.setItem(HIDDEN, brief.briefAtUtc);
    } catch {
      // Storage refused: it hides until the next render brings it back, which is fine.
    }
    setHidden(brief.briefAtUtc);
  }

  const more = brief.followUpCount - brief.followUpNames.length;
  const names = brief.followUpNames.join(", ") + (more > 0 ? ` and ${more} more` : "");
  return (
    <div
      role="dialog"
      aria-label="Today's brief from the Advisor"
      className={cn(
        "fixed inset-x-3 z-40 transition-all duration-300 sm:inset-x-auto sm:right-6 sm:w-[400px]",
        shown ? "translate-y-0 opacity-100" : "pointer-events-none translate-y-6 opacity-0",
      )}
      style={{ bottom: "max(0.75rem, env(safe-area-inset-bottom))" }}
    >
      <div className="max-h-[80dvh] overflow-y-auto rounded-[14px] border border-brand/30 bg-card p-4 shadow-xl">
        <div className="flex items-start gap-3">
          <span className="flex size-9 shrink-0 items-center justify-center rounded-full bg-brand/10 text-brand">
            <Lightbulb className="size-5" />
          </span>
          <div className="min-w-0 flex-1">
            <div className="text-[11px] font-semibold uppercase tracking-wide text-muted-foreground">Today's brief</div>
            <p className="mt-0.5 text-[15px] font-semibold leading-snug">{brief.headline}</p>
          </div>
          <button
            type="button"
            onClick={later}
            aria-label="Not now"
            className="-mr-1 -mt-1 flex size-9 shrink-0 items-center justify-center rounded-full text-muted-foreground hover:bg-accent"
          >
            <X className="size-4" />
          </button>
        </div>
        {brief.actions.length > 0 && (
          <ol className="mt-3 space-y-2">
            {brief.actions.map((a, i) => (
              <li key={i} className="flex gap-2 text-sm">
                <span className="mt-0.5 flex size-5 shrink-0 items-center justify-center rounded-full bg-muted text-[11px] font-semibold">
                  {i + 1}
                </span>
                <span className="min-w-0">
                  {a.title} <Badge tone={IMPACT[a.impact] ?? "neutral"}>{a.impact}</Badge>
                </span>
              </li>
            ))}
          </ol>
        )}
        {brief.followUpCount > 0 && (
          <p className="mt-3 rounded-[8px] bg-muted px-3 py-2 text-xs">
            <b>{brief.followUpCount}</b> to follow up{names ? `: ${names}` : ""}. Open one and Claude drafts their email.
          </p>
        )}
        <div className="mt-3 flex gap-2">
          <Button asChild className="h-11 flex-1">
            <Link href="/advisor">Open the Advisor</Link>
          </Button>
          <Button variant="outline" className="h-11" onClick={later}>
            Not now
          </Button>
        </div>
      </div>
    </div>
  );
}
