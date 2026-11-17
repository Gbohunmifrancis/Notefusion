// The Christmas carol pack's four parts (soprano, alto, tenor, bass), as the API embeds them
// (src/NoteFusion.Application/Carols/carol-parts.json, made by server/tools/carol_parts.py), for the carols' hymn pages:
// Silent Night, the pack's free carol, shows all four in Tonic Solfa; every other carol in the pack says its parts are there.
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { engineGrid, toLines } from "./solfa.mjs";
import { gridHtml } from "./grid-html.mjs";
import { escapeHtml } from "./util.mjs";

const PARTS_FILE = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../../../src/NoteFusion.Application/Carols/carol-parts.json");

/** The carol free to anyone (CarolCatalogue.FreeSlug): its parts are shown in full. */
export const FREE_CAROL = "silent-night";

export const VOICES = [["soprano", "Soprano"], ["alto", "Alto"], ["tenor", "Tenor"], ["bass", "Bass"]];

/** The pack's carols by slug; empty when the file is not there (a checkout without the API). */
export function carolsBySlug(file = PARTS_FILE) {
  if (!fs.existsSync(file)) return new Map();
  const data = JSON.parse(fs.readFileSync(file, "utf8"));
  return new Map((data.carols || []).map((c) => [c.slug, c]));
}

const notesOf = (part) => part.map(([pitchMidi, startBeat, durBeats]) => ({ pitchMidi, startBeat, durBeats }));

/**
 * Each part's bars in hymn-book lines, every part labelled from the soprano's doh, so the four line up bar for bar:
 * [{ voice, name, lines }], the doh header beside them.
 */
export function partLines(carol, { lineBars = 4 } = {}) {
  const soprano = notesOf(carol.parts.soprano);
  let header = "";
  const parts = VOICES.filter(([v]) => carol.parts[v]?.length).map(([voice, name]) => {
    const grid = engineGrid({ notes: notesOf(carol.parts[voice]), time: carol.time, pickup: carol.pickup }, { key: carol.key, ref: soprano });
    header = grid.header;
    return { voice, name, lines: toLines(grid.bars, { lineBars, pickup: carol.pickup ? 1 : 0 }) };
  });
  return { header, parts };
}

/** The four parts as a hymn book prints them: a line at a time, the parts stacked under each other. */
export function partsHtml(carol) {
  const { header, parts } = partLines(carol);
  const lineCount = Math.max(...parts.map((p) => p.lines.length));
  const systems = Array.from({ length: lineCount }, (_, i) => `<div class="parts-system">
${parts.filter((p) => p.lines[i]).map((p) => `  <div class="parts-row"><span class="parts-voice" title="${p.name}">${p.name[0]}</span>${gridHtml([p.lines[i]], { words: false })}</div>`).join("\n")}
</div>`);
  return `<div class="solfa-head"><span class="doh">${escapeHtml(header)}</span><span class="time">${escapeHtml(carol.time)}</span></div>
<div class="hymn-grid parts-grid">
${systems.join("\n")}
</div>`;
}
