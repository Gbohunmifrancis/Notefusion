// Write a song and Practice grooves: the two With Pro tool pages, their samples, the home strip and the footer link.
import { test } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { chorusSample, chorusFigure, grooveFigure, writeStrip, TOOL_ENTRIES, GROOVE_SAMPLE } from "../lib/render-tools.mjs";
import { engineGrid } from "../lib/solfa.mjs";

const SITE = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../../../web-site");
const size = (p) => fs.statSync(path.join(SITE, p.replace(/^\//, ""))).size;

test("the samples are within their sizes", () => {
  const s = chorusSample();
  assert.ok(size(s.recording) <= 400_000, "the chorus recording at most 400 kB");
  assert.ok(size(GROOVE_SAMPLE.src) <= 300_000, "the groove at most 300 kB");
  assert.ok(size(s.staff) > 0, "the staff engraving");
});

test("the chorus's solfa is the engine's own: the JS mirror labels every note as the worker did", () => {
  const s = chorusSample();
  const g = engineGrid({ notes: s.notes.map(({ pitchMidi, startBeat, durBeats }) => ({ pitchMidi, startBeat, durBeats })), time: s.time, pickup: 0 }, { key: s.key });
  assert.deepEqual(g.labelled.map((n) => n.solfa + n.octaveMark), s.notes.map((n) => n.solfa));
  assert.equal(g.header, "Doh is G");
  const fig = chorusFigure(s);
  assert.match(fig, /<audio controls preload="none" controlslist="nodownload" src="\/assets\/samples\/write-a-song-chorus\.mp3"/);
  assert.match(fig, /<img src="\/assets\/samples\/write-a-song-chorus-staff\.svg" width="613" height="254"/);
  assert.match(fig, /<span>G major<\/span><span>4\/4<\/span><span>96 BPM<\/span>/);
  assert.doesNotMatch(fig, /undefined|NaN/);
});

test("the groove sample loops", () => {
  assert.match(grooveFigure(), /<audio controls loop preload="none" controlslist="nodownload" src="\/assets\/samples\/practice-groove-highlife\.mp3"/);
});

test("both pages are Pro's, built, and say one free to try", () => {
  for (const slug of ["write-a-song", "practice-grooves"]) {
    assert.ok(TOOL_ENTRIES.some((t) => t.path === `/tools/${slug}` && t.pro), slug);
    const html = fs.readFileSync(path.join(SITE, "tools", slug, "index.html"), "utf8");
    assert.match(html, /With Pro/);
    assert.match(html, /one free/i);
    assert.match(html, /made with AI/i);
    assert.match(html, /"@type": ?"FAQPage"/);
  }
  const write = fs.readFileSync(path.join(SITE, "tools/write-a-song/index.html"), "utf8");
  assert.match(write, /href="\/app\?view=write&utm_source=tool-write-a-song"/);
});

test("the home page carries the strip exactly, and every footer links the page", () => {
  const home = fs.readFileSync(path.join(SITE, "index.html"), "utf8");
  assert.ok(home.includes(writeStrip()), "the strip as render-tools.mjs writes it");
  assert.match(home, /<a href="\/tools\/write-a-song">Write a song<\/a>/);
  for (const page of ["privacy/index.html", "terms/index.html", "hymns/index.html", "tools/index.html"]) {
    assert.match(fs.readFileSync(path.join(SITE, page), "utf8"), /href="\/tools\/write-a-song"/, page);
  }
});
