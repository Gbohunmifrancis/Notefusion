import { test } from "node:test";
import assert from "node:assert/strict";
import { LIBRARY_FRESH_MS, PROGRESS_FRESH_MS, SUBSCRIPTION_FRESH_MS, freshness } from "./freshness.ts";

test("a read is fresh for its time and no longer; nothing read is never fresh", () => {
  const f = freshness(45_000);
  assert.equal(f.fresh(1_000), false);
  f.answered(f.asking(), 1_000);
  assert.equal(f.fresh(1_000), true);
  assert.equal(f.fresh(45_999), true);
  assert.equal(f.fresh(46_000), false);
  // A clock set back never makes an old read fresh for longer.
  assert.equal(f.fresh(500), false);
});

test("a change makes the read stale at once, and an answer asked for before the change is not counted", () => {
  const f = freshness(45_000);
  f.answered(f.asking(), 1_000);
  f.stale();
  assert.equal(f.fresh(1_001), false);
  // Asked, then a sheet was saved, then the answer came: it may be the list from before the save.
  const asked = f.asking();
  f.stale();
  f.answered(asked, 2_000);
  assert.equal(f.fresh(2_001), false);
  f.answered(f.asking(), 3_000);
  assert.equal(f.fresh(3_001), true);
});

test("the list is good for 45 s, the practice progress a minute, the membership three", () => {
  assert.equal(LIBRARY_FRESH_MS, 45_000);
  assert.equal(PROGRESS_FRESH_MS, 60_000);
  assert.equal(SUBSCRIPTION_FRESH_MS, 180_000);
});
