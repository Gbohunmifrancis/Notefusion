import { test } from "node:test";
import assert from "node:assert/strict";
import { FREE_RESET_FALLBACK, FREE_TRIAL_TRANSCRIPTIONS, freeResetLabel, freeTrial, freeWeek, trialLine } from "./freeWeek.ts";

/** Runs `fn` with the process in time zone `tz` (Node re-reads TZ when it changes). */
function inZone<T>(tz: string, fn: () => T): T {
  const was = process.env.TZ;
  process.env.TZ = tz;
  try {
    return fn();
  } finally {
    if (was === undefined) delete process.env.TZ;
    else process.env.TZ = was;
  }
}

// Fri 16 Oct 2026, 17:00 UTC.
const RESET = "2026-10-16T17:00:00Z";

test("the reset reads as Friday 6pm in Lagos", () => {
  assert.equal(inZone("Africa/Lagos", () => freeResetLabel(RESET)), "Friday 6pm");
});

test("the reset is shown in the phone's own time", () => {
  assert.equal(inZone("Europe/London", () => freeResetLabel(RESET)), "Friday 6pm"); // BST is UTC+1 too
  assert.equal(inZone("America/New_York", () => freeResetLabel(RESET)), "Friday 1pm");
  assert.equal(inZone("Australia/Sydney", () => freeResetLabel(RESET)), "Saturday 4am");
  assert.equal(inZone("Asia/Kolkata", () => freeResetLabel(RESET)), "Friday 10:30pm");
  assert.equal(inZone("Pacific/Auckland", () => freeResetLabel(RESET)), "Saturday 6am");
});

test("without a moment from the API, the rule itself, in UTC and never another zone", () => {
  assert.equal(freeResetLabel(null), FREE_RESET_FALLBACK);
  assert.equal(freeResetLabel("nonsense"), FREE_RESET_FALLBACK);
  assert.equal(FREE_RESET_FALLBACK, "Friday 17:00 UTC");
});

test("this week's free ones come from the weekly fields, the trial and bought ones apart", () => {
  const sub = {
    trialGenerationsRemaining: 4,
    trialGenerationsTotal: 4,
    boughtTranscriptionsRemaining: 1,
    boughtTranscriptionsTotal: 1,
    freeTranscriptionsRemaining: 1,
    freeTranscriptionsPerWeek: 1,
    freeResetsAtUtc: RESET,
    freeTrialRemaining: 2,
    freeTrialTotal: 2,
  };
  assert.deepEqual(inZone("Africa/Lagos", () => freeWeek(sub)), { left: 1, total: 1, back: "Friday 6pm" });
  assert.deepEqual(freeTrial(sub), { left: 2, total: 2 });
});

test("the trial reads off the subscription, and an older server has none left", () => {
  assert.deepEqual(freeTrial({ freeTrialRemaining: 1, freeTrialTotal: 2 }), { left: 1, total: 2 });
  assert.deepEqual(freeTrial({ freeTrialRemaining: 0, freeTrialTotal: 2 }), { left: 0, total: 2 });
  assert.deepEqual(freeTrial({ freeTranscriptionsRemaining: 3, freeTranscriptionsPerWeek: 3 }), { left: 0, total: FREE_TRIAL_TRANSCRIPTIONS });
  assert.equal(freeTrial(null), null);
});

test("the trial's line says what it is and how much is left", () => {
  assert.equal(trialLine(2, 2), "Trial: 2 of 2 left · everything Pro has");
  assert.equal(trialLine(1, 2), "Trial: 1 of 2 left · everything Pro has");
});

test("an older API's totals are taken apart into the free ones", () => {
  assert.deepEqual(
    freeWeek({ trialGenerationsRemaining: 2, trialGenerationsTotal: 5, boughtTranscriptionsRemaining: 1, boughtTranscriptionsTotal: 2 }),
    { left: 1, total: 3, back: FREE_RESET_FALLBACK },
  );
  assert.equal(freeWeek(null), null);
});

// Pay per song: one free take a calendar month (UTC), back on the first (web-site/tests/freeweek.test.mjs, the same).
const MONTH = "2027-01-01T00:00:00Z";
test("with pay per song, the free one is the month's take, said with the day it comes back", () => {
  const sub = { payPerSong: true, freeTakeAvailable: true, freeTakeResetsAtUtc: MONTH, freeTranscriptionsRemaining: 1, freeTranscriptionsPerWeek: 1 };
  assert.deepEqual(inZone("Africa/Lagos", () => freeWeek(sub)), { left: 1, total: 1, back: "1 Jan, 1am", month: true });
  assert.deepEqual(inZone("America/New_York", () => freeWeek({ ...sub, freeTakeAvailable: false })), {
    left: 0,
    total: 1,
    back: "31 Dec, 7pm",
    month: true,
  });
});

test("with pay per song and no moment from the API, the rule itself", () => {
  assert.equal(freeWeek({ payPerSong: true, freeTakeAvailable: false, freeTakeResetsAtUtc: null })?.back, "the 1st of the month");
});
