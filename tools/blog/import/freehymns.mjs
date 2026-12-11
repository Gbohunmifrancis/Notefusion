#!/usr/bin/env node
// Imports public-domain hymns from the freehymns data set (github.com/freehymns/hymns: the Cyber Hymnal's
// scores converted to ABC, with the words as plain text, one file each) into content/hymns.
//
//   node tools/blog/import/freehymns.mjs --src DIR [--date YYYY-MM-DD] [--dry-run] [--max N]
//
// DIR is a clone of that repository (it holds `music/<letter>/<Name>.abc` and `en/<letter>/<Name>.txt`). The
// files are data: read as text and parsed here, never run. See docs/BLOG.md, "Importing from freehymns".
//
// The score's own lyric lines are placeholders ("A1 A2 A3 … / +:B1 B2 …": a letter a poetic line, a number a note,
// "_" a note held), so the first verse's syllables come from the words file and are laid one to a placeholder; a
// verse that does not fit its line's placeholders is not imported. The result goes through the Open Hymnal importer's
// own converter (ohp.mjs `convertScore`), so every gate it has applies: the melody parses with bars that add up, one
// syllable or held note per note, a singable range, and the strict public-domain rule from the dates given. Only a
// hymn that passes everything is written; the rest are listed, with why, in freehymns-report.json.
//
// What is added to those gates here, because the score is a transcription of someone else's, not an editor's own:
//   - the file's own terms must read plain "Public Domain" or say nothing at all, the dates then deciding alone (a
//     copyright note, an arrangement credit or an
//     "alt."/"Alterations"/"Revisions" note on the words keeps it out);
//   - nobody is taken as dead before 1955 from a guess: a death year comes from the score's own "(1856–1932)", from what
//     our other pages already say of the same person, or from freehymns-dates.json (dates looked up by hand, each with the
//     page it came from, as cceh-dates.json); with no death year, work in print before 1850 is the rule the CCEH importer
//     uses ("activeBy"); everyone else is left undated and the hymn is not imported;
//   - the tune must look like a tune: no repeats, D.C./D.S. or key change, an ending on the doh or la, and almost no
//     note outside its key (a transcription slip shows as a stray accidental);
//   - already on the site (same title, same first line) is never touched; a tune we hold note for note (same pitches
//     throughout, same number of notes) is reused, which also checks the transcription against that tune.
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { CONTENT_DIR } from "../lib/site.mjs";
import { slugify } from "../lib/util.mjs";
import { OCCASION_NAMES } from "../lib/collections.mjs";
import { loadEngine, parseMelody } from "../lib/solfa.mjs";
import { tunePublicDomainProblems } from "../lib/content.mjs";
import { convertScore, describe, normalizeTitle, titleCase } from "./ohp.mjs";

const HYMNS_DIR = path.join(CONTENT_DIR, "hymns");
const TUNES_DIR = path.join(HYMNS_DIR, "tunes");
const HERE = path.dirname(fileURLToPath(import.meta.url));
export const REPORT_PATH = path.join(HERE, "freehymns-report.json");
/**
 * Dates looked up for people the scores name without them: {"Charles Austin Miles": {"born": 1868, "died": 1946,
 * "source": "the page and the words the dates came from"}}, optionally "correctName" where the score misspells the name.
 * Every entry needs a death year and its source; a work whose year does not fit the life is still refused (a namesake).
 */
export const DATES_PATH = path.join(HERE, "freehymns-dates.json");
export function readCheckedDates(file = DATES_PATH) {
  if (!fs.existsSync(file)) return {};
  const data = readJson(file);
  for (const [name, d] of Object.entries(data)) {
    if (!Number.isInteger(d.died) || typeof d.source !== "string" || !d.source.trim()) throw new Error(`freehymns-dates.json: ${name} needs a "died" year and a "source"`);
    if (d.born != null && !Number.isInteger(d.born)) throw new Error(`freehymns-dates.json: ${name}: "born" is a year`);
    if (d.correctName != null && (typeof d.correctName !== "string" || !d.correctName.trim())) throw new Error(`freehymns-dates.json: ${name}: "correctName" is text`);
  }
  return data;
}

export const SOURCE_NAME = "freehymns (the Cyber Hymnal's scores)";
export const SOURCE_REPO = "https://github.com/freehymns/hymns";
export const SOURCE_LICENCE = "Public domain. The score's own header says “Terms: Public Domain” (it is the Cyber Hymnal's transcription of a hymn whose words and tune are public domain by their dates); the repository it comes from carries no licence file of its own.";
/** For a score whose header states no terms: public domain by the dates alone. */
export const SOURCE_LICENCE_BY_DATES = "Public domain by its dates: everyone who wrote the words and the tune died before 1955 and both were published before 1929. The score's header (the Cyber Hymnal's transcription) states no terms of its own; the repository it comes from carries no licence file.";
/**
 * Publication years looked up for scores that give none: {"<words file stem>": {"words": 1876, "music": 1872,
 * "source": "the pages and the words the years came from"}}; "words" is the translation's year for a translated hymn.
 */
export const YEARS_PATH = path.join(HERE, "freehymns-years.json");
export function readCheckedYears(file = YEARS_PATH) {
  if (!fs.existsSync(file)) return {};
  const data = readJson(file);
  for (const [stem, y] of Object.entries(data)) {
    if (typeof y.source !== "string" || !y.source.trim()) throw new Error(`freehymns-years.json: ${stem} needs a "source"`);
    for (const f of ["words", "music"]) if (y[f] != null && !(Number.isInteger(y[f]) && y[f] > 1000 && y[f] < 2100)) throw new Error(`freehymns-years.json: ${stem}: "${f}" is a year`);
  }
  return data;
}
export const SOURCE_CREDIT = "Melody and words from the freehymns data set (Cyber Hymnal transcriptions), public domain by the dates given.";

const readJson = (f) => JSON.parse(fs.readFileSync(f, "utf8"));
const jsonText = (x) => JSON.stringify(x, null, 2) + "\n";
const walk = (d) => fs.readdirSync(d, { withFileTypes: true }).flatMap((e) => (e.isDirectory() ? walk(path.join(d, e.name)) : [path.join(d, e.name)]));

// ── Parsing the two files ───────────────────────────────────────────────────
/** The words file: {title, blocks: [{label, lines}], footer: {Author: "…", Tune: "…"}}; the lines still carry their syllable hyphens. */
export function parseWords(text) {
  const [body, ...rest] = String(text).replace(/\r/g, "").split(/\n---\n/);
  const footer = {};
  for (const l of rest.join("\n---\n").split("\n")) { const m = /^([A-Za-z]+):\s*(.*)$/.exec(l.trim()); if (m && !(m[1] in footer)) footer[m[1]] = m[2].trim(); }
  const chunks = body.trim().split(/\n\s*\n/).map((c) => c.split("\n").map((l) => l.trim()).filter(Boolean)).filter((c) => c.length);
  const title = (chunks.shift() || [""])[0];
  const blocks = [];
  for (const c of chunks) {
    const m = /^(Verse\s*\d+|Refrain(?:\s*\d*)?|Chorus(?:\s*\d*)?|Verse|Coda|Introduction)\s*:\s*0?\s*(?:@([A-Za-z])(\d+))?\s*$/i.exec(c[0]);
    if (!m) { blocks.push({ label: "?", lines: c }); continue; }
    blocks.push({ label: /^verse/i.test(m[1]) ? "Verse" : /^(refrain|chorus)/i.test(m[1]) ? "Refrain" : m[1], name: m[1], ...(m[2] ? { anchor: m[2].toUpperCase() } : {}), lines: c.slice(1) });
  }
  return { title, blocks, footer };
}

/** A line with its syllable hyphens: the syllables ("Bright-en the cor-ner" → [Bright, en, the, cor, ner]) and the plain line. */
const BREAK = /(?<=[\p{L}'’])[-=](?=[\p{L}'’])/u;
/**
 * "=" or "_" after a syllable ("The= em-blem", "O_ safe", "Long__") is sung over one more note each, a slur: the next
 * placeholder is held. "_" inside a word ("lov_est", "Temp_ta-tions") does the same and the word goes on. ("=" between
 * two letters stays a plain break, as it also joins two words where the file has lost a space.)
 */
const SLUR = /(?<=[\p{L}'’.,;:!?])_+(?=[\p{L}'’])|(?<=[\p{L}'’.,;:!?])[=_]+(?=\s|$)/gu;
/** One word's syllables: {t, joins, extra}, extra the notes it is slurred over. */
const wordSyllables = (w) => {
  const out = [];
  for (const piece of w.split(BREAK)) {
    const parts = piece.split(/(_+)(?=[\p{L}'’])/u);
    for (let i = 0; i < parts.length; i += 2) {
      const m = /^(.*?)([=_]*)$/u.exec(parts[i]);
      out.push({ t: m[1], joins: true, extra: (m[2] || "").length + (parts[i + 1] || "").length });
    }
  }
  out[out.length - 1].joins = false;
  return out;
};
const lineSyllables = (line) => line.split(/\s+/).filter(Boolean).flatMap(wordSyllables);
const syllablesOf = (line) => lineSyllables(line).map((x) => x.t);
const plainLine = (line) => line.replace(/~/g, " ").replace(SLUR, "").replace(new RegExp(BREAK.source, "gu"), "").replace(/\s+/g, " ").trim();

/** The score: header fields, the first voice's music lines joined, and its lyric placeholder tokens grouped by letter. */
export function parseScore(text) {
  const lines = String(text).replace(/\r/g, "").split("\n");
  const head = {}, headLines = [];
  let i = 0;
  for (; i < lines.length; i++) {
    const m = /^([A-Za-z]):(.*)$/.exec(lines[i]);
    if (m) { (head[m[1]] = head[m[1]] || []).push(m[2].trim()); headLines.push(lines[i]); if (m[1] === "K") { i++; break; } }
  }
  const music = [], tokens = [];
  let inV1 = false;
  for (; i < lines.length; i++) {
    const l = lines[i];
    if (/^V:/.test(l)) { inV1 = /^V:\s*1\b/.test(l); continue; }
    if (!inV1 || /^(I:|%)/.test(l) || !l.trim()) continue;
    const w = /^(?:w|\+):\s*(.*)$/.exec(l);
    if (w) { tokens.push(...w[1].trim().split(/\s+/).filter(Boolean)); continue; }
    if (/^[A-Za-z]:/.test(l)) continue;
    music.push(l.trim());
  }
  // Placeholder lines: letter + number (+ "_" when the note is held over the next).
  const lyricLines = [];
  for (const t of tokens) {
    const m = /^([A-Za-z])(\d+)(_*)$/.exec(t);
    if (!m) return { head, music, lyricLines: null, bad: `a lyric token "${t}" is not a placeholder` };
    const last = lyricLines[lyricLines.length - 1];
    if (!last || last.letter !== m[1]) lyricLines.push({ letter: m[1], holds: [] });
    lyricLines[lyricLines.length - 1].holds.push(m[3].length);
  }
  return { head, music, lyricLines };
}

// ── People: dates only from the score, from our own pages, or the pre-1850 rule ──
/** Every person our pages already date: normalised name → {born, died, activeBy}. */
export function knownPeople(dirs = [HYMNS_DIR, TUNES_DIR]) {
  const raw = new Map();
  const add = (p) => {
    if (!p || !p.name || p.traditional) return;
    const k = normalizeTitle(p.name);
    const o = raw.get(k) || { died: [], born: [], activeBy: [] };
    if (Number.isInteger(p.died) && !p.lived) o.died.push(p.died);
    if (Number.isInteger(p.born)) o.born.push(p.born);
    if (Number.isInteger(p.activeBy)) o.activeBy.push(p.activeBy);
    raw.set(k, o);
  };
  for (const d of dirs) for (const f of fs.readdirSync(d).filter((f) => f.endsWith(".json"))) {
    const j = readJson(path.join(d, f));
    (j.text || []).forEach(add); (j.music || []).forEach(add);
  }
  // A name two of our pages date differently by more than two years may be two people: not used.
  const map = new Map();
  for (const [k, o] of raw) {
    const near = (a) => a.length && Math.max(...a) - Math.min(...a) <= 2;
    map.set(k, { ...(near(o.died) ? { died: Math.max(...o.died) } : {}), ...(near(o.born) ? { born: Math.min(...o.born) } : {}), ...(o.activeBy.length ? { activeBy: Math.min(...o.activeBy) } : {}), ambiguous: !!(o.died.length && !near(o.died)) });
  }
  return map;
}

/** "Ina D. Ogdon, 1913" / "Name (1856–1932)" / "Name" / "Traditional Gaelic tune" → {name, born?, died?, year?, traditional?} or null when it is not one plain person. */
export function personOf(raw) {
  // A courtesy title is not part of the name ("Miss C. A. Wellesley", "Rev. John Ellerton").
  const s = String(raw || "").trim().replace(/\.$/, "").replace(/^(miss|mrs|mr|rev|dr)\.?\s+(?=[A-Z])/i, "")
    .replace(/,\s*(Jr|Sr)\.?(?=,|\s|$)/, " $1.");
  if (!s) return null;
  if (/^(unknown|anonymous|traditional\b.*|.*\b(melody|tune|hymn|carol|chant)|(old|early|\d+(st|nd|rd|th) century)\b.*)$/i.test(s) && !/\d{4}/.test(s)) return { name: /^(unknown|anonymous)$/i.test(s) ? "Anonymous" : s[0].toUpperCase() + s.slice(1), traditional: true };
  if (/[;&]|\band\b|\balt\b|\barr\b|\bad\b|\bof\b|\bfrom\b|\bby\b|\bto\b|\bafter\b|\bad\.|\?|\bcirca\b|\bc\.\s*\d|\bd\.\s*\d|\bfl\b|\bversified\b/i.test(s.replace(/\(\s*\d{4}\s*[–-]\s*\d{4}\s*\)/, ""))) return null;
  let m = /^([^,(\d]+?)\s*\(\s*(\d{4})\s*[–-]\s*(\d{4})\s*\)$/.exec(s);
  if (m) return { name: m[1].trim(), born: +m[2], died: +m[3] };
  m = /^([^,(\d]+?)\s*[,(]\s*(\d{4})\s*\)?$/.exec(s);
  if (m) return { name: m[1].trim(), year: +m[2] };
  m = /^([^,(\d]+)$/.exec(s);
  if (m) return { name: m[1].trim() };
  return null;
}

/** The "%OH…" value for a person: dates when known, else "active by <year>" (the pre-1850 rule), else null. */
function datedPerson(p, known, byYear, undated) {
  if (p.traditional) return p.name;
  const k = known.get(normalizeTitle(p.name));
  // The score's own dates; but where our pages date the same name within two years of them, ours, so one person is not split into two pages.
  if (p.died) {
    if (k && k.died && !k.ambiguous && Math.abs(k.died - p.died) <= 2 && (!p.born || !k.born || Math.abs(k.born - p.born) <= 2)) return `${p.name} (${k.born || p.born || "?"}-${k.died})`;
    return `${p.name} (${p.born || "?"}-${p.died})`;
  }
  // A death year from our own pages is used only when the work's year fits that life (a namesake would not).
  const work = [p.year, byYear].filter(Number.isFinite);
  if (k && k.died && !k.ambiguous && work.every((y) => y <= k.died + 3 && (!k.born || y >= k.born + 8))) return `${k.name || p.name} (${k.born || "?"}-${k.died})`;
  const early = [p.year, byYear, k && k.activeBy].filter(Number.isFinite).filter((y) => y < 1850);
  if (early.length && !(k && k.died)) return `${p.name} (active by ${Math.min(...early)})`;
  undated.add(p.name);
  return null;
}

/** Four-digit years in a header's Sources line (the books it was printed in); the earliest, as "in print by". */
function sourcesYear(text) {
  const ys = [...String(text || "").matchAll(/(?<!\d)(1[5-9]\d\d|20\d\d)(?!\d)/g)].map((m) => +m[1]);
  return ys.length ? Math.min(...ys) : null;
}

const tuneNameOf = (footerTune, abcTitle) => String(footerTune || abcTitle || "").replace(/([a-z])([A-Z])/g, "$1 $2").replace(/[_]+/g, " ").trim().toUpperCase();

/** The pitch steps of a parsed melody, for comparing two tunes whatever their key: every note, repeats kept. */
const stepsOf = (notes) => notes.map((n) => n.pitchMidi).map((p, i, a) => (i ? p - a[i - 1] : 0)).slice(1).join(",");

/** The notes outside the key's scale (as a share), a transcription slip's sign: [outside, total]. */
function outsideScale(notes, keyText) {
  const N = loadEngine();
  const k = N.parseKey(keyText);
  const tonic = k.tonicPitchClass != null ? k.tonicPitchClass : null;
  if (tonic == null) return null;
  const minor = /minor/.test(keyText);
  const scale = minor ? [0, 2, 3, 5, 7, 8, 10, 11, 9] : [0, 2, 4, 5, 7, 9, 11];
  const set = new Set(scale.map((s) => (s + tonic) % 12));
  const out = notes.filter((n) => !set.has(((n.pitchMidi % 12) + 12) % 12)).length;
  return [out, notes.length];
}

// ── One hymn ────────────────────────────────────────────────────────────────
/**
 * Converts one (words, score) pair. Returns {skip: "why"} or {hymn, tune, notes: [...], undated: [...], melodyParsed}.
 */
export function convertPair({ base, words, score, known, today, years = {} }) {
  const undated = new Set();
  const w = parseWords(words);
  const s = parseScore(score);
  const terms = (s.head.Z || []).map((z) => /^Terms:\s*(.*)$/i.exec(z)?.[1]).find((x) => x != null) ?? "";
  // No terms at all is not a claim of anything: the dates decide alone. Any other wording (a copyright, an arrangement) keeps it out.
  const termsStated = terms.trim() !== "";
  if (termsStated && !/^public\s+domain\s*,?\s*$/i.test(terms)) return { skip: `the score's terms are not plain “Public Domain” (“${terms}”)` };
  if (/\b(alt|adapt|rev)\.|Alterations|Revisions|Versification|Translatior/i.test(w.footer.Author || "") || ["Alterations", "Revisions", "Versification"].some((k) => k in w.footer)) return { skip: "the words carry an alteration, revision or versification note" };
  if (!w.title) return { skip: "no title" };
  if (!s.lyricLines) return { skip: s.bad };
  if (s.music.length === 0) return { skip: "no first voice" };
  const music = s.music.join(" ");
  if (/!(D\.C\.|D\.S\.|dacapo|dalsegno|fine|coda|segno)!|\|:|:\||\[\d|\|\d|\(\d/i.test(music)) return { skip: "a repeat, D.C./D.S./Fine or triplet in the music" };

  // The words: verse 1 (and the refrain, when the tune has lines for it) under the notes.
  const verse1 = w.blocks.find((b) => b.label === "Verse");
  if (!verse1) return { skip: "no verse 1" };
  const refrain = w.blocks.find((b) => b.label === "Refrain");
  const unknown = w.blocks.find((b) => b.label === "?" || /^(Coda|Introduction)$/i.test(b.label));
  if (unknown) return { skip: "a block of the words is not a verse or refrain" };
  const L = s.lyricLines.length;
  const letters = s.lyricLines.map((l) => l.letter.toUpperCase());
  // Which of the tune's lines each block sits on: its own "@e1" anchor, else verse 1 first and the refrain after it.
  const spans = [{ b: verse1, at: verse1.anchor ? letters.indexOf(verse1.anchor) : 0 }];
  if (refrain && (refrain.anchor || L > verse1.lines.length)) spans.push({ b: refrain, at: refrain.anchor ? letters.indexOf(refrain.anchor) : verse1.lines.length });
  spans.sort((a, b) => a.at - b.at);
  let next = 0;
  const under = [];
  for (const { b, at } of spans) {
    if (at !== next) return { skip: `the tune's ${L} lines of words do not line up with verse 1${refrain ? " and the refrain" : ""} (a block starts at line ${at + 1}, expected ${next + 1})` };
    under.push(...b.lines); next += b.lines.length;
  }
  if (next !== L) return { skip: `the tune has ${L} lines of words, verse 1 ${verse1.lines.length}${refrain ? ` and the refrain ${refrain.lines.length}` : ""}` };
  // Two words on one note ("man-y~a") would print as "‿", which the PDF's font does not have.
  if (under.some((l) => l.includes("~"))) return { skip: "an elision (two words on one note) in the sung lines" };
  const wLines = [];
  for (let i = 0; i < L; i++) {
    const syl = lineSyllables(under[i]);
    const holds = s.lyricLines[i].holds;
    const wanted = syl.reduce((n, x) => n + 1 + x.extra, 0);
    if (wanted !== holds.length) return { skip: `line ${i + 1} (“${plainLine(under[i]).slice(0, 40)}”) has ${wanted} syllables for ${holds.length} placeholders` };
    // A syllable ends a word when the next token is a new word; "_" after it holds the note over the next. A slurred
    // syllable's extra placeholders are held notes ("_") too, each with its own holds from the score.
    const held = (p) => (holds[p] ? " " + "_".repeat(holds[p]).split("").join(" ") : "");
    const out = [];
    let p = 0;
    for (const x of syl) {
      out.push(`${x.t.replace(/_/g, "")}${x.joins ? "-" : ""}${held(p)}`); p++;
      for (let e = 0; e < x.extra; e++) { out.push(`_${held(p)}`); p++; }
    }
    wLines.push(out.join(" "));
  }

  // People and years.
  const authorRaw = w.footer.Author;
  const translatorRaw = w.footer.Translator;
  const composerRaw = (s.head.C || [""])[0];
  const author = personOf(authorRaw), translator = translatorRaw ? personOf(translatorRaw) : null, composer = personOf(composerRaw);
  if (!author) return { skip: `the words' author is not one plain name (“${authorRaw || ""}”)` };
  if (translatorRaw && !translator) return { skip: `the translator is not one plain name (“${translatorRaw}”)` };
  if (!composer) return { skip: `the composer is not one plain name (“${composerRaw}”)` };
  const bookYear = sourcesYear((s.head.Z || []).filter((z) => /^Sources?:/i.test(z)).join(" "));
  // A year the score leaves out may come from freehymns-years.json (looked up, with its source).
  const looked = years[base] || {};
  const authorYear = author.year || (translator ? null : looked.words) || null;
  const translationYear = translator ? translator.year || looked.words || null : null;
  const musicYear = composer.year || looked.music || bookYear;
  // The words in print by: their own year, else (a writer with life dates only) the book the score names.
  const wordsIn = translator ? translationYear : authorYear || bookYear;
  const wordsYear = authorYear;
  const authorOH = datedPerson(author, known, wordsYear || bookYear, undated);
  const translatorOH = translator ? datedPerson(translator, known, translationYear || bookYear, undated) : null;
  const composerOH = datedPerson(composer, known, musicYear, undated);
  if (undated.size) return { skip: `no death year for ${[...undated].join(", ")}`, undated: [...undated] };
  const tuneName = tuneNameOf(w.footer.Tune, (s.head.T || [""])[0]);
  if (!tuneName) return { skip: "no tune name" };
  const title = /[a-z]/.test(w.title) ? w.title.trim() : titleCase(w.title.toLowerCase());

  // The score handed to the Open Hymnal importer's converter: header, the melody voice, the real first verse.
  const hdr = (k) => (s.head[k] || [])[0];
  const abc = [
    "X:1",
    `T:${title}`,
    `C:Words: ${author.name}, ${translator ? authorYear || "" : wordsIn || ""}. ${translator ? `Translation: ${translator.name}, ${translationYear || ""}. ` : ""}Music: '${tuneName}' ${composer.name}, ${musicYear || ""}.`,
    `S:${(s.head.Z || []).filter((z) => /^Sources?:/i.test(z)).map((z) => z.replace(/^Sources?:\s*/i, "")).join(" ")}`,
    `%OHAUTHOR ${authorOH}`,
    ...(translatorOH ? [`%OHTRANSLATOR ${translatorOH}`] : []),
    `%OHCOMPOSER ${composerOH}`,
    `%OHMETRICAL none`,
    `M:${hdr("M")}`, `L:${hdr("L") || "1/1"}`, ...(hdr("Q") ? [`Q:${hdr("Q")}`] : []),
    "V:1", `K:${hdr("K")}`,
    music.replace(/\s+/g, " "),
    `w: ${wLines.join(" ")}`,
  ].join("\n").replace(/^C:(.*)$/m, (m) => `C:${m.slice(2)}\nC:copyright: public domain`);
  let r;
  try { r = convertScore(abc, { base, today }); } catch (e) { return { skip: `the score cannot be read: ${e.message}` }; }
  // The words come from the words file, whole: verse 1 and the refrain as printed, every other verse, no repeated refrain.
  const verses = [];
  let seenRefrain = false;
  for (const b of w.blocks) {
    if (b.label === "Refrain") { if (seenRefrain) continue; seenRefrain = true; verses.push({ label: "Refrain", lines: b.lines.map(plainLine) }); continue; }
    verses.push({ lines: b.lines.map(plainLine) });
  }
  if (verses.some((v) => v.lines.some((l) => !l || /\d|\[|\]|<|>/.test(l)))) return { skip: "the words hold digits or editor's marks" };
  if (r.problems.length) return { skip: r.problems.join("; "), undated: [] , converted: r };
  // Bars, accidentals, the ending: does it look like the tune?
  const notes = r.parsed.notes;
  const out = outsideScale(notes, r.tune.key);
  if (out && out[0] > Math.max(2, Math.round(out[1] * 0.04))) return { skip: `${out[0]} of ${out[1]} notes are outside the key's scale (a transcription slip, or too chromatic to trust)` };
  const last = notes[notes.length - 1];
  const k = loadEngine().parseKey(r.tune.key);
  const finalPc = ((last.pitchMidi % 12) + 12) % 12;
  const tonic = k.tonicPitchClass;
  const fifthOk = false;
  if (finalPc !== tonic && !fifthOk) return { skip: "the tune does not end on its key note" };
  const topics = w.footer.Topic ? [w.footer.Topic] : [];
  const occasion = OCCASION_NAMES.find((o) => o.toLowerCase() === (w.footer.Topic || "").toLowerCase());
  return { r, verses, occasion, topic: w.footer.Topic || null, tuneName, wordsIn, bookYear, composer, author, translator, musicYear, termsStated, looked };
}

// ── The run ─────────────────────────────────────────────────────────────────
const firstLineKeys = (verses) => {
  const w = normalizeTitle((verses[0]?.lines || []).join(" ")).split(" ");
  return [w.slice(0, 5).join(" "), "~" + w.slice(1, 6).join(" ")];
};
/** A spelling-proof key ("Ev'ry"/"Every", "Ris'n"/"Risen", "Savior"/"Saviour"): the letters without vowels, so an elision does not hide a copy. */
const skeleton = (t) => "§" + normalizeTitle(t).replace(/[aeiouy ]/g, "");

export function runImport({ src, today, dryRun = false, max = Infinity, hymnsDir = HYMNS_DIR, tunesDir = TUNES_DIR, reportPath = REPORT_PATH, log = console.log, checkedDates = readCheckedDates(), checkedYears = readCheckedYears() }) {
  const musicFiles = new Map(walk(path.join(src, "music")).filter((f) => f.endsWith(".abc")).map((f) => [path.basename(f, ".abc").toLowerCase(), f]));
  const wordFiles = walk(path.join(src, "en")).filter((f) => f.endsWith(".txt")).sort();
  const hymnsOnSite = fs.readdirSync(hymnsDir).filter((f) => f.endsWith(".json")).map((f) => readJson(path.join(hymnsDir, f)));
  const tunesOnSite = new Map(fs.readdirSync(tunesDir).filter((f) => f.endsWith(".json")).map((f) => [f.replace(/\.json$/, ""), readJson(path.join(tunesDir, f))]));
  const keysOf = (title, also, verses) => [normalizeTitle(title), skeleton(title), ...(also || []).flatMap((t) => [normalizeTitle(t), skeleton(t)]), ...firstLineKeys(verses || []), ...firstLineKeys(verses || []).map((k) => (k.startsWith("~") ? k : skeleton(k)))];
  const have = new Set(hymnsOnSite.flatMap((h) => keysOf(h.title, h.alsoKnownAs, h.verses)));
  have.add("§"); have.add("§~");
  have.delete("~");
  const pieces = path.join(CONTENT_DIR, "pieces");
  if (fs.existsSync(pieces)) for (const f of fs.readdirSync(pieces).filter((f) => f.endsWith(".json"))) { const p = readJson(path.join(pieces, f)); if (p.title) { have.add(normalizeTitle(p.title)); have.add(skeleton(p.title)); } }
  const known = knownPeople([hymnsDir, tunesDir]);
  // Dates looked up by hand fill in only who our own pages do not date.
  for (const [name, d] of Object.entries(checkedDates)) {
    const k = normalizeTitle(name);
    if (!known.get(k)?.died) known.set(k, { ...(known.get(k) || {}), born: d.born, died: d.died, ambiguous: false, ...(d.correctName ? { name: d.correctName } : {}) });
  }
  // The same words under another title or another spelling: the first verses share most of their words.
  const wordSet = (lines) => new Set(normalizeTitle((lines || []).join(" ")).replace(/[aeiouy]/g, "").split(" ").filter((x) => x.length > 1));
  const verseSets = hymnsOnSite.filter((h) => h.verses && h.verses[0]).map((h) => ({ slug: h.title, set: wordSet(h.verses[0].lines) }));
  const similar = (lines) => {
    const a = wordSet(lines);
    if (a.size < 6) return null;
    for (const v of verseSets) { let n = 0; for (const x of a) if (v.set.has(x)) n++; if (n / (a.size + v.set.size - n) >= 0.6) return v.slug; }
    return null;
  };
  const usedSlugs = new Set(hymnsOnSite.map((h) => normalizeTitle(h.title)).length ? fs.readdirSync(hymnsDir).map((f) => f.replace(/\.json$/, "")) : []);
  const tuneSlugs = new Set(tunesOnSite.keys());
  const report = { source: SOURCE_NAME, repository: SOURCE_REPO, date: today, published: [], skipped: [], alreadyOnSite: [], undatedPeople: {} };
  const outHymns = [], outTunes = [];
  const gotSongs = new Set();
  for (const wf of wordFiles) {
    if (outHymns.length >= max) break;
    const base = path.basename(wf, ".txt");
    const words = fs.readFileSync(wf, "utf8");
    const tuneKey = (/^Tune:\s*(.*)$/m.exec(words) || [])[1]?.trim().toLowerCase();
    const mf = musicFiles.get(base.toLowerCase()) || (tuneKey && musicFiles.get(tuneKey));
    if (!mf) { report.skipped.push({ words: base, reason: "no score" }); continue; }
    const wp = parseWords(words);
    const title = wp.title;
    const v1 = wp.blocks.find((b) => b.label === "Verse");
    const keys = keysOf(title, [], v1 ? [{ lines: v1.lines.map(plainLine) }] : []).filter((k) => k && k !== "~" && k !== "§" && k !== "§~");
    const dup = keys.find((k) => have.has(k));
    if (dup) { report.alreadyOnSite.push({ words: base, title }); continue; }
    const like = v1 && similar(v1.lines.map(plainLine));
    if (like) { report.alreadyOnSite.push({ words: base, title, sameWordsAs: like }); continue; }
    const c = convertPair({ base, words, score: fs.readFileSync(mf, "utf8"), known, today, years: checkedYears });
    if (c.skip) {
      report.skipped.push({ words: base, title, reason: c.skip });
      for (const n of c.undated || []) report.undatedPeople[n] = (report.undatedPeople[n] || 0) + 1;
      continue;
    }
    const { r } = c;
    let slug = slugify(r.hymn.title);
    if (usedSlugs.has(slug)) { report.skipped.push({ words: base, title, reason: `the slug ${slug} is taken by another page` }); continue; }
    // A tune we already hold note for note is reused.
    const mine = r.parsed.notes;
    let tuneSlug = null;
    for (const [ts, t] of tunesOnSite) {
      if (!t.melody || tunePublicDomainProblems({ music: t.music, musicPublished: t.musicPublished }).length) continue;
      let p;
      try { p = parseMelody(t.melody, { time: t.time, pickup: t.pickup || 0 }); } catch { continue; }
      if (p.notes.length === mine.length && stepsOf(p.notes) === stepsOf(mine)) { tuneSlug = ts; break; }
    }
    const reused = !!tuneSlug;
    if (!tuneSlug) {
      tuneSlug = slugify(r.tune.name);
      for (let n = 2; tuneSlugs.has(tuneSlug) || outTunes.some((t) => t.slug === tuneSlug); n++) tuneSlug = `${slugify(r.tune.name)}-freehymns${n > 2 ? "-" + n : ""}`;
      const tune = {
        ...r.tune,
        source: SOURCE_NAME,
        sourceUrl: SOURCE_REPO,
        licence: c.termsStated ? SOURCE_LICENCE : SOURCE_LICENCE_BY_DATES,
        reviewNotes: `Imported from the freehymns data set's ABC score of the Cyber Hymnal's transcription (${path.relative(src, mf)}); check the notes against a hymn book you trust, then set "reviewed": true.${!c.composer.year && c.bookYear ? ` The score gives no year for the tune; it was in print by ${c.bookYear}, the year of the book the score names.` : ""}${c.looked.music && !c.composer.year ? ` The tune's year (${c.looked.music}) was looked up: ${c.looked.source}.` : ""}${r.notes.length ? " " + r.notes.join(" ") : ""}`,
        confidence: "imported, unchecked: every automatic check passed",
      };
      outTunes.push({ slug: tuneSlug, data: tune });
      tuneSlugs.add(tuneSlug);
    }
    const hymn = {
      ...r.hymn,
      tune: tuneSlug,
      verses: c.verses,
      ...(c.occasion ? { occasions: [c.occasion] } : {}),
      source: SOURCE_NAME,
      sourceUrl: SOURCE_REPO,
      licence: c.termsStated ? SOURCE_LICENCE : SOURCE_LICENCE_BY_DATES,
      credits: SOURCE_CREDIT,
      importedFrom: `freehymns:${base}`,
    };
    delete hymn.category; delete hymn.topics; delete hymn.metre;
    // Words with no year of their own are in print by the year of the book the score names.
    if (!c.translator && !c.author.year && !c.looked.words) { hymn.textPublishedBy = true; hymn.about = hymn.about.map((x) => x.replace(/, first published in (\d{4})\./, ", in print by $1.")); }
    hymn.description = describe(hymn.title, c.verses.length);
    hymn.about = [hymn.about[0].replace(/This version of the melody and the words comes from the Open Hymnal Project\.$/, "This version of the melody and the words comes from the freehymns data set, which transcribes the Cyber Hymnal's scores.")];
    hymn.description = hymn.description.replace(/ in Tonic Solfa/, " in Tonic Solfa");
    outHymns.push({ slug, data: hymn });
    usedSlugs.add(slug);
    for (const k of keys) have.add(k);
    report.published.push({ slug, words: base, tune: tuneSlug, ...(reused ? { reusedTune: true } : {}) });
  }
  let written = 0;
  const put = (dir, slug, data) => { written++; if (!dryRun) fs.writeFileSync(path.join(dir, slug + ".json"), jsonText(data)); };
  for (const t of outTunes) put(tunesDir, t.slug, t.data);
  for (const h of outHymns) put(hymnsDir, h.slug, h.data);
  report.counts = { published: report.published.length, newTunes: outTunes.length, skipped: report.skipped.length, alreadyOnSite: report.alreadyOnSite.length, wordsFiles: wordFiles.length };
  report.undatedPeople = Object.fromEntries(Object.entries(report.undatedPeople).sort((a, b) => b[1] - a[1]));
  if (!dryRun) fs.writeFileSync(reportPath, jsonText(report));
  log(`${wordFiles.length} words files: ${report.counts.published} published (${report.counts.newTunes} new tunes), ${report.counts.alreadyOnSite} already on the site, ${report.counts.skipped} skipped. ${written} files written${dryRun ? " (dry run: nothing written)" : ""}.`);
  return report;
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const args = process.argv.slice(2);
  const get = (name) => { const i = args.indexOf(name); return i >= 0 ? args[i + 1] : null; };
  const src = get("--src");
  if (!src || !fs.existsSync(src)) { console.error("Usage: node tools/blog/import/freehymns.mjs --src DIR [--date YYYY-MM-DD] [--dry-run] [--max N]"); process.exit(2); }
  const today = get("--date") || new Date().toISOString().slice(0, 10);
  try { runImport({ src: path.resolve(src), today, dryRun: args.includes("--dry-run"), max: get("--max") ? Number(get("--max")) : Infinity }); }
  catch (e) { console.error(`Import failed: ${e.stack || e.message}`); process.exit(1); }
}
