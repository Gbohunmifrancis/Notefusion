// The sheet's own lyrics under the staff the phone writes (lib/musicxml lyricWords), laid as the solfa grid lays them
// (lib/choir lyricsUnderNotes). The same cases are in web-site/tests/musicxml-words.test.mjs.
import { test } from "node:test";
import assert from "node:assert/strict";
import { buildMusicXml, lyricWords, resolveKeySignature, type ScoreNote } from "./musicxml.ts";

const n = (pitchMidi: number, startBeat: number, durBeats = 1): ScoreNote => ({ pitchMidi, startBeat, durBeats, conf: 1 });
const lyric = (syllabic: string, text: string, verse = 1) =>
  `<lyric number="${verse}"><syllabic>${syllabic}</syllabic><text>${text}</text></lyric>`;
const four = [n(60, 0), n(62, 1), n(64, 2), n(65, 3)];
const C_MAJOR = resolveKeySignature("C major");
const notesOf = (xml: string) => [...xml.matchAll(/<note\b[^>]*>([\s\S]*?)<\/note>/g)].map((m) => m[1]!);
/** The words (verse `verse`) under the staff's sung heads, in time order: rests and tied-on heads carry none. */
const staffWords = (xml: string, verse = 1) =>
  notesOf(xml)
    .filter((inner) => !/<rest\b/.test(inner) && !/<tie\s+type="stop"/.test(inner))
    .map((inner) => new RegExp(`<lyric number="${verse}">\\s*<syllabic>[a-z]+</syllabic>\\s*<text>([^<]*)</text>`).exec(inner)?.[1] ?? "");

test("a word's syllables are begin, middle and end; a word alone is single", () => {
  assert.deepEqual(lyricWords(four, "A-maz-ing grace"), [
    lyric("begin", "A"), lyric("middle", "maz"), lyric("end", "ing"), lyric("single", "grace"),
  ]);
});

test("a held syllable and a note past the last syllable get no word", () => {
  assert.deepEqual(lyricWords(four, "Lord_ come"), [lyric("single", "Lord"), "", lyric("single", "come"), ""]);
  // Held inside a word: the word goes on over the held note.
  assert.deepEqual(lyricWords(four, "glo_-ri-a"), [lyric("begin", "glo"), "", lyric("middle", "ri"), lyric("end", "a")]);
});

test("the syllables follow the notes in time order, by the notes' own index", () => {
  const shuffled = [n(64, 2), n(60, 0), n(62, 1)];
  assert.deepEqual(lyricWords(shuffled, "one two three"), [lyric("single", "three"), lyric("single", "one"), lyric("single", "two")]);
});

test("more syllables than notes: the rest are left off, as the solfa grid leaves them", () => {
  assert.deepEqual(lyricWords(four.slice(0, 2), "one two three four"), [lyric("single", "one"), lyric("single", "two")]);
});

test("a word is written as text, never as markup", () => {
  assert.deepEqual(lyricWords(four.slice(0, 2), `R&B <"x">`), [lyric("single", "R&amp;B"), lyric("single", "&lt;&quot;x&quot;&gt;")]);
});

test("no lyrics, no words", () => {
  assert.equal(lyricWords(four, ""), null);
  assert.equal(lyricWords(four, "   "), null);
  assert.equal(lyricWords(four, null), null);
  assert.equal(lyricWords([], "one"), null);
  assert.equal(lyricWords(four, "one", 2)![0], lyric("single", "one", 2));
  // The staff with no lyrics is as it always was: no word under any head.
  assert.doesNotMatch(buildMusicXml(four, C_MAJOR, "4/4")!, /<lyric/);
  assert.doesNotMatch(buildMusicXml(four, C_MAJOR, "4/4", { words: "" })!, /<lyric/);
});

test("the staff carries one word a note, under its first head, never a rest or a tied-on head", () => {
  // In 4/4: a note held over the bar line (two heads, tied), a rest, then two notes.
  const notes = [n(60, 0, 2), n(62, 3, 2), n(64, 6, 1), n(65, 7, 1)];
  const xml = buildMusicXml(notes, C_MAJOR, "4/4", { words: "Hal-le-lu-jah" })!;
  assert.equal((xml.match(/<lyric/g) ?? []).length, 4);
  assert.deepEqual(staffWords(xml), ["Hal", "le", "lu", "jah"]);
  const tiedOn = notesOf(xml).filter((inner) => /<tie\s+type="stop"/.test(inner));
  assert.equal(tiedOn.length, 1);
  assert.doesNotMatch(tiedOn[0]!, /<lyric/);
});

test("a note the staff cannot show takes its word with it: no other word moves", () => {
  // Two notes on one onset: the staff shows one head there, the grid both, with both their syllables.
  const notes = [n(60, 0), n(64, 0), n(62, 1)];
  assert.deepEqual(staffWords(buildMusicXml(notes, C_MAJOR, "4/4", { words: "a b c" })!), ["b", "c"]);
});

test("with the solfa printed too, the words are a verse of their own under it", () => {
  const solfa = four.map((note, i) => ({ ...note, solfa: ["d", "r", "m", "f"][i] }));
  const xml = buildMusicXml(solfa, C_MAJOR, "4/4", { lyrics: true, words: "A-maz-ing grace" })!;
  assert.deepEqual(staffWords(xml, 1), ["d", "r", "m", "f"]);
  assert.deepEqual(staffWords(xml, 2), ["A", "maz", "ing", "grace"]);
  // The solfa line first, then the words, under each head.
  for (const inner of notesOf(xml)) assert.ok(inner.indexOf('<lyric number="1">') < inner.indexOf('<lyric number="2">'));
});
