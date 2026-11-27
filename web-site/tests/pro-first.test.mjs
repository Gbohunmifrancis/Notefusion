// node --test web-site/tests/*.test.mjs
// pro-first.js is a plain browser script that sets window.NfProFirst; mobile/src/lib/proFirst.test.ts runs the same cases.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/pro-first.js", import.meta.url), "utf8"), { window, Math, String });
const { proFirst, valueLine, timesWords } = window.NfProFirst;

// The seeded prices (BillingSeeder), with Pro's songs as GET /api/billing/plans carries them.
const plan = (code, amountMinor, currency, interval, extra = {}) => ({ id: code, code, name: code, amountMinor, currency, interval, ...extra });
const pro = (code, amountMinor, currency, interval) => plan(code, amountMinor, currency, interval, { songsPerMonth: 20 });
const NG = [pro("pro_monthly_ngn", 750000, "NGN", "monthly"), pro("pro_yearly_ngn_v2", 6000000, "NGN", "yearly"), plan("one_song_ngn_v2", 300000, "NGN", "single")];
const REGIONAL = [pro("pro_monthly_usd_regional", 499, "USD", "monthly"), pro("pro_yearly_usd_regional", 3999, "USD", "yearly"), plan("one_song_usd_regional_v3", 199, "USD", "single")];
const STANDARD = [pro("pro_monthly_usd", 999, "USD", "monthly"), pro("pro_yearly_usd", 7900, "USD", "yearly"), plan("one_song_usd", 199, "USD", "single")];

test("Nigeria: Pro Monthly leads, framed against the naira single song", () => {
  const p = proFirst(NG);
  assert.equal(p.applies, true);
  assert.equal(p.monthly.code, "pro_monthly_ngn");
  assert.equal(p.priceLine, "₦7,500 a month");
  assert.equal(p.valueLine, "20 songs a month for the price of 2½ single songs");
  assert.equal(p.yearlySave, 33);
  assert.equal(p.singleLine, "Just this song · ₦3,000");
});

test("the regional dollar set: about 2½ single songs", () => {
  const p = proFirst(REGIONAL);
  assert.equal(p.priceLine, "$4.99 a month");
  assert.equal(p.valueLine, "20 songs a month for the price of about 2½ single songs");
  assert.equal(p.yearlySave, 33);
  assert.equal(p.singleLine, "Just this song · $1.99");
});

test("the standard dollar set: about 5 single songs", () => {
  const p = proFirst(STANDARD);
  assert.equal(p.priceLine, "$9.99 a month");
  assert.equal(p.valueLine, "20 songs a month for the price of about 5 single songs");
  assert.equal(p.yearlySave, 34);
});

test("the single is shown only once asked for", () => {
  assert.equal(proFirst(STANDARD).showSingle, false);
  assert.equal(proFirst(STANDARD, { revealed: true }).showSingle, true);
  assert.equal(proFirst(STANDARD).revealLabel, "Just this one song?");
});

test("no single on sale: nothing to reveal, Pro still described", () => {
  const p = proFirst(STANDARD.slice(0, 2), { revealed: true });
  assert.equal(p.applies, false);
  assert.equal(p.showSingle, false);
  assert.equal(p.singleLine, null);
  assert.equal(p.valueLine, "Unlimited hummed tunes and 20 whole songs a month");
});

test("Pro is read in the single's currency when naira and dollars are offered side by side", () => {
  const p = proFirst([...STANDARD.slice(0, 2), ...NG]);
  assert.equal(p.monthly.code, "pro_monthly_ngn");
  assert.equal(p.yearly.code, "pro_yearly_ngn_v2");
});

test("choir plans never stand in for Pro", () => {
  const p = proFirst([plan("choir_monthly_usd", 1999, "USD", "monthly", { choirSeats: 25 }), ...STANDARD]);
  assert.equal(p.monthly.code, "pro_monthly_usd");
});

test("a weak comparison, or Pro's songs unknown, falls back to a plain value line", () => {
  // Pro's month dearer than half its songs bought one at a time.
  const dear = [pro("m", 2500, "USD", "monthly"), plan("s", 199, "USD", "single")];
  assert.equal(proFirst(dear).valueLine, "Unlimited hummed tunes and 20 whole songs a month");
  // An API that does not say how many songs Pro gives.
  const unknown = [plan("m", 999, "USD", "monthly"), plan("s", 199, "USD", "single")];
  assert.equal(proFirst(unknown).valueLine, "Unlimited hummed tunes, whole songs and every download");
  // Pro cheaper than one song says nothing as a comparison.
  assert.equal(valueLine(pro("m", 100, "USD", "monthly"), plan("s", 199, "USD", "single")), "Unlimited hummed tunes and 20 whole songs a month");
});

test("an offer's monthly price is the one compared", () => {
  const p = proFirst(STANDARD, { monthlyAmountMinor: 699 });
  assert.equal(p.priceLine, "$6.99 a month");
  assert.equal(p.valueLine, "20 songs a month for the price of about 3½ single songs");
});

test("the times are said to the half, 'about' unless exact", () => {
  assert.equal(timesWords(2.5), "2½ single songs");
  assert.equal(timesWords(5.02), "about 5 single songs");
  assert.equal(timesWords(1), "1 single song");
  assert.equal(timesWords(0.6), null);
});

test("the reveal's words carry the value line", () => {
  assert.equal(proFirst(NG).revealMessage, "Pay once for the song you need now, no subscription. With Pro: 20 songs a month for the price of 2½ single songs.");
});
