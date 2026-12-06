/**
 * A tap you feel, on a phone that can (Android's Chrome; iPhones' Safari has no vibration and is skipped quietly).
 * Kept short, like the app's (mobile expo-haptics "light"), and never with reduced motion.
 *
 * `installTapHaptics` gives every primary or destructive button, every nav row and every switch a tick as it is
 * pressed, once for the whole console, so no page has to remember to.
 */

type Feel = "tap" | "select" | "success" | "warning";

const PATTERNS: Record<Feel, number | number[]> = {
  tap: 8,
  select: 5,
  success: [10, 60, 18],
  warning: [24, 50, 24],
};

function quiet(): boolean {
  try {
    return window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  } catch {
    return false;
  }
}

export function haptic(feel: Feel = "tap"): void {
  if (typeof navigator === "undefined" || typeof navigator.vibrate !== "function" || quiet()) return;
  try {
    navigator.vibrate(PATTERNS[feel]);
  } catch {
    // Some browsers throw before the page has been touched; nothing to feel then.
  }
}

/** What a press feels like: the button's own `data-haptic`, else by kind. Null: nothing. */
function feelFor(target: Element): Feel | null {
  const own = target.closest<HTMLElement>("[data-haptic]");
  if (own) return (own.dataset.haptic as Feel) || "tap";
  const button = target.closest<HTMLElement>('[data-slot="button"]');
  if (button && button.getAttribute("aria-disabled") !== "true" && !(button as HTMLButtonElement).disabled) {
    const variant = button.dataset.variant;
    if (variant === "default") return "tap";
    if (variant === "destructive") return "warning";
    return "select";
  }
  if (target.closest('[data-sidebar="menu-button"], [role="switch"], [role="tab"], [data-slot="toggle"]')) return "select";
  return null;
}

let installed = false;

/** Listens once, on the document, for presses; returns a function that stops (for tests and hot reload). */
export function installTapHaptics(): () => void {
  if (installed || typeof document === "undefined") return () => {};
  installed = true;
  const onDown = (event: PointerEvent) => {
    if (event.pointerType === "mouse") return;
    const feel = event.target instanceof Element ? feelFor(event.target) : null;
    if (feel) haptic(feel);
  };
  document.addEventListener("pointerdown", onDown, { passive: true });
  return () => {
    installed = false;
    document.removeEventListener("pointerdown", onDown);
  };
}
