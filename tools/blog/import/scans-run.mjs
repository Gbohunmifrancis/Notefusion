#!/usr/bin/env node
// Imports tunes read from scanned public-domain hymn books (the Internet Archive's scans) into
// content/hymns/tunes, as draft tune pages for a person to check.
//
//   node tools/blog/import/scans-run.mjs --book KEY --pieces FILE [--date YYYY-MM-DD] [--dry-run]
//
// tools/blog/import/scans/KEY.names.json, when there, names the pieces (by number) as their headings say.
//
// FILE is tools/blog/import/scans/assemble.py's output for the book: its pieces, each the pages it spans and
// its tune bar by bar as NoteFusion's music reader (homr, as the server's sheet_reader runs it) read the top
// staff, with the words OCR found under the music. KEY names the book in BOOKS below. See docs/BLOG.md,
// "Importing tunes from scanned hymn books".
//
// Every tune is a draft ("reviewed": false): a music reader's tune is checked against the scan before it is
// published. A tune with fewer than 16 notes, or whose melody does not parse, is rejected; the same melody as a
// tune already on the site (sameMelody, any key) or as an earlier piece of the run is a duplicate, ours kept.
// The run writes tools/blog/import/scans-report-KEY.json.
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { CONTENT_DIR } from "../lib/site.mjs";
import { parseMelody } from "../lib/solfa.mjs";
import { slugify } from "../lib/util.mjs";
import { sameMelody } from "./cceh-run.mjs";
import { keyText, dohOfSignature } from "./cceh-melody.mjs";

const TUNES_DIR = path.join(CONTENT_DIR, "hymns", "tunes");
const HERE = path.dirname(fileURLToPath(import.meta.url));

/** The books: what the scan is, who edited its music, when it was first published, what it is sung at. */
export const BOOKS = {
  "carols-new-and-old-1": {
    archiveId: "chricarolsn00bram",
    title: "Christmas Carols New and Old",
    citation: "Christmas Carols New and Old, words edited by Henry Ramsden Bramley, music edited by John Stainer (first series, 1871; McLoughlin Brothers' reprint)",
    published: 1871,
    music: [{ name: "John Stainer", born: 1840, died: 1901, role: "Music edited (1871)" }],
    occasions: ["Christmas"],
  },
  "carols-new-and-old-2": {
    archiveId: "christmascarolsn00lond",
    title: "Christmas Carols New and Old, Second Series",
    citation: "Christmas Carols New and Old, Second Series, words edited by Henry Ramsden Bramley, music edited by John Stainer (Novello, 1878)",
    published: 1878,
    music: [{ name: "John Stainer", born: 1840, died: 1901, role: "Music edited (1878)" }],
    occasions: ["Christmas"],
  },
  "sacred-songs-and-solos-1890": {
    archiveId: "sacredsongssolos00unse",
    title: "Sacred Songs and Solos",
    citation: "Sacred Songs and Solos, with Standard Hymns, compiled and sung by Ira D. Sankey (Morgan and Scott, London, 1890)",
    published: 1890,
    music: [{ name: "Ira David Sankey", born: 1840, died: 1908, role: "Compiled (1890)" }],
    occasions: null,
    // Each hymn's credit line names the words' writer on the left and the composer on the right.
    creditsOnPage: true,
  },
};

const readJson = (f) => JSON.parse(fs.readFileSync(f, "utf8"));
const jsonText = (x) => JSON.stringify(x, null, 2) + "\n";
const fmt = (x) => String(Math.round(x * 1000) / 1000).replace(/^0\./, ".");

/** The first line sung under the music, as OCR read it, made a name: syllables joined, the first phrase, title case. */
export function nameFromSung(sung) {
  const first = (sung || []).find((l) => /[A-Za-z]{3}/.test(l));
  if (!first) return null;
  let t = first.replace(/[“”"«»*_|\\=]/g, " ");
  for (let i = 0; i < 4; i++) t = t.replace(/([A-Za-z’'])\s*-\s*([A-Za-z’'])/g, "$1$2");
  t = t
    .replace(/[^A-Za-z’',;:!?. ]/g, " ").replace(/\s+/g, " ").trim();
  t = t.replace(/^(?:[a-z]{1,2}\s+)+/, "").replace(/^(?:mf|ff|pp|f|p)\s+/i, "");
  t = t.split(/[,;:!?.]/)[0].trim();
  const words = t.split(" ").filter(Boolean).slice(0, 7);
  if (words.length < 2) return null;
  return words.map((w, i) => (i && /^(a|an|and|the|of|in|on|to|for|with|by|is)$/i.test(w) ? w.toLowerCase() : w[0].toUpperCase() + w.slice(1).toLowerCase())).join(" ");
}

/** A credit line's name as OCR read it ("IRA D. SANKEY.", "Geo. F. Root") in title case, or null. */
export function personFromCredit(text) {
  const t = String(text || "").replace(/[^A-Za-z.' -]/g, " ").replace(/\s+/g, " ").replace(/^[ .]+|[ .,]+$/g, "").trim();
  if (!/[A-Za-z]{3}/.test(t) || t.split(" ").length > 5) return null;
  return t.split(" ").map((w) => (w.length <= 2 && w.endsWith(".") ? w.toUpperCase() : w[0].toUpperCase() + w.slice(1).toLowerCase())).join(" ");
}

/** A piece's melody, time and pickup from its bars [text, length, bar length]; problems keep it a draft. */
export function melodyOf(piece) {
  const bars = (piece.bars_text || []).filter((b) => b[0] && b[1] > 0);
  const problems = [];
  if (!bars.length) return { problems: ["the music reader found no tune"] };
  const time = piece.time;
  if (!time || !/^\d+\/(2|4|8)$/.test(time)) return { problems: [`the time signature ${time || "(none read)"} is not one the solfa grid bars`] };
  const [num, den] = time.split("/").map(Number);
  const bpb = (num * 4) / den;
  const pickup = bars[0][1] < bpb - 1e-6 ? bars[0][1] : 0;
  // A bar the reader made too long or too short is fitted by its last note (or, when that cannot take the
  // difference, by scaling the bar's notes onto the quarter-beat grid), and named for the reviewer.
  const fixed = [];
  const texts = bars.map((b, i) => {
    const want = i === 0 && pickup ? pickup : i === bars.length - 1 && bars.length > 1 ? bpb - pickup : bpb;
    const r = fitBar(b[0], want);
    if (r.changed) fixed.push(i + 1);
    return r.text;
  });
  if (fixed.length) problems.push(`${fixed.length} of ${bars.length} bars did not add up to ${time} as read and were fitted (bar ${fixed.slice(0, 10).join(", ")}${fixed.length > 10 ? ", …" : ""}): check them against the scan`);
  if (piece.lost) problems.push("the reader lost the tune staff on some systems; notes may be missing");
  return { melody: texts.join(" | "), time, pickup: Number(fmt(pickup)), problems, fixed };
}

/** A bar's tokens ("G4:1 A4:.5~ r:1") fitted to `want` quarter beats. */
export function fitBar(text, want) {
  const toks = text.split(" ").map((t) => { const m = /^(.+):([\d.]+)(~?)$/.exec(t); return { p: m[1], d: Number(m[2]), tie: m[3] }; }).filter((t) => t.d >= 0.25 - 1e-6);
  if (!toks.length) return { text: `r:${fmt(want)}`, changed: true };
  const sum = toks.reduce((a, t) => a + t.d, 0);
  const diff = want - sum;
  if (Math.abs(diff) < 1e-6) return { text: toks.map((t) => `${t.p}:${fmt(t.d)}${t.tie}`).join(" "), changed: false };
  const last = toks[toks.length - 1];
  if (last.d + diff >= 0.25 - 1e-6) last.d += diff;
  else {
    // Scale onto the grid, then put the remainder on the longest note.
    for (const t of toks) t.d = Math.max(0.25, Math.round((t.d * want) / sum * 4) / 4);
    const s2 = toks.reduce((a, t) => a + t.d, 0);
    const longest = toks.reduce((a, t) => (t.d > a.d ? t : a), toks[0]);
    longest.d += want - s2;
    if (longest.d < 0.25 - 1e-6) return { text: `r:${fmt(want)}`, changed: true };
  }
  return { text: toks.map((t) => `${t.p}:${fmt(t.d)}${t.tie}`).join(" "), changed: true };
}

export function runImport({ book, pieces, names = {}, today, dryRun = false, tunesDir = TUNES_DIR, reportDir = HERE, log = console.log }) {
  const B = BOOKS[book];
  if (!B) throw new Error(`no book "${book}" (one of ${Object.keys(BOOKS).join(", ")})`);
  const tunes = new Map(fs.readdirSync(tunesDir).filter((f) => f.endsWith(".json")).map((f) => [f.replace(/\.json$/, ""), readJson(path.join(tunesDir, f))]));
  const source = `Scan: ${B.title}`;
  const ours = [];
  // A book defers to the site's own tunes and to the books before it in BOOKS, never to a later one (else
  // two books that both hold a carol could each leave it to the other).
  const order = Object.keys(BOOKS), mine = order.indexOf(book);
  const laterBook = (t) => order.some((k, i) => i >= mine && t.source === `Scan: ${BOOKS[k].title}`);
  for (const [slug, t] of tunes) {
    if (laterBook(t) || !t.melody) continue;
    try { ours.push({ slug, parsed: parseMelody(t.melody, { time: t.time, pickup: t.pickup || 0 }) }); } catch { /* the build reports it */ }
  }
  const report = { book: B.citation, scan: `https://archive.org/details/${B.archiveId}`, date: today, drafts: [], duplicates: [], rejected: [] };
  const taken = new Set([...tunes].filter(([, t]) => t.source !== source).map(([s]) => s));
  // Tunes this book wrote before and does not write now are removed at the end (a reading or a rule changed).
  const before = [...tunes].filter(([, t]) => t.source === source).map(([s]) => s);
  const out = new Map(), imported = [];
  for (const p of pieces) {
    const first = Number(String(p.pages[0]).replace(/\D/g, ""));
    const pageUrl = `https://archive.org/details/${B.archiveId}/page/n${first - 1}/mode/1up`;
    const label = { number: p.number, pages: p.pages.join(" "), url: pageUrl };
    if (p.next != null && p.next - p.number > 1) { report.rejected.push({ ...label, reason: `No. ${p.number + 1} was not found: its music may have run into this one (a heading OCR missed)` }); continue; }
    if (p.pages.length > 6) { report.rejected.push({ ...label, reason: `${p.pages.length} pages: probably several pieces run together (a heading OCR missed)` }); continue; }
    if ((p.notes || 0) < 16) { report.rejected.push({ ...label, reason: `the music reader found ${p.notes || 0} notes` }); continue; }
    const m = melodyOf(p);
    if (!m.melody) { report.rejected.push({ ...label, reason: m.problems.join("; ") }); continue; }
    let parsed;
    try { parsed = parseMelody(m.melody, { time: m.time, pickup: m.pickup }); }
    catch (e) { report.rejected.push({ ...label, reason: `the melody does not parse: ${e.message}` }); continue; }
    const dup = ours.map((o) => ({ o, d: sameMelody(o.parsed.notes, parsed.notes) })).find((x) => x.d !== null);
    if (dup) { report.duplicates.push({ ...label, ours: dup.o.slug, edits: dup.d }); continue; }
    const norm = (x) => String(x || "").toLowerCase().replace(/[^a-z]/g, "");
    const sameTitle = [...tunes].find(([, t]) => String(t.source || "").startsWith("Scan:") && !laterBook(t) && norm(t.title) === norm(names[String(p.number)] || nameFromSung(p.sung)));
    if (sameTitle) { report.duplicates.push({ ...label, ours: sameTitle[0], edits: null, note: "the same title as a tune read from another scanned book: compare the two against the scans and keep the better reading" }); continue; }
    const dupRun = imported.find((x) => sameMelody(x.parsed.notes, parsed.notes) !== null);
    if (dupRun) { report.duplicates.push({ ...label, ours: dupRun.slug, edits: sameMelody(dupRun.parsed.notes, parsed.notes) }); continue; }

    const sharps = Number.isInteger(p.sharps) ? p.sharps : 0;
    const doh = dohOfSignature(sharps);
    const lastPitch = parsed.notes[parsed.notes.length - 1].pitchMidi;
    const mode = ((lastPitch % 12) + 12) % 12 === (doh + 9) % 12 ? "minor" : "major";
    const named = names[String(p.number)];
    const name = named || nameFromSung(p.sung) || `${B.title} No. ${p.number}`;
    let slug = slugify(name);
    if (taken.has(slug)) slug = slugify(`${name} ${B.archiveId}`);
    let k = 2;
    while (taken.has(slug)) slug = slugify(`${name} ${k++}`);
    taken.add(slug);
    const notes = [
      `Read by NoteFusion's music reader from the scan of ${B.title} (${p.pages.length === 1 ? "page" : "pages"} ${p.pages.join(", ")} of the Internet Archive's copy); check every note, the bar lines and the key against the scan, then set "reviewed": true.`,
      named ? `The name was read from the scan's heading by eye.` : `The name is the first line sung under the music as OCR read it: check it against the book's heading.`,
      ...m.problems,
    ];
    const composer = B.creditsOnPage ? personFromCredit(p.credits?.[1]) : null;
    if (B.creditsOnPage) notes.push(composer ? `The composer is named as OCR read the credit line ("${p.credits[1]}"): check the spelling and add the dates.` : "OCR did not read the composer's name from the credit line: add it from the scan.");
    const tune = {
      name: name.toUpperCase(),
      title: name,
      music: composer ? [{ name: composer, role: `Music (in ${B.title}, ${B.published})` }] : B.music,
      musicPublished: B.published,
      key: keyText(doh, mode),
      time: m.time,
      tempo: 96,
      pickup: m.pickup,
      melody: m.melody,
      ...(B.occasions ? { occasions: B.occasions } : {}),
      reviewed: false,
      confidence: "read from a scan, unchecked",
      draft: true,
      source,
      sourceUrl: pageUrl,
      licence: `Public domain: ${B.citation}, printed before 1929, everyone named died before 1955. The scan is the Internet Archive's (${B.archiveId}).`,
      credits: `Melody read from the scan of ${B.citation}.`,
      reviewNotes: notes.join(" "),
      importedFrom: `scan:${B.archiveId}:${p.pages[0]}`,
      updated: today,
    };
    out.set(slug, tune);
    imported.push({ slug, parsed });
    report.drafts.push({ slug, ...label, notes: parsed.notes.length, problems: m.problems });
  }

  let written = 0;
  for (const [slug, t] of out) {
    const old = tunes.get(slug);
    if (old && jsonText({ ...old, updated: null }) === jsonText({ ...t, updated: null })) continue;
    written++;
    if (!dryRun) fs.writeFileSync(path.join(tunesDir, slug + ".json"), jsonText(t));
  }
  let removed = 0;
  for (const slug of before) if (!out.has(slug)) { removed++; if (!dryRun) fs.rmSync(path.join(tunesDir, slug + ".json")); }
  report.counts = { pieces: pieces.length, drafts: report.drafts.length, duplicates: report.duplicates.length, rejected: report.rejected.length };
  if (!dryRun) fs.writeFileSync(path.join(reportDir, `scans-report-${book}.json`), jsonText(report));
  log(`${B.title}: ${pieces.length} pieces, ${report.drafts.length} draft tunes, ${report.duplicates.length} already on the site, ${report.rejected.length} rejected; ${written} files written, ${removed} removed${dryRun ? " (dry run)" : ""}.`);
  return report;
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const args = process.argv.slice(2);
  const get = (n) => { const i = args.indexOf(n); return i >= 0 ? args[i + 1] : null; };
  const book = get("--book"), file = get("--pieces");
  if (!book || !file || !fs.existsSync(file)) { console.error("Usage: node tools/blog/import/scans-run.mjs --book KEY --pieces FILE [--date YYYY-MM-DD] [--dry-run]"); process.exit(2); }
  const namesFile = path.join(HERE, "scans", `${book}.names.json`);
  const names = fs.existsSync(namesFile) ? readJson(namesFile) : {};
  try { runImport({ book, pieces: readJson(file), names, today: get("--date") || new Date().toISOString().slice(0, 10), dryRun: args.includes("--dry-run") }); }
  catch (e) { console.error(`Import failed: ${e.stack || e.message}`); process.exit(1); }
}
