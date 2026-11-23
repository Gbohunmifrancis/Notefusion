/**
 * The app's own code and data, loaded as they ship.
 *
 * Nothing here is a port: the solfa engine (`src/lib/solfa.ts`), the hymn pack's rules (`src/lib/hymnPack.ts`), the
 * letter index, the MusicXML writer, the Night palette (`src/design/theme.ts` `darkColors`), the icon glyphs, the
 * season's costume placement and the cap's drawing are imported straight from `mobile/src`. Node strips the types;
 * `ts-hooks.mjs` adds the `.ts` the app's extensionless imports leave off. The data is the website's hymn pack
 * (`web-site/hymns/pack.json`, what the phone downloads) and the carol pack's parts
 * (`src/NoteFusion.Application/Carols/carol-parts.json`, written by the engine's harmoniser, `harmonise_sheet`, which
 * is what `POST /v1/harmonise` runs when the Result's "Write alto, tenor and bass" is tapped).
 */

import { register } from "node:module";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { pathToFileURL } from "node:url";

register(pathToFileURL(join(import.meta.dirname, "ts-hooks.mjs")).href, import.meta.url);

export const REPO = join(import.meta.dirname, "..", "..", "..", "..");
export const MOBILE = join(REPO, "mobile");
const SRC = join(MOBILE, "src");
const load = (p) => import(pathToFileURL(join(SRC, p)).href);

export const solfa = await load("lib/solfa.ts");
export const hymnPack = await load("lib/hymnPack.ts");
export const letterIndex = await load("lib/letterIndex.ts");
export const musicxml = await load("lib/musicxml.ts");
export const season = await load("lib/season.ts");
export const confidence = await load("lib/confidence.ts");
export const readingLayouts = await load("lib/readingLayouts.ts");
export const theme = await load("design/theme.ts");
export const { ICON_GLYPHS } = await load("design/iconGlyphs.ts");
export const { ART } = await load("components/practice/art/svgs.ts");

/** Night: the app's default mode, `darkColors`. */
export const C = theme.darkColors;

// ─── The pack, as the phone parses it ────────────────────────────────────────

const packText = readFileSync(join(REPO, "web-site", "hymns", "pack.json"), "utf8");
export const PACK = hymnPack.parsePack(packText);
if (!PACK) throw new Error("web-site/hymns/pack.json is not a pack this build can read");

/** HymnsScreen: the season's shelf (Christmas: `carols()`, best known first). */
export const CAROLS = hymnPack.seasonShelf(PACK.hymns, "christmas");

/** HymnsScreen `openings`: `openingLine(deriveSolfa(hymnSheet(h).notes, h.key, h.time).notes)`. */
export function opening(h) {
  return hymnPack.openingLine(solfa.deriveSolfa(hymnPack.hymnSheet(h).notes, h.key, h.time).notes);
}

export const SILENT_NIGHT = PACK.hymns.find((h) => h.slug === "silent-night");
if (!SILENT_NIGHT) throw new Error("the pack has no silent-night");

// ─── Silent Night opened from Hymns (lib/openSheet `resultFromHymn`) ──────────

export function resultFromHymn(h) {
  const sheet = hymnPack.hymnSheet(h);
  const derived = solfa.deriveSolfa(sheet.notes, sheet.key, sheet.timeSignature);
  return {
    key: sheet.key,
    tempo: sheet.tempo,
    timeSignature: sheet.timeSignature,
    notes: derived.notes,
    solfaLines: derived.solfaLines,
    overallConfidence: 1,
    lyrics: sheet.lyrics,
    hymn: sheet.hymn,
  };
}

// ─── The four parts (carol-parts.json), labelled as ResultScreen labels them ──

const carolParts = JSON.parse(
  readFileSync(join(REPO, "src", "NoteFusion.Application", "Carols", "carol-parts.json"), "utf8"),
);
if (carolParts.packVersion !== PACK.version) {
  throw new Error(`carol-parts.json is for pack ${carolParts.packVersion}, the pack is ${PACK.version}: rerun tools/carol_parts.py`);
}

const toEvents = (rows) =>
  rows.map(([pitchMidi, startBeat, durBeats]) => ({ pitchMidi, startBeat, durBeats, degree: 0, solfa: "", octaveMark: "", conf: 1 }));

/** The parts the harmoniser wrote under a carol: `{ soprano: { notes, solfaLines: [] }, … }`. */
export function partsFor(slug) {
  const c = carolParts.carols.find((x) => x.slug === slug);
  if (!c) throw new Error(`no parts for ${slug}`);
  return Object.fromEntries(Object.entries(c.parts).map(([v, rows]) => [v, { notes: toEvents(rows), solfaLines: [] }]));
}

/** ResultScreen `labelPart`, verbatim. */
function labelPart(notes, reference, keyText) {
  const key = solfa.parseKey(keyText);
  if (!key || notes.length === 0) return [...notes];
  const pc = solfa.dohPitchClass(key);
  const refDoh = solfa.referenceDoh(reference.map((n) => n.pitchMidi), pc, key.mode);
  const flags = solfa.ascendingFlags(notes.map((n) => n.pitchMidi), pc);
  return notes.map((n, i) => ({ ...n, ...solfa.syllable(n.pitchMidi, pc, refDoh, flags[i]) }));
}

/** ResultScreen `partLines`, verbatim. */
function partLines(name, part, reference, keyText, timeSignature) {
  if (part.solfaLines.length > 1) return part.solfaLines;
  const key = solfa.parseKey(keyText);
  if (!key || part.notes.length === 0) return [];
  const labelled = labelPart(part.notes, reference, keyText);
  return solfa.renderSolfaLines(
    labelled,
    `${solfa.dohHeader(solfa.dohPitchClass(key))} · ${name[0].toUpperCase()}${name.slice(1)}`,
    timeSignature,
  );
}

const VOICES = ["soprano", "alto", "tenor", "bass"];

/** ResultScreen `partsView`: each voice and its solfa lines, the soprano's notes the reference (`partReference`). */
export function partsView(parts, melody, key, timeSignature) {
  const reference = solfa.partReference(parts, melody);
  return VOICES.filter((v) => parts[v]).map((name) => ({
    name,
    lines: partLines(name, parts[name], reference, key, timeSignature),
  }));
}

/** ResultScreen `barCountOf`. */
export function barCountOf(notes, timeSignature) {
  if (notes.length === 0) return 0;
  const [num, den] = timeSignature.split("/").map(Number);
  const barBeats = num && den ? (num * 4) / den : 4;
  const end = Math.max(...notes.map((n) => n.startBeat + Math.max(0, n.durBeats)));
  return Math.max(1, Math.ceil(end / barBeats - 1e-9));
}

/** lib/synth `voicesWav`'s length: the last note's end at the tempo, plus RELEASE_SEC (0.35), no count-in. */
export function audioSeconds(notes, tempoBpm) {
  const end = Math.max(...notes.map((n) => n.startBeat + Math.max(0, n.durBeats)));
  return end * (60 / Math.max(tempoBpm, 30)) + 0.35;
}

/** usePractice `formatTime`. */
export function formatTime(totalSeconds) {
  if (!Number.isFinite(totalSeconds) || totalSeconds < 0) return "0:00";
  const mins = Math.floor(totalSeconds / 60);
  const secs = Math.floor(totalSeconds % 60);
  return `${mins}:${secs.toString().padStart(2, "0")}`;
}

// ─── The cap (components/season/Costume.tsx `MarkCostume`) ────────────────────

export const MARK_W = 331;
export const MARK_H = 438;

/** Costume.tsx `drawing("season-cap")`: the cap's own drawing, its brim's middle moved to (0, 0). */
export function capDrawing() {
  const inner = ART["season-cap"].replace(/^<svg[^>]*>/, "").replace(/<\/svg>$/, "");
  return `<g transform='translate(-100 -125)'>${inner}</g>`;
}

/**
 * The cap as `MarkCostume` lays it over a mark `height` px tall: an <svg> to place at (-PAD_LEFT·s, -PAD_TOP·s) from
 * the mark's top left, `width` × `height` px.
 */
export function markCap(height) {
  const PAD_TOP = 170;
  const PAD_LEFT = 50;
  const s = height / MARK_H;
  const w = (MARK_W + PAD_LEFT) * s;
  const h = (MARK_H + PAD_TOP) * s;
  const svg =
    `<svg xmlns='http://www.w3.org/2000/svg' width='${w}' height='${h}' viewBox='${-PAD_LEFT} ${-PAD_TOP} ${MARK_W + PAD_LEFT} ${MARK_H + PAD_TOP}'>` +
    `<g transform='${season.costumeOnMark("cap", height)}'>${capDrawing()}</g></svg>`;
  return { svg, left: -PAD_LEFT * s, top: -PAD_TOP * s, width: w, height: h };
}

export const MARK_PNG = join(MOBILE, "assets", "brand", "mark.png");
export const ICON_PNG = join(MOBILE, "assets", "icon.png");
