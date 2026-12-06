// node --test web-site/tests/*.test.mjs
// sample-hymn.js is a plain browser script that sets window.NfSampleHymn.
// The example must stay the phone's bundled example (mobile/src/lib/exampleSheet.ts): same hymn, same notes.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/sample-hymn.js", import.meta.url), "utf8"), { window });
const { EXAMPLE, EXAMPLE_SUBTITLE, EXAMPLE_NOTICE, notes } = window.NfSampleHymn;

test("the sample is Amazing Grace, doh G, 3/4, at 76 BPM", () => {
  assert.equal(EXAMPLE.slug, "amazing-grace");
  assert.equal(EXAMPLE.title, "Amazing Grace");
  assert.equal(EXAMPLE.key, "G major");
  assert.equal(EXAMPLE.time, "3/4");
  assert.equal(EXAMPLE.tempo, 76);
  assert.equal(EXAMPLE.tune, "NEW BRITAIN");
});

test("the notes match the phone's bundled example, all 32 of them", () => {
  const ns = notes();
  assert.equal(ns.length, 32);
  assert.deepEqual([ns[0].pitchMidi, ns[0].startBeat, ns[0].durBeats], [62, 2, 1]);
  assert.deepEqual([ns[31].pitchMidi, ns[31].startBeat, ns[31].durBeats], [67, 45, 5]);
  assert.ok(ns.every((n) => n.conf === 1), "published notes, nothing in doubt");
  assert.ok(ns.every((n, i) => i === 0 || n.startBeat >= ns[i - 1].startBeat), "in time order");
});

test("the words cover the first verse", () => {
  assert.match(EXAMPLE.words, /A-maz-ing_ grace/);
  assert.match(EXAMPLE.words, /now I see/);
  assert.equal(EXAMPLE_SUBTITLE, "An example — not in your Library");
  assert.match(EXAMPLE_NOTICE, /Record a tune/);
});
