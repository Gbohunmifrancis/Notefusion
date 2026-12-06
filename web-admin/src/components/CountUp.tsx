"use client";

import { useEffect, useRef, useState } from "react";

/**
 * A figure that counts to its new value, as the app's XP does: "₦7,500", "1,234", "42%" or "3.5k" keep their own
 * prefix, separators, decimals and suffix, and only the number moves (from the last value shown, or from zero on the
 * first paint, over 0.6 s, easing out). Text with no number, or reduced motion, is shown as it is.
 */
export function CountUp({ value }: { value: string }) {
  const parsed = parse(value);
  // Starts at zero (no flash of the final figure before the count), unless it will not move.
  const [shown, setShown] = useState(() => (parsed && !reduced() ? format(parsed, 0) : value));
  const from = useRef<number | null>(null);

  useEffect(() => {
    if (!parsed || reduced()) {
      setShown(value);
      if (parsed) from.current = parsed.number;
      return;
    }
    const start = from.current ?? 0;
    const end = parsed.number;
    from.current = end;
    if (start === end) {
      setShown(value);
      return;
    }
    const began = performance.now();
    let frame = 0;
    const step = (now: number) => {
      const t = Math.min(1, (now - began) / 600);
      const eased = 1 - Math.pow(1 - t, 3);
      setShown(t >= 1 ? value : format(parsed, start + (end - start) * eased));
      if (t < 1) frame = requestAnimationFrame(step);
    };
    frame = requestAnimationFrame(step);
    return () => cancelAnimationFrame(frame);
    // `parsed` is derived from `value`.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [value]);

  return <>{shown}</>;
}

type Parsed = { before: string; after: string; number: number; decimals: number; grouped: boolean };

/** The one number in `text` with what sits around it; null when there is none (or more than one). */
export function parse(text: string): Parsed | null {
  const match = /^([^\d-]*)(-?\d[\d,]*(?:\.\d+)?)([^\d]*)$/.exec(text);
  if (!match) return null;
  const digits = match[2]!;
  const number = Number(digits.replace(/,/g, ""));
  if (!Number.isFinite(number)) return null;
  return {
    before: match[1]!,
    after: match[3]!,
    number,
    decimals: digits.includes(".") ? digits.split(".")[1]!.length : 0,
    grouped: digits.includes(","),
  };
}

export function format(p: Parsed, n: number): string {
  const body = p.grouped
    ? n.toLocaleString("en-US", { minimumFractionDigits: p.decimals, maximumFractionDigits: p.decimals })
    : n.toFixed(p.decimals);
  return `${p.before}${body}${p.after}`;
}

function reduced(): boolean {
  try {
    return window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  } catch {
    return true;
  }
}
