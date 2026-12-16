// The guides (/guides): answer-first pages, and llms-full.txt made from them.
import { test } from "node:test";
import assert from "node:assert/strict";
import { loadAll } from "../lib/content.mjs";
import { prepareHymn } from "../lib/render-hymns.mjs";
import { renderGuidePages, guideSitemapEntries, llmsFull, htmlToText, GUIDE_LINKS } from "../lib/guides.mjs";
import { COMPARISONS, TOOL_ENTRIES } from "../lib/render-tools.mjs";
import { TITLE_MAX } from "../lib/layout.mjs";

const { hymns, tunes } = loadAll();
hymns.forEach(prepareHymn);
const hymnsBySlug = new Map(hymns.map((h) => [h.slug, h]));
const pages = new Map(renderGuidePages({ hymnsBySlug }));
const ld = (html) => [...html.matchAll(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/g)].map((m) => JSON.parse(m[1]));
const unescape = (s) => s.replace(/&amp;/g, "&").replace(/&quot;/g, "\"").replace(/&#39;/g, "'");

test("every guide opens with a short answer an assistant can quote, and is marked up as an article with its questions", () => {
  assert.equal(pages.size, GUIDE_LINKS.length + 1);
  for (const [path] of GUIDE_LINKS) {
    const html = pages.get(path);
    const title = unescape(/<title>([^<]*)<\/title>/.exec(html)[1]);
    assert.ok(title.length <= TITLE_MAX, `${path}: "${title}" is ${title.length} characters`);
    assert.ok(/<meta name="description" content="([^"]*)">/.exec(html)[1].length <= 160, path);
    const answer = /<section class="answer"[^>]*>[\s\S]*?<p>([\s\S]*?)<\/p>/.exec(html)[1];
    const words = answer.split(/\s+/).length;
    assert.ok(words >= 40 && words <= 90, `${path}: the short answer is ${words} words`);
    const types = ld(html).map((x) => x["@type"]);
    for (const t of ["Article", "BreadcrumbList", "FAQPage"]) assert.ok(types.includes(t), `${path}: no ${t}`);
    const article = ld(html).find((x) => x["@type"] === "Article");
    assert.equal(article.publisher["@id"], "https://notefusion.studio/#organization");
  }
  assert.ok(ld(pages.get("/guides/how-to-convert-a-song-to-tonic-solfa")).some((x) => x["@type"] === "HowTo"));
});

test("the apps guide names every app it compares, as its own listing has it, and no other", () => {
  const html = pages.get("/guides/tonic-solfa-apps");
  for (const c of COMPARISONS) {
    assert.ok(html.includes(`<th scope="row">${c.other}</th>`), `${c.other} is in the table`);
    assert.ok(html.includes(`href="/compare/${c.slug}"`), `${c.other}'s comparison is linked`);
  }
  const answer = /<section class="answer"[^>]*>[\s\S]*?<p>([\s\S]*?)<\/p>/.exec(html)[1];
  const named = [...answer.matchAll(/apps compared below, ([^,]+(?:, [^,]+)*?), are made/g)][0][1].split(/, | and /);
  assert.deepEqual([...named].sort(), COMPARISONS.map((c) => c.other).sort());
  // Each app's facts with the day they were read: October 2026 for the first three, Songscription's in December.
  assert.match(html, /ScoreCloud: scorecloud\.com, as of October 2026;/);
  assert.match(html, /as of 16 December 2026\), and may have changed since/);
});

test("the guides are in the sitemap", () => {
  const locs = guideSitemapEntries().map((e) => e.loc.replace("https://notefusion.studio", ""));
  assert.deepEqual(locs, ["/guides", ...GUIDE_LINKS.map(([p]) => p)]);
});

test("llms-full.txt holds the facts and every guide's answer and questions, in plain text", () => {
  const txt = llmsFull({ hymnCount: hymns.length, tuneCount: Object.keys(tunes).length, tools: TOOL_ENTRIES });
  assert.match(txt, /- Backing track maker \(Pro\): /);
  assert.doesNotMatch(txt, /<[a-z][^>]*>/i);
  assert.match(txt, /^# NoteFusion/);
  for (const [path, name] of GUIDE_LINKS) assert.ok(txt.includes(`https://notefusion.studio${path}`), name);
  assert.match(txt, /Short answer: Tonic Solfa is a way of writing music/);
  assert.match(txt, /Q: Is Tonic Solfa the same as solfège\?/);
  assert.match(txt, new RegExp(`${Math.floor(hymns.length / 100) * 100}`.replace(/\B(?=(\d{3})+$)/g, ",")));
});

test("HTML as plain text: links keep their address, table cells their order", () => {
  assert.equal(htmlToText('<p>See <a href="/hymns">the hymns</a> &amp; more.</p>'), "See the hymns (https://notefusion.studio/hymns) & more.");
  assert.equal(htmlToText("<table><tr><th>A</th><td>B</td><td>C</td></tr></table>"), "A | B | C");
});
