import { test } from "node:test";
import assert from "node:assert/strict";
import {
  FAST_LANE_READY,
  FAST_LANE_WINDOW_MS,
  FAST_TARGET,
  adMayShow,
  bannerUnit,
  canWatchForFastLane,
  fastLaneArmed,
  fastLaneConfirmed,
  fastLaneUnit,
  rewardTarget,
  rewardedUnit,
} from "./adRules.ts";

const on = { showAds: true, bannerUnitId: "ca-app-pub-1/2", rewardedUnitId: "ca-app-pub-1/3" };

test("the banner shows only when the server says, while the server has the job", () => {
  assert.equal(bannerUnit(on, {}), "ca-app-pub-1/2");
  assert.equal(bannerUnit({ ...on, showAds: false }, {}), null);
  assert.equal(bannerUnit(undefined, {}), null);
  assert.equal(bannerUnit({ showAds: true, bannerUnitId: " " }, {}), null);
  for (const at of [{ guest: true }, { uploading: true }, { failed: true }, { dataSaver: true }])
    assert.equal(bannerUnit(on, at), null, JSON.stringify(at));
});

test("the rewarded ad is offered on a locked sheet beside banner ads only", () => {
  assert.equal(rewardedUnit(on, { locked: true }), "ca-app-pub-1/3");
  assert.equal(rewardedUnit(on, { locked: false }), null);
  assert.equal(rewardedUnit({ ...on, showAds: false }, { locked: true }), null);
  assert.equal(rewardedUnit({ showAds: true, rewardedUnitId: null }, { locked: true }), null);
});

test("the ad is watched for the saved sheet, else the job", () => {
  assert.equal(rewardTarget({ savedId: "s1", jobId: "j1" }), "sheet:s1");
  assert.equal(rewardTarget({ jobId: "j1" }), "job:j1");
  assert.equal(rewardTarget({}), null);
});

const free = { isActive: false, showAds: true, adPracticeUnitId: "ca-app-pub-1/4", fastLaneAdsLeft: 2 };

test("the fast-lane ad is offered to a free account with the practice unit and one left", () => {
  assert.equal(FAST_TARGET, "fast");
  assert.equal(canWatchForFastLane(free), true);
  assert.equal(fastLaneUnit(free), "ca-app-pub-1/4");
  assert.equal(canWatchForFastLane({ ...free, isActive: true }), false, "Pro is in the fast lane already");
  assert.equal(canWatchForFastLane({ ...free, adPracticeUnitId: null }), false, "without a unit");
  assert.equal(canWatchForFastLane({ ...free, adPracticeUnitId: " " }), false, "a blank unit");
  assert.equal(canWatchForFastLane({ ...free, fastLaneAdsLeft: 0 }), false, "none left today");
  assert.equal(canWatchForFastLane({ ...free, fastLaneAdsLeft: null }), false, "an older server says nothing");
  assert.equal(canWatchForFastLane({ ...free, showAds: false }), false);
  assert.equal(canWatchForFastLane(null), false);
  assert.equal(canWatchForFastLane(undefined), false);
});

test("the server has the fast-lane ad once its count falls", () => {
  assert.equal(fastLaneConfirmed(3, 2), true);
  assert.equal(fastLaneConfirmed(1, 0), true);
  assert.equal(fastLaneConfirmed(2, 2), false);
  assert.equal(fastLaneConfirmed(null, 2), false);
  assert.equal(fastLaneConfirmed(2, null), false);
});

test("a fast lane earned waits ten minutes for a send", () => {
  const t = 1_000_000;
  assert.equal(FAST_LANE_WINDOW_MS, 10 * 60_000);
  assert.equal(fastLaneArmed(null, t), false);
  assert.equal(fastLaneArmed(t, t), true);
  assert.equal(fastLaneArmed(t, t + FAST_LANE_WINDOW_MS - 1), true);
  assert.equal(fastLaneArmed(t, t + FAST_LANE_WINDOW_MS), false);
});

test("a rewarded ad never shows while a microphone records anywhere in the app", () => {
  assert.equal(adMayShow([], false), true);
  assert.equal(adMayShow([{ isRecording: false }, { isRecording: false }], false), true);
  assert.equal(adMayShow([{ isRecording: false }, { isRecording: true }], false), false);
  assert.equal(adMayShow([], true), false, "Find the key is listening");
  // A recorder already released throws when read: it records nothing.
  const released = {
    get isRecording(): boolean {
      throw new Error("released");
    },
  };
  assert.equal(adMayShow([released], false), true);
});

test("the fast lane's line says it waits for the next send, not that the send waits", () => {
  assert.ok(!/next send in 10 minutes/.test(FAST_LANE_READY));
  assert.match(FAST_LANE_READY, /^Fast lane/);
});
