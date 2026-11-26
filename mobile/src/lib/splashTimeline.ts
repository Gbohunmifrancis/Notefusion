/**
 * The animated splash's timeline (screens/SplashScreen), in milliseconds from the moment it starts playing.
 *
 * The caller (lib/appReady) hands over to the app 1700 ms after a first launch's intro starts and 650 ms after a later
 * cold start's brief one, so everything that stays on screen (the mark, the wordmark, the tagline) has landed by then
 * (`landedBy`); only the background's ripples and drifting solfa letters may still be moving when the app takes over.
 */

/** The drawn word, one `Text` a letter. */
export const WORD = "Notefusion";
/** The promise, phrase by phrase (the intro only). */
export const TAGLINE = ["Hear it.", "See it.", "Notate it."] as const;
/** How many level bars the intro raises (the brief one raises only the mark's own three). */
export const INTRO_BARS = 7;
export const BRIEF_BARS = 3;

/** Something that starts at `at` and takes `ms`. */
export interface Beat {
  at: number;
  ms: number;
}
/** A run of the same thing, each `gap` after the one before. */
export interface Run extends Beat {
  gap: number;
}

export interface SplashTimeline {
  /** The blue bloom behind the mark scales and fades in. */
  bloom: Beat;
  /** The bars spring up, one after another. */
  bars: Run;
  /** Four fall away and three close up (the intro only: the brief one starts closed). */
  settle: Beat | null;
  /** The mark springs in (scale 0.82 → 1 with an overshoot) as the kept bars fade under it. */
  mark: Beat;
  /** Soft rings out from the mark as it lands. */
  ripples: Run & { count: number };
  /** "Notefusion", letter by letter. */
  letters: Run;
  /** "Hear it." "See it." "Notate it." */
  tagline: Run | null;
  /** Faint solfa letters drifting up behind everything. */
  solfa: Run | null;
  /** When a season's costume drops onto the mark (its chime is timed to this). */
  costume: number;
}

export const INTRO: SplashTimeline = {
  bloom: { at: 0, ms: 520 },
  bars: { at: 80, gap: 45, ms: 340 },
  settle: { at: 660, ms: 300 },
  mark: { at: 920, ms: 420 },
  ripples: { at: 1040, gap: 220, ms: 760, count: 2 },
  letters: { at: 1000, gap: 38, ms: 300 },
  tagline: { at: 1060, gap: 170, ms: 240 },
  solfa: { at: 180, gap: 150, ms: 1300 },
  costume: 1000,
};

export const BRIEF: SplashTimeline = {
  bloom: { at: 0, ms: 320 },
  bars: { at: 0, gap: 30, ms: 220 },
  settle: null,
  mark: { at: 240, ms: 300 },
  ripples: { at: 300, gap: 0, ms: 700, count: 1 },
  letters: { at: 240, gap: 0, ms: 320 },
  tagline: null,
  solfa: null,
  costume: 240,
};

/** Reduce Motion: the finished frame, faded in. */
export const REDUCED_FADE_MS = 250;

/** When the nth of a run starts. */
export function startOf(run: Run, n: number): number {
  return run.at + n * run.gap;
}

/** When the last of a run of `count` has landed. */
export function endOf(run: Run, count: number): number {
  return startOf(run, Math.max(0, count - 1)) + run.ms;
}

/** The moment the last thing that stays on screen (bars, mark, wordmark, tagline) stops moving. */
export function landedBy(t: SplashTimeline, bars: number): number {
  return Math.max(
    t.bloom.at + t.bloom.ms,
    endOf(t.bars, bars),
    t.settle ? t.settle.at + t.settle.ms : 0,
    t.mark.at + t.mark.ms,
    endOf(t.letters, WORD.length),
    t.tagline ? endOf(t.tagline, TAGLINE.length) : 0,
  );
}
