/**
 * The Solfa lead sheet as text: chords above, the solfa in the middle and the lyric below, a syllable a line,
 * so a choir can sing from it without the staff. The same three rows the web lead sheet prints
 * (web-site/assets/lead-sheet.js), from the same note data: the tune's cells (lib/choir `hymnRows`), the chord
 * row and the words under it. A sheet with no chords still gets solfa and words, and one with no words still
 * gets solfa. The lines are plain text in a monospace face, kept short enough to read on a phone: four bars a
 * line, else two, else one, so a long hymn verse never runs off the edge.
 *
 * No imports of the app: the tests run on Node's own type stripping.
 */

import { hymnRows, type HymnCell } from "./choir.ts";
import { divisionsFor, dohHeader, dohPitchClass, parseKey } from "./solfa.ts";
import type { ChordSymbol, NoteEvent } from "../api/types.ts";

/** A line this wide still fits the share sheet's text view and the PDF's mono face. */
export const LEAD_SHEET_MAX_CHARS = 88;

/** Quarter-note beats per bar; mirrors solfa.ts. */
function beatsPerBar(timeSignature: string): number {
  const [num, den] = timeSignature.split("/").map(Number);
  if (!num || !den) return 4;
  return (num * 4) / den;
}

function pad(text: string, width: number): string {
  return text + " ".repeat(Math.max(0, width - text.length));
}

interface PlacedChord {
  symbol: string;
  solfa: string;
  held: boolean;
}

/**
 * The lead sheet as text lines: the key header first, then a system per row of bars, each with the chord symbols
 * over the solfa and the words under it, every cell padded so the three rows line up column for column. A system
 * is four bars, two, or one, whichever fits: a phrase is two or four bars, so a line never ends mid-phrase.
 */
export function leadSheetLines(args: {
  notes: readonly NoteEvent[];
  lyrics: string;
  chords: readonly ChordSymbol[] | null;
  timeSignature: string;
  key: string;
}): string[] {
  const { notes, lyrics, chords, timeSignature, key } = args;
  if (notes.length === 0) return [];
  const divisions = divisionsFor(notes);
  const cellBeats = 1 / divisions;
  const barBeats = beatsPerBar(timeSignature);
  const cellsPerBar = Math.max(1, Math.round(barBeats * divisions));
  const words = lyrics.trim();
  const rows = hymnRows(notes, words, timeSignature, 4, divisions);
  const bars: HymnCell[][] = rows.flat();
  // Bars run on past the tune, blank, while the chords do, as the web's chord grid lays them (assets/chords.js
  // `grid`): a chord after the last note gets a bar of its own, never piled onto the tune's last cell.
  let chordsEnd = 0;
  for (const ch of chords ?? []) chordsEnd = Math.max(chordsEnd, ch.startBeat + Math.max(0, ch.durBeats));
  while (bars.length < Math.ceil(chordsEnd / barBeats - 1e-9)) {
    bars.push(Array.from({ length: cellsPerBar }, () => ({ solfa: "_", lyric: "" })));
  }
  const totalCells = bars.length * cellsPerBar;
  if (totalCells === 0) return [];

  // Each chord on the cell its beat falls in; a bar that opens while a chord is still sounding repeats it,
  // marked held, so every bar can be read on its own.
  const placed: (PlacedChord | null)[] = Array.from({ length: totalCells }, () => null);
  const ordered = [...(chords ?? [])].sort((a, b) => a.startBeat - b.startBeat);
  for (const ch of ordered) {
    const at = Math.min(totalCells - 1, Math.max(0, Math.round(ch.startBeat / cellBeats)));
    const was = placed[at];
    placed[at] = was
      ? { symbol: `${was.symbol} ${ch.symbol}`, solfa: `${was.solfa} ${ch.solfa}`, held: false }
      : { symbol: ch.symbol, solfa: ch.solfa, held: false };
  }
  for (let b = 0; b < bars.length; b++) {
    const first = b * cellsPerBar;
    if (placed[first]) continue;
    const start = b * barBeats;
    for (let k = ordered.length - 1; k >= 0; k--) {
      const ch = ordered[k]!;
      if (ch.startBeat < start - 1e-6) {
        if (ch.startBeat + ch.durBeats > start + 1e-6) {
          placed[first] = { symbol: ch.symbol, solfa: ch.solfa, held: true };
        }
        break;
      }
    }
  }

  const hasChords = (chords ?? []).length > 0;
  const parsed = parseKey(key);
  const header = parsed ? dohHeader(dohPitchClass(parsed)) : "";

  function build(perLine: number): string[] {
    const out: string[] = [];
    for (let r = 0; r < bars.length; r += perLine) {
      const chunk = bars.slice(r, r + perLine);
      let sym = "";
      let sol = "";
      let tune = "";
      let wordRow = "";
      chunk.forEach((bar, bi) => {
        sym += "  ";
        sol += "  ";
        tune += "| ";
        wordRow += "  ";
        bar.forEach((cell, ci) => {
          const chord = placed[(r + bi) * cellsPerBar + ci] ?? null;
          const s = chord ? (chord.held ? `(${chord.symbol})` : chord.symbol) : "";
          const root = chord && !chord.held ? chord.solfa : "";
          const w = Math.max(s.length, root.length, cell.solfa.length, words ? cell.lyric.length : 0, 2) + 1;
          sym += pad(s, w);
          sol += pad(root, w);
          tune += pad(cell.solfa, w);
          wordRow += pad(words ? cell.lyric : "", w);
        });
      });
      tune += "|";
      if (hasChords) out.push(sym.replace(/\s+$/, ""), sol.replace(/\s+$/, ""));
      out.push(tune);
      if (words) out.push(wordRow.replace(/\s+$/, ""));
      out.push("");
    }
    return out;
  }

  let made = build(4);
  const widest = (lines: string[]): number => lines.reduce((m, l) => Math.max(m, l.length), 0);
  if (widest(made) > LEAD_SHEET_MAX_CHARS) made = build(2);
  if (widest(made) > LEAD_SHEET_MAX_CHARS) made = build(1);
  // A key that cannot be read names no doh: no header line rather than an empty one.
  return header ? [header, ...made] : made;
}
