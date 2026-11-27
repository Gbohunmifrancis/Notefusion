import type { Plan } from "../api/types";

/**
 * Pro first (the owner's call, 26 Nov 2026): wherever the one-song purchase is offered, Pro Monthly leads with its value
 * framed against the single song from the region's own prices, and the single is shown only once the person asks for
 * it ("Just this one song?" / "Not now"). Pure, a copy of web-site/assets/pro-first.js with the same cases
 * (`proFirst.test.ts` ↔ web-site/tests/pro-first.test.mjs).
 */

type PlanLike = Pick<Plan, "amountMinor" | "currency" | "interval"> & Partial<Pick<Plan, "choirSeats" | "songsPerMonth">>;

export interface ProFirst<P extends PlanLike = Plan> {
  /** A single and Pro Monthly are both on sale: Pro leads and the single waits to be asked for. */
  applies: boolean;
  monthly: P | null;
  yearly: P | null;
  single: P | null;
  headline: string;
  /** "₦7,500 a month". */
  priceLine: string | null;
  /** "20 songs a month for the price of 2½ single songs", or a plain line when the comparison says little. */
  valueLine: string | null;
  /** The year's saving against twelve months, in whole percent. */
  yearlySave: number | null;
  /** The single is on screen: asked for, and on sale. */
  showSingle: boolean;
  revealLabel: string;
  /** "Just this song · $1.99". */
  singleLine: string | null;
  revealTitle: string;
  revealMessage: string;
}

/**
 * "$4.99", "₦7,500": `lib/price` `formatPrice`'s rule, kept here so this file has no runtime import (the tests run it
 * under node alone, as the web's copy).
 */
function formatPrice(amountMinor: number, currency: string): string {
  const whole = Math.trunc(amountMinor / 100);
  const minor = Math.abs(amountMinor % 100);
  const grouped = whole.toString().replace(/\B(?=(\d{3})+(?!\d))/g, ",");
  const major = minor === 0 && currency !== "USD" ? grouped : `${grouped}.${String(minor).padStart(2, "0")}`;
  const symbol = currency === "USD" ? "$" : currency === "NGN" ? "₦" : null;
  return symbol ? `${symbol}${major}` : `${currency} ${major}`;
}

function isPro(p: PlanLike | null | undefined): boolean {
  return !!p && !p.choirSeats && (p.interval === "monthly" || p.interval === "yearly");
}

/**
 * How many single songs Pro's month costs, as words: to the nearest half ("2½", "5"), "about" unless it is that
 * exactly. Null below one song, where the comparison says nothing.
 */
export function timesWords(ratio: number): string | null {
  const half = Math.round(ratio * 2) / 2;
  if (!(half >= 1)) return null;
  const whole = Math.floor(half);
  const words = String(whole) + (half > whole ? "½" : "");
  return (Math.abs(ratio - half) < 0.001 ? "" : "about ") + words + (half === 1 ? " single song" : " single songs");
}

/**
 * Pro's month against the single song: "20 songs a month for the price of about 2½ single songs". A plain line when
 * the songs Pro gives are not known, the two are in different currencies, or the comparison is weak (Pro's month
 * dearer than half its songs bought one at a time).
 */
export function valueLine(monthly: PlanLike, single: PlanLike | null | undefined, monthlyAmountMinor?: number): string {
  const songs = monthly.songsPerMonth && monthly.songsPerMonth > 0 ? monthly.songsPerMonth : 0;
  const plain = songs
    ? `Unlimited hummed tunes and ${songs} whole songs a month`
    : "Unlimited hummed tunes, whole songs and every download";
  if (!songs || !single || !(single.amountMinor > 0) || single.currency !== monthly.currency) return plain;
  const amount = monthlyAmountMinor && monthlyAmountMinor > 0 ? monthlyAmountMinor : monthly.amountMinor;
  const ratio = amount / single.amountMinor;
  const half = Math.round(ratio * 2) / 2;
  const times = timesWords(ratio);
  if (!times || songs < 2 * half) return plain;
  return `${songs} songs a month for the price of ${times}`;
}

/**
 * What to show where the one-song purchase is offered. `plans`: the region's Pro plans and its one-song purchase, in
 * any order (choir plans are left out); `revealed`: the person asked for the single; `monthlyAmountMinor`: Pro
 * Monthly's price under a running offer. Pro is in the single's currency (an account whose country is unknown is
 * offered naira and dollars side by side).
 */
export function proFirst<P extends PlanLike>(
  plans: readonly (P | null | undefined)[],
  opts: { revealed?: boolean; monthlyAmountMinor?: number } = {},
): ProFirst<P> {
  const list = plans.filter((p): p is P => !!p);
  const single = list.find((p) => p.interval === "single") ?? null;
  const pro = list.filter(isPro);
  const currency = single ? single.currency : pro[0]?.currency ?? null;
  const same = pro.filter((p) => p.currency === currency);
  const monthly = same.find((p) => p.interval === "monthly") ?? null;
  const yearly = same.find((p) => p.interval === "yearly") ?? null;
  const applies = !!(single && monthly);
  let save: number | null = null;
  if (monthly && yearly) {
    save = Math.round(100 - (yearly.amountMinor / (monthly.amountMinor * 12)) * 100);
    if (!(save > 0)) save = null;
  }
  const offered = opts.monthlyAmountMinor && opts.monthlyAmountMinor > 0 ? opts.monthlyAmountMinor : undefined;
  const value = monthly ? valueLine(monthly, single, offered) : null;
  return {
    applies,
    monthly,
    yearly,
    single,
    headline: "NoteFusion Pro",
    priceLine: monthly ? `${formatPrice(offered ?? monthly.amountMinor, monthly.currency)} a month` : null,
    valueLine: value,
    yearlySave: save,
    showSingle: applies && !!opts.revealed,
    revealLabel: "Just this one song?",
    singleLine: single ? `Just this song · ${formatPrice(single.amountMinor, single.currency)}` : null,
    revealTitle: "Just this one song?",
    revealMessage: value
      ? `Pay once for the song you need now, no subscription. With Pro: ${value.charAt(0).toLowerCase()}${value.slice(1)}.`
      : "Pay once for the song you need now, no subscription.",
  };
}
