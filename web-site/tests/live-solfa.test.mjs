// Live Tonic Solfa (assets/live-solfa.js): the pitch stream made into notes and named by the solfa engine (choir.js).
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { createRequire } from "node:module";
import vm from "node:vm";

const L = createRequire(import.meta.url)("../assets/live-solfa.js");
const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/choir.js", import.meta.url), "utf8"), { window });
const choir = window.NfChoir;

/** Readings every 20 ms: [midi or null, how many ms] in turn. */
function sing(tracker, plan, t0 = 0) {
  let t = t0;
  for (const [midi, ms] of plan) for (let k = 0; k < ms; k += 20) { tracker.push(midi, t); t += 20; }
  return t;
}

test("a held pitch is a note; a slide or a wobble between two is not one of its own", () => {
  const tr = L.createTracker();
  sing(tr, [[60.1, 400], [61.2, 40], [62.6, 40], [64, 400], [null, 200], [64.2, 300], [65.4, 60], [64.1, 300]]);
  // d, a slide up, m, a breath, m again, a quick wobble, still m.
  assert.deepEqual(tr.notes.map((n) => n.midi), [60, 64, 64]);
  assert.ok(tr.notes[0].endMs <= tr.notes[1].startMs);
  assert.ok(tr.notes[2].endMs - tr.notes[2].startMs > 500, "the wobble stayed inside the last note");
});

test("a note too short to hold is never written", () => {
  const tr = L.createTracker();
  sing(tr, [[60, 300], [null, 120], [67, 60], [null, 200], [62, 300]]);
  assert.deepEqual(tr.notes.map((n) => n.midi), [60, 62]);
});

test("the doh a singer holds sets the key and their own tuning, so a choir a little flat is read in tune", () => {
  const tr = L.createTracker();
  // Doh sung 30 cents under concert Eb, then soh and lah the same way.
  sing(tr, [[62.7, 700], [null, 120], [69.7, 300], [71.7, 300]]);
  const doh = L.sungDoh(tr.notes);
  assert.equal(doh.pc, 3);
  assert.ok(Math.abs(doh.tuning + 0.3) < 0.01);
  assert.equal(L.dohName(doh.pc), "Eb");
  assert.deepEqual(L.names(tr.notes, doh.pc, doh.tuning, choir), ["d", "s", "l"]);
  assert.equal(L.nowAt(69.7, doh.pc, doh.tuning).inTune, true);
  assert.equal(L.nowAt(69.7, doh.pc, 0).inTune, false, "without the singer's tuning the same note reads flat");
});

test("the names are the engine's: a chromatic is named for where it goes, and the octave marks are a hymn book's", () => {
  const notes = (midis) => midis.map((m, i) => ({ centre: m, midi: m, startMs: i * 400, endMs: i * 400 + 300 }));
  assert.deepEqual(L.names(notes([60, 61, 62]), 0, 0, choir), ["d", "de", "r"]);
  assert.deepEqual(L.names(notes([62, 61, 60]), 0, 0, choir), ["r", "ra", "d"]);
  assert.deepEqual(L.names(notes([67, 69, 71, 72, 74]), 0, 0, choir), ["s", "l", "t", "d'", "r'"]);
  // The unmarked octave starts at the doh at or below the line's middle note, so a line around s, t, d is marked from the doh below.
  assert.deepEqual(L.names(notes([55, 59, 60]), 0, 0, choir), ["s", "t", "d'"]);
  // Whatever the line, the names are exactly what the engine writes on a sheet in that key.
  const line = [60, 55, 53, 55, 60, 64, 67, 66, 67];
  const sheet = choir.label(line.map((p, i) => ({ pitchMidi: p, startBeat: i, durBeats: 1 })), "C major").map((n) => n.solfa + n.octaveMark);
  assert.deepEqual(L.names(notes(line), 0, 0, choir), sheet);
});

test("what the voice is on now, the word under it and its place on the modulator", () => {
  assert.deepEqual(L.nowAt(64.12, 0, 0), { syllable: "m", cents: 12, inTune: true });
  assert.equal(L.nowAt(63.3, 0, 0).syllable, "ma");
  assert.equal(L.tuneWord(5), "In tune");
  assert.equal(L.tuneWord(28), "A little sharp");
  assert.equal(L.tuneWord(-45), "Flat");
  assert.deepEqual(L.ladder(64.5, 0, 0), { footMidi: 60, at: 4.5 });
  assert.deepEqual(L.ladder(57, 0, 0), { footMidi: 48, at: 9 });
});

test("the line draws a held note with a dash", () => {
  const notes = [{ startMs: 0, endMs: 300 }, { startMs: 300, endMs: 1200 }];
  assert.equal(L.lineText(notes, ["d", "m"]), "d  m –");
});
