import { test } from "node:test";
import assert from "node:assert/strict";
import {
  WELCOME_PAYWALL_WITHIN_MS,
  shouldShowWelcomePaywall,
  welcomeBuyLabel,
  welcomeEyebrow,
  welcomePaywallKey,
  welcomePaywallUndecided,
  welcomePlans,
  yearPerMonthMinor,
  yearSavePercent,
} from "./welcomePaywall.ts";

const NOW = Date.UTC(2026, 10, 26, 12);
const NEW = { signedIn: true, known: true, isPro: false, joinedAt: NOW - 60_000, now: NOW, seen: false };

test("a new free account signed in sees it once", () => {
  assert.equal(shouldShowWelcomePaywall(NEW), true);
  assert.equal(shouldShowWelcomePaywall({ ...NEW, seen: true }), false);
});

test("never for a guest, a Pro account, or before the server has answered", () => {
  assert.equal(shouldShowWelcomePaywall({ ...NEW, signedIn: false }), false);
  assert.equal(shouldShowWelcomePaywall({ ...NEW, isPro: true }), false);
  assert.equal(shouldShowWelcomePaywall({ ...NEW, known: false }), false);
  assert.equal(shouldShowWelcomePaywall({ ...NEW, joinedAt: null }), false);
});

test("only within a day of the account being made; a clock behind the server's still counts", () => {
  assert.equal(shouldShowWelcomePaywall({ ...NEW, joinedAt: NOW - WELCOME_PAYWALL_WITHIN_MS + 1 }), true);
  assert.equal(shouldShowWelcomePaywall({ ...NEW, joinedAt: NOW - WELCOME_PAYWALL_WITHIN_MS }), false);
  assert.equal(shouldShowWelcomePaywall({ ...NEW, joinedAt: NOW - 3 * WELCOME_PAYWALL_WITHIN_MS }), false);
  assert.equal(shouldShowWelcomePaywall({ ...NEW, joinedAt: NOW + 90_000 }), true);
});

test("undecided until the plan and the account's age are read; a Pro answer decides at once", () => {
  assert.equal(welcomePaywallUndecided({ known: false, isPro: false, joinedAt: NOW }), true);
  assert.equal(welcomePaywallUndecided({ known: true, isPro: false, joinedAt: null }), true);
  assert.equal(welcomePaywallUndecided({ known: true, isPro: true, joinedAt: null }), false);
  assert.equal(welcomePaywallUndecided({ known: true, isPro: false, joinedAt: NOW }), false);
});

test("the key is per account", () => {
  assert.equal(welcomePaywallKey("u1"), "nf.proWelcome.u1");
});

const naira = [
  { id: "s", interval: "single", currency: "NGN", amountMinor: 300_000 },
  { id: "m", interval: "monthly", currency: "NGN", amountMinor: 750_000 },
  { id: "y", interval: "yearly", currency: "NGN", amountMinor: 6_000_000 },
  { id: "cm", interval: "monthly", currency: "NGN", amountMinor: 3_000_000, choirSeats: 25 },
];

test("Pro's month and year in the account's set, never the song or a choir plan", () => {
  const p = welcomePlans(naira);
  assert.equal(p?.monthly.id, "m");
  assert.equal(p?.yearly.id, "y");
  const choirFirst = [naira[3]!, ...naira];
  assert.equal(welcomePlans(choirFirst)?.monthly.id, "m");
});

test("no month or no year: nothing to offer", () => {
  assert.equal(welcomePlans(naira.filter((p) => p.id !== "y")), null);
  assert.equal(welcomePlans([]), null);
  // The two in different currencies are not a pair.
  assert.equal(
    welcomePlans([
      { interval: "monthly", currency: "NGN", amountMinor: 750_000 },
      { interval: "yearly", currency: "USD", amountMinor: 7_900 },
    ]),
    null,
  );
});

test("the year's saving is rounded down, and only when it saves", () => {
  assert.equal(yearSavePercent({ amountMinor: 750_000, currency: "NGN" }, { amountMinor: 6_000_000, currency: "NGN" }), 33);
  assert.equal(yearSavePercent({ amountMinor: 999, currency: "USD" }, { amountMinor: 7_900, currency: "USD" }), 34);
  assert.equal(yearSavePercent({ amountMinor: 499, currency: "USD" }, { amountMinor: 3_999, currency: "USD" }), 33);
  assert.equal(yearSavePercent({ amountMinor: 1_000, currency: "USD" }, { amountMinor: 12_000, currency: "USD" }), null);
  assert.equal(yearSavePercent({ amountMinor: 999, currency: "USD" }, { amountMinor: 7_900, currency: "NGN" }), null);
  assert.equal(yearSavePercent({}, { amountMinor: 7_900, currency: "USD" }), null);
});

test("the year a month: to the cent, to the whole naira", () => {
  assert.equal(yearPerMonthMinor({ amountMinor: 7_900, currency: "USD" }), 658);
  assert.equal(yearPerMonthMinor({ amountMinor: 6_000_000, currency: "NGN" }), 500_000);
  assert.equal(yearPerMonthMinor({ amountMinor: 6_100_000, currency: "NGN" }), 508_300);
});

test("the eyebrow names the first name in capitals, or none", () => {
  assert.equal(welcomeEyebrow("Ada Obi"), "YOU'RE IN, ADA");
  assert.equal(welcomeEyebrow("  "), "YOU'RE IN");
  assert.equal(welcomeEyebrow(null), "YOU'RE IN");
});

test("the button says the price and the period", () => {
  assert.equal(welcomeBuyLabel("₦60,000", "yearly"), "Get Pro · ₦60,000 a year");
  assert.equal(welcomeBuyLabel("$9.99", "monthly"), "Get Pro · $9.99 a month");
});
