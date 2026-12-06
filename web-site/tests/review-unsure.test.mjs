// node --test web-site/tests/*.test.mjs
// The unsure-notes walkthrough: only the flagged notes, in the order they are sung, one at a time.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

function load() {
  const window = {};
  for (const file of ["../assets/choir.js", "../assets/musicxml.js", "../assets/sheet-edit.js", "../assets/sample-hymn.js", "../assets/note-fixes.js", "../assets/review-unsure.js"]) {
    vm.runInNewContext(readFileSync(new URL(file, import.meta.url), "utf8"), { window });
  }
  return window;
}
const window = load();
const { EXAMPLE, notes } = window.NfSampleHymn;
const C = window.NfChoir;
const R = window.NfReviewUnsure;

// The sample, with three notes the engine was least sure about.
function mixed() {
  return C.label(notes(), EXAMPLE.key).map((n, i) => ({ ...n, conf: i === 2 || i === 5 || i === 20 ? 0.4 : 0.95 }));
}

test("flagged: only the low-confidence notes, in order", () => {
  assert.deepEqual([...R.flagged(mixed())], [2, 5, 20]);
  assert.deepEqual([...R.flagged(C.label(notes(), EXAMPLE.key))], [], "the sample is certain throughout");
  assert.deepEqual([...R.flagged([])], []);
});

test("label: the note's place and bar, in the fix tool's words", () => {
  const ns = mixed();
  assert.equal(R.label(ns, 2, EXAMPLE.key, EXAMPLE.time).text, "Note 3 (bar 1, m)");
  assert.equal(R.label(ns, 0, EXAMPLE.key, EXAMPLE.time).text, "Note 1 (the pickup, s,)");
  assert.equal(R.label(ns, 20, EXAMPLE.key, EXAMPLE.time).bar, 10);
});

test("the walkthrough steps through the flagged notes and stops when none are left", () => {
  const ns = mixed();
  const state = R.create();
  assert.equal(R.next(state, ns), 2);
  assert.equal(R.left(state, ns), 3);
  R.pass(state, ns[2]);
  assert.equal(R.next(state, ns), 5);
  assert.equal(R.left(state, ns), 2);
  R.pass(state, ns[5]);
  assert.equal(R.next(state, ns), 20);
  R.pass(state, ns[20]);
  assert.equal(R.next(state, ns), -1);
  assert.equal(R.left(state, ns), 0);
});

test("a note fixed between steps drops out: the walkthrough never offers it again", () => {
  const ns = mixed();
  const state = R.create();
  R.pass(state, ns[2]);
  // The fix rewrites the note with full confidence, as the fix flow does.
  const fixed = ns.map((n, i) => (i === 5 ? { ...n, conf: 1 } : n));
  assert.equal(R.next(state, fixed), 20);
  assert.equal(R.left(state, fixed), 1);
});
