// node --test web-site/tests/*.test.mjs
// referral.js is a plain browser script that sets window.NfReferral.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {}; // the vm realm has its own Object, so results are spread back into this one to compare
vm.runInNewContext(readFileSync(new URL("../assets/referral.js", import.meta.url), "utf8"), { window, Date, String, Math, isNaN, JSON });
const { normalise, inviteUrl, fromUrl, fromText, shareMessage, readStored, store, clearStored, KEY, TTL_MS } = window.NfReferral;

test("a code normalises like the server: letters and digits only, upper-cased, exactly eight", () => {
  assert.equal(normalise("k7pq-2mzd"), "K7PQ2MZD");
  assert.equal(normalise("K7PQ2MZD"), "K7PQ2MZD");
  assert.equal(normalise(null), null);
  assert.equal(normalise("short"), null);
  assert.equal(normalise("toolongcode"), null);
  assert.equal(normalise("   "), null);
});

test("the invite link carries the code", () => {
  assert.equal(inviteUrl("K7PQ2MZD"), "https://notefusion.studio/app?ref=K7PQ2MZD");
});

test("a code is read out of the website link, and nothing else", () => {
  assert.equal(fromUrl("https://notefusion.studio/app?ref=K7PQ2MZD"), "K7PQ2MZD");
  assert.equal(fromUrl("https://www.notefusion.studio/app?ref=k7pq2mzd"), "K7PQ2MZD");
  assert.equal(fromUrl("https://notefusion.studio/app/invite/K7PQ2MZD"), "K7PQ2MZD");
  assert.equal(fromUrl("https://notefusion.studio/app?join=K7PQ2MZD"), null);
  assert.equal(fromUrl("https://notefusion.studio/app"), null);
  assert.equal(fromUrl(null), null);
});

test("a pasted message gives up its code, or the bare code itself", () => {
  assert.equal(
    fromText("Join me on NoteFusion! https://notefusion.studio/app?ref=K7PQ2MZD"),
    "K7PQ2MZD",
  );
  assert.equal(fromText("k7pq-2mzd"), "K7PQ2MZD");
  assert.equal(fromText("no code here"), null);
});

test("the share message names the singer, the link and the code", () => {
  const message = shareMessage("Ada Referrer", "K7PQ2MZD");
  assert.match(message, /Ada invited you to NoteFusion/);
  assert.match(message, /https:\/\/notefusion\.studio\/app\?ref=K7PQ2MZD/);
  assert.match(message, /Referral code: K7PQ2MZD/);
});

test("a remembered code is kept for a month and forgotten after", () => {
  const now = Date.now();
  const stored = JSON.stringify({ code: "K7PQ2MZD", savedAt: now });
  assert.deepEqual({ ...readStored(stored, now) }, { code: "K7PQ2MZD", savedAt: now });
  assert.equal(readStored(stored, now + TTL_MS + 1), null);
  assert.equal(readStored(JSON.stringify({ code: "short", savedAt: now }), now), null);
  assert.equal(readStored("not json", now), null);
  assert.equal(readStored(null, now), null);
});

test("storing and clearing round-trips through storage", () => {
  const backing = new Map();
  const storage = {
    setItem: (k, v) => backing.set(k, v),
    getItem: (k) => (backing.has(k) ? backing.get(k) : null),
    removeItem: (k) => backing.delete(k),
  };
  const now = Date.now();
  store(storage, "K7PQ2MZD", now);
  assert.equal(readStored(storage.getItem(KEY), now).code, "K7PQ2MZD");
  clearStored(storage);
  assert.equal(storage.getItem(KEY), null);
});

const { statusLines } = window.NfReferral;
const base = { invitedCount: 0, rewardedCount: 0, choirReferredMembers: 0, choirRewardThreshold: 5, choirRewardGrantedAtUtc: null };

test("the status says what ten people earn before anyone joins", () => {
  assert.deepEqual([...statusLines({ ...base, peoplePerWeek: 10 })], [
    "No one has joined with your code yet. Every 10 people who join and use NoteFusion earn you a free week of Pro.",
    "0 of 5 invited singers in your choir for a free month.",
  ]);
});

test("the status counts down to the next free week and names the weeks earned and those still waiting", () => {
  assert.deepEqual([...statusLines({ ...base, invitedCount: 14, countedCount: 12, waitingCount: 1, rewardedCount: 1, peoplePerWeek: 10, choirReferredMembers: 3 })], [
    "14 people joined, 12 counted. 8 more people for your next free week of Pro.",
    "1 person is still in their first week: people count once they've used NoteFusion for a week.",
    "1 free week earned.",
    "3 of 5 invited singers in your choir for a free month.",
  ]);
  assert.equal(statusLines({ ...base, invitedCount: 1, countedCount: 9, peoplePerWeek: 10 })[0], "1 person joined, 9 counted. 1 more person for your next free week of Pro.");
});

test("a paused code says so and nothing else", () => {
  assert.deepEqual([...statusLines({ ...base, invitedCount: 30, paused: true })], ["Your invite rewards are paused. Chat with us if you think that's a mistake."]);
});

test("an older server's answer, without counts, still reads", () => {
  assert.equal(statusLines({ ...base, invitedCount: 2, choirRewardGrantedAtUtc: "2026-12-01T00:00:00Z" })[0], "2 people joined, 0 counted. 10 more people for your next free week of Pro.");
});

test("the invites one by one: first name, the day they joined, where they stand and the server's sentence", () => {
  const { inviteRows } = window.NfReferral;
  const rows = inviteRows({
    invites: [
      { firstName: "Eve", joinedAtUtc: "2026-12-14T12:00:00Z", state: "waiting", reason: "Counts from 21 Dec if they keep using NoteFusion", countsFromUtc: "2026-12-21T12:00:00Z" },
      { firstName: "Dee", joinedAtUtc: "2026-12-01T12:00:00Z", state: "wontCount", reason: "This one can't count", countsFromUtc: null },
      { firstName: "Ben", joinedAtUtc: "2026-11-20T12:00:00Z", state: "counted", reason: "Counts towards your next free week", countsFromUtc: null },
      { firstName: "", joinedAtUtc: "not a date", state: "later", reason: null },
    ],
  }).map((r) => ({ ...r }));
  assert.deepEqual(rows, [
    { name: "Eve", joined: "Joined 14 Dec", state: "waiting", label: "Waiting", reason: "Counts from 21 Dec if they keep using NoteFusion" },
    { name: "Dee", joined: "Joined 1 Dec", state: "wontCount", label: "Won't count", reason: "This one can't count" },
    { name: "Ben", joined: "Joined 20 Nov", state: "counted", label: "Counted", reason: "Counts towards your next free week" },
    { name: "Someone", joined: "", state: "later", label: "Waiting", reason: "" },
  ]);
  // An older API sends no list.
  assert.deepEqual([...inviteRows({ invitedCount: 3 })], []);
});
