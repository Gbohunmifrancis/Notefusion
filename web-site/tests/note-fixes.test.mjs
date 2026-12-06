// node --test web-site/tests/*.test.mjs
// Remembered corrections: a fix made once on a hymn is made again, silently, when the hymn is opened again,
// and making it twice changes nothing.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

function load() {
  const store = new Map();
  const window = { localStorage: { getItem: (k) => (store.has(k) ? store.get(k) : null), setItem: (k, v) => store.set(k, v), removeItem: (k) => store.delete(k) } };
  for (const file of ["../assets/choir.js", "../assets/musicxml.js", "../assets/sheet-edit.js", "../assets/sample-hymn.js", "../assets/note-fixes.js"]) {
    vm.runInNewContext(readFileSync(new URL(file, import.meta.url), "utf8"), { window });
  }
  return window;
}
const window = load();
const { EXAMPLE, notes } = window.NfSampleHymn;
const C = window.NfChoir;
const F = window.NfNoteFixes;
const labelled = () => C.label(notes(), EXAMPLE.key);

test("remember and load: a correction survives, an identical one is not kept twice", () => {
  const c = { startBeat: 2, from: "s", to: "r" };
  F.remember("amazing-grace", c);
  F.remember("amazing-grace", c);
  // Values made inside the vm carry the vm's prototypes, so compare through plain JSON.
  assert.deepEqual(JSON.parse(JSON.stringify(F.load("amazing-grace"))), [c]);
  assert.deepEqual(JSON.parse(JSON.stringify(F.load("another-hymn"))), []);
});

test("applyRemembered: the fix lands, and lands only once", () => {
  const out = F.applyRemembered(labelled(), EXAMPLE.key, EXAMPLE.time, [{ startBeat: 2, from: "s", to: "r" }]);
  assert.equal(out.applied, 1);
  assert.equal(out.notes[0].pitchMidi, 57, "the D becomes the A below it, the nearest ray");
  assert.equal(out.notes[0].solfa, "r");
  const again = F.applyRemembered(out.notes, EXAMPLE.key, EXAMPLE.time, [{ startBeat: 2, from: "s", to: "r" }]);
  assert.equal(again.applied, 0, "the note no longer reads s, so there is nothing to do");
  assert.equal(again.notes[0].pitchMidi, 57);
});

test("applyRemembered: a correction whose note no longer matches is skipped, not forced", () => {
  const out = F.applyRemembered(labelled(), EXAMPLE.key, EXAMPLE.time, [
    { startBeat: 2, from: "m", to: "f" },
    { startBeat: 99, from: "s", to: "r" },
  ]);
  assert.equal(out.applied, 0);
  assert.equal(out.notes[0].pitchMidi, 62);
});

test("changed: only notes whose pitch moved are named, by the syllable they were", () => {
  const before = labelled();
  const after = C.label(before.map((n, i) => (i === 1 ? { ...n, pitchMidi: n.pitchMidi + 2 } : n)), EXAMPLE.key);
  assert.deepEqual(JSON.parse(JSON.stringify(F.changed(before, after))), [{ startBeat: before[1].startBeat, from: before[1].solfa, to: after[1].solfa }]);
  assert.deepEqual(JSON.parse(JSON.stringify(F.changed(before, before))), []);
  assert.deepEqual(JSON.parse(JSON.stringify(F.changed(before, before.slice(1)))), [], "a removal is not remembered");
});

test("isUnsure: below 0.75, the same cut the confidence badge uses", () => {
  assert.equal(F.isUnsure({ conf: 0.5 }), true);
  assert.equal(F.isUnsure({ conf: 0.74 }), true);
  assert.equal(F.isUnsure({ conf: 0.75 }), false);
  assert.equal(F.isUnsure({ conf: 0.99 }), false);
  assert.equal(F.isUnsure({}), false, "a note with no confidence is not flagged");
  assert.equal(F.isUnsure(null), false);
});

test("the tap picker offers the twelve chromatic syllables", () => {
  assert.deepEqual([...F.SYLLABLES], ["d", "de", "r", "re", "m", "f", "fe", "s", "se", "l", "le", "t"]);
});
