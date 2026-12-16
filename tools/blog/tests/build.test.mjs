// Builds the real content, with the posts as the API serves them (tests/fixtures/published.json, the two
// launch posts in the shape of GET /api/blog/published), into a throwaway copy of web-site/ and checks what
// search engines and feed readers will see — the deploy's build, without the network.
import { test, before, after } from "node:test";
import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { SITE_DIR, INDEXNOW_KEY, WHATSAPP_CHAT_URL } from "../lib/site.mjs";
import { whatsAppStrip } from "../lib/render-whatsapp.mjs";
import { writeSite } from "../build.mjs";
import { checkSite, checkPdfs, staleFiles, xmlError, resolveSitePath } from "../check.mjs";
import { handWrittenEntries } from "../lib/sitemap-feed.mjs";
import { melodyToMusicXml } from "../lib/musicxml.mjs";
import { parseMelody } from "../lib/solfa.mjs";
import { withInlineCta } from "../lib/render-blog.mjs";
import { yuleStrip, YULE_CAROLS } from "../lib/layout.mjs";

const API = JSON.parse(fs.readFileSync(new URL("./fixtures/published.json", import.meta.url), "utf8"));

let dir, offline;
const read = (rel) => fs.readFileSync(path.join(dir, rel), "utf8");
before(async () => {
  dir = fs.mkdtempSync(path.join(os.tmpdir(), "nf-build-"));
  fs.cpSync(SITE_DIR, dir, { recursive: true });
  await writeSite({ siteDir: dir, api: API });
  offline = fs.mkdtempSync(path.join(os.tmpdir(), "nf-build-offline-"));
  fs.cpSync(SITE_DIR, offline, { recursive: true });
  await writeSite({ siteDir: offline });
});
after(() => {
  fs.rmSync(dir, { recursive: true, force: true });
  fs.rmSync(offline, { recursive: true, force: true });
});

test("the committed site is what the build writes from content/ alone (the CI staleness check)", () => {
  assert.deepEqual(staleFiles(offline, SITE_DIR), []);
  assert.ok(!fs.existsSync(path.join(SITE_DIR, "blog", "catalogue.json")), "the catalogue is written at deploy time only");
});

test("the build from content/ alone passes the checks too (no link to a post that only the API has)", () => {
  assert.deepEqual(checkSite(offline), []);
});

test("the built site passes the link, SEO and JSON-LD checks", () => {
  assert.deepEqual(checkSite(dir), []);
});

test("the sitemap keeps the hand-written pages and adds every post and hymn with lastmod", () => {
  const xml = read("sitemap.xml");
  assert.equal(xmlError(xml), null);
  for (const loc of ["https://notefusion.studio/", "https://notefusion.studio/privacy", "https://notefusion.studio/terms"]) assert.ok(xml.includes(`<loc>${loc}</loc>`), loc);
  assert.match(xml, /<loc>https:\/\/notefusion\.studio\/blog\/how-to-read-tonic-solfa<\/loc>\n\s*<lastmod>\d{4}-\d{2}-\d{2}<\/lastmod>/);
  assert.match(xml, /<loc>https:\/\/notefusion\.studio\/hymns\/amazing-grace<\/loc>\n\s*<lastmod>/);
  assert.ok(!xml.includes("/blog/tag/"), "tag pages are noindex, so not in the sitemap");
  // Rebuilding from its own output does not duplicate or lose entries.
  assert.equal(handWrittenEntries(xml).length, 3);
});

test("the feed is RSS 2.0 with one item per post, absolute links inside", () => {
  const xml = read("blog/feed.xml");
  assert.equal(xmlError(xml), null);
  assert.match(xml, /<rss version="2.0"/);
  const items = [...xml.matchAll(/<item>/g)].length;
  assert.equal(items, fs.readdirSync(path.join(dir, "blog")).filter((d) => !["tag", "author", "page", "feed.xml", "index.html", "catalogue.json"].includes(d)).length);
  assert.match(xml, /<pubDate>\w{3}, \d{2} \w{3} \d{4} 12:00:00 \+0000<\/pubDate>/);
  assert.ok(!/href="\/[^/]/.test(xml), "links in content:encoded are absolute");
});

test("a post: one h1, canonical, Open Graph, BlogPosting + BreadcrumbList + FAQPage, the tracker", () => {
  const html = read("blog/how-to-read-tonic-solfa/index.html");
  assert.equal((html.match(/<h1[\s>]/g) || []).length, 1);
  assert.match(html, /<link rel="canonical" href="https:\/\/notefusion\.studio\/blog\/how-to-read-tonic-solfa">/);
  assert.match(html, /<meta property="og:type" content="article">/);
  const types = [...html.matchAll(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/g)].map((m) => JSON.parse(m[1])["@type"]);
  assert.deepEqual(types, ["BlogPosting", "BreadcrumbList", "FAQPage"]);
  assert.match(html, /<time datetime="2026-10-15">/);
  assert.match(html, /class="toc"/);
  assert.match(html, /\/assets\/track\.js/);
  assert.match(html, /href="\/app\?utm_source=blog"/);
});

test("a post carries the way into the app once, right before its second section (board m-ux-medium W4c)", () => {
  const html = read("blog/how-to-read-tonic-solfa/index.html");
  const body = html.slice(html.indexOf('<div class="post-body">'), html.indexOf('<section class="faq"'));
  const cta = '<p class="inline-cta"><a href="/app?utm_source=blog-inline" data-track="Blog: inline cta">Got a recording? Get it in solfa&nbsp;→</a></p>\n';
  assert.equal(body.split(cta).length, 2, "once");
  const h2s = [...body.matchAll(/<h2 /g)].map((m) => m.index);
  assert.ok(h2s.length >= 2);
  assert.equal(body.indexOf(cta) + cta.length, h2s[1]);
  // The end-of-post box stays; the feed's copy of the body is the post's own words.
  assert.match(html, /href="\/app\?utm_source=blog"/);
  assert.ok(!read("blog/feed.xml").includes("blog-inline"));
});

test("a post with fewer than two sections has the line at the end of its body, before the FAQ", () => {
  const cta = withInlineCta("");
  assert.equal(withInlineCta("<p>One.</p>\n"), "<p>One.</p>\n" + cta);
  assert.equal(withInlineCta('<p>One.</p>\n<h2 id="a">A</h2>\n<p>Two.</p>\n'), '<p>One.</p>\n<h2 id="a">A</h2>\n<p>Two.</p>\n' + cta);
  assert.equal(withInlineCta('<h2 id="a">A</h2>\n<p>x</p>\n<h2 id="b">B</h2>\n'), '<h2 id="a">A</h2>\n<p>x</p>\n' + cta + '<h2 id="b">B</h2>\n');
});

test("a post's header: kicker, title, dek, then the byline with the read-count slot, before the body", () => {
  const html = read("blog/how-to-read-tonic-solfa/index.html");
  const header = html.slice(html.indexOf('<header class="post-header">'), html.indexOf("</header>", html.indexOf('<header class="post-header">')));
  assert.match(header, /<p class="kicker"><a href="\/blog\/tag\/tonic-solfa">Tonic Solfa<\/a><\/p>/);
  assert.match(header, /<p class="post-lede">Everything a new singer needs/);
  assert.match(header, /By <a href="\/blog\/author\/francis" rel="author">Francis<\/a>/);
  assert.match(header, /<span class="avatar avatar-initials avatar-48" aria-hidden="true">F<\/span>/);
  assert.match(header, /<span class="meta-reads" data-reads-path="\/blog\/how-to-read-tonic-solfa" aria-hidden="true"><\/span>/);
  assert.ok(html.indexOf('class="post-header"') < html.indexOf('class="post-body"'));
  // Shares as plain links, WhatsApp first; no third-party script.
  const share = html.slice(html.indexOf('class="share"'), html.indexOf("</section>", html.indexOf('class="share"')));
  assert.deepEqual([...share.matchAll(/data-track="Share: ([^"]+)"/g)].map((m) => m[1]), ["WhatsApp", "X", "Facebook", "copy link"]);
  assert.match(share, /href="https:\/\/wa\.me\/\?text=How%20to%20Read%20Tonic%20Solfa/);
  const external = [...html.matchAll(/<script[^>]+src="(https?:[^"]+)"/g)].map((m) => new URL(m[1]).hostname);
  assert.deepEqual(external, []);
  // Adsterra, not AdSense: the page says it carries the full set, and site-ads.js fills it after the cookie Accept.
  assert.match(html, /<body [^>]*data-ads="full"/);
  assert.match(html, /<script src="\/assets\/site-ads\.js\?v=\d+" defer><\/script>/);
  // Theme before paint, read counts and the tracker after; no inline script that runs.
  assert.match(html, /<meta name="viewport"[^>]*>\n<script src="\/assets\/theme-boot\.js\?v=\d+" data-default="system"><\/script>/);
  assert.match(html, /<script src="\/assets\/blog\.js\?v=\d+" defer><\/script>/);
  // The reading analytics run on track.js, so they load right after it.
  assert.match(html, /<script src="\/assets\/track\.js\?v=\d+" defer><\/script>\n<script src="\/assets\/blog-track\.js\?v=\d+" defer><\/script>/);
  assert.equal([...html.matchAll(/<script(?![^>]*\bsrc=)(?![^>]*type="application\/(?:ld\+)?json")[^>]*>/g)].length, 0);
  const posting = [...html.matchAll(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/g)].map((m) => JSON.parse(m[1])).find((d) => d["@type"] === "BlogPosting");
  assert.deepEqual(posting.author, { "@type": "Person", name: "Francis", jobTitle: "founder of NoteFusion", url: "https://notefusion.studio/blog/author/francis" });
});

test("the blog's front page: the newest post set large, the rest beside it, topics, the hymnal", () => {
  const html = read("blog/index.html");
  assert.match(html, /<article class="feature" aria-labelledby="feature-title">[\s\S]*?href="\/blog\/how-to-read-tonic-solfa"/);
  assert.match(html, /<section class="front-side"[\s\S]*?href="\/blog\/how-to-find-the-doh-of-a-song"/);
  assert.match(html, /<nav class="topics" aria-label="Topics"><a href="\/blog" aria-current="page">All<\/a>/);
  assert.match(html, /data-reads-path="\/blog\/how-to-find-the-doh-of-a-song" data-reads-format="compact"/);
  assert.match(html, /<section class="hymnal"[\s\S]*?href="\/hymns\/[a-z0-9-]+"[\s\S]*?All \d+ hymns/);
  // The site's call to action, once, after the stories and before the hymnal (board n-ux-low V3d).
  assert.equal([...html.matchAll(/<aside class="cta-box"/g)].length, 1);
  assert.match(html, /<div class="front-top[\s\S]*?<aside class="cta-box" aria-labelledby="cta-blog-index">[\s\S]*?href="\/app\?utm_source=blog-index"[\s\S]*?<\/aside>\s*<section class="hymnal"/);
});

test("a hymn page: the engine's solfa as text, MusicComposition JSON-LD, the score as data", () => {
  const html = read("hymns/amazing-grace/index.html");
  assert.match(html, /<title>Amazing Grace — Tonic Solfa &amp; Sheet Music \(Doh is G\)<\/title>/);
  // The plain-text solfa is one unit per bar (so a phone wraps it at bar lines), its words under it;
  // read in order the bars are the line's text exactly.
  const firstLine = /<div class="solfa-line">([\s\S]*?)<\/div>/.exec(html)[1];
  // Octave marks sit in a span (drawn small and low, apart from any quarter-beat mark); the text is the engine's.
  assert.equal([...firstLine.matchAll(/<code>(.*?)<\/code>/g)].map((m) => m[1].replace(/<[^>]*>/g, "")).join(""), "| s, - | d - - - m d | m - - - r - | d - - - l, - | s, - - - s, - |");
  assert.match(firstLine, /^<span class="solfa-bar"><code>\| s<span class="om om-low">,<\/span> - <\/code><span class="solfa-words">A-<\/span><\/span><span class="solfa-bar"><code>\| d - - - m d <\/code><span class="solfa-words">mazing<\/span>/);
  const ld = [...html.matchAll(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/g)].map((m) => JSON.parse(m[1]));
  const comp = ld.find((d) => d["@type"] === "MusicComposition");
  assert.equal(comp.musicalKey, "G major");
  assert.equal(comp.lyricist[0].name, "John Newton");
  const data = JSON.parse(/<script type="application\/json" id="hymn-data">([\s\S]*?)<\/script>/.exec(html)[1]);
  assert.equal(xmlError(data.musicXml), null);
  assert.equal(data.notes.length, 32);
});

test("a carol in the pack: its title and heading name the PDF and SATB parts, the Learn my part bar sits under the solfa, the FAQ answers the doh and time, the PDF and parts, and practising a part, as its FAQ markup says", () => {
  const html = read("hymns/joy-to-the-world/index.html");
  assert.match(html, /<title>Joy to the World Tonic Solfa, PDF &amp; SATB Parts<\/title>/);
  assert.match(html, /<h1>Joy to the World: Tonic Solfa, PDF &amp; SATB Parts<\/h1>/);
  // The bar comes after the solfa card, never above the solfa.
  assert.ok(html.indexOf('id="hymn-grid"') < html.indexOf('class="parts-bar"'));
  assert.match(html, /<a class="parts-bar-go" href="\/app\?view=carols&amp;utm_source=hymn-parts&amp;utm_medium=seasonal-cta" data-track="Learn my part bar \(carol\)">Learn My Part<\/a>/);
  assert.match(html, /<a class="parts-bar-more" href="\/tools\/tonic-solfa-converter"/);
  const ld = [...html.matchAll(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/g)].map((m) => JSON.parse(m[1]));
  const faq = ld.find((d) => d["@type"] === "FAQPage").mainEntity.map((q) => q.name);
  const shown = [...html.matchAll(/<section class="faq"[\s\S]*?<\/section>/g)][0][0].match(/<h3>(.*?)<\/h3>/g).map((h) => h.slice(4, -5).replace(/&amp;/g, "&"));
  assert.deepEqual(shown, faq);
  assert.ok(faq.includes("What is the doh and time signature of Joy to the World?"));
  assert.ok(faq.includes("How do I get the Joy to the World Tonic Solfa PDF and SATB parts?"));
  assert.ok(faq.includes("How can each singer practise their own part of Joy to the World?"));
  assert.equal(ld.find((d) => d["@type"] === "MusicComposition").isPartOf.url, "https://notefusion.studio/hymns");
  // The facts: the opening line of solfa is the solfa's own first line, and the season links its page.
  const first = /<div class="solfa-line">([\s\S]*?)<\/div>/.exec(html)[1];
  const firstText = [...first.matchAll(/<code>(.*?)<\/code>/g)].map((m) => m[1].replace(/<[^>]*>/g, "")).join("").replace(/\s+/g, " ").trim();
  assert.ok(html.includes(`<dt>Opening line</dt><dd><code>${firstText}</code></dd>`));
  assert.match(html, /<dt>Season<\/dt><dd><a href="\/hymns\/occasions\/christmas">Christmas<\/a><\/dd>/);
});

test("a hymn outside the pack has no Learn my part bar; a hymn's own choir note and tips are shown", () => {
  const glory = read("hymns/to-god-be-the-glory/index.html");
  assert.doesNotMatch(glory, /class="parts-bar"/);
  assert.match(glory, /<aside class="card choir-note" aria-labelledby="choir-note-title">/);
  assert.match(glory, /<a href="\/hymns\/occasions\/harvest">Harvest hymns in Tonic Solfa<\/a>/);
  const hark = read("hymns/hark-the-herald-angels-sing/index.html");
  assert.match(hark, /<p class="post-lede">The Hark! The Herald Angels Sing tonic solfa/);
  assert.match(hark, /<li><strong>Balance the last verse\.<\/strong>/);
});

test("the Christmas carols link strip: hidden until the season shows it, on /hymns and two tool pages, the same on the hand-written home page", () => {
  for (const rel of ["hymns/index.html", "tools/tonic-solfa-converter/index.html", "tools/youtube-to-sheet-music/index.html"]) {
    const html = read(rel);
    assert.match(html, /<nav class="yule-strip" aria-label="Christmas carols in Tonic Solfa" data-season-show="christmas" hidden>/, rel);
    for (const [slug] of YULE_CAROLS) assert.ok(fs.existsSync(path.join(dir, "hymns", slug, "index.html")), slug);
  }
  assert.doesNotMatch(read("tools/hum-to-sheet-music/index.html"), /yule-strip/);
  const home = fs.readFileSync(path.join(SITE_DIR, "index.html"), "utf8");
  assert.ok(home.includes(yuleStrip("home")));
  // Under the hero: the try box keeps its place.
  assert.ok(home.indexOf('id="try"') < home.indexOf('class="yule-strip"'));
});

test("a hymn page's player has the bar for a phone's foot: Play/Pause, the name and tempo, the same speeds (board n-ux-low V3e)", () => {
  const html = read("hymns/amazing-grace/index.html");
  assert.match(html, /<div class="mini-player" id="mini-player" role="group" aria-label="Player" hidden>\s*<button type="button" class="play-btn" id="mini-play" data-track="Hymn: mini player">Play<\/button>\s*<span class="mini-title"><b>Amazing Grace<\/b><small>Piano · 76 beats a minute<\/small><\/span>\s*<label class="mini-speed"><span class="sr-only">Speed<\/span><select id="mini-rate">/);
  const speeds = (id) => new RegExp(`<select id="${id}">(.*?)</select>`).exec(html)[1];
  assert.equal(speeds("mini-rate"), speeds("rate"));
});

test("a hymn page names its PDF (button, <link rel=alternate>, JSON-LD) and links its writers and seasons", () => {
  const html = read("hymns/amazing-grace/index.html");
  assert.match(html, /<link rel="alternate" type="application\/pdf" href="\/hymns\/amazing-grace\/amazing-grace-tonic-solfa\.pdf" title="Amazing Grace in Tonic Solfa \(PDF\)">/);
  assert.match(html, /<a class="pdf-button" href="\/hymns\/amazing-grace\/amazing-grace-tonic-solfa\.pdf" type="application\/pdf" data-track="Hymn: download PDF"><svg class="ic" aria-hidden="true"><use href="\/assets\/icons\.svg#i-download"\/><\/svg>Download the solfa \(PDF\)<\/a>/);
  assert.match(html, /<dt>Words<\/dt><dd><a href="\/hymns\/people\/john-newton">John Newton<\/a><\/dd>/);
  assert.match(html, /<h2 id="more-by-john-newton">More by John Newton<\/h2>/);
  const comp = [...html.matchAll(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/g)].map((m) => JSON.parse(m[1])).find((d) => d["@type"] === "MusicComposition");
  assert.equal(comp.associatedMedia.contentUrl, "https://notefusion.studio/hymns/amazing-grace/amazing-grace-tonic-solfa.pdf");
  assert.equal(comp.lyricist[0].url, "https://notefusion.studio/hymns/people/john-newton");
  assert.ok(fs.statSync(path.join(dir, "hymns/amazing-grace/amazing-grace-tonic-solfa.pdf")).size > 10000);
  assert.match(read("hymns/silent-night/index.html"), /<h2 id="more-christmas">More Christmas carols<\/h2>/);
});

test("the hymn index links every season's page (no buttons to wait for), the people and the first lines", () => {
  const html = read("hymns/index.html");
  assert.match(html, /<nav class="hymn-browse" aria-label="Browse the hymns"><a href="\/hymns" aria-current="page">All hymns A–Z<\/a><a href="\/hymns\/occasions">Seasons and occasions<\/a><a href="\/hymns\/people">Writers and composers<\/a><a href="\/hymns\/first-lines">First lines<\/a><\/nav>/);
  assert.match(html, /<nav class="hymn-seasons" aria-label="Seasons and occasions"><a href="\/hymns\/occasions\/advent"/);
  assert.ok(!html.includes("data-filter="), "the seasons are links now, not filter buttons");
  // Hymns or tunes: one segmented control with a choice always made, All first (board m-ux-medium W4a).
  assert.match(html, /<div class="hymn-kinds" role="group" aria-label="Hymns or tunes"><button type="button" data-kind="" aria-pressed="true">All<\/button><button type="button" data-kind="hymn" aria-pressed="false">Hymns<\/button><button type="button" data-kind="tune" aria-pressed="false">Tunes<\/button><\/div>/);
});

test("the built PDFs pass the checker, and every new page is in the sitemap", async () => {
  assert.deepEqual(await checkPdfs(dir), []);
  const xml = read("sitemap.xml");
  for (const p of ["/hymns/occasions", "/hymns/occasions/christmas", "/hymns/people", "/hymns/people/fanny-crosby", "/hymns/first-lines"]) {
    assert.match(xml, new RegExp(`<loc>https://notefusion\\.studio${p.replace(/\//g, "\\/")}</loc>\\n\\s*<lastmod>\\d{4}-\\d{2}-\\d{2}</lastmod>`), p);
  }
  assert.ok(!xml.includes(".pdf<"), "the PDFs are found through the pages that link them, not the sitemap");
  // The PDFs are never committed: the staleness check leaves them out.
  assert.ok(!staleFiles(offline, SITE_DIR).some((f) => f.endsWith(".pdf")));
});

test("the checker catches a PDF that is missing or does not print its page's solfa", async () => {
  const copy = fs.mkdtempSync(path.join(os.tmpdir(), "nf-pdf-"));
  fs.cpSync(path.join(dir, "hymns"), path.join(copy, "hymns"), { recursive: true });
  fs.rmSync(path.join(copy, "hymns/amazing-grace/amazing-grace-tonic-solfa.pdf"));
  fs.copyFileSync(path.join(dir, "hymns/silent-night/silent-night-tonic-solfa.pdf"), path.join(copy, "hymns/abide-with-me/abide-with-me-tonic-solfa.pdf"));
  const errors = await checkPdfs(copy);
  assert.ok(errors.some((e) => e.includes("hymns/amazing-grace/index.html: its PDF /hymns/amazing-grace/amazing-grace-tonic-solfa.pdf was not built")), errors.join("\n"));
  assert.ok(errors.some((e) => e.startsWith("hymns/abide-with-me/abide-with-me-tonic-solfa.pdf: its first line of solfa is not the page's")), errors.join("\n"));
  fs.rmSync(copy, { recursive: true, force: true });
});

test("the hum-to-find page: a WebApplication with its FAQ, the recorder and the finder's script, linked and in the sitemap", () => {
  const html = read("hymns/identify/index.html");
  assert.match(html, /<title>Find a Hymn by Humming It — Hum to Find a Hymn \| NoteFusion<\/title>/);
  assert.match(html, /<link rel="canonical" href="https:\/\/notefusion\.studio\/hymns\/identify">/);
  const ld = [...html.matchAll(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/g)].map((m) => JSON.parse(m[1]));
  const app = ld.find((d) => d["@type"] === "WebApplication");
  assert.equal(app.url, "https://notefusion.studio/hymns/identify");
  assert.equal(app.isAccessibleForFree, true);
  assert.ok(ld.find((d) => d["@type"] === "FAQPage").mainEntity.length >= 3);
  assert.match(html, /<script src="\/assets\/recorder\.js\?v=\d+" defer><\/script>\n<script src="\/assets\/hymn-identify\.js\?v=\d+" defer><\/script>/);
  assert.match(html, /id="identify-record"[^>]*disabled/, "the button waits for the script");
  assert.match(read("hymns/index.html"), /<a href="\/hymns\/identify"/);
  assert.match(read("hymns/amazing-grace/index.html"), /<a href="\/hymns\/identify">Hum to find a hymn<\/a>/);
  assert.match(read("sitemap.xml"), /<loc>https:\/\/notefusion\.studio\/hymns\/identify<\/loc>\n\s*<lastmod>\d{4}-\d{2}-\d{2}<\/lastmod>/);
});

test("the free tools: the home page's try box at its versions, a WebApplication with its FAQ, no ads, linked and in the sitemap", () => {
  const html = read("tools/tonic-solfa-converter/index.html");
  assert.match(html, /<link rel="canonical" href="https:\/\/notefusion\.studio\/tools\/tonic-solfa-converter">/);
  const ld = [...html.matchAll(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/g)].map((m) => JSON.parse(m[1]));
  assert.equal(ld.find((d) => d["@type"] === "WebApplication").url, "https://notefusion.studio/tools/tonic-solfa-converter");
  assert.ok(ld.find((d) => d["@type"] === "FAQPage").mainEntity.length >= 4);
  // assets/preview.js finds the box by these ids, and loads at the version the home page loads it (one cache, one script).
  for (const id of ["try", "try-record", "try-file", "try-form", "try-url", "try-submit", "try-meter", "try-section", "try-status"]) assert.match(html, new RegExp(`id="${id}"`), id);
  const versions = (page) => Object.fromEntries([...page.matchAll(/\/assets\/((?:home|preview|songlink|rangepicker|recorder|meter|back)\.(?:js|css))\?v=(\d+)/g)].map((m) => [m[1], m[2]]));
  const home = versions(read("index.html")), tool = versions(html);
  assert.equal(Object.keys(tool).length, 9);
  for (const [file, v] of Object.entries(tool)) assert.equal(v, home[file], file);
  // The page about links opens its link field; no ads on any tool page or on the home page; the blog keeps them.
  assert.match(read("tools/youtube-to-sheet-music/index.html"), /<details class="try-link" id="try-link" open>/);
  for (const rel of ["index.html", "tools/index.html", "tools/tonic-solfa-converter/index.html", "compare/scorecloud-alternative/index.html"]) assert.doesNotMatch(read(rel), /googlesyndication/, rel);
  // Adsterra (assets/site-ads.js): the full set on the blog, one native ad on a free tool page, none on the others.
  assert.match(read("blog/how-to-read-tonic-solfa/index.html"), /data-ads="full"/);
  assert.match(read("tools/tonic-solfa-converter/index.html"), /data-ads="native"/);
  for (const rel of ["index.html", "tools/index.html", "compare/scorecloud-alternative/index.html"]) assert.doesNotMatch(read(rel), /data-ads=/, rel);
  // A guide is linked once the build has the post: the deploy's build, not the committed one.
  assert.match(html, /<a href="\/blog\/how-to-find-the-doh-of-a-song">/);
  assert.doesNotMatch(fs.readFileSync(path.join(offline, "tools/tonic-solfa-converter/index.html"), "utf8"), /\/blog\/how-to-find-the-doh-of-a-song/);
  // A comparison names where its facts come from, and never a price.
  const compare = read("compare/sing2notes-alternative/index.html");
  assert.match(compare, /comes from Sing2Notes' Google Play and App Store listings, as of October 2026/);
  assert.doesNotMatch(compare.slice(compare.indexOf("<main"), compare.indexOf("</main>")), /[$£€₦]\s?\d/);
  const songscription = read("compare/songscription-alternative/index.html");
  assert.match(songscription, /comes from songscription\.ai and its pricing page \(plans updated 15 December 2026\), as of 16 December 2026/);
  assert.doesNotMatch(songscription.slice(songscription.indexOf("<main"), songscription.indexOf("</main>")), /[$£€₦]\s?\d/);
  // Every hymn and post points to the converter; the home page and every footer link the tools.
  assert.match(read("hymns/amazing-grace/index.html"), /<p class="cta-alt">Or try 30 seconds in the <a href="\/tools\/tonic-solfa-converter"/);
  assert.match(read("index.html"), /<a href="\/tools\/tonic-solfa-converter">Tonic Solfa converter<\/a>/);
  assert.match(read("blog/index.html"), /<a href="\/tools">Free tools<\/a>/);
  const sitemap = read("sitemap.xml");
  for (const p of ["tools", "tools/tonic-solfa-converter", "tools/hum-to-sheet-music", "tools/youtube-to-sheet-music", "tools/sheet-music-to-tonic-solfa", "tools/tonic-solfa-of-worship-songs", "compare/sing2notes-alternative", "compare/melody-scanner-alternative", "compare/scorecloud-alternative", "compare/songscription-alternative"]) {
    assert.equal(sitemap.split(`<loc>https://notefusion.studio/${p}</loc>`).length, 2, p);
  }
});

test("the home page tells search engines who we are: the app, the organisation and the site", () => {
  const ld = [...read("index.html").matchAll(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/g)].map((m) => JSON.parse(m[1]));
  assert.deepEqual(ld.map((d) => d["@type"]), ["MobileApplication", "Organization", "WebSite"]);
  assert.deepEqual(ld[0].offers, { "@type": "Offer", price: "0", priceCurrency: "USD" });
  assert.equal(ld[1].logo, "https://notefusion.studio/assets/icon-512.png");
});

test("the home page shows the newest posts between its markers", () => {
  const html = read("index.html");
  const block = html.slice(html.indexOf("<!-- blog-latest:start -->"), html.indexOf("<!-- blog-latest:end -->"));
  assert.match(block, /href="\/blog\/how-to-read-tonic-solfa"/);
  assert.equal(read(`${INDEXNOW_KEY}.txt`).trim(), INDEXNOW_KEY);
});

test("NoteFusion on WhatsApp: its page, the home page's strip, every footer and the converters lead to the chat, and no page prints the number", () => {
  const html = read("whatsapp/index.html");
  assert.match(html, /<link rel="canonical" href="https:\/\/notefusion\.studio\/whatsapp">/);
  assert.match(html, /<h1>Get Tonic Solfa on WhatsApp<\/h1>/);
  assert.ok(html.includes(`<a class="btn btn-primary btn-lg wa-go" href="${WHATSAPP_CHAT_URL}" target="_blank" rel="noopener"`));
  assert.match(html, /<img class="wa-qr-code" src="\/assets\/whatsapp-qr\.svg" width="164" height="164"/);
  assert.ok(fs.existsSync(path.join(SITE_DIR, "assets", "whatsapp-qr.svg")));
  const ld = [...html.matchAll(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/g)].map((m) => JSON.parse(m[1]));
  assert.ok(ld.find((d) => d["@type"] === "FAQPage").mainEntity.length >= 5);
  assert.ok(ld.some((d) => d["@type"] === "HowTo"));
  assert.equal(read("sitemap.xml").split("<loc>https://notefusion.studio/whatsapp</loc>").length, 2);
  assert.equal(handWrittenEntries(read("sitemap.xml")).length, 3, "the page is the build's, never kept as a hand-written entry");
  // The home page carries the strip exactly as the builder writes it, under the hero, after the try box.
  const home = fs.readFileSync(path.join(SITE_DIR, "index.html"), "utf8");
  assert.ok(home.includes(whatsAppStrip()));
  assert.ok(home.indexOf('id="try"') < home.indexOf('class="wa-strip"') && home.indexOf('class="wa-strip"') < home.indexOf('id="how"'));
  // Every footer, generated and hand-written, links the page.
  for (const rel of ["index.html", "blog/index.html", "hymns/amazing-grace/index.html", "tools/index.html", "guides/index.html", "privacy/index.html", "terms/index.html", "delete-account/index.html"]) {
    const page = read(rel);
    assert.match(page.slice(page.lastIndexOf("<footer")), /<a href="\/whatsapp">NoteFusion on WhatsApp<\/a>/, rel);
  }
  // The free converters offer it under their try box; the Pro pages do not.
  for (const slug of ["tonic-solfa-converter", "hum-to-sheet-music", "youtube-to-sheet-music", "sheet-music-to-tonic-solfa", "tonic-solfa-of-worship-songs"]) {
    assert.match(read(`tools/${slug}/index.html`), /<p class="tool-wa">[\s\S]*?<strong>Prefer WhatsApp\?<\/strong>[\s\S]*?href="https:\/\/wa\.me\//, slug);
  }
  assert.doesNotMatch(read("tools/backing-track-maker/index.html"), /class="tool-wa"/);
  assert.match(read("guides/how-to-convert-a-song-to-tonic-solfa/index.html"), /<a href="\/whatsapp">/);
  assert.match(read("guides/tonic-solfa-apps/index.html"), /<h2>Without an app: Tonic Solfa on WhatsApp<\/h2>/);
  // Link and QR only: the number lives in the wa.me address and nowhere else, on any page or in the files for assistants.
  const digits = /\d{7,}/.exec(new URL(WHATSAPP_CHAT_URL).pathname)[0];
  const local = digits.slice(3);
  for (const rel of ["index.html", "whatsapp/index.html", "tools/tonic-solfa-converter/index.html", "guides/tonic-solfa-apps/index.html", "llms.txt", "llms-full.txt"]) {
    const text = read(rel).split(WHATSAPP_CHAT_URL).join("");
    assert.ok(!text.includes(local) && !text.replace(/[\s-]/g, "").includes(local), `${rel} prints the number`);
  }
});

test("every page's header names three places, Pricing, Hymns and Blog; the hand-written copies too (board n-ux-low V3a)", () => {
  for (const rel of ["index.html", "blog/index.html", "hymns/amazing-grace/index.html", "privacy/index.html", "terms/index.html", "delete-account/index.html", "reset-password/index.html"]) {
    const html = read(rel);
    for (const nav of ["site-shell-links", "site-shell-panel"]) {
      const links = new RegExp(`<nav class="${nav}"[^>]*>([\\s\\S]*?)(?:</nav>|<a class=)`).exec(html)[1];
      assert.deepEqual([...links.matchAll(/>([^<]+)<\/a>/g)].map((m) => m[1]), ["Pricing", "Hymns", "Blog"], `${rel} ${nav}`);
    }
  }
});

test("the checker catches broken links, missing ids and stale output", () => {
  const copy = fs.mkdtempSync(path.join(os.tmpdir(), "nf-broken-"));
  fs.cpSync(dir, copy, { recursive: true });
  const f = path.join(copy, "blog", "index.html");
  fs.writeFileSync(f, fs.readFileSync(f, "utf8").replace("</main>", '<a href="/blog/nope">x</a><a href="#missing">y</a></main>'));
  const errors = checkSite(copy);
  assert.ok(errors.some((e) => e.includes("broken link /blog/nope")), errors.join("\n"));
  assert.ok(errors.some((e) => e.includes("no id for #missing")));
  assert.deepEqual(staleFiles(dir, copy), ["blog/index.html (differs)"]);
  // Two pages with one title compete for the same search.
  const grace = /<title>[^<]*<\/title>/.exec(fs.readFileSync(path.join(copy, "hymns", "amazing-grace", "index.html"), "utf8"))[0];
  fs.writeFileSync(f, fs.readFileSync(f, "utf8").replace(/<title>[^<]*<\/title>/, grace));
  assert.ok(checkSite(copy).some((e) => /the same <title> as/.test(e)), "a shared title is caught");
  fs.rmSync(copy, { recursive: true, force: true });
});

test("clean URLs resolve like Vercel serves them", () => {
  assert.ok(resolveSitePath(dir, "/blog"));
  assert.ok(resolveSitePath(dir, "/hymns/amazing-grace?x=1#faq-title"));
  assert.ok(resolveSitePath(dir, "/privacy"));
  assert.equal(resolveSitePath(dir, "/nope"), null);
});

test("MusicXML: key, pickup measure, ties across the bar, lyric syllables", () => {
  const m = parseMelody("D4:1 | G4:2 B4:1 | D5:3~ | D5:2", { time: "3/4", pickup: 1 });
  const xml = melodyToMusicXml(m, { key: "G major", underlay: "A-maz-ing grace" });
  assert.equal(xmlError(xml), null);
  assert.match(xml, /<fifths>1<\/fifths><mode>major<\/mode>/);
  assert.match(xml, /<measure number="0" implicit="yes">/);
  assert.match(xml, /<tie type="start"\/>/);
  assert.match(xml, /<syllabic>begin<\/syllabic><text>A<\/text>/);
  assert.match(xml, /<syllabic>end<\/syllabic><text>ing<\/text>/);
  const flat = melodyToMusicXml(parseMelody("Bb4:3", { time: "3/4" }), { key: "F major" });
  assert.match(flat, /<step>B<\/step><alter>-1<\/alter><octave>4<\/octave>/);
});
