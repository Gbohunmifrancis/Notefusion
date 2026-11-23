// node --test web-site/tests/*.test.mjs
// pdf-credit.js decides a song PDF's header: the title, "Arranged by / NoteFusion Editions" and "By / <artist>".
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/pdf-credit.js", import.meta.url), "utf8"), { window });
const P = window.NfPdfCredit;
// The vm realm has its own Array, so results are copied back into this one to compare.
const plain = (v) => JSON.parse(JSON.stringify(v));

const hummed = { key: "C major", notes: [] };
const linked = { source: { provider: "youtube", title: "Ojuelegba", artist: "Wizkid" } };

test("a linked song, a tagged upload, a separated song and a song sheet are songs", () => {
  assert.equal(P.isSong({ result: linked }), true);
  assert.equal(P.isSong({ result: { fileTags: { title: "Ye", artist: "Burna Boy" } } }), true);
  assert.equal(P.isSong({ result: { singing: { score: 80 } } }), true);
  assert.equal(P.isSong({ result: hummed, sheet: { fromLink: true } }), true);
  assert.equal(P.isSong({ result: hummed, sheet: { hasBacking: true } }), true);
  assert.equal(P.isSong({ result: hummed, sheet: { artist: "Olamide" } }), true);
});

test("a hummed tune is no song", () => {
  assert.equal(P.isSong({ result: hummed }), false);
  assert.equal(P.isSong({ result: hummed, sheet: { fromLink: false, hasBacking: false, artist: null } }), false);
  assert.equal(P.isSong({ result: { fileTags: { title: "Recording 12", artist: "Unknown Artist" } } }), false);
});

test("the artist: the sheet's own first, then the link's, then the file's tags", () => {
  assert.equal(P.artistFor({ result: linked, sheet: { artist: "  Wizkid ft. Tems " } }), "Wizkid ft. Tems");
  assert.equal(P.artistFor({ result: linked, sheet: { artist: "" } }), "Wizkid");
  assert.equal(P.artistFor({ result: { fileTags: { artist: "Asake" } } }), "Asake");
  assert.equal(P.artistFor({ result: hummed }), null);
});

test("a blank or Unknown Artist is no artist", () => {
  assert.equal(P.artistFor({ result: { fileTags: { artist: "   " } } }), null);
  assert.equal(P.artistFor({ result: { fileTags: { artist: "unknown ARTIST" } } }), null);
  assert.equal(P.artistFor({ result: { source: { artist: "Unknown Artist" } }, sheet: { artist: "Unknown Artist" } }), null);
});

test("the title drops the server's trailing \" — Artist\" once the artist is known", () => {
  assert.equal(P.titleFor({ title: "Ojuelegba — Wizkid", artist: "Wizkid" }), "Ojuelegba");
  assert.equal(P.titleFor({ title: "Ojuelegba - wizkid", artist: "Wizkid" }), "Ojuelegba");
  assert.equal(P.titleFor({ title: "Ojuelegba — Wizkid", artist: null }), "Ojuelegba — Wizkid");
  // Only a trailing credit, and the artist's name taken literally.
  assert.equal(P.titleFor({ title: "Wizkid — Live", artist: "Wizkid" }), "Wizkid — Live");
  assert.equal(P.titleFor({ title: "Song — A.B", artist: "A.B" }), "Song");
  assert.equal(P.titleFor({ title: "Song — AxB", artist: "A.B" }), "Song — AxB");
});

test("the saved title wins; else the link's or the file's; else Untitled", () => {
  assert.equal(P.titleFor({ title: "My arrangement", result: linked, artist: "Wizkid" }), "My arrangement");
  assert.equal(P.titleFor({ title: "", result: linked, artist: "Wizkid" }), "Ojuelegba");
  assert.equal(P.titleFor({ result: { fileTags: { title: "Ye", artist: "Burna Boy" } }, artist: "Burna Boy" }), "Ye");
  assert.equal(P.titleFor({ result: hummed }), "Untitled");
  assert.equal(P.titleFor({}), "Untitled");
});

test("the question is pre-filled from the file's tags, else the title's credit, else nothing", () => {
  assert.equal(P.artistGuess({ title: "Ye — Someone", result: { fileTags: { artist: "Burna Boy" } } }), "Burna Boy");
  assert.equal(P.artistGuess({ title: "Ye — Burna Boy", result: { fileTags: { artist: "Unknown Artist" } } }), "Burna Boy");
  assert.equal(P.artistGuess({ title: "Recording · Sun 17:10", result: hummed }), "");
  assert.equal(P.artistGuess({}), "");
});

test("a song's header: Arranged by on the left, By on the right with an artist", () => {
  assert.deepEqual(plain(P.header({ title: "Ojuelegba", artist: "Wizkid", song: true })),
    { title: "Ojuelegba", left: ["Arranged by", "NoteFusion Editions"], right: ["By", "Wizkid"] });
  assert.deepEqual(plain(P.header({ title: "Ojuelegba", artist: null, song: true })),
    { title: "Ojuelegba", left: ["Arranged by", "NoteFusion Editions"], right: null });
});

test("a hummed tune's header has no credit blocks", () => {
  assert.deepEqual(plain(P.header({ title: "Recording · Sun 17:10", artist: null, song: false })),
    { title: "Recording · Sun 17:10", left: null, right: null });
});
