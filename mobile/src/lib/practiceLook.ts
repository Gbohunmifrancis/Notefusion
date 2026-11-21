/**
 * The Practice tab's quiet look (the unslopped redesign): the words and shapes its cards are drawn from, kept pure so
 * they are tested. The drill as a line from a hymn book (`| m :r | d :– ||`), the unit's modulator column (the rungs
 * of the scale it sings, a semitone apart in height), the unit card's rows, the quests' and a mode path's lines, and
 * the count a number tweens through. Nothing here reads the clock or the network.
 */

import type { DailyQuests, Drill, NoteEvent } from "../api/types";

// ── The drill as a hymn-book line ───────────────────────────────────────────

/** One piece of the line: the bar and beat marks as plain text, a syllable with the index of its note. */
export interface LinePart {
  text: string;
  note: number | null;
}

/** Past this the line would not sit on one row of a phone: the card shows the syllables spaced instead. */
export const HYMN_LINE_MAX = 44;

type LineNote = Pick<NoteEvent, "startBeat" | "durBeats" | "solfa" | "octaveMark">;

/**
 * The drill's notes in Curwen's way, as a hymn book prints a line: `| m :r | d :– ||`. Each beat after a bar's first
 * opens with `:`, a note starting half a beat in with `.`, a held beat is `–`, the last bar ends `||`. Null when the
 * notes do not sit on eighths, two start together, the metre is not in quarter beats, or the line would be too long
 * (`HYMN_LINE_MAX`): the card then shows the syllables spaced.
 */
export function hymnLine(notes: readonly LineNote[], timeSignature: string): LinePart[] | null {
  if (notes.length === 0) return null;
  const m = /^(\d+)\s*\/\s*(\d+)$/.exec(timeSignature.trim());
  const perBar = m ? Number(m[1]) : 4;
  if (m && Number(m[2]) !== 4) return null;
  if (!(perBar >= 1 && perBar <= 6)) return null;
  const order = notes.map((n, i) => ({ n, i })).sort((a, b) => a.n.startBeat - b.n.startBeat);
  const cellOf = new Map<number, number>();
  for (const { n, i } of order) {
    const cell = n.startBeat * 2;
    if (n.startBeat < 0 || Math.abs(cell - Math.round(cell)) > 0.01 || cellOf.has(Math.round(cell))) return null;
    cellOf.set(Math.round(cell), i);
  }
  const ends = notes.map((n) => n.startBeat + Math.max(0, n.durBeats));
  const bars = Math.max(1, Math.ceil(Math.max(...ends) / perBar - 1e-9));
  const sounding = (cell: number) => notes.some((n, i) => n.startBeat * 2 < cell - 0.01 && ends[i]! * 2 > cell + 0.01);
  const syl = (i: number) => `${notes[i]!.solfa}${notes[i]!.octaveMark}`;

  const parts: LinePart[] = [{ text: "| ", note: null }];
  for (let b = 0; b < bars; b++) {
    for (let k = 0; k < perBar; k++) {
      const cell = (b * perBar + k) * 2;
      if (k > 0) parts.push({ text: " :", note: null });
      const first = cellOf.get(cell);
      if (first != null) parts.push({ text: syl(first), note: first });
      else parts.push({ text: sounding(cell) ? "–" : " ", note: null });
      const second = cellOf.get(cell + 1);
      if (second != null) {
        parts.push({ text: " .", note: null });
        parts.push({ text: syl(second), note: second });
      }
    }
    parts.push({ text: b < bars - 1 ? " | " : " ||", note: null });
  }
  return parts.map((p) => p.text).join("").length > HYMN_LINE_MAX ? null : parts;
}

// ── The modulator column ────────────────────────────────────────────────────

/** Each syllable's semitones above doh (tonic solfa hymn-book conventions: up de re fe se le, down ra ma sa la ta). */
const SEMITONES: Record<string, number> = {
  d: 0, de: 1, ra: 1, r: 2, re: 3, ma: 3, m: 4, f: 5, fe: 6, sa: 6, s: 7, se: 8, la: 8, l: 9, le: 10, ta: 10, t: 11,
};
const DIATONIC: readonly [string, number][] = [["d", 0], ["r", 2], ["m", 4], ["f", 5], ["s", 7], ["l", 9], ["t", 11]];

function octaves(mark: string): number {
  let n = 0;
  for (const ch of mark) n += ch === "'" ? 1 : ch === "," ? -1 : 0;
  return n;
}

export interface Rung {
  /** The syllable with its octave mark: "s", "t,", "d'". */
  label: string;
  /** Sung in this drill. */
  lit: boolean;
  /** Semitones under the top rung: the column's spacing, so me–fah and te–doh sit closer than the rest. */
  below: number;
}

/** The fewest rungs the column shows, so a three-note drill still reads as a ladder. */
export const MIN_RUNGS = 6;

/**
 * The modulator column for a drill, top to bottom: the scale's steps the notes span, one more below and above, then
 * more above up to `MIN_RUNGS`, each lit when a note sings it. `m r d` gives s f m r d t, with m r d lit. Empty when
 * no note's syllable is one the engine writes.
 */
export function modulatorRungs(notes: readonly Pick<NoteEvent, "pitchMidi" | "solfa" | "octaveMark">[]): Rung[] {
  const known = notes.filter((n) => SEMITONES[n.solfa] != null);
  if (known.length === 0) return [];
  const first = known[0]!;
  const doh = first.pitchMidi - SEMITONES[first.solfa]! - 12 * octaves(first.octaveMark);
  const rels = known.map((n) => n.pitchMidi - doh);
  const lo = Math.min(...rels);
  const hi = Math.max(...rels);
  const steps: number[] = [];
  for (let o = -3; o <= 3; o++) for (const [, s] of DIATONIC) steps.push(o * 12 + s);
  const under = steps.filter((s) => s < lo);
  const over = steps.filter((s) => s > hi);
  const chosen = steps.filter((s) => s >= lo && s <= hi);
  if (under.length) chosen.unshift(under[under.length - 1]!);
  for (const s of over) {
    if (chosen.length >= MIN_RUNGS && chosen[chosen.length - 1]! > hi) break;
    chosen.push(s);
  }
  const top = chosen[chosen.length - 1]!;
  return chosen.reverse().map((rel) => {
    const o = Math.floor(rel / 12);
    const name = DIATONIC.find(([, s]) => s === rel - o * 12)![0];
    return { label: name + (o > 0 ? "'".repeat(o) : ",".repeat(-o)), lit: rels.includes(rel), below: top - rel };
  });
}

// ── The unit card ───────────────────────────────────────────────────────────

/** "Grade 1 · Unit 1 of 3" over the unit's title, in sentence case. Null for a drill with no place on a path. */
export function unitHeading(drill: Pick<Drill, "grade" | "unit" | "title" | "unitIndex" | "unitCount">): { meta: string; title: string } | null {
  if (!drill.grade) return null;
  const unit = drill.unitIndex > 0 ? ` · Unit ${drill.unitIndex}${drill.unitCount > 0 ? ` of ${drill.unitCount}` : ""}` : "";
  return { meta: `${drill.grade}${unit}`, title: drill.unit || drill.title };
}

/** The drill's syllables spaced, as the row under its title and the card's fallback: "m r d". */
export function syllables(notes: readonly Pick<NoteEvent, "solfa" | "octaveMark">[]): string {
  return notes.map((n) => `${n.solfa}${n.octaveMark}`).join(" ");
}

/** A row of the unit card: the drill on screen by its title and notes, the others by their place. */
export function drillRow(
  stop: { kind: "done" | "current" | "locked" | "chest"; index: number },
  drill: Pick<Drill, "title" | "notes">,
): { title: string; line: string } {
  if (stop.kind === "current") return { title: drill.title, line: syllables(drill.notes) };
  return { title: `Drill ${stop.index}`, line: stop.kind === "done" ? "Done" : "Locked" };
}

const ORDINALS = ["first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth"];

/** The chest's line at the unit's end: "Unit chest after the third drill". */
export function chestAfter(drillCount: number): string {
  const n = ORDINALS[drillCount - 1];
  return n ? `Unit chest after the ${n} drill` : `Unit chest after drill ${drillCount}`;
}

/** "Drill 1 of 3" beside the drill's thin bar; null without a place. */
export function drillOf(drill: Pick<Drill, "drillIndex" | "drillCount">): string | null {
  return drill.drillIndex > 0 && drill.drillCount > 0 ? `Drill ${drill.drillIndex} of ${drill.drillCount}` : null;
}

// ── The day's quests ────────────────────────────────────────────────────────

/** "1 of 3 done" beside the heading. */
export function questsDone(quests: Pick<DailyQuests, "quests">): string {
  return `${quests.quests.filter((q) => q.done).length} of ${quests.quests.length} done`;
}

/** The chest that leads the card: what opens it, or that it opened. */
export function chestLead(quests: Pick<DailyQuests, "chestOpened" | "chestXp" | "quests">): { title: string; line: string } {
  if (quests.chestOpened) return { title: "Chest opened", line: `+${quests.chestXp} XP today. New quests tomorrow.` };
  const all = quests.quests.length === 3 ? "all three" : `all ${quests.quests.length}`;
  return { title: "Open today's chest", line: `Finish ${all} for +${quests.chestXp} XP` };
}

// ── A mode's path ───────────────────────────────────────────────────────────

/** The path screen's line under the mode's name: "Hear a rhythm, clap it back · 0 of 15 stars". */
export function pathSubtitle(subtitle: string, path: { stars: number; maxStars: number }): string {
  const stars = `${path.stars} of ${path.maxStars} stars`;
  return subtitle ? `${subtitle} · ${stars}` : stars;
}

/** "Unit 1 · Steady beats"; just "Unit 1" when the unit is named after the mode (never the mode's name twice). */
export function modeUnitTitle(unitTitle: string, index: number, modeTitle: string): string {
  const same = !unitTitle || unitTitle.trim().toLowerCase() === modeTitle.trim().toLowerCase();
  return same ? `Unit ${index + 1}` : `Unit ${index + 1} · ${unitTitle}`;
}

const COUNTS = ["", "it", "both", "all three", "all four", "all five", "all six", "all seven", "all eight"];

/** The trophy row at a unit's end: what opens the next, or that it is done. */
export function unitTrophyLine(unit: { complete: boolean; stops: readonly unknown[] }, index: number, unitCount: number): string {
  if (unit.complete) return `Unit ${index + 1} done`;
  const n = COUNTS[unit.stops.length] ?? `all ${unit.stops.length}`;
  return index + 1 < unitCount ? `Star ${n} to open Unit ${index + 2}` : `Star ${n} to finish the path`;
}

/** A stop's quiet line: its best mark, or not tried. */
export function stopLine(stop: { best: number | null; state: string }): string {
  if (stop.state === "locked" || stop.state === "jump") return "Locked";
  return stop.best == null ? "Not tried yet" : `Best ${stop.best}`;
}

// ── A number on its way ─────────────────────────────────────────────────────

/** The count shown `t` (0–1) of the way from one number to another, easing out so it settles on the new one. */
export function countAt(from: number, to: number, t: number): number {
  const k = t <= 0 ? 0 : t >= 1 ? 1 : 1 - Math.pow(1 - t, 3);
  return Math.round(from + (to - from) * k);
}
