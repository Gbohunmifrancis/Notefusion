import { test } from "node:test";
import assert from "node:assert/strict";
import { ARRANGER, artistFor, artistGuess, header, isSong, titleFor } from "./pdfCredit.ts";

const linked = { source: { title: "Ireti", artist: "Olamide" } };
const hummed = {};

test("a linked song is a song, by its link's artist", () => {
  assert.equal(isSong({ result: linked }), true);
  assert.equal(artistFor({ result: linked }), "Olamide");
});

test("a hummed tune is no song and has no artist", () => {
  assert.equal(isSong({ result: hummed }), false);
  assert.equal(isSong({ result: hummed, sheet: { fromLink: false, hasBacking: false, artist: null } }), false);
  assert.equal(artistFor({ result: hummed }), null);
  assert.deepEqual(header({ title: "Morning tune", artist: null, song: false }), { title: "Morning tune", left: null, right: null });
});

test("a saved sheet's artist comes first, then the link's, then the file's tags", () => {
  const both = { source: { title: "A", artist: "Link Artist" }, fileTags: { title: "A", artist: "Tag Artist" } };
  assert.equal(artistFor({ result: both, sheet: { artist: "  Sheet Artist " } }), "Sheet Artist");
  assert.equal(artistFor({ result: both, sheet: { artist: "" } }), "Link Artist");
  assert.equal(artistFor({ result: { fileTags: { artist: "Tag Artist" } } }), "Tag Artist");
});

test("Unknown Artist is no artist, in any case", () => {
  const r = { fileTags: { title: "Song", artist: "unknown ARTIST" } };
  assert.equal(artistFor({ result: r }), null);
  assert.equal(artistGuess({ title: "Song", result: r }), "");
  assert.equal(isSong({ result: r }), false);
});

test("a separated upload, a link sheet or a singing result is a song", () => {
  assert.equal(isSong({ result: {}, sheet: { hasBacking: true } }), true);
  assert.equal(isSong({ result: {}, sheet: { fromLink: true } }), true);
  assert.equal(isSong({ result: { singing: { score: 80 } } }), true);
  assert.equal(isSong({ result: {}, sheet: { artist: "Asa" } }), true);
});

test("the title drops a trailing ' — Artist' or ' - Artist' when the artist is printed", () => {
  assert.equal(titleFor({ title: "Ireti — Olamide", result: linked, artist: "Olamide" }), "Ireti");
  assert.equal(titleFor({ title: "Ireti - olamide", result: linked, artist: "Olamide" }), "Ireti");
  assert.equal(titleFor({ title: "Ireti — Olamide", result: linked, artist: null }), "Ireti — Olamide");
  assert.equal(titleFor({ title: "Ireti — Wizkid", result: linked, artist: "Olamide" }), "Ireti — Wizkid");
});

test("the title falls back to the song's, then Untitled", () => {
  assert.equal(titleFor({ title: "", result: linked, artist: "Olamide" }), "Ireti");
  assert.equal(titleFor({ title: null, result: { fileTags: { title: "Calm Down" } }, artist: null }), "Calm Down");
  assert.equal(titleFor({ title: " ", result: hummed }), "Untitled");
});

test("the guess is the file's tag, else what follows the em dash", () => {
  assert.equal(artistGuess({ title: "X — Y", result: { fileTags: { artist: "Rema" } } }), "Rema");
  assert.equal(artistGuess({ title: "Essence — Wizkid", result: {} }), "Wizkid");
  assert.equal(artistGuess({ title: "Recording · Sun 17:10", result: {} }), "");
});

test("the header: arranged by on every song, by only with an artist", () => {
  assert.deepEqual(header({ title: "Ireti", artist: "Olamide", song: true }), {
    title: "Ireti",
    left: ["Arranged by", ARRANGER],
    right: ["By", "Olamide"],
  });
  assert.deepEqual(header({ title: "Ireti", artist: "", song: true }), {
    title: "Ireti",
    left: ["Arranged by", "NoteFusion Editions"],
    right: null,
  });
});
