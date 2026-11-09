import { test } from "node:test";
import assert from "node:assert/strict";
import { bannerUnit, rewardTarget, rewardedUnit } from "./adRules.ts";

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
