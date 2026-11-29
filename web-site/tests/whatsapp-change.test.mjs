// node --test web-site/tests/*.test.mjs
// whatsapp-change.js is a plain browser script that sets window.NfWaChange; mobile/src/lib/whatsAppChange.test.ts runs the same cases.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/whatsapp-change.js", import.meta.url), "utf8"), { window, JSON, Date, Object, Array, isNaN });
const { due, message, read, write } = window.NfWaChange;

const NOW = Date.parse("2026-11-29T12:00:00Z");
const change = (over = {}) => ({ kind: "connected", atUtc: "2026-11-29T11:00:00Z", number: "+234 •••• 1234", previousNumber: null, by: "app", ...over });

test("a change never shown on this browser is due", () => {
  assert.equal(due(change(), null, NOW), true);
});

test("a change already shown, or an older one, is not", () => {
  assert.equal(due(change(), "2026-11-29T11:00:00Z", NOW), false);
  assert.equal(due(change(), "2026-11-29T11:30:00Z", NOW), false);
  assert.equal(due(change(), "2026-11-29T10:00:00Z", NOW), true);
});

test("a change over a week old is not shown on a new browser", () => {
  assert.equal(due(change({ atUtc: "2026-11-21T11:00:00Z" }), null, NOW), false);
  assert.equal(due(change({ atUtc: "2026-11-23T11:00:00Z" }), null, NOW), true);
});

test("no change, an unknown kind or an unreadable time is never shown", () => {
  assert.equal(due(null, null, NOW), false);
  assert.equal(due(change({ kind: "moved" }), null, NOW), false);
  assert.equal(due(change({ atUtc: "soon" }), null, NOW), false);
});

test("the three messages", () => {
  assert.deepEqual({ ...message(change()) }, { title: "WhatsApp connected", text: "NoteFusion will answer +234 •••• 1234. Send a voice note to try it.", open: true });
  assert.deepEqual({ ...message(change({ kind: "replaced", previousNumber: "+234 •••• 5678" })) },
    { title: "WhatsApp changed", text: "Your account now uses +234 •••• 1234 instead of +234 •••• 5678.", open: true });
  assert.deepEqual({ ...message(change({ kind: "disconnected" })) }, {
    title: "WhatsApp disconnected",
    text: "+234 •••• 1234 is no longer connected to your NoteFusion account. Send \"link\" to NoteFusion on WhatsApp to connect it again.",
    open: false,
  });
});

test("no message uses a dash as punctuation", () => {
  for (const kind of ["connected", "replaced", "disconnected"]) {
    const m = message(change({ kind, previousNumber: "+234 •••• 5678" }));
    for (const s of [m.title, m.text]) assert.doesNotMatch(s, /[—–]| - /);
  }
});

test("what was shown is kept per account", () => {
  const one = write(null, "ada", "2026-11-29T11:00:00Z");
  const two = write(one, "bayo", "2026-11-28T09:00:00Z");
  assert.equal(read(two, "ada"), "2026-11-29T11:00:00Z");
  assert.equal(read(two, "bayo"), "2026-11-28T09:00:00Z");
  assert.equal(read(two, "chidi"), null);
  assert.equal(read("not json", "ada"), null);
  assert.equal(read(write("[1,2]", "ada", "x"), "ada"), "x");
});

test("at most five accounts are remembered", () => {
  let raw = null;
  for (const who of ["a", "b", "c", "d", "e", "f"]) raw = write(raw, who, "2026-11-29T11:00:00Z");
  assert.equal(read(raw, "a"), null);
  assert.equal(read(raw, "f"), "2026-11-29T11:00:00Z");
  assert.equal(Object.keys(JSON.parse(raw)).length, 5);
});
