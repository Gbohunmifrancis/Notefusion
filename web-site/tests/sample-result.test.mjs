// node --test web-site/tests/*.test.mjs
// The sample sheet as app.js builds it in openSample(): the sample hymn's notes, labelled for the key,
// engraved by musicxml.js, with the words under the notes. If any of the three modules changes shape,
// this is the test that says so.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
for (const file of ["../assets/choir.js", "../assets/musicxml.js", "../assets/sample-hymn.js"]) {
  vm.runInNewContext(readFileSync(new URL(file, import.meta.url), "utf8"), { window });
}
const { EXAMPLE, notes } = window.NfSampleHymn;
const C = window.NfChoir;
const X = window.NfMusicXml;

function buildSampleResult() {
  const labelled = C.label(notes(), EXAMPLE.key);
  const under = C.lyricsUnderNotes(labelled, EXAMPLE.words);
  const lyricXml = under.map((s) => (s ? "<lyric><text>" + s.replace(/&/g, "&amp;").replace(/</g, "&lt;") + "</text></lyric>" : ""));
  return {
    key: EXAMPLE.key,
    tempo: EXAMPLE.tempo,
    timeSignature: EXAMPLE.time,
    musicXml: X.build(labelled, EXAMPLE.key, EXAMPLE.time, EXAMPLE.tempo, lyricXml),
    notes: labelled,
    solfaLines: C.renderLines(labelled, C.keyHeader(EXAMPLE.key), EXAMPLE.time),
    overallConfidence: 1,
  };
}

test("the sample builds into a full result: 32 labelled notes, staff, solfa, words", () => {
  const r = buildSampleResult();
  assert.equal(r.notes.length, 32);
  assert.equal(r.notes[0].solfa, "s");
  assert.equal(r.notes[0].octaveMark, ",");
  assert.equal(r.solfaLines[0], "Doh is G");
  assert.match(r.solfaLines[1], /\| _ _ _ _ s, - \| d - - - m d \|/);
  assert.match(r.musicXml, /<score-partwise version="4.0">/);
  assert.match(r.musicXml, /<lyric><text>A-<\/text><\/lyric>/);
  assert.match(r.musicXml, /<lyric><text>maz-<\/text><\/lyric>/);
  assert.match(r.musicXml, /<lyric><text>see\.<\/text><\/lyric>/);
  assert.match(r.musicXml, /<per-minute>76<\/per-minute>/);
  assert.equal((r.musicXml.match(/<note>/g) || []).length, 34, "32 notes, plus a tied-over head each for the two notes that cross a bar line");
});

test("the sample is Amazing Grace in G major, 3/4, with a one-beat pickup", () => {
  const r = buildSampleResult();
  assert.equal(r.key, "G major");
  assert.equal(r.timeSignature, "3/4");
  assert.equal(r.tempo, 76);
  assert.equal(r.notes[0].startBeat, 2, "the pickup sits on beat 2 of the bar");
  assert.match(r.musicXml, /<measure number="0" implicit="yes">/);
});
