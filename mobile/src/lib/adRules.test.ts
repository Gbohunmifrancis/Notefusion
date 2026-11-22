import { test } from "node:test";
import assert from "node:assert/strict";
import {
  BREAK_EVERY_TAKES,
  breakPrize,
  interstitialUnit,
  introCountdown,
  introWords,
  laneOfferDue,
  laneTarget,
  nativeAdAfter,
  nativeAdUnit,
  collapsibleOnce,
  FAST_LANE_READY,
  FAST_LANE_WINDOW_MS,
  FAST_TARGET,
  HEART_BUTTON,
  HEART_TARGET,
  adMayShow,
  canDoubleXp,
  doubleXpButton,
  heartAdUnit,
  heartsRose,
  practiceAdLine,
  xpDoubledLine,
  xpRose,
  pollUntil,
  rewardWait,
  practiceRewardUnit,
  xpTarget,
  bannerUnit,
  adErrorLine,
  hymnBannerUnit,
  stripBannerUnit,
  canWatchForFastLane,
  fastLaneArmed,
  fastLaneConfirmed,
  fastLaneUnit,
  rewardTarget,
  rewardedUnit,
  PDF_AD_UNFINISHED,
  pdfAdUnit,
  pdfAfterAd,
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

test("the fast lane plays its own unit when the server names one", () => {
  assert.equal(fastLaneUnit({ ...free, adFastLaneUnitId: "ca-app-pub-1/9" }), "ca-app-pub-1/9");
  assert.equal(fastLaneUnit({ ...free, adFastLaneUnitId: " " }), "ca-app-pub-1/4", "a blank one falls back");
  assert.equal(fastLaneUnit({ ...free, adPracticeUnitId: null, adFastLaneUnitId: "ca-app-pub-1/9" }), "ca-app-pub-1/9");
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

const learner = { showAds: true, isActive: false, adPracticeUnitId: "ca-app-pub-1/9" };
const hearts = { hearts: 0, max: 5, nextHeartAtUtc: null, unlimited: false, heartAdsLeft: 3, doubleXpAdsLeft: 2, firstWeekUntilUtc: null };

test("practice's rewarded unit is given beside showAds only", () => {
  assert.equal(practiceRewardUnit(learner), "ca-app-pub-1/9");
  assert.equal(practiceRewardUnit({ ...learner, showAds: false }), null);
  assert.equal(practiceRewardUnit({ ...learner, isActive: true }), null);
  assert.equal(practiceRewardUnit({ ...learner, adPracticeUnitId: " " }), null);
  assert.equal(practiceRewardUnit({ ...learner, adPracticeUnitId: null }), null);
  assert.equal(practiceRewardUnit(null), null);
  assert.equal(practiceRewardUnit(undefined), null);
});

test("what a practice ad is watched for", () => {
  assert.equal(HEART_TARGET, "hearts");
  assert.equal(xpTarget("0f8c1e5e-6a7b-4b4f-9d2a-3c1b2a4d5e6f"), "xp:0f8c1e5e-6a7b-4b4f-9d2a-3c1b2a4d5e6f");
});

test("a heart ad is offered while one of the day's is left and a unit is given", () => {
  assert.equal(heartAdUnit(hearts, learner), "ca-app-pub-1/9");
  assert.equal(heartAdUnit({ ...hearts, heartAdsLeft: 0 }, learner), null);
  assert.equal(heartAdUnit({ ...hearts, unlimited: true }, learner), null);
  assert.equal(heartAdUnit(hearts, { ...learner, showAds: false }), null);
  assert.equal(heartAdUnit(null, learner), null);
});

test("a take's XP can be doubled at 80 or more, free, with a session, a unit and one of the day's left", () => {
  const grade = { score: 80, sessionId: "s1", hearts };
  assert.equal(canDoubleXp(grade, learner), true);
  assert.equal(canDoubleXp({ ...grade, score: 79 }, learner), false);
  assert.equal(canDoubleXp({ ...grade, sessionId: null }, learner), false);
  assert.equal(canDoubleXp({ ...grade, sessionId: undefined }, learner), false);
  assert.equal(canDoubleXp({ ...grade, hearts: { ...hearts, doubleXpAdsLeft: 0 } }, learner), false);
  assert.equal(canDoubleXp({ ...grade, hearts: { ...hearts, unlimited: true } }, learner), false);
  assert.equal(canDoubleXp({ ...grade, hearts: null }, learner), false);
  assert.equal(canDoubleXp(grade, { ...learner, isActive: true }), false);
  assert.equal(canDoubleXp(grade, { ...learner, adPracticeUnitId: null }), false);
  assert.equal(canDoubleXp(grade, null), false);
  assert.equal(canDoubleXp(null, learner), false);
});

test("the double-XP button names what the ad adds (the server's doubleXp), else no number", () => {
  assert.equal(doubleXpButton(15), "Watch an ad · double +15 XP");
  assert.equal(doubleXpButton(0), "Watch an ad · double this take's XP");
  assert.equal(doubleXpButton(null), "Watch an ad · double this take's XP");
  assert.equal(doubleXpButton(undefined), "Watch an ad · double this take's XP");
});

test("the heart ad's button says the heart as text", () => {
  assert.equal(HEART_BUTTON, "Watch an ad · +1 ♥\uFE0E");
});

test("pollUntil asks until the server agrees, at most so many times", async () => {
  let asked = 0;
  assert.equal(await pollUntil(async () => ++asked >= 3, 0, 8), true);
  assert.equal(asked, 3);
  asked = 0;
  assert.equal(await pollUntil(async () => { asked++; return false; }, 0, 4), false);
  assert.equal(asked, 4);
  // A failed read is a no.
  assert.equal(await pollUntil(async () => { throw new Error("offline"); }, 0, 2), false);
});

test("the server has the ad once the hearts or the XP rise past what they were before it", () => {
  assert.equal(heartsRose(0, { hearts: 1 }), true);
  assert.equal(heartsRose(0, { hearts: 0 }), false);
  assert.equal(heartsRose(null, { hearts: 1 }), false);
  assert.equal(heartsRose(0, null), false);
  assert.equal(xpRose(120, 135), true);
  assert.equal(xpRose(120, 120), false);
  assert.equal(xpRose(null, 135), false);
  assert.equal(xpRose(120, null), false);
});

test("what an ad that gave nothing says: a quiet line at most", () => {
  assert.equal(practiceAdLine("failed"), "No ad is ready right now. Try again later.");
  assert.equal(practiceAdLine("blocked"), "An ad can't play while the microphone is on.");
  assert.equal(practiceAdLine("dismissed"), null);
  assert.equal(practiceAdLine("earned"), null);
});

test("doubled XP's toast", () => {
  assert.equal(xpDoubledLine(15), "XP doubled: +15 XP");
  assert.equal(xpDoubledLine(0), "Your XP is doubled.");
  assert.equal(xpDoubledLine(null), "Your XP is doubled.");
});

test("Ad check: an AdMob error code in plain words", () => {
  assert.match(adErrorLine("googleMobileAds/error-code-no-fill"), /no fill/);
  assert.match(adErrorLine("no-fill"), /no fill/);
  assert.match(adErrorLine("googleMobileAds/error-code-invalid-request"), /unit ID is wrong/);
  assert.match(adErrorLine("googleMobileAds/error-code-network-error"), /could not be reached/);
  assert.equal(adErrorLine("googleMobileAds/error-code-request-id-mismatch"), "It did not load (request-id-mismatch).");
  assert.equal(adErrorLine(undefined), "It did not load.");
});

test("the banner strip: Home, Library and Hymns only, for an account shown ads, never on Data saver", () => {
  const on = { showAds: true, bannerUnitId: " u1 " };
  assert.equal(stripBannerUnit(on, { tab: "Home" }), "u1");
  assert.equal(stripBannerUnit(on, { tab: "Library" }), "u1");
  assert.equal(stripBannerUnit(on, { tab: "Hymns" }), "u1");
  assert.equal(stripBannerUnit(on, { tab: "Record" }), null);
  assert.equal(stripBannerUnit(on, { tab: "Practice" }), null);
  assert.equal(stripBannerUnit(on, { tab: "Home", dataSaver: true }), null);
  assert.equal(stripBannerUnit({ showAds: false, bannerUnitId: "u1" }, { tab: "Home" }), null);
  assert.equal(stripBannerUnit({ showAds: true, bannerUnitId: " " }, { tab: "Home" }), null);
  assert.equal(stripBannerUnit(undefined, { tab: "Home" }), null);
});

test("the hymn banner: a hymn opened from the Hymns tab only, never one's own sheet", () => {
  const on = { showAds: true, bannerUnitId: "u1" };
  assert.equal(hymnBannerUnit(on, { openedFrom: "hymn" }), "u1");
  assert.equal(hymnBannerUnit(on, { openedFrom: "saved" }), null);
  assert.equal(hymnBannerUnit(on, { openedFrom: undefined }), null);
  assert.equal(hymnBannerUnit(on, { openedFrom: "hymn", dataSaver: true }), null);
  assert.equal(hymnBannerUnit({ showAds: false, bannerUnitId: "u1" }, { openedFrom: "hymn" }), null);
});

test("rewardWait keeps asking past the quick checks, as AdMob's callback can lag", async () => {
  let asked = 0;
  assert.equal(await rewardWait(async () => ++asked >= 6, { everyMs: 0, times: 3 }, { everyMs: 0, times: 5 }), true);
  assert.equal(asked, 6);
  asked = 0;
  assert.equal(await rewardWait(async () => { asked++; return false; }, { everyMs: 0, times: 2 }, { everyMs: 0, times: 3 }), false);
  assert.equal(asked, 5);
});

test("collapsibleOnce: one collapsible banner a session, the first time it is asked", () => {
  assert.equal(collapsibleOnce(), true);
  assert.equal(collapsibleOnce(), false);
  assert.equal(collapsibleOnce(), false);
});

test("nativeAdUnit: the native unit for an account shown ads, never searching, picking or on Data saver", () => {
  const account = { showAds: true, nativeUnitId: " ca-app-pub-1/2 " };
  assert.equal(nativeAdUnit(account, {}), "ca-app-pub-1/2");
  assert.equal(nativeAdUnit({ ...account, showAds: false }, {}), null);
  assert.equal(nativeAdUnit({ showAds: true }, {}), null);
  assert.equal(nativeAdUnit({ showAds: true, nativeUnitId: "  " }, {}), null);
  assert.equal(nativeAdUnit(account, { dataSaver: true }), null);
  assert.equal(nativeAdUnit(account, { searching: true }), null);
  assert.equal(nativeAdUnit(account, { selecting: true }), null);
  assert.equal(nativeAdUnit(null, {}), null);
});

test("nativeAdAfter: under the third row, the last of fewer, none in an empty list", () => {
  assert.equal(nativeAdAfter(["a", "b", "c", "d", "e"]), "c");
  assert.equal(nativeAdAfter(["a", "b"]), "b");
  assert.equal(nativeAdAfter(["a"]), "a");
  assert.equal(nativeAdAfter([]), null);
  assert.equal(nativeAdAfter(["a", "b", "c"], 1), "a");
});

test("interstitialUnit: the rewarded interstitial for a free account shown ads, never Pro", () => {
  assert.equal(interstitialUnit({ showAds: true, adRewardedInterstitialUnitId: " u/1 " }), "u/1");
  assert.equal(interstitialUnit({ showAds: true, isActive: true, adRewardedInterstitialUnitId: "u/1" }), null);
  assert.equal(interstitialUnit({ showAds: false, adRewardedInterstitialUnitId: "u/1" }), null);
  assert.equal(interstitialUnit({ showAds: true }), null);
  assert.equal(interstitialUnit(null), null);
});

test("breakPrize: a heart back when one is missing, else a good take's XP doubled, every third take at most", () => {
  const hearts = { hearts: 3, max: 5, unlimited: false, heartAdsLeft: 2, doubleXpAdsLeft: 2 };
  const take = { score: 90, sessionId: "s1", doubleXp: 12, hearts };
  const none = new Set<string>();
  assert.deepEqual(breakPrize(take, BREAK_EVERY_TAKES, none), { target: "hearts", kind: "hearts" });
  assert.equal(breakPrize(take, BREAK_EVERY_TAKES - 1, none), null);
  const full = { ...hearts, hearts: 5 };
  assert.deepEqual(breakPrize({ ...take, hearts: full }, 3, none), { target: "xp:s1", kind: "xp" });
  assert.equal(breakPrize({ ...take, hearts: full }, 3, new Set(["s1"])), null, "doubled already by its button");
  assert.equal(breakPrize({ ...take, score: 70, hearts: full }, 3, none), null);
  assert.equal(breakPrize({ ...take, hearts: { ...full, doubleXpAdsLeft: 0 } }, 3, none), null);
  assert.equal(breakPrize({ ...take, hearts: { ...hearts, heartAdsLeft: 0 } }, 3, none)?.kind, "xp");
  assert.equal(breakPrize({ ...take, hearts: { ...hearts, unlimited: true } }, 3, none), null);
  assert.equal(breakPrize(null, 3, none), null);
});

test("laneOfferDue: a job waiting behind another, once, with a fast lane left", () => {
  const job = { stage: "queued", queuePosition: 2, inFastLane: false, guest: false, offered: false, adsLeft: 1 };
  assert.equal(laneOfferDue(job), true);
  assert.equal(laneOfferDue({ ...job, queuePosition: 0 }), false);
  assert.equal(laneOfferDue({ ...job, stage: "transcribing" }), false);
  assert.equal(laneOfferDue({ ...job, inFastLane: true }), false);
  assert.equal(laneOfferDue({ ...job, guest: true }), false);
  assert.equal(laneOfferDue({ ...job, offered: true }), false);
  assert.equal(laneOfferDue({ ...job, adsLeft: 0 }), false);
  assert.equal(laneOfferDue({ ...job, adsLeft: null }), false);
  assert.equal(laneTarget("abc"), "lane:abc");
});

test("introWords and introCountdown: the prize named, then the countdown", () => {
  assert.equal(introWords("hearts").title, "Get a heart back");
  assert.equal(introWords("xp", { xp: 12 }).title, "Double your +12 XP");
  assert.match(introWords("lane", { place: 1 }).body, /^One take is ahead of yours/);
  assert.match(introWords("lane", { place: 3 }).body, /^3 takes are ahead/);
  assert.equal(introCountdown(4.2), "Ad starts in 5");
  assert.equal(introCountdown(-1), "Ad starts in 0");
});

test("a free account shown ads watches one before a PDF; Pro, a trial and a guest do not", () => {
  assert.equal(pdfAdUnit(on), "ca-app-pub-1/3");
  assert.equal(pdfAdUnit({ ...on, showAds: false }), null);
  assert.equal(pdfAdUnit({ ...on, showAds: undefined }), null); // billing has not answered: nothing is shown
  assert.equal(pdfAdUnit({ ...on, rewardedUnitId: " " }), null);
  assert.equal(pdfAdUnit(null), null);
});

test("the PDF downloads after the ad, and when none could be shown, but not when it was closed early", () => {
  assert.deepEqual(pdfAfterAd("earned"), { download: true, line: null });
  assert.deepEqual(pdfAfterAd("failed"), { download: true, line: null });
  assert.deepEqual(pdfAfterAd("blocked"), { download: true, line: null });
  assert.deepEqual(pdfAfterAd("dismissed"), { download: false, line: PDF_AD_UNFINISHED });
});
