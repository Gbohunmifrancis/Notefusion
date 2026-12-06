/**
 * Pro's Trim: the clean part of a recording, transcribed again (`components/result/TrimSheet`). The rules for the part
 * chosen, its words, the key it is sent under and how long the phone keeps a finished take for it. A line-for-line
 * mirror of the web's `web-site/assets/trim-window.js` (the same tests: trimWindow.test.ts ↔ trim-window.test.mjs);
 * the server checks the same rule (`TrimWindow.cs`, the worker's `_trim_window`). `stillKept` is the phone's alone
 * (the web keeps its takes in memory); the web's `peaks` is the web's alone (the phone draws no waveform).
 *
 * No imports: the tests run on Node's own type stripping.
 */

export interface TrimWin {
  start: number;
  end: number;
}

/** A part must be longer than this, in seconds (the server's rule). */
export const MIN_SECONDS = 2;
/** The handles never come closer than this, so a part they leave always passes. */
export const MIN_GAP = 3;
/** The longest part: what Pro reads of any recording. */
export const MAX_SECONDS = 900;
/** How long a finished take's audio is kept on the device for Trim. */
export const KEEP_MS = 24 * 60 * 60 * 1000;

const round = (n: number) => Math.round(n * 10) / 10;
const clamp = (n: number, lo: number, hi: number) => Math.min(hi, Math.max(lo, n));
const len = (duration: number) => (Number.isFinite(duration) && duration > 0 ? duration : 0);

/** m:ss, floored to the second, never negative. */
export function clock(seconds: number): string {
  const total = Math.max(0, Math.floor(Number.isFinite(seconds) ? seconds : 0));
  const m = Math.floor(total / 60);
  const s = total % 60;
  return `${m}:${s < 10 ? "0" : ""}${s}`;
}

/** How long the part is, in words: "36 s" under a minute, else "1:05". */
export function lengthLabel(seconds: number): string {
  const s = Math.max(0, Math.round(seconds || 0));
  return s < 60 ? `${s} s` : clock(s);
}

/** "0:12 – 0:48 · 36 s". */
export function label(win: TrimWin): string {
  return `${clock(win.start)} – ${clock(win.end)} · ${lengthLabel(win.end - win.start)}`;
}

/** The whole recording, up to the longest part. */
export function wholeWindow(duration: number): TrimWin {
  return { start: 0, end: round(Math.min(len(duration), MAX_SECONDS)) };
}

/** The smallest gap a recording this long allows: MIN_GAP, or the whole of a shorter one. */
function gapFor(duration: number): number {
  return Math.min(MIN_GAP, len(duration));
}

/** The start moved to `to`: on the recording, MIN_GAP before the end; the end follows when the part grows past the longest. */
export function moveStart(win: TrimWin, to: number, duration: number): TrimWin {
  const d = len(duration);
  const start = round(clamp(to, 0, Math.max(0, win.end - gapFor(d))));
  let end = win.end;
  if (end - start > MAX_SECONDS) end = round(start + MAX_SECONDS);
  return { start, end };
}

/** The end moved to `to`: on the recording, MIN_GAP after the start; the start follows past the longest. */
export function moveEnd(win: TrimWin, to: number, duration: number): TrimWin {
  const d = len(duration);
  const end = round(clamp(to, Math.min(d, win.start + gapFor(d)), d));
  let start = win.start;
  if (end - start > MAX_SECONDS) start = round(end - MAX_SECONDS);
  return { start, end };
}

/** True while the part is the whole recording as it was sent: nothing to transcribe again. */
export function isWhole(win: TrimWin, duration: number): boolean {
  return win.start <= 0.05 && win.end >= Math.min(len(duration), MAX_SECONDS) - 0.05;
}

/** Why the part cannot be sent, in words; null when it can. */
export function problem(win: TrimWin | null | undefined, duration: number): string | null {
  const d = len(duration);
  if (!win || !Number.isFinite(win.start) || !Number.isFinite(win.end) || win.start < 0) return "Pick a part of the recording.";
  if (win.end - win.start <= MIN_SECONDS) return "Pick a part longer than two seconds.";
  if (win.end - win.start > MAX_SECONDS + 0.01) return `Pick up to ${clock(MAX_SECONDS)} of the recording.`;
  if (d > 0 && win.end > d + 0.05) return "The part runs past the end of the recording.";
  return null;
}

/** The Idempotency-Key a trim is sent under: its take's own and the part, so a second tap is the same job. */
export function sendKey(base: string | null | undefined, win: TrimWin): string {
  return `${String(base || "take").slice(0, 160)}.trim-${Math.round(win.start * 10)}-${Math.round(win.end * 10)}`;
}

/** True once a kept take is past its 24 hours. */
export function expired(keptAt: number, now: number): boolean {
  return !(keptAt > 0) || now - keptAt > KEEP_MS;
}

/**
 * Whether a result can be trimmed: "ok" for an upload or a mic take, "link" for a linked song (its section picker
 * is the way), "page" for a photo, PDF or score file (read off the page, nothing to trim).
 */
export function availability(
  job: { fromLink?: boolean; source?: unknown; from?: string; page?: boolean } | null | undefined,
): "ok" | "link" | "page" {
  if (!job) return "page";
  if (job.fromLink || job.source || job.from === "link") return "link";
  if (job.page) return "page";
  return "ok";
}

/** The phone's kept takes still in their 24 hours, and those to delete (the phone only). */
export function stillKept<T extends { keptAt: number }>(entries: T[], now: number): { keep: T[]; drop: T[] } {
  const keep: T[] = [];
  const drop: T[] = [];
  for (const e of entries) (expired(e.keptAt, now) ? drop : keep).push(e);
  return { keep, drop };
}
