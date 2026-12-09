// Write a song and Practice grooves: the two With Pro tool pages, their samples, the home strip and the footer link.
import { test } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { chorusSample, chorusFigure, grooveFigure, writeStrip, TOOL_ENTRIES, GROOVE_SAMPLE, writeASongTool, practiceGroovesTool, musicToolPage } from "../lib/render-tools.mjs";
import { musicGuideSection, musicFacts } from "../lib/guides.mjs";
import { MUSIC_OPEN } from "../lib/site.mjs";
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

test("both pages are Pro's, built as MUSIC_OPEN says, made with AI, with their questions", () => {
  for (const slug of ["write-a-song", "practice-grooves"]) {
    assert.ok(TOOL_ENTRIES.some((t) => t.path === `/tools/${slug}` && t.pro), slug);
    const html = fs.readFileSync(path.join(SITE, "tools", slug, "index.html"), "utf8");
    assert.equal(html, musicToolPage(slug, MUSIC_OPEN), `${slug} is built from the constant`);
    assert.match(html, /With Pro/);
    assert.match(html, /one (song|groove),? (once,? )?to try|one free (song|groove)/i);
    assert.match(html, /made with AI/i);
    assert.match(html, /"@type": ?"FAQPage"/);
  }
  const write = fs.readFileSync(path.join(SITE, "tools/write-a-song/index.html"), "utf8");
  assert.match(write, /href="\/app\?view=write&utm_source=tool-write-a-song"/);
});

/** Every line a tool's entry prints about what you can do (the page's own words, its FAQ and so its JSON-LD). */
const said = (t) => [t.description, t.dek, t.summary, t.open, t.openNote, t.body(), ...t.faq.map((f) => f.a)].join("\n");

test("while MUSIC_OPEN is false every static line says coming soon to Pro, never a date or an internal note", () => {
  for (const t of [writeASongTool(false), practiceGroovesTool(false)]) {
    for (const line of [t.description, t.dek, t.summary, t.openNote]) assert.match(line, /coming soon to/i, `${t.slug}: ${line}`);
    assert.match(t.body(), /Coming soon to Pro/);
    const free = t.faq.find((f) => f.q === "Is it free?");
    assert.match(free.a, /^It is not open yet\./);
    assert.doesNotMatch(said(t), /switched on|until it is|20\d\d|January|February|March|April|June|July|August|September|October|November|December/, t.slug);
    const ld = musicToolPage(t.slug, false);
    assert.match(ld, /"text": ?"It is not open yet\./, `${t.slug}: the FAQPage markup says so too`);
  }
  assert.match(writeASongTool(false).faq[0].a, /^Soon: Write a song is coming soon to Pro and is not open yet\./);
  assert.match(writeStrip(false), /Coming soon to Pro/);
  assert.match(writeStrip(false), /See how it works/);
  assert.match(musicGuideSection(false), /Coming soon to Pro, NoteFusion will also/);
  assert.match(musicGuideSection(false), /not open yet/);
  for (const line of musicFacts(false).split("\n")) assert.match(line, /coming soon to Pro, not open yet/);
});

test("once MUSIC_OPEN is true each line says it as it is", () => {
  for (const t of [writeASongTool(true), practiceGroovesTool(true)]) {
    assert.doesNotMatch(said(t), /soon|not open yet|once it opens|when it opens/i, t.slug);
    assert.match(t.dek, /Part of Pro, with one free (song|groove) to try\./);
  }
  assert.match(writeASongTool(true).faq[0].a, /^Yes\./);
  assert.equal(writeASongTool(true).open, "Write a song in the app");
  assert.doesNotMatch(writeStrip(true) + musicGuideSection(true) + musicFacts(true), /soon|not open yet/i);
  assert.match(writeStrip(true), /With Pro · one free song to try/);
});

test("the web app's own lines start as coming soon and name both words for GET /api/music to pick", () => {
  const app = fs.readFileSync(path.join(SITE, "app/index.html"), "utf8");
  const perks = [...app.matchAll(/<span data-music-perk data-open="([^"]+)" data-soon="([^"]+)">([^<]+)<\/span>/g)];
  assert.equal(perks.length, 3);
  for (const [, open, soon, shown] of perks) {
    assert.equal(shown, soon);
    assert.match(soon, /\(coming soon\)$/);
    assert.doesNotMatch(open, /soon/);
  }
  assert.match(fs.readFileSync(path.join(SITE, "assets/pricing.js"), "utf8"), /soon: "Write songs and practice grooves \(coming soon\)"/);
});

test("the home page carries the strip exactly, and every footer links the page", () => {
  const home = fs.readFileSync(path.join(SITE, "index.html"), "utf8");
  assert.ok(home.includes(writeStrip()), "the strip as render-tools.mjs writes it");
  assert.match(home, /<a href="\/tools\/write-a-song">Write a song<\/a>/);
  for (const page of ["privacy/index.html", "terms/index.html", "hymns/index.html", "tools/index.html"]) {
    assert.match(fs.readFileSync(path.join(SITE, page), "utf8"), /href="\/tools\/write-a-song"/, page);
  }
});
