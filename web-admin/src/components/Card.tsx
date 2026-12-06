"use client";

import { ChevronDown } from "lucide-react";
import { useEffect, useRef, useState } from "react";
import type { ReactNode } from "react";

import { InfoHint } from "@/components/InfoHint";
import { cn } from "@/lib/utils";

interface CardProps {
  title?: string;
  /** Sits under the title in small muted type. Use it for a caveat that must be read. */
  hint?: string;
  /** A longer explanation, tucked behind an ⓘ beside the title. */
  info?: string;
  /** Rendered at the top right — a grouping toggle, a range control, a count. */
  action?: ReactNode;
  /** Drop the body's padding so a table can reach the card's edges. */
  bleed?: boolean;
  /**
   * A card taller than `FOLD_AT` is folded to `FOLDED` with a fade and a "Show all" key, so a long list never pushes the
   * rest of the page a screen away. On by default; a card holding a form or a field never folds (its Save would hide).
   */
  fold?: boolean;
  className?: string;
  children: ReactNode;
}

/**
 * The single surface primitive. Everything on a page sits in one of these.
 *
 * It wears `.nf-panel` (src/app/globals.css): the card fill, a 1px hairline and a 10px corner,
 * so every page's cards share one quiet surface without each page restyling them.
 *
 * Not built on shadcn's `Card`. That one is a five-part composition (`CardHeader`,
 * `CardTitle`, `CardAction`, …) whose own `py-6`/`gap-6` rhythm would have to be overridden
 * at every call site to reach this padding, and its title slot has nowhere to put the ⓘ. This
 * component's whole value is that a page says `<Card title hint info action>` and gets the
 * arrangement for free.
 */
export function Card({
  title,
  hint,
  info,
  action,
  bleed = false,
  fold = true,
  className,
  children,
}: CardProps) {
  const hasHeader = Boolean(title || action);
  const body = bleed ? undefined : hasHeader ? "px-5 pb-5 pt-1" : "p-5";
  const { contentRef, folded, foldable, toggle, sectionRef } = useFold(fold);

  return (
    // `min-w-0`: as a grid item a card would otherwise refuse to shrink below the min-content
    // width of its own nowrap text, widening the track and scrolling the page sideways on a
    // phone. It is inert for a card that is not a grid or flex item.
    <section ref={sectionRef} className={cn("nf-panel overflow-hidden", className)}>
      {hasHeader && (
        <header
          className={cn(
            "flex flex-wrap items-center justify-between gap-x-4 gap-y-2 px-5 py-4",
            bleed && "border-b border-border"
          )}
        >
          <div className="min-w-0">
            {title && (
              <h2 className="flex items-center gap-1.5 text-sm font-semibold text-foreground">
                <span className="truncate">{title}</span>
                {info && <InfoHint text={info} />}
              </h2>
            )}
            {hint && <p className="mt-0.5 text-xs text-muted-foreground">{hint}</p>}
          </div>
          {action}
        </header>
      )}
      <div
        className={cn("relative", foldable && "transition-[max-height] duration-300 ease-out")}
        style={folded ? { maxHeight: FOLDED, overflow: "hidden" } : undefined}
      >
        <div ref={contentRef} className={body}>
          {children}
        </div>
        {folded && <div aria-hidden="true" className="nf-fold-fade pointer-events-none absolute inset-x-0 bottom-0 h-24" />}
      </div>
      {foldable && (
        <div className={cn("flex justify-center px-5 pb-4", folded ? "-mt-2" : "pt-1")}>
          <button
            type="button"
            onClick={toggle}
            aria-expanded={!folded}
            className="nf-press inline-flex items-center gap-1.5 rounded-full border border-border bg-card px-3.5 py-1.5 text-xs font-medium text-muted-foreground shadow-[var(--panel-shadow)] transition-colors hover:text-foreground"
          >
            {folded ? "Show all" : "Show less"}
            <ChevronDown size={14} aria-hidden="true" className={cn("transition-transform duration-200", !folded && "rotate-180")} />
          </button>
        </div>
      )}
    </section>
  );
}

/** Folded height, and the height past which a card folds (the slack keeps a card a little too tall from folding). */
const FOLDED = 520;
const FOLD_AT = 680;

function useFold(enabled: boolean) {
  const contentRef = useRef<HTMLDivElement>(null);
  const sectionRef = useRef<HTMLElement>(null);
  const [tall, setTall] = useState(false);
  const [open, setOpen] = useState(false);

  useEffect(() => {
    const el = contentRef.current;
    if (!enabled || !el || typeof ResizeObserver === "undefined") return;
    const measure = () =>
      setTall(!el.querySelector("input, textarea, select, form, [contenteditable='true']") && el.scrollHeight > FOLD_AT);
    measure();
    const watch = new ResizeObserver(measure);
    watch.observe(el);
    return () => watch.disconnect();
  }, [enabled]);

  const toggle = () => {
    setOpen((was) => {
      // Folding again from far down the card: bring its top back into sight rather than leave the reader below it.
      if (was) {
        const top = sectionRef.current?.getBoundingClientRect().top ?? 0;
        if (top < 0) sectionRef.current?.scrollIntoView({ block: "start", behavior: "smooth" });
      }
      return !was;
    });
  };

  return { contentRef, sectionRef, foldable: enabled && tall, folded: enabled && tall && !open, toggle };
}

