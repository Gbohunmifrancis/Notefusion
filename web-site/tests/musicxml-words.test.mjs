// node --test web-site/tests/*.test.mjs
// The sheet's own lyrics under a staff written here (assets/musicxml.js lyricWords), laid as the solfa grid lays them
// (choir.js lyricsUnderNotes). The same cases are in mobile/src/lib/musicxml.test.ts.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
for (const file of ["choir.js", "musicxml.js"]) {
  vm.runInNewContext(readFileSync(new URL(`../assets/${file}`, import.meta.url), "utf8"), { window });
}
const X = window.NfMusicXml;
// Objects made in the sandbox are of another realm: compared as plain data.
const plain = (value) => JSON.parse(JSON.stringify(value));

const n = (pitchMidi, startBeat, durBeats = 1) => ({ pitchMidi, startBeat, durBeats, conf: 1 });
const lyric = (syllabic, text, verse = 1) => `<lyric number="${verse}"><syllabic>${syllabic}</syllabic><text>${text}</text></lyric>`;
const four = [n(60, 0), n(62, 1), n(64, 2), n(65, 3)];
/** The words under the staff's sung heads, in time order: rests and tied-on heads carry none. */
const staffWords = (xml) => [...xml.matchAll(/<note\b[^>]*>([\s\S]*?)<\/note>/g)]
  .filter(([, inner]) => !/<rest\b/.test(inner) && !/<tie\s+type="stop"/.test(inner))
  .map(([, inner]) => (/<lyric number="1">[\s\S]*?<text>([^<]*)<\/text>/.exec(inner) || [])[1] || "");

test("a word's syllables are begin, middle and end; a word alone is single", () => {
  assert.deepEqual(plain(X.lyricWords(four, "A-maz-ing grace")), [
    lyric("begin", "A"), lyric("middle", "maz"), lyric("end", "ing"), lyric("single", "grace"),
  ]);
});

test("a held syllable and a note past the last syllable get no word", () => {
  assert.deepEqual(plain(X.lyricWords(four, "Lord_ come")), [lyric("single", "Lord"), "", lyric("single", "come"), ""]);
  // Held inside a word: the word goes on over the held note.
  assert.deepEqual(plain(X.lyricWords(four, "glo_-ri-a")), [lyric("begin", "glo"), "", lyric("middle", "ri"), lyric("end", "a")]);
});

test("the syllables follow the notes in time order, by the notes' own index", () => {
  const shuffled = [n(64, 2), n(60, 0), n(62, 1)];
  assert.deepEqual(plain(X.lyricWords(shuffled, "one two three")), [lyric("single", "three"), lyric("single", "one"), lyric("single", "two")]);
});

test("more syllables than notes: the rest are left off, as the solfa grid leaves them", () => {
  assert.deepEqual(plain(X.lyricWords(four.slice(0, 2), "one two three four")), [lyric("single", "one"), lyric("single", "two")]);
});

test("a word is written as text, never as markup", () => {
  assert.deepEqual(plain(X.lyricWords(four.slice(0, 2), `R&B <"x">`)), [lyric("single", "R&amp;B"), lyric("single", "&lt;&quot;x&quot;&gt;")]);
});

test("no lyrics, no words", () => {
  assert.equal(X.lyricWords(four, ""), null);
  assert.equal(X.lyricWords(four, "   "), null);
  assert.equal(X.lyricWords(four, null), null);
  assert.equal(X.lyricWords([], "one"), null);
  assert.equal(X.lyricWords(four, "one", 2)[0], lyric("single", "one", 2));
});

test("the staff carries one word a note, under its first head, never a rest or a tied-on head", () => {
  // In 4/4: a note held over the bar line (two heads, tied), a rest, then two notes.
  const notes = [n(60, 0, 2), n(62, 3, 2), n(64, 6, 1), n(65, 7, 1)];
  const xml = X.build(notes, "C major", "4/4", null, X.lyricWords(notes, "Hal-le-lu-jah"));
  assert.equal((xml.match(/<lyric/g) || []).length, 4);
  assert.deepEqual(staffWords(xml), ["Hal", "le", "lu", "jah"]);
  const tiedOn = [...xml.matchAll(/<note\b[^>]*>([\s\S]*?)<\/note>/g)].map(([, inner]) => inner).filter((inner) => /<tie\s+type="stop"/.test(inner));
  assert.equal(tiedOn.length, 1);
  assert.doesNotMatch(tiedOn[0], /<lyric/);
});

test("a note the staff cannot show takes its word with it: no other word moves", () => {
  // Two notes on one onset: the staff shows one head there, the grid both, with both their syllables.
  const notes = [n(60, 0), n(64, 0), n(62, 1)];
  const xml = X.build(notes, "C major", "4/4", null, X.lyricWords(notes, "a b c"));
  assert.deepEqual(staffWords(xml), ["b", "c"]);
});
