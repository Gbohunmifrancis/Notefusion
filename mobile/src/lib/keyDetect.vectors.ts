/**
 * The shared test vectors for "Find the key": a recipe for each clip (chords with five harmonics, silence, room
 * clicks) and what the detector says after each step. `keyDetect.test.ts` checks the TypeScript detector against
 * `__fixtures__/keyDetect.json`, and the native port's JUnit test (modules/notefusion-listen/android/src/test,
 * KeyDetectorTest.kt) builds the same clips from the same recipes and checks KeyDetector.kt against the same file, so
 * the two cannot drift. Regenerate after a change to keyDetect.ts (and port the change to KeyDetector.kt):
 * `KEY_FIXTURES_WRITE=1 node --test src/lib/keyDetect.test.ts`.
 *
 * Import-free and erasable syntax only, like keyDetect.ts (node's type stripping runs it).
 */

export type Step =
  | { kind: "progression"; chords: number[][]; repeats: number; seconds: number; cents: number; clicks: boolean }
  | { kind: "chord"; midis: number[]; seconds: number; cents: number }
  | { kind: "silence"; seconds: number };

export interface VectorCase {
  name: string;
  options: { halfLifeSec?: number; winsNeeded?: number; minMargin?: number };
  steps: Step[];
}

export const SAMPLE_RATE = 16000;
/** Samples per push: the 250 ms the microphone service hands over. */
export const CHUNK = SAMPLE_RATE / 4;

/** A decaying chord with five harmonics per note, `cents` off concert pitch, summed into float32 as the phone's PCM is. */
export function synthChord(midis: number[], seconds: number, cents: number): Float32Array {
  const out = new Float32Array(Math.round(seconds * SAMPLE_RATE));
  for (const m of midis) {
    const f0 = 440 * Math.pow(2, (m - 69 + cents / 100) / 12);
    for (let h = 1; h <= 5; h++) {
      for (let i = 0; i < out.length; i++) {
        out[i] += (0.2 / h) * Math.sin((2 * Math.PI * f0 * h * i) / SAMPLE_RATE) * Math.exp(-i / SAMPLE_RATE / 1.5);
      }
    }
  }
  return out;
}

/** Broadband clicks every 250 ms: drums and claps in a room. */
export function addClicks(audio: Float32Array): void {
  for (let t = 0; t < audio.length; t += CHUNK) {
    for (let k = 0; k < 40 && t + k < audio.length; k++) {
      audio[t + k] += (k % 2 === 0 ? 0.35 : -0.35) * Math.exp(-k / 12);
    }
  }
}

/** Every clip a step plays, in order. */
export function clipsOf(step: Step): Float32Array[] {
  if (step.kind === "silence") return [new Float32Array(Math.round(step.seconds * SAMPLE_RATE))];
  if (step.kind === "chord") return [synthChord(step.midis, step.seconds, step.cents)];
  const clips: Float32Array[] = [];
  for (let r = 0; r < step.repeats; r++) {
    for (const c of step.chords) {
      const audio = synthChord(c, step.seconds, step.cents);
      if (step.clicks) addClicks(audio);
      clips.push(audio);
    }
  }
  return clips;
}

const C_MAJOR = [[48, 64, 67, 72], [53, 65, 69, 72], [55, 62, 67, 71], [48, 64, 67, 72]];
const G_MAJOR = [[43, 59, 62, 67], [48, 60, 64, 67], [50, 57, 62, 66], [43, 59, 62, 67]];
const A_MINOR = [[45, 60, 64, 69], [50, 62, 65, 69], [52, 59, 64, 68], [45, 60, 64, 69]];
const EB_MAJOR = [[51, 67, 70, 75], [56, 68, 72, 75], [58, 65, 70, 74], [51, 67, 70, 75]];
const F_MAJOR = [[41, 57, 60, 65], [46, 58, 62, 65], [48, 55, 60, 64], [41, 57, 60, 65]];
const FS_MAJOR = [[54, 66, 70, 73], [59, 66, 71, 75], [61, 65, 68, 73], [54, 66, 70, 73]];
const AFRO_DM = [[50, 57, 62, 65], [46, 58, 62, 65], [41, 57, 60, 65], [48, 55, 60, 64]];
const E_MINOR = [[40, 55, 59, 64], [45, 57, 60, 64], [47, 54, 59, 63], [40, 55, 59, 64]];

const prog = (chords: number[][], cents = 0, clicks = false): Step => ({ kind: "progression", chords, repeats: 3, seconds: 1.0, cents, clicks });

export const CASES: VectorCase[] = [
  { name: "C major I-IV-V-I", options: {}, steps: [prog(C_MAJOR)] },
  { name: "G major 30 cents sharp", options: {}, steps: [prog(G_MAJOR, 30)] },
  { name: "A minor i-iv-V-i", options: {}, steps: [prog(A_MINOR)] },
  { name: "Eb major", options: {}, steps: [prog(EB_MAJOR)] },
  { name: "F major 35 cents flat", options: {}, steps: [prog(F_MAJOR, -35)] },
  { name: "E minor i-iv-V-i", options: {}, steps: [prog(E_MINOR)] },
  { name: "D minor Afrobeats loop with room clicks", options: {}, steps: [prog(AFRO_DM, 0, true)] },
  { name: "silence", options: {}, steps: [{ kind: "silence", seconds: 2 }] },
  {
    name: "hearing drops in a gap and comes back",
    options: {},
    steps: [prog(C_MAJOR), { kind: "silence", seconds: 1.5 }, { kind: "chord", midis: [48, 64, 67, 72], seconds: 0.5, cents: 0 }],
  },
  {
    name: "a new key only after it keeps winning",
    options: { halfLifeSec: 2 },
    steps: [prog(C_MAJOR), { kind: "chord", midis: [54, 66, 70, 73], seconds: 0.3, cents: 0 }, prog(FS_MAJOR)],
  },
  { name: "a live D minor chord", options: {}, steps: [{ kind: "chord", midis: [50, 57, 62, 65], seconds: 1.5, cents: 0 }] },
];
