// The Solfa lead sheet (lib/leadSheet): chords above, solfa in the middle, lyric below, per syllable.
import { test } from "node:test";
import assert from "node:assert/strict";
import { LEAD_SHEET_MAX_CHARS, leadSheetLines } from "./leadSheet.ts";
import type { ChordSymbol, NoteEvent } from "../api/types.ts";

const n = (
  pitchMidi: number,
  startBeat: number,
  durBeats = 1,
  solfa = "",
  octaveMark = "",
): NoteEvent => ({ pitchMidi, startBeat, durBeats, degree: 0, solfa, octaveMark, conf: 1 });
// Two bars of 4/4 in C: the tune, a chord a bar, a word a note.
const notes: NoteEvent[] = [
  n(60, 0, 1, "d"), n(62, 1, 1, "r"), n(64, 2, 1, "m"), n(65, 3, 1, "f"),
  n(67, 4, 1, "s"), n(69, 5, 1, "l"), n(71, 6, 1, "t"), n(72, 7, 1, "d", "'"),
];
const chords: ChordSymbol[] = [
  { startBeat: 0, durBeats: 4, root: 0, quality: "maj", bass: null, symbol: "C", solfa: "d" },
  { startBeat: 4, durBeats: 4, root: 7, quality: "maj", bass: null, symbol: "G", solfa: "s" },
];
const args = {
  notes,
  lyrics: "Joy to the world the Lord is come",
  chords,
  timeSignature: "4/4",
  key: "C major",
};

test("chord, solfa and lyric rows line up per syllable", () => {
  const lines = leadSheetLines(args);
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
  const long: NoteEvent[] = [];
  for (let b = 0; b < 32; b++) {
    for (let q = 0; q < 4; q++) {
      long.push(n(60 + [0, 2, 4, 7][q]!, b * 4 + q, 1, ["d", "r", "m", "s"][q]!));
    }
  }
  const verse = Array.from({ length: 32 }, () => "Bless-ed be the name of the Lord").join(" ");
  const lines = leadSheetLines({
    ...args,
    notes: long,
    lyrics: verse,
    chords: Array.from({ length: 32 }, (_, b) => ({
      startBeat: b * 4, durBeats: 4, root: 0, quality: "maj" as const, bass: null,
      symbol: ["C", "G", "Am", "F"][b % 4]!, solfa: "d",
    })),
  });
  for (const line of lines) assert.ok(line.length <= LEAD_SHEET_MAX_CHARS, `line too wide: ${line.length} ${line}`);
  // No line holds four bars: the widest is two, a phrase, never one bar cut short.
  for (const line of lines) {
    if (!line.startsWith("|")) continue;
    const bars = line.split("|").length - 2;
    assert.ok(bars === 2 || bars === 1, `a line holds ${bars} bars: ${line}`);
  }
  assert.ok(lines.some((l) => l.startsWith("|") && l.split("|").length - 2 === 2), "no line kept two bars");
});

test("no chords, no empty chord rows: solfa and words still line up", () => {
  const lines = leadSheetLines({ ...args, chords: [] });
  assert.equal(lines[0], "Doh is C");
  assert.equal(lines.length, 4);
  const [tune, words] = lines.slice(1, 3);
  assert.equal(tune.replace(/[|\s-]/g, ""), "drmfsltd'");
  assert.equal(words.indexOf("Joy"), tune.indexOf("d"));
  assert.equal(words.indexOf("come"), tune.indexOf("d'"));
  assert.equal(lines[3], "");
});

test("no words, solfa only: no lyric row", () => {
  const lines = leadSheetLines({ ...args, lyrics: "" });
  assert.equal(lines.length, 5);
  assert.equal(lines[3]!.replace(/[|\s-]/g, ""), "drmfsltd'");
  assert.equal(lines[4], "");
});

test("no tune, no lead sheet", () => {
  assert.deepEqual(leadSheetLines({ ...args, notes: [] }), []);
});

// The same case, line for line, is in web-site/tests/lead-sheet.test.mjs.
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
  ...args,
  notes: notes.slice(0, 4),
  lyrics: "",
  chords: (["C", "G", "Am", "F"] as const).map((symbol, b) => ({
    startBeat: b * 4, durBeats: 4, root: 0, quality: "maj" as const, bass: null,
    symbol, solfa: ["d", "s", "l", "f"][b]!,
  })),
};

test("chords past the last note get blank bars of their own, one chord a bar", () => {
  assert.deepEqual(leadSheetLines(pastTheTune), PAST_THE_TUNE);
});

test("a key that cannot be read leaves the header out, never an empty first line", () => {
  const lines = leadSheetLines({ ...pastTheTune, key: "not a key" });
  assert.deepEqual(lines, PAST_THE_TUNE.slice(1));
  assert.notEqual(lines[0], "");
  assert.equal(leadSheetLines({ ...args, key: "" })[0]!.trim().split(/\s+/)[0], "C");
});

test("a chord held over the bar line is repeated in brackets", () => {
  // One C chord for eight beats: the second bar opens on it still sounding.
  const lines = leadSheetLines({ ...args, chords: [{ ...chords[0]!, durBeats: 8 }] });
  const sym = lines[1]!;
  assert.equal(sym.indexOf("C"), lines[3]!.indexOf("d"));
  assert.ok(sym.includes("(C)"), `held chord not repeated: ${sym}`);
});
