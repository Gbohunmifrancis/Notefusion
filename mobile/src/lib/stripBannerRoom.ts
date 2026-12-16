/**
 * How tall the banner strip above the tab bar is right now (0 when none shows), so Home, Library and Hymns leave that
 * much more room under their content and Intercom's launcher on Home stands above it: the strip never covers a line.
 */
import { useSyncExternalStore } from "react";

let height = 0;
const listeners = new Set<() => void>();

export function setStripBannerHeight(next: number): void {
  const rounded = Math.max(0, Math.round(next));
  if (rounded === height) return;
  height = rounded;
  listeners.forEach((l) => l());
}

export function useStripBannerRoom(): number {
  return useSyncExternalStore(
    (l) => {
      listeners.add(l);
      return () => listeners.delete(l);
    },
    () => height,
  );
}
