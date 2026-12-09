/**
 * The practice groove under the sheet: the phone's copy of the web's `web-site/assets/groove.js` (same tests), and
 * `grooveAt`, which the phone's looping player follows.
 *
 * A groove is a percussion loop of `bars` whole bars fitted to `grooveBpm`, its first beat its bar 1. Under the sheet it
 * plays on the clock the notes play on (lib/backingClock `audioTimeOfBeat`: the song's own beat times when the sheet has
 * them, else steady at the sheet's tempo from beatOriginSec), its bar 1 on the sheet's bar 1 (notation beat 0) and every
 * pass after it on the bar line `bars` bars on. A pass is read `rate` times as fast as it was made: the groove's length at
 * its own tempo over the time the sheet gives those bars. Nothing plays under a pickup.
 *
 * The web starts each pass on its bar line; the phone loops the file natively and keeps it where `grooveAt` says
 * (components/result/useBacking with `wrapSec`), moving its rate pass by pass on a song that keeps its beat times.
 */
import { audioTimeOfBeat, beatOfAudioTime, type BeatClock } from "./backingClock.ts";

const EPS = 1e-9;

export interface GrooveOpts extends BeatClock {
  meter: string;
  bars: number;
  grooveBpm: number;
}

export interface GroovePass {
  /** The sheet's beat the pass starts on (a bar line). */
  beat: number;
  /** Where that falls in the song, in seconds. */
  atSec: number;
  /** How fast the loop's file is read for this pass. */
  rate: number;
}

export function beatsPerBar(meter: string | null | undefined): number {
  const top = parseInt(String(meter || "4/4").split("/")[0]!, 10);
  return Number.isFinite(top) && top > 0 ? top : 4;
}

/** The loop's length in the sheet's beats. */
export function loopBeats(opts: { bars: number; meter: string }): number {
  return Math.max(0, Math.round(Number(opts.bars) || 0)) * beatsPerBar(opts.meter);
}

/** The loop's file length, in its own seconds. */
export function loopSeconds(opts: { bars: number; meter: string; grooveBpm: number }): number {
  const bpm = Number(opts.grooveBpm);
  return bpm > 0 ? (loopBeats(opts) * 60) / bpm : 0;
}

function clockOf(opts: BeatClock): BeatClock {
  return { tempo: opts.tempo, beatOriginSec: opts.beatOriginSec || 0, beatTimesSec: opts.beatTimesSec || null };
}

/**
 * Every pass that sounds in [fromBeat, toBeat): a pass already under way at fromBeat comes first; none before bar 1.
 */
export function loopStarts(opts: GrooveOpts & { fromBeat: number; toBeat: number }): GroovePass[] {
  const L = loopBeats(opts);
  const bpm = Number(opts.grooveBpm);
  const from = Number(opts.fromBeat) || 0;
  const to = Number(opts.toBeat);
  if (!(L > 0) || !(bpm > 0) || !(to > from)) return [];
  const clock = clockOf(opts);
  const loopSec = (L * 60) / bpm;
  const out: GroovePass[] = [];
  for (let k = Math.max(0, Math.floor((from + EPS) / L)); k * L < to - EPS; k++) {
    const beat = k * L;
    const at = audioTimeOfBeat(beat, clock);
    const span = audioTimeOfBeat(beat + L, clock) - at;
    out.push({ beat, atSec: at, rate: span > 0 ? loopSec / span : 1 });
  }
  return out;
}

/** How far into the loop's file a pass is when the song is at `audioSec`. */
export function offsetIn(pass: GroovePass, audioSec: number): number {
  return Math.max(0, (audioSec - pass.atSec) * pass.rate);
}

/**
 * The passes due to start from beat `next` before `untilBeat` and before `stopBeat`, and the beat of the pass after
 * them (kept, never dropped, at `stopBeat`). Null `next`: nothing to start. The web's scheduler; kept for parity.
 */
export function fill(
  opts: GrooveOpts,
  next: number | null,
  stopBeat: number,
  untilBeat: number,
): { passes: GroovePass[]; next: number | null } {
  const L = loopBeats(opts);
  const passes: GroovePass[] = [];
  if (next == null || !(L > 0)) return { passes, next };
  let at: number = next;
  while (at < stopBeat - EPS && at < untilBeat - EPS) {
    const pass: GroovePass | undefined = loopStarts({ ...opts, fromBeat: at, toBeat: at + 1e-3 })[0];
    if (!pass) return { passes, next: null };
    passes.push(pass);
    at = pass.beat + L;
  }
  return { passes, next: at };
}

/**
 * Where the looping player should be when the song is at `audioSec`: `sec` in the loop's own timeline unwrapped
 * (k passes of the file plus the offset into the k-th, so it only grows), and `rate` the pass's. Null before bar 1 (a
 * pickup: the groove waits, silent) or when the groove cannot be placed.
 */
export function grooveAt(audioSec: number, opts: GrooveOpts): { sec: number; rate: number } | null {
  const L = loopBeats(opts);
  const loopSec = loopSeconds(opts);
  if (!(L > 0) || !(loopSec > 0)) return null;
  const beat = beatOfAudioTime(audioSec, clockOf(opts));
  if (!(beat >= -EPS)) return null;
  const pass = loopStarts({ ...opts, fromBeat: Math.max(0, beat), toBeat: Math.max(0, beat) + 1e-3 })[0];
  if (!pass) return null;
  const k = Math.round(pass.beat / L);
  return { sec: k * loopSec + Math.min(loopSec, offsetIn(pass, audioSec)), rate: pass.rate };
}
