/**
 * Whether the welcome paywall (lib/useWelcomePaywall) may still rise this session, or is on screen: Home's one-time
 * sheets (components/WhatsNew, lib/feedback's "How did you hear about us?") wait while it does, so none ever lands on
 * top of it. Kept apart, with no imports, so those can read it without importing the paywall's runtime.
 */

/** The signed-in account Home is showing, or null. */
let account: string | null = null;
/** The account whose paywall has been decided this session (shown, or not to be shown). */
let decided: string | null = null;
let showing = false;

export function welcomePaywallHolds(): boolean {
  return showing || (account !== null && decided !== account);
}

export function setWelcomePaywallAccount(id: string | null): void {
  account = id;
}

export function welcomePaywallDecided(id: string): void {
  decided = id;
}

export function isWelcomePaywallDecided(id: string): boolean {
  return decided === id;
}

export function setWelcomePaywallShowing(next: boolean): void {
  showing = next;
}
