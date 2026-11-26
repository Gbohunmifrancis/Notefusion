/**
 * The welcome paywall (screens/WelcomePaywallScreen): Pro offered once to a new account, right after sign-up, before
 * Home. Skippable ("Not now", "Start free"), and its "Get Pro" runs the Upgrade screen's own checkout for the plan
 * chosen. Pure, so it is tested (`welcomePaywall.test.ts`); `lib/useWelcomePaywall` reads the account and the phone.
 *
 * Not the payment welcome (`lib/proWelcome`, components/ProWelcomeModal), which greets a payment that has landed.
 */

/** A new account: made within this long. */
export const WELCOME_PAYWALL_WITHIN_MS = 24 * 60 * 60 * 1000;

/** AsyncStorage: set once the paywall has been shown to this account on this phone, so it never shows there again. */
export function welcomePaywallKey(userId: string): string {
  return `nf.proWelcome.${userId}`;
}

/**
 * Whether it shows now: a signed-in account (never a guest) the server has answered for and says is not Pro, made in
 * the last 24 hours (`createdAt` from /api/me; unknown is no), and not shown before on this phone. A clock a little
 * behind the server's (the account "made" in the future) still counts as new.
 */
export function shouldShowWelcomePaywall(x: {
  signedIn: boolean;
  /** The subscription has been read from the server (lib/subscription `known`). */
  known: boolean;
  isPro: boolean;
  /** When the account was made (ms), or null until the profile has been read. */
  joinedAt: number | null;
  now: number;
  /** Shown before to this account on this phone. */
  seen: boolean;
}): boolean {
  if (!x.signedIn || !x.known || x.isPro || x.seen || x.joinedAt === null) return false;
  return x.now - x.joinedAt < WELCOME_PAYWALL_WITHIN_MS;
}

/** What the decision waits on still being unread: until then nothing else on Home rises in its place. */
export function welcomePaywallUndecided(x: { known: boolean; isPro: boolean; joinedAt: number | null }): boolean {
  if (x.known && x.isPro) return false;
  return !x.known || x.joinedAt === null;
}

type PlanLike = { interval: string; currency: string; amountMinor: number; choirSeats?: number | null };

/**
 * Pro's month and year in the account's own set (the server lists only its region's plans: naira for Nigeria, the
 * regional or standard dollar set elsewhere): never the one-song purchase or a choir plan, both in the currency the
 * server lists first. Null when either is missing, and then the paywall is not shown.
 */
export function welcomePlans<T extends PlanLike>(plans: readonly T[]): { monthly: T; yearly: T } | null {
  const pro = plans.filter((p) => !p.choirSeats && (p.interval === "monthly" || p.interval === "yearly"));
  const currency = pro[0]?.currency;
  const monthly = pro.find((p) => p.interval === "monthly" && p.currency === currency);
  const yearly = pro.find((p) => p.interval === "yearly" && p.currency === currency);
  return monthly && yearly ? { monthly, yearly } : null;
}

type Price = { amountMinor?: number; currency?: string };

/**
 * "SAVE n%" on the year: twelve months against the year, rounded down so it never claims more than it saves. Null
 * when a price is unknown, the two are in different currencies, or the year saves nothing.
 */
export function yearSavePercent(monthly: Price, yearly: Price): number | null {
  if (!monthly.amountMinor || !yearly.amountMinor || !monthly.currency || monthly.currency !== yearly.currency) return null;
  const twelve = monthly.amountMinor * 12;
  const pct = Math.floor(((twelve - yearly.amountMinor) / twelve) * 100);
  return pct > 0 ? pct : null;
}

/** The year's share of a month in minor units: to the cent, but to the whole naira (as lib/price `yearNote`). */
export function yearPerMonthMinor(yearly: { amountMinor: number; currency: string }): number {
  const unit = yearly.currency === "NGN" ? 100 : 1;
  return Math.round(yearly.amountMinor / 12 / unit) * unit;
}

/** "YOU'RE IN, ADA", or "YOU'RE IN" with no name to say. */
export function welcomeEyebrow(fullName: string | null | undefined): string {
  const first = (fullName ?? "").trim().split(/\s+/)[0] ?? "";
  return first ? `YOU'RE IN, ${first.toUpperCase()}` : "YOU'RE IN";
}

/** The main button: "Get Pro · ₦60,000 a year", "Get Pro · $9.99 a month". */
export function welcomeBuyLabel(price: string, interval: "monthly" | "yearly"): string {
  return `Get Pro · ${price} ${interval === "yearly" ? "a year" : "a month"}`;
}
