// The rehearsal kit's rules (assets/kit-rules.js).
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { createRequire } from "node:module";
import vm from "node:vm";

const K = createRequire(import.meta.url)("../assets/kit-rules.js");
const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/choir.js", import.meta.url), "utf8"), { window });
const choir = window.NfChoir;

const n = (pitchMidi, startBeat, durBeats = 1) => ({ pitchMidi, startBeat, durBeats });
// Two bars of 4/4 in C: the tune and three parts under it.
const sheet = {
  key: "C major", timeSignature: "4/4", tempo: 90,
  notes: [n(64, 0), n(62, 1), n(60, 2, 2), n(62, 4), n(64, 5), n(67, 6, 2)],
  parts: {
    soprano: { notes: [n(64, 0), n(62, 1), n(60, 2, 2), n(62, 4), n(64, 5), n(67, 6, 2)] },
    alto: { notes: [n(60, 0), n(59, 1), n(57, 2, 2), n(59, 4), n(60, 5), n(64, 6, 2)] },
    tenor: { notes: [n(55, 0), n(55, 1), n(53, 2, 2), n(55, 4), n(55, 5), n(60, 6, 2)] },
    bass: { notes: [n(48, 0), n(43, 1), n(45, 2, 2), n(43, 4), n(48, 5), n(48, 6, 2)] },
  },
};

test("a sheet's parts become the rehearsal piano's song, and the sets it can offer", () => {
  const song = K.songFromSheet(sheet, { id: "abc", title: "Hymn" });
  assert.deepEqual(song.parts.alto[0], [60, 0, 1]);
  assert.equal(song.parts.bass.length, 6);
  assert.deepEqual([song.id, song.title, song.key, song.time, song.tempo], ["abc", "Hymn", "C major", "4/4", 90]);
  assert.deepEqual(K.setsFor(song), ["satb", "sat"]);
  const noBass = { ...sheet, parts: { ...sheet.parts, bass: undefined } };
  assert.deepEqual(K.setsFor(K.songFromSheet(noBass)), ["sat"]);
  assert.equal(K.hasParts(sheet), true);
  assert.equal(K.hasParts({ notes: sheet.notes }), false);
  // No arranged soprano: the tune itself is sung as the soprano.
  const tuneOnly = { ...sheet, parts: { alto: sheet.parts.alto, tenor: sheet.parts.tenor } };
  assert.equal(K.songFromSheet(tuneOnly).parts.soprano.length, 6);
});

test("the parts PDF stacks the four voices a system at a time, every bar lined up", () => {
  const lines = K.stackedLines(sheet, choir);
  assert.deepEqual(lines.map((l) => l.slice(0, 3)), ["S  ", "A  ", "T  ", "B  ", ""]);
  // The bar lines fall in the same columns in every voice.
  const bars = (l) => [...l].map((ch, i) => (ch === "|" ? i : -1)).filter((i) => i >= 0);
  for (const l of lines.slice(1, 4)) assert.deepEqual(bars(l), bars(lines[0]));
  // Named as the sheet names them, each from the soprano's doh.
  assert.match(lines[0], /^S {2}\| m - r - d - - - +\| r - m - s - - - +\|$/);
  assert.match(lines[3], /^B {2}\| d, /);
});

test("the choir link opens the shared sheet on Learn your part, and the message says what to do", () => {
  const url = K.choirUrl("t0k/en");
  assert.equal(url, "https://notefusion.studio/app/sheet/?s=t0k%2Fen&learn=1");
  assert.match(K.choirMessage("Hymn", url), /^Learn your part for “Hymn”: .* soprano, alto, tenor or bass.* https:\/\/notefusion\.studio\/app\/sheet\/\?s=/);
});
