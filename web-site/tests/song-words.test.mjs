// node --test web-site/tests/*.test.mjs
// song-words.js is a plain browser script that sets window.NfSongWords; mobile src/lib/songWords.ts has the same cases.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/song-words.js", import.meta.url), "utf8"), { window });
const { singingLine, instrumentsLine, wordLines, unheardNote, startingLyrics } = window.NfSongWords;
const plain = (x) => JSON.parse(JSON.stringify(x)); // objects from the script's own realm

test("a sung song says how melodic it is and nothing more", () => {
  assert.equal(singingLine({ score: 97, label: "Very melodic", sungSeconds: 29, rappedSeconds: 0, sections: [{ start: 0, end: 29, kind: "sung" }] }),
    "How melodic: 97/100 · Very melodic.");
  assert.equal(singingLine(null), null);
});

test("a rapped verse is named as left out of the notes", () => {
  assert.equal(singingLine({ score: 57, label: "Sung and rapped", sungSeconds: 18, rappedSeconds: 11,
    sections: [{ start: 0, end: 11, kind: "rapped" }, { start: 11, end: 29, kind: "sung" }] }),
    "How melodic: 57/100 · Sung and rapped. Rapped (0:00–0:11, 11 s): left out of the notes; their words are with the lyrics.");
});

test("a song rapped nearly throughout keeps its notes and says so", () => {
  assert.match(singingLine({ score: 8, label: "Rapped or spoken", sungSeconds: 3, rappedSeconds: 70, sections: [{ start: 0, end: 70, kind: "rapped" }] }),
    /every part was written as notes/);
});

test("a sheet read from the instruments says so, and nothing else does", () => {
  assert.match(instrumentsLine({ instruments: true }), /^Written from the instruments, with the voice taken out/);
  assert.equal(instrumentsLine({ instruments: false }), null);
  assert.equal(instrumentsLine(null), null);
});

test("heard lines list with their time and rapped mark", () => {
  assert.deepEqual(plain(wordLines({ lines: [{ start: 65.4, end: 67, text: "Money dey", kind: "rapped" }, { start: 3, end: 5, text: "Baby", kind: "sung" }] })),
    [{ time: "1:05", text: "Money dey", rapped: true }, { time: "0:03", text: "Baby", rapped: false }]);
  assert.deepEqual(plain(wordLines(null)), []);
});

test("unheard words are said once, with at most three stretches", () => {
  assert.equal(unheardNote({ unheard: [] }), null);
  assert.match(unheardNote({ unheard: [{ start: 20, end: 28 }] }), /^Some sung words weren't caught \(0:20–0:28\): lines in Yoruba/);
  assert.match(unheardNote({ unheard: [{ start: 0, end: 5 }, { start: 10, end: 15 }, { start: 20, end: 25 }, { start: 30, end: 35 }] }), /0:20–0:25, …\)/);
});

test("the heard words fill the lyrics only when none were typed", () => {
  assert.equal(startingLyrics("", { underlay: "ba-by" }), "ba-by");
  assert.equal(startingLyrics("my words", { underlay: "ba-by" }), "my words");
  assert.equal(startingLyrics("", null), "");
});
