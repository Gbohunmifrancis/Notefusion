// node --test web-site/tests/*.test.mjs
// One free Learn my part session a week, on the weekly free sheet only.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/learn-my-part.js", import.meta.url), "utf8"), { window });
const L = window.NfLearnMyPart;

test("the taste applies to a free account on its weekly free sheet, and nowhere else", () => {
  const free = { freeLearnMyPartAvailable: true };
  assert.equal(L.taste(false, false, false, free), true, "free, weekly free sheet, session left");
  assert.equal(L.taste(false, false, true, free), false, "a trial or bought sheet already has it; the taste is not spent there");
  assert.equal(L.taste(false, false, undefined, free), false, "a sheet the API said nothing about");
  assert.equal(L.taste(false, true, false, free), false, "Pro never needs it");
  assert.equal(L.taste(true, false, false, free), false, "a visitor has no weekly sheet");
  assert.equal(L.taste(false, false, false, { freeLearnMyPartAvailable: false }), false, "the session is spent");
  assert.equal(L.taste(false, false, false, null), false, "no subscription answer yet");
});

test("locked: the weekly free sheet with the session spent, and only that", () => {
  const spent = { freeLearnMyPartAvailable: false };
  assert.equal(L.locked(false, false, false, spent), true);
  assert.equal(L.locked(false, false, false, { freeLearnMyPartAvailable: true }), false, "the taste opens it");
  assert.equal(L.locked(false, false, true, spent), false, "a trial or bought sheet is not locked by this");
  assert.equal(L.locked(false, true, false, spent), false, "Pro is not locked");
  assert.equal(L.locked(true, false, false, spent), false, "a visitor is asked to sign up, not locked by this");
});

test("freeLeft: only a free account with the server's word for it", () => {
  assert.equal(L.freeLeft({ freeLearnMyPartAvailable: true }, false), true);
  assert.equal(L.freeLeft({ freeLearnMyPartAvailable: true }, true), false);
  assert.equal(L.freeLeft({ freeLearnMyPartAvailable: false }, false), false);
  assert.equal(L.freeLeft(null, false), false);
});
