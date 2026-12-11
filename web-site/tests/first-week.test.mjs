// node --test web-site/tests/*.test.mjs
// first-week.js is a plain browser script that sets window.NfFirstWeek.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/first-week.js", import.meta.url), "utf8"), { window, Date, JSON, Array, isNaN });
const { offer, done, read, WORDS } = window.NfFirstWeek;

const NOW = Date.parse("2026-12-11T12:00:00Z");
const base = { userId: "u1", freshJob: true, guest: false, createdAt: "2026-12-08T09:00:00Z", now: NOW, doneRaw: null };

test("a new account's fresh result carries the card", () => {
  assert.equal(offer(base), true);
});

test("not after the first seven days, nor before the account existed", () => {
  assert.equal(offer({ ...base, createdAt: "2026-12-04T12:00:00Z" }), false); // exactly 7 days
  assert.equal(offer({ ...base, createdAt: "2026-12-04T12:00:01Z" }), true);
  assert.equal(offer({ ...base, createdAt: "2026-12-12T00:00:00Z" }), false);
  assert.equal(offer({ ...base, createdAt: "" }), false);
});

test("never for a visitor, a sheet from the library, or with no account", () => {
  assert.equal(offer({ ...base, guest: true }), false);
  assert.equal(offer({ ...base, freshJob: false }), false);
  assert.equal(offer({ ...base, userId: null }), false);
});

test("gone once that account opened Practice or put it away, only for that account", () => {
  const raw = done([], "u1");
  assert.equal(offer({ ...base, doneRaw: raw }), false);
  assert.equal(offer({ ...base, userId: "u2", doneRaw: raw }), true);
});

test("the remembered list keeps the newest 20 and survives junk", () => {
  let raw = "[]";
  for (let i = 0; i < 25; i++) raw = done(read(raw), "u" + i);
  const list = read(raw);
  assert.equal(list.length, 20);
  assert.equal(list[19], "u24");
  assert.deepEqual([...read("not json")], []);
  assert.deepEqual([...read('{"a":1}')], []);
});

test("the words use no dash as punctuation", () => {
  for (const w of Object.values(WORDS)) assert.doesNotMatch(w, / - |—|–/);
});
