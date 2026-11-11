// Notes' hymn catalogue (src/.../Assistant/Catalogue/hymn-catalogue.json): the published pages and pieces, sorted, stable.
import { test } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import { loadAll } from "../lib/content.mjs";
import { prepareHymn } from "../lib/render-hymns.mjs";
import { loadPieces } from "../lib/hymn-index.mjs";
import { catalogueEntries, cutAbout, ASSISTANT_CATALOGUE_PATH } from "../lib/assistant-catalogue.mjs";

const { hymns, allHymns } = loadAll();
hymns.forEach(prepareHymn);
const pieces = loadPieces();
const entries = catalogueEntries(hymns, pieces);

test("every published hymn and piece is in the catalogue, sorted by slug", () => {
  assert.equal(entries.length, hymns.length + pieces.length);
  const slugs = entries.map((e) => e.slug);
  assert.deepEqual(slugs, [...slugs].sort());
  assert.equal(new Set(slugs).size, slugs.length);
  for (const h of allHymns.filter((x) => x.draft)) assert.ok(!slugs.includes(h.slug), `${h.slug} is a draft`);
  const grace = entries.find((e) => e.slug === "amazing-grace");
  assert.equal(grace.kind, "hymn");
  assert.equal(grace.firstLine, "Amazing grace! how sweet the sound");
  assert.equal(grace.url, "https://notefusion.studio/hymns/amazing-grace");
  assert.equal(grace.published, "1779");
  assert.ok(entries.some((e) => e.kind === "words") && entries.some((e) => e.kind === "piece"));
  assert.ok(entries.find((e) => e.slug === "silent-night").occasions.includes("Christmas"));
});

test("the committed file is what the build writes", () => {
  const file = fs.readFileSync(ASSISTANT_CATALOGUE_PATH, "utf8");
  assert.deepEqual(JSON.parse(file), JSON.parse(JSON.stringify(entries)));
});

test("about is cut at a sentence end within 1200 characters", () => {
  const sentence = "This is a sentence of some length that goes on a while. ";
  const long = sentence.repeat(40);
  const cut = cutAbout(long);
  assert.ok(cut.length <= 1200 && cut.endsWith("."));
  assert.equal(cutAbout("Short one."), "Short one.");
  const noEnd = cutAbout("word ".repeat(400));
  assert.ok(noEnd.length <= 1201 && noEnd.endsWith("…"));
  assert.equal(cutAbout("headed “_Advent_” and **bold** [a link](http://x)"), "headed “Advent” and bold a link");
  for (const e of entries) assert.ok(e.about.length <= 1201, e.slug);
});

test("no text field says undefined or null; every piece has an about, no page of ours, and its source link apart", () => {
  for (const e of entries) {
    for (const k of ["title", "firstLine", "tune", "metre", "credits", "about", "url", "sourceUrl"]) {
      assert.ok(typeof e[k] === "string" && !/\b(undefined|null)\b/.test(e[k]), `${e.slug}.${k}`);
    }
  }
  const ps = entries.filter((e) => e.kind === "piece");
  assert.equal(ps.length, pieces.length);
  for (const e of ps) { assert.ok(e.about.length > 20, e.slug); assert.equal(e.url, ""); }
  assert.ok(ps.some((e) => e.sourceUrl.startsWith("https://")));
  assert.match(ps.find((e) => e.slug === "piece-after-the-ball").about, /^After the Ball is a popular piece by Charles K\. Harris \(1867–1930\) from United States\./);
});
