// node --test web-site/tests/*.test.mjs
// A moved bar line writes the staff afresh from the same notes (assets/musicxml.js build and buildParts): the pickup is
// an implicit bar 0, a note held over a bar line is tied, and every part of a four-part score has the same bars.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
for (const file of ["choir.js", "musicxml.js", "bar-line.js"]) {
  vm.runInNewContext(readFileSync(new URL(`../assets/${file}`, import.meta.url), "utf8"), { window });
}
const C = window.NfChoir;
const X = window.NfMusicXml;
const B = window.NfBarLine;

const n = (pitchMidi, startBeat, durBeats = 1) => ({ pitchMidi, startBeat, durBeats, conf: 1 });
const tune = () => [n(60, 0), n(62, 1), n(64, 2, 2), n(65, 4)];
const measures = (xml) => (xml.match(/<measure [^>]*>/g) || []).map((m) => m.match(/number="(\d+)"/)[1]);
const ties = (xml, type) => (xml.match(new RegExp(`<tie type="${type}"/>`, "g")) || []).length;

test("as heard, the staff has no pickup and no ties", () => {
  const xml = X.build(tune(), "C major", "4/4", 100);
  assert.deepEqual(measures(xml), ["1", "2"]);
  assert.equal(ties(xml, "start"), 0);
});

test("the bar line half a beat later: a pickup bar and the notes over a bar line tied", () => {
  const out = B.apply({ notes: tune(), timeSignature: "4/4", tempo: 100 }, 0.5);
  const xml = X.build(out.notes, "C major", "4/4", 100);
  assert.match(xml, /<measure number="0" implicit="yes">/);
  assert.deepEqual(measures(xml), ["0", "1", "2"]);
  assert.equal(ties(xml, "start"), 2); // d over the first bar line, f over the second
  assert.equal(ties(xml, "stop"), 2);
});

test("the solfa grid re-bars from the same notes", () => {
  const out = B.apply({ notes: tune(), timeSignature: "4/4", tempo: 100 }, -1);
  const labelled = C.label(out.notes, "C major");
  const lines = C.renderLines(labelled, C.keyHeader("C major"), out.timeSignature);
  assert.equal(lines[1], "| _ _ d - r - m - | - - f - _ _ _ _ |");
  const three = B.apply({ notes: tune(), timeSignature: "4/4", tempo: 100 }, 0, "3/4");
  assert.equal(C.renderLines(C.label(three.notes, "C major"), C.keyHeader("C major"), "3/4")[1], "| d - r - m - | - - f - _ _ |");
});

test("every part of a four-part score has the same bars after a move", () => {
  const out = B.apply({ notes: tune(), timeSignature: "4/4", tempo: 100, parts: {
    soprano: { notes: tune() }, bass: { notes: [n(48, 0, 4), n(43, 4)] },
  } }, 0.5);
  const xml = X.buildParts(out.parts, "C major", "4/4", 100);
  const parts = xml.split("<part id=").slice(1);
  assert.equal(parts.length, 2);
  for (const part of parts) assert.deepEqual(measures(part), ["0", "1", "2"]);
  assert.equal(ties(parts[1], "start"), 2); // the bass's held d over both bar lines
  assert.equal(X.buildParts({}, "C major", "4/4", 100), null);
});
