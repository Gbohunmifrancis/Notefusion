import { test } from "node:test";
import assert from "node:assert/strict";
import {
  clearHearts,
  currentHearts,
  heartsAllowTake,
  heartsBefore,
  recordTake,
  setHearts,
  setPracticeAdShowing,
  subscribeHearts,
} from "./heartsState.ts";
import { canTakeMarked } from "./practiceProgress.ts";
import type { Hearts } from "../api/types";

const now = new Date("2026-11-14T12:00:00Z");
const hearts = (over: Partial<Hearts> = {}): Hearts => ({
  hearts: 3,
  max: 5,
  nextHeartAtUtc: "2026-11-14T15:00:00Z",
  unlimited: false,
  heartAdsLeft: 10,
  doubleXpAdsLeft: 5,
  firstWeekUntilUtc: null,
  ...over,
});

test("no word from the server leaves the last one standing", () => {
  clearHearts();
  setHearts(hearts());
  setHearts(null);
  setHearts(undefined);
  assert.equal(currentHearts()?.hearts, 3);
});

test("a marked take may start with a heart, on Pro, or before any read; never at none or under an ad", () => {
  clearHearts();
  assert.equal(heartsAllowTake(canTakeMarked, now), true); // nothing read: the server decides
  setHearts(hearts({ hearts: 0 }));
  assert.equal(heartsAllowTake(canTakeMarked, now), false);
  setHearts(hearts({ hearts: 0, unlimited: true }));
  assert.equal(heartsAllowTake(canTakeMarked, now), true);
  setHearts(hearts({ hearts: 2 }));
  setPracticeAdShowing(true);
  assert.equal(heartsAllowTake(canTakeMarked, now), false);
  setPracticeAdShowing(false);
  assert.equal(heartsAllowTake(canTakeMarked, now), true);
});

test("each take keeps the hearts held before it, and sign-out forgets everything", () => {
  clearHearts();
  setHearts(hearts({ hearts: 4 }));
  recordTake("s1", hearts({ hearts: 3 }));
  assert.equal(heartsBefore("s1")?.hearts, 4);
  assert.equal(currentHearts()?.hearts, 3);
  recordTake("s2", null); // an older server: nothing changes
  assert.equal(heartsBefore("s2")?.hearts, 3);
  assert.equal(currentHearts()?.hearts, 3);
  assert.equal(heartsBefore(null), null);
  assert.equal(heartsBefore("unknown"), null);

  const told: (Hearts | null)[] = [];
  const stop = subscribeHearts((h) => told.push(h));
  setPracticeAdShowing(true);
  clearHearts();
  stop();
  assert.equal(currentHearts(), null);
  assert.equal(heartsBefore("s1"), null);
  assert.deepEqual(told, [null]);
  assert.equal(heartsAllowTake(canTakeMarked, now), true);
});
