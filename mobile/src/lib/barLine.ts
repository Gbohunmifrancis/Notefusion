/**
 * Move the bar line (free, every owner): where bar 1 starts and how many beats a bar holds. A sheet keeps no bar
 * offset of its own: as the worker writes a pickup, bar lines fall at beat 0, one bar, two bars…, and the first note
 * sits somewhere in the first bar (at 0 the tune starts on bar 1, later it starts with a pickup). Moving the bar line
 * moves every note, part note and chord by one and the same number of beats, and the recording's beat clock with them
 * so the backing stays in step; the solfa, the staff and the PDF are then barred again from the same notes. A move
 * always leaves the first note in the first bar: no empty bar before the tune, no note before its start.
 *
 * A line-for-line copy of the web's `web-site/assets/bar-line.js` (the same tests: barLine.test.ts ↔
 * web-site/tests/bar-line.test.mjs); the API checks the move it is sent (src/NoteFusion.Core/Notation/BarLine.cs,
 * `PUT /api/library/{id}/bar-line`) and moves the stored clock the same way. Pure and import-free.
 */

/** The meters a sheet may be barred in (the Result's meter chips). */
export const METERS = ["4/4", "3/4", "2/4", "6/8", "12/8"] as const;
/** The steps the bar line moves by, in beats: half a beat and a whole one. */
export const STEPS = [0.5, 1] as const;
const EPS = 1e-6;

/** A note, part note or chord as the move needs it. */
export interface Placed {
  startBeat: number;
}

/** The recording's clock, as lib/backingClock reads it. */
export interface MovableClock {
  tempo: number;
  beatOriginSec?: number | null;
  beatTimesSec?: readonly number[] | null;
}

function round(n: number): number {
  return Math.round(n * 1e6) / 1e6;
}

/** Quarter-note beats in a bar ("6/8" is three, "12/8" six); 4 when it cannot be read. */
export function beatsPerBar(ts: string | null | undefined): number {
  const p = String(ts || "4/4").split("/").map(Number);
  return p[0]! > 0 && p[1]! > 0 ? (p[0]! * 4) / p[1]! : 4;
}

/** Where the first note starts, in beats (0 with none). */
function firstBeat(notes: readonly Placed[] | null | undefined): number {
  let first = Infinity;
  for (const n of notes ?? []) if (n && Number.isFinite(n.startBeat) && n.startBeat < first) first = n.startBeat;
  return first === Infinity ? 0 : first;
}

/**
 * The beats every note moves when the bar line moves `later` beats (negative: earlier) in `ts`: minus `later`,
 * then whole bars more or less so the first note stays in the first bar.
 */
export function moveFor(notes: readonly Placed[] | null | undefined, ts: string, later: number): number {
  return settle(notes, ts, -(later || 0));
}

/** `by` beats, then whole bars more or less so the first note sits in the first bar of `ts`. */
function settle(notes: readonly Placed[] | null | undefined, ts: string, by: number): number {
  if (!notes || !notes.length) return 0;
  const bar = beatsPerBar(ts);
  const at = firstBeat(notes) + by;
  return round(by - Math.floor(at / bar + EPS) * bar) || 0;
}

/** The beats of the tune before bar 1 (its pickup); 0 when bar 1 starts on the first note. */
export function pickupBeats(notes: readonly Placed[] | null | undefined, ts: string): number {
  if (!notes || !notes.length) return 0;
  const bar = beatsPerBar(ts);
  const first = firstBeat(notes);
  const phase = round(first - Math.floor(first / bar + EPS) * bar);
  return phase < EPS ? 0 : round(bar - phase);
}

/** A number of beats in words: "½ beat", "1 beat", "1½ beats", "¾ beat". */
export function beats(n: number): string {
  const whole = Math.floor(n + EPS);
  const rest = round(n - whole);
  const part = rest === 0.5 ? "½" : rest === 0.25 ? "¼" : rest === 0.75 ? "¾" : "";
  const text = (whole || !part ? String(whole) : "") + part;
  return text + (n > 1 + EPS ? " beats" : " beat");
}

/** What the sheet's first bar is, in words: "Bar 1 starts on the first note." or "The tune starts ½ beat before bar 1." */
export function describe(notes: readonly Placed[] | null | undefined, ts: string): string {
  const p = pickupBeats(notes, ts);
  return p ? `The tune starts ${beats(p)} before bar 1.` : "Bar 1 starts on the first note.";
}

/** Each note `d` beats later (a copy; the same notes when d is 0). */
export function shiftNotes<T extends Placed>(notes: readonly T[] | null | undefined, d: number): T[] {
  return (notes ?? []).map((n) => (d ? { ...n, startBeat: round(n.startBeat + d) } : n));
}

/** The parts moved the same way; their solfa lines are dropped so every view bars them afresh. */
export function shiftParts<T extends Partial<Record<string, PartLike | null>>>(parts: T | null | undefined, d: number): T | null | undefined {
  if (!parts) return parts;
  const out: Partial<Record<string, PartLike | null>> = {};
  for (const k of Object.keys(parts)) {
    const p = parts[k];
    out[k] = p ? { ...p, notes: shiftNotes(p.notes ?? [], d), solfaLines: [] } : p;
  }
  return out as T;
}

/**
 * The beats that keep a pickup as long in `to` as it was in `from` (a half-beat upbeat stays a half beat in 3/4), or
 * bar 1 on the first note when there was none; a pickup a whole bar of `to` or longer keeps only what is over.
 */
function keepPickup(notes: readonly Placed[] | null | undefined, from: string, to: string): number {
  if (!notes || !notes.length) return 0;
  const bar = beatsPerBar(to);
  const p = round(pickupBeats(notes, from) % bar);
  return round((p > EPS ? bar - p : 0) - firstBeat(notes));
}

/** Where notation beat `beat` falls in the recording (the backing clock's own mapping, lib/backingClock). */
function timeOf(beat: number, times: readonly number[]): number {
  const last = times.length - 1;
  if (beat <= 0) return times[0]! + beat * (times[1]! - times[0]!);
  if (beat >= last) return times[last]! + (beat - last) * (times[last]! - times[last - 1]!);
  const i = Math.floor(beat);
  return times[i]! + (beat - i) * (times[i + 1]! - times[i]!);
}

function usable(times: readonly number[] | null | undefined): times is readonly number[] {
  if (!times || times.length < 2) return false;
  for (let i = 0; i < times.length; i++) if (!Number.isFinite(times[i]!) || (i > 0 && !(times[i]! > times[i - 1]!))) return false;
  return true;
}

/**
 * The recording's clock for notes moved `d` beats: notation beat j now is what beat j − d was. Beat times are read
 * again on the same mapping, as many as the notes need; without them beat 0 moves by the tempo's beats.
 */
export function moveClock(
  clock: MovableClock,
  d: number,
): { beatOriginSec: number | null | undefined; beatTimesSec: readonly number[] | null | undefined } {
  const origin = clock.beatOriginSec;
  const times = clock.beatTimesSec;
  if (!d) return { beatOriginSec: origin, beatTimesSec: times };
  const spb = 60 / (Number.isFinite(clock.tempo) && clock.tempo > 0 ? clock.tempo : 120);
  if (!usable(times)) {
    return { beatOriginSec: typeof origin === "number" && Number.isFinite(origin) ? round(origin - d * spb) : origin, beatTimesSec: times };
  }
  const count = Math.max(2, Math.ceil(times.length - 1 + d - EPS) + 1);
  const moved: number[] = [];
  for (let j = 0; j < count; j++) moved.push(round(timeOf(j - d, times)));
  return { beatOriginSec: moved[0], beatTimesSec: moved };
}

/** A part as the parts carry it: its notes, and the solfa lines a move drops. */
export interface PartLike {
  notes: readonly Placed[];
  solfaLines?: readonly string[];
}

export interface BarSheet<N extends Placed, T extends Partial<Record<string, PartLike | null>>, C extends Placed> {
  notes: readonly N[];
  timeSignature: string;
  tempo: number;
  parts?: T | null;
  chords?: readonly C[] | null;
  beatOriginSec?: number | null;
  beatTimesSec?: readonly number[] | null;
}

/**
 * The sheet barred again: in `meter` (its own when none is named; its pickup kept as long as it was) with the bar line
 * `later` beats later (negative: earlier). The answer has the sheet's fields moved, `move` (the beats every note moved,
 * which the API is sent) and `changed`.
 */
export function apply<N extends Placed, T extends Partial<Record<string, PartLike | null>>, C extends Placed>(
  sheet: BarSheet<N, T, C>,
  later: number,
  meter?: string,
) {
  const was = sheet.timeSignature || "4/4";
  const ts = meter || was;
  const d = settle(sheet.notes, ts, -(later || 0) + (ts !== was ? keepPickup(sheet.notes, was, ts) : 0));
  const changed = d !== 0 || ts !== sheet.timeSignature;
  const clock = moveClock({ tempo: sheet.tempo, beatOriginSec: sheet.beatOriginSec, beatTimesSec: sheet.beatTimesSec }, d);
  return {
    move: d,
    changed,
    timeSignature: ts,
    notes: shiftNotes(sheet.notes, d),
    parts: changed ? shiftParts(sheet.parts, d) : sheet.parts,
    chords: sheet.chords ? shiftNotes(sheet.chords, d) : sheet.chords,
    beatOriginSec: clock.beatOriginSec,
    beatTimesSec: clock.beatTimesSec,
  };
}
