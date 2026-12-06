// The Solfa lead sheet (assets/lead-sheet.js): chords above, solfa in the middle, lyric below, per syllable.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { createRequire } from "node:module";
import vm from "node:vm";

const L = createRequire(import.meta.url)("../assets/lead-sheet.js");
const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/choir.js", import.meta.url), "utf8"), { window });
const choir = window.NfChoir;
vm.runInNewContext(readFileSync(new URL("../assets/chords.js", import.meta.url), "utf8"), { window });
const chords = window.NfChords;
const engines = { choir, chords };

const n = (pitchMidi, startBeat, durBeats = 1, solfa = "", octaveMark = "") =>
  ({ pitchMidi, startBeat, durBeats, solfa, octaveMark });
// Two bars of 4/4 in C: the tune, a chord a bar, a word a note.
const sheet = {
  key: "C major", timeSignature: "4/4", tempo: 90,
  notes: [n(60, 0, 1, "d"), n(62, 1, 1, "r"), n(64, 2, 1, "m"), n(65, 3, 1, "f"),
    n(67, 4, 1, "s"), n(69, 5, 1, "l"), n(71, 6, 1, "t"), n(72, 7, 1, "d", "'")],
  chords: [
    { startBeat: 0, durBeats: 4, symbol: "C", solfa: "d" },
    { startBeat: 4, durBeats: 4, symbol: "G", solfa: "s" },
  ],
};
const lyrics = "Joy to the world the Lord is come";

test("chord, solfa and lyric rows line up per syllable", () => {
  const lines = L.lines(sheet, engines, lyrics);
  assert.equal(lines[0], "Doh is C");
  // One system: chord symbols, chord solfa, tune, words, blank.
  assert.equal(lines.length, 6);
  const [sym, sol, tune, words] = lines.slice(1, 5);
  // A quarter note holds its cell and the half-beat after it; the tune reads d r m f s l t d' across the bars.
  assert.match(tune, /^\| d /);
  assert.ok(tune.endsWith("|"));
  assert.equal(tune.replace(/[|\s-]/g, ""), "drmfsltd'");
  // Each chord sits over the syllable it belongs to, each word under its note.
  assert.equal(sym.indexOf("C"), tune.indexOf("d"));
  assert.equal(sym.indexOf("G"), tune.indexOf("s"));
  assert.equal(sol.indexOf("d"), tune.indexOf("d"));
  assert.equal(sol.indexOf("s"), tune.indexOf("s"));
  assert.equal(words.indexOf("Joy"), tune.indexOf("d"));
  assert.equal(words.indexOf("come"), tune.indexOf("d'"));
  assert.equal(words.indexOf("world"), tune.indexOf("f"));
  assert.equal(words.indexOf("the"), tune.indexOf("m"));
});

test("a long hymn verse stays on the page and never ends a line mid-phrase", () => {
  // 32 bars of quarter notes, long words, a chord a bar: four bars a line would run past the page.
  const notes = [];
  for (let b = 0; b < 32; b++) {
    for (let q = 0; q < 4; q++) notes.push(n(60 + [0, 2, 4, 7][q], b * 4 + q, 1, ["d", "r", "m", "s"][q]));
  }
  const long = {
    ...sheet,
    notes,
    chords: Array.from({ length: 32 }, (_, b) => ({ startBeat: b * 4, durBeats: 4, symbol: ["C", "G", "Am", "F"][b % 4], solfa: "d" })),
  };
  const verse = Array.from({ length: 32 }, () => "Bless-ed be the name of the Lord").join(" ");
  const lines = L.lines(long, engines, verse);
  for (const line of lines) assert.ok(line.length <= L.MAX_CHARS, "line too wide: " + line.length + " " + line);
  // No line holds four bars: the widest is two, a phrase, never one bar cut short.
  for (const line of lines) {
    if (!line.startsWith("|")) continue;
    const bars = line.split("|").length - 2;
    assert.ok(bars === 2 || bars === 1, "a line holds " + bars + " bars: " + line);
  }
  assert.ok(lines.some((l) => l.startsWith("|") && l.split("|").length - 2 === 2), "no line kept two bars");
});

test("no chords, no empty chord rows: solfa and words still line up", () => {
  const lines = L.lines({ ...sheet, chords: [] }, engines, lyrics);
  assert.equal(lines[0], "Doh is C");
  assert.equal(lines.length, 4);
  const [tune, words] = lines.slice(1, 3);
  assert.equal(tune.replace(/[|\s-]/g, ""), "drmfsltd'");
  assert.equal(words.indexOf("Joy"), tune.indexOf("d"));
  assert.equal(words.indexOf("come"), tune.indexOf("d'"));
  assert.equal(lines[3], "");
});

test("no words, solfa only: no lyric row", () => {
  const lines = L.lines(sheet, engines, "");
  assert.equal(lines.length, 5);
  assert.equal(lines[3].replace(/[|\s-]/g, ""), "drmfsltd'");
  assert.equal(lines[4], "");
});

test("no tune, no lead sheet", () => {
  assert.deepEqual(L.lines({ ...sheet, notes: [] }, engines, lyrics), []);
});

// The same case, line for line, is in mobile/src/lib/leadSheet.test.ts.
const PAST_THE_TUNE = [
  "Doh is C",
  "  C                         G",
  "  d                         s",
  "| d  -  r  -  m  -  f  -  | _  _  _  _  _  _  _  _  |",
  "",
  "  Am                        F",
  "  l                         f",
  "| _  _  _  _  _  _  _  _  | _  _  _  _  _  _  _  _  |",
  "",
];
const pastTheTune = {
  ...sheet,
  notes: sheet.notes.slice(0, 4),
  chords: ["C", "G", "Am", "F"].map((symbol, b) => ({ startBeat: b * 4, durBeats: 4, symbol, solfa: ["d", "s", "l", "f"][b] })),
};

test("chords past the last note get blank bars of their own, one chord a bar", () => {
  assert.deepEqual(L.lines(pastTheTune, engines, ""), PAST_THE_TUNE);
});

test("a key that cannot be read leaves the header out, never an empty first line", () => {
  const lines = L.lines({ ...pastTheTune, key: "not a key" }, engines, "");
  assert.deepEqual([...lines], PAST_THE_TUNE.slice(1)); // a copy: the rows are made in the engines' own context
  assert.notEqual(lines[0], "");
  assert.equal(L.lines({ ...sheet, key: "" }, engines, lyrics)[0].trim().split(/\s+/)[0], "C");
});

test("notes without labels are labelled against the key", () => {
  const bare = { ...sheet, notes: sheet.notes.map(({ pitchMidi, startBeat, durBeats }) => ({ pitchMidi, startBeat, durBeats })) };
  const lines = L.lines(bare, engines, lyrics);
  assert.equal(lines[3].replace(/[|\s-]/g, ""), "drmfsltd'");
});

test("title and share text name the piece and the doh, with no em dash", () => {
  assert.equal(L.title("Silent Night"), "Silent Night · lead sheet");
  const text = L.shareText("Silent Night", "Doh is Bb");
  assert.match(text, /Silent Night/);
  assert.match(text, /Doh is Bb/);
  assert.doesNotMatch(text, /—/);
  assert.doesNotMatch(L.title("Silent Night"), /—/);
});
