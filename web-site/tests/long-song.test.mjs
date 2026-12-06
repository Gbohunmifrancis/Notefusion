// node --test web-site/tests/*.test.mjs
// Long-song honesty: the limit for the account, and which minutes to send.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/long-song.js", import.meta.url), "utf8"), { window });
const L = window.NfLongSong;

test("limitFor: guest 30 seconds, free week 1 minute, Pro, trial or bought 15 minutes", () => {
  assert.equal(L.limitFor({ guest: true, isPro: false, trialLeft: 0, boughtLeft: 0 }), 30);
  assert.equal(L.limitFor({ guest: false, isPro: false, trialLeft: 0, boughtLeft: 0 }), 60);
  assert.equal(L.limitFor({ guest: false, isPro: true, trialLeft: 0, boughtLeft: 0 }), 900);
  assert.equal(L.limitFor({ guest: false, isPro: false, trialLeft: 1, boughtLeft: 0 }), 900, "the trial has everything Pro has");
  assert.equal(L.limitFor({ guest: false, isPro: false, trialLeft: 0, boughtLeft: 2 }), 900, "a bought song reads the whole fifteen minutes");
});

test("needsChoice: only a recording past the limit", () => {
  assert.equal(L.needsChoice(754, 360), true);
  assert.equal(L.needsChoice(360, 360), false, "exactly the limit needs no choice");
  assert.equal(L.needsChoice(59, 60), false);
  assert.equal(L.needsChoice(NaN, 60), false, "an unreadable length is sent as before");
  assert.equal(L.needsChoice(Infinity, 60), false, "a length the browser could not measure is sent as before");
});

test("windowFor: the chosen minutes, clamped inside the recording", () => {
  const w = (d, l, s) => JSON.parse(JSON.stringify(L.windowFor(d, l, s)));
  assert.deepEqual(w(754, 360, 0), { start: 0, end: 360 });
  assert.deepEqual(w(754, 360, 200), { start: 200, end: 560 });
  assert.deepEqual(w(754, 360, 394), { start: 394, end: 754 });
  assert.deepEqual(w(754, 360, 999), { start: 394, end: 754 }, "a start past the last window slides back to it");
  assert.deepEqual(w(754, 360, -5), { start: 0, end: 360 });
});

test("message: the honesty line, in plain words", () => {
  assert.equal(L.message(754, 360), "This recording runs 12:34. Only 6 minutes of it will be transcribed, so pick which 6 minutes to send.");
  assert.equal(L.message(754, 900), "This recording runs 12:34. Only 15 minutes of it will be transcribed, so pick which 15 minutes to send.");
  assert.equal(L.message(125, 60), "This recording runs 2:05. Only 1 minute of it will be transcribed, so pick which 1 minute to send.");
  assert.equal(L.message(45, 30), "This recording runs 0:45. Only 30 seconds of it will be transcribed, so pick which 30 seconds to send.");
});

test("fmt and limitWords", () => {
  assert.equal(L.fmt(0), "0:00");
  assert.equal(L.fmt(61), "1:01");
  assert.equal(L.fmt(3600), "60:00");
  assert.equal(L.limitWords(360), "6 minutes");
  assert.equal(L.limitWords(900), "15 minutes");
  assert.equal(L.limitWords(60), "1 minute");
  assert.equal(L.limitWords(30), "30 seconds");
});
