import { test } from "node:test";
import assert from "node:assert/strict";
import {
  normaliseReferralCode,
  referralCodeFromText,
  referralCodeFromUrl,
  referralInviteUrl,
  referralShareMessage,
} from "./referralCode.ts";

test("a code normalises like the server: letters and digits only, upper-cased, exactly eight", () => {
  assert.equal(normaliseReferralCode("k7pq-2mzd"), "K7PQ2MZD");
  assert.equal(normaliseReferralCode("K7PQ2MZD"), "K7PQ2MZD");
  assert.equal(normaliseReferralCode(null), null);
  assert.equal(normaliseReferralCode("short"), null);
  assert.equal(normaliseReferralCode("toolongcode"), null);
  assert.equal(normaliseReferralCode("   "), null);
});

test("the invite link carries the code", () => {
  assert.equal(referralInviteUrl("K7PQ2MZD"), "https://notefusion.studio/app?ref=K7PQ2MZD");
});

test("a code is read out of the app link and the website link, and nothing else", () => {
  assert.equal(referralCodeFromUrl("notefusion://invite/K7PQ2MZD"), "K7PQ2MZD");
  assert.equal(referralCodeFromUrl("notefusion://invite/k7pq-2mzd"), "K7PQ2MZD");
  assert.equal(referralCodeFromUrl("https://notefusion.studio/app?ref=K7PQ2MZD"), "K7PQ2MZD");
  assert.equal(referralCodeFromUrl("https://www.notefusion.studio/app?ref=k7pq2mzd"), "K7PQ2MZD");
  assert.equal(referralCodeFromUrl("https://notefusion.studio/app/invite/K7PQ2MZD"), "K7PQ2MZD");
  assert.equal(referralCodeFromUrl("notefusion://join/K7PQ2MZD"), null);
  assert.equal(referralCodeFromUrl("notefusion://listen"), null);
  assert.equal(referralCodeFromUrl(null), null);
});

test("a pasted message gives up its code, or the bare code itself", () => {
  assert.equal(
    referralCodeFromText("Join me on NoteFusion! https://notefusion.studio/app?ref=K7PQ2MZD"),
    "K7PQ2MZD",
  );
  assert.equal(referralCodeFromText("k7pq-2mzd"), "K7PQ2MZD");
  assert.equal(referralCodeFromText("no code here"), null);
});

test("the share message names the singer, the link and the code", () => {
  const message = referralShareMessage("Ada Referrer", "K7PQ2MZD");
  assert.match(message, /Ada invited you to NoteFusion/);
  assert.match(message, /https:\/\/notefusion\.studio\/app\?ref=K7PQ2MZD/);
  assert.match(message, /Referral code: K7PQ2MZD/);
});
