// node --test web-site/tests/*.test.mjs
// news-card.js is a plain browser script that sets window.NfNewsCard; its top level touches only `window`, and the
// browser wiring is skipped here.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/news-card.js", import.meta.url), "utf8"), { window, JSON, Date, Math });
const N = window.NfNewsCard;

const NOW = Date.UTC(2026, 11, 9, 13, 0, 0);
const OPEN = { enabled: true, signedIn: false, pro: false, songsLeft: null, songsPerMonth: 10, trialSong: null };

function memory(initial) {
  const m = new Map(initial ? [[N.KEY, initial]] : []);
  return { getItem: (k) => (m.has(k) ? m.get(k) : null), setItem: (k, v) => m.set(k, String(v)), raw: m };
}

function env(over) {
  return Object.assign({ now: NOW, home: OPEN, stored: N.read(memory()), path: "/", calm: true }, over);
}

test("open, calm and unseen: the card is due", () => {
  assert.equal(N.due(env()), true);
});

test("never while Write a song is not open or the answer is unread", () => {
  assert.equal(N.due(env({ home: Object.assign({}, OPEN, { enabled: false }) })), false);
  assert.equal(N.due(env({ home: null })), false);
});

test("never over anything else that floats, nor before the cookie notice is answered", () => {
  assert.equal(N.due(env({ calm: false })), false);
});

test("never on the Write a song page itself", () => {
  assert.equal(N.due(env({ path: "/tools/write-a-song" })), false);
  assert.equal(N.due(env({ path: "/tools/write-a-song/" })), false);
});

test("gone for good after Try it or the cross", () => {
  const s = memory();
  N.done(s);
  assert.equal(N.due(env({ stored: N.read(s) })), false);
});

test("shown on at most three page views", () => {
  const s = memory();
  for (let i = 0; i < 3; i++) {
    assert.equal(N.due(env({ stored: N.read(s) })), true, "view " + (i + 1));
    N.seen(s);
  }
  assert.equal(N.due(env({ stored: N.read(s) })), false);
});

test("stops for everyone after 31 Jan 2027", () => {
  assert.equal(N.due(env({ now: Date.UTC(2027, 0, 31, 23, 59) })), true);
  assert.equal(N.due(env({ now: Date.UTC(2027, 1, 1, 0, 0) })), false);
});

test("not for someone who has already made a song", () => {
  const freeTried = Object.assign({}, OPEN, { signedIn: true, trialSong: false });
  const freeNot = Object.assign({}, OPEN, { signedIn: true, trialSong: true });
  const proUsed = Object.assign({}, OPEN, { signedIn: true, pro: true, songsLeft: 9, songsPerMonth: 10 });
  const proNot = Object.assign({}, OPEN, { signedIn: true, pro: true, songsLeft: 10, songsPerMonth: 10 });
  assert.equal(N.due(env({ home: freeTried })), false);
  assert.equal(N.due(env({ home: freeNot })), true);
  assert.equal(N.due(env({ home: proUsed })), false);
  assert.equal(N.due(env({ home: proNot })), true);
});

test("unreadable or foreign storage reads as never seen", () => {
  const plain = (v) => JSON.parse(JSON.stringify(v)); // the script's objects come from another realm
  assert.deepEqual(plain(N.read(memory("not json"))), { done: false, views: 0 });
  assert.deepEqual(plain(N.read(null)), { done: false, views: 0 });
  assert.deepEqual(plain(N.read({ getItem() { throw new Error("blocked"); } })), { done: false, views: 0 });
});

test("words: the free song for a visitor or free account, the month's ten for Pro; no dash, no date", () => {
  const free = N.words(OPEN);
  const pro = N.words(Object.assign({}, OPEN, { signedIn: true, pro: true }));
  assert.equal(free.title, "New: Write a song");
  assert.match(free.body, /Your first song is free\.$/);
  assert.match(pro.body, /10 songs a month are part of your Pro\.$/);
  assert.equal(free.action, "Try it");
  for (const w of [free, pro]) {
    const all = w.title + " " + w.body + " " + w.action;
    assert.doesNotMatch(all, /[—–]| - /);
    assert.doesNotMatch(all, /20\d\d|January|February|soon/);
  }
});

test("the Pro words follow the allowance the server names", () => {
  const pro = N.words(Object.assign({}, OPEN, { signedIn: true, pro: true, songsPerMonth: 12 }));
  assert.match(pro.body, /12 songs a month/);
});

test("spent: nothing left to show, so nothing is asked of the API", () => {
  const fresh = memory();
  assert.equal(N.spent(N.read(fresh), NOW), false);
  N.done(fresh);
  assert.equal(N.spent(N.read(fresh), NOW), true, "after Try it or the cross");
  const used = memory(JSON.stringify({ done: false, views: 3 }));
  assert.equal(N.spent(N.read(used), NOW), true, "after three views");
  assert.equal(N.spent(N.read(memory()), Date.UTC(2027, 1, 1)), true, "after the end");
});

test("storable: a browser that cannot keep the answer gets no card, as it could not keep a no", () => {
  assert.equal(N.storable(memory()), true);
  assert.equal(N.storable(null), false);
  assert.equal(N.storable({ getItem: () => null, setItem() { throw new Error("blocked"); }, removeItem() {} }), false);
  assert.equal(N.storable({ getItem: () => null, setItem() { /* drops it */ }, removeItem() {} }), false);
});

test("the home page leaves a browser that is signed in to the web app, which tells it there", () => {
  assert.equal(N.signedInHere(memory()), false);
  const s = memory(); s.setItem("nf.web.account", "{\"sub\":\"x\"}");
  assert.equal(N.signedInHere(s), true);
  assert.equal(N.signedInHere(null), false);
});
