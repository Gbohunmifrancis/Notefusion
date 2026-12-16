/**
 * Live key estimation from microphone PCM — the engine behind "Find the key".
 *
 * Streaming: 16 kHz mono float samples go in ~250 ms at a time; every 4096-point frame (hop 2048)
 * extracts parabolic-interpolated spectral peaks, tracks continuous A440 tuning drift, gates out
 * percussive/noisy frames, builds a harmonic-suppressed 36-bin HPCP folded to 12 pitch classes
 * (plus a bass-register anchor), and scores the slowly decaying profile against an ensemble of
 * Krumhansl-Kessler, Temperley, and Shaath key templates. A new key is only reported once it has
 * won a few frames in a row by a margin, so the display does not flicker on every chord.
 *
 * No imports, and erasable TypeScript syntax only (no parameter properties, no enums): the tests run
 * on Node's own type stripping. Doh is *not* derived here — the hook uses `solfa.ts` for that, so the
 * la-based minor rule lives in one place.
 *
 * MIRRORED by the native modules/notefusion-listen/android/.../KeyDetector.kt, which finds the key with no JS running
 * (the widget, the Find the key tile, the Listen notification). Change both together and regenerate the shared vectors
 * both tests check (`__fixtures__/keyDetect.json`, recipes in `keyDetect.vectors.ts`):
 * `KEY_FIXTURES_WRITE=1 node --test src/lib/keyDetect.test.ts`.
 */

export type KeyMode = "major" | "minor";

export interface KeyEstimate {
  /** Pitch class of the tonic, 0 = C. */
  tonic: number;
  mode: KeyMode;
  /** 0..1, from the template correlation and how far ahead of the runner-up it is. */
  confidence: number;
}

export interface ChordEstimate {
  /** Pitch class of the root, 0 = C. */
  root: number;
  quality: "maj" | "min";
}

export interface KeyStatus {
  /** False after a second of nothing above the silence floor: "Can't hear anything". */
  hearing: boolean;
  /** The key shown: changes only after `winsNeeded` consecutive frames agree with margin. */
  stable: KeyEstimate | null;
  /** The frame-by-frame best guess, for the confidence bar before anything is stable. */
  candidate: KeyEstimate | null;
  /** The chord sounding now, from a fast-decaying chroma; null when nothing dominates. */
  chord: ChordEstimate | null;
}

// Ensemble of three complementary key profiles (cancels Krumhansl's dominant lean and
// Temperley's relative-major bias, mirroring server/app/pipeline/transcriber.py).
const KK_MAJOR = [6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88];
const KK_MINOR = [6.33, 2.68, 3.52, 5.38, 2.6, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17];
const TEMP_MAJOR = [5.0, 2.0, 3.5, 2.0, 4.5, 4.0, 2.0, 4.5, 2.0, 3.5, 1.5, 4.0];
const TEMP_MINOR = [5.0, 2.0, 3.5, 4.5, 2.0, 4.0, 2.0, 4.5, 3.5, 2.0, 1.5, 4.0];
const SHAATH_MAJOR = [6.6, 2.0, 3.5, 2.3, 4.6, 4.0, 2.5, 5.2, 2.4, 3.7, 2.3, 3.4];
const SHAATH_MINOR = [6.5, 2.7, 3.5, 5.4, 2.6, 3.5, 2.5, 5.2, 4.0, 2.7, 4.3, 3.2];

const MAJOR_PROFILES = [KK_MAJOR, TEMP_MAJOR, SHAATH_MAJOR];
const MINOR_PROFILES = [KK_MINOR, TEMP_MINOR, SHAATH_MINOR];

const FFT_SIZE = 4096;
const HOP = FFT_SIZE / 2;
/** MIDI range the salience scan covers: C2..C6. */
const LOW_MIDI = 36;
const HIGH_MIDI = 84;
/** Upper boundary of bass register for tonic anchoring (B3). */
const BASS_HIGH_MIDI = 59;
/** Frame RMS below this is silence (about −48 dBFS). */
const SILENCE_RMS = 0.004;
/** Consecutive silent frames (128 ms each) before `hearing` drops. */
const SILENT_FRAMES = 8;

/** In-place radix-2 FFT. */
function fft(re: Float64Array, im: Float64Array): void {
  const n = re.length;
  for (let i = 1, j = 0; i < n; i++) {
    let bit = n >> 1;
    for (; j & bit; bit >>= 1) j ^= bit;
    j ^= bit;
    if (i < j) {
      const tr = re[i];
      re[i] = re[j];
      re[j] = tr;
      const ti = im[i];
      im[i] = im[j];
      im[j] = ti;
    }
  }
  for (let len = 2; len <= n; len <<= 1) {
    const ang = (-2 * Math.PI) / len;
    const wr = Math.cos(ang);
    const wi = Math.sin(ang);
    for (let i = 0; i < n; i += len) {
      let cr = 1;
      let ci = 0;
      for (let k = 0; k < len / 2; k++) {
        const a = i + k;
        const b = a + len / 2;
        const tr = re[b] * cr - im[b] * ci;
        const ti = re[b] * ci + im[b] * cr;
        re[b] = re[a] - tr;
        im[b] = im[a] - ti;
        re[a] += tr;
        im[a] += ti;
        const nr = cr * wr - ci * wi;
        ci = cr * wi + ci * wr;
        cr = nr;
      }
    }
  }
}

/** Pearson correlation of two 12-vectors. */
function corr(a: ArrayLike<number>, b: ArrayLike<number>): number {
  let ma = 0;
  let mb = 0;
  for (let i = 0; i < 12; i++) {
    ma += a[i];
    mb += b[i];
  }
  ma /= 12;
  mb /= 12;
  let num = 0;
  let da = 0;
  let db = 0;
  for (let i = 0; i < 12; i++) {
    num += (a[i] - ma) * (b[i] - mb);
    da += (a[i] - ma) ** 2;
    db += (b[i] - mb) ** 2;
  }
  return da > 0 && db > 0 ? num / Math.sqrt(da * db) : 0;
}

interface Scored {
  tonic: number;
  mode: KeyMode;
  score: number;
}

/** All 24 keys scored against chroma + bass register using the 3-profile ensemble, best first. */
function rankKeys(chroma: ArrayLike<number>, bass: ArrayLike<number>): Scored[] {
  const out: Scored[] = [];
  const rolled = new Float64Array(12);
  let bassSum = 0;
  for (let i = 0; i < 12; i++) bassSum += bass[i];

  for (let t = 0; t < 12; t++) {
    for (let i = 0; i < 12; i++) rolled[i] = chroma[(i + t) % 12];
    let maj = 0;
    let min = 0;
    for (let p = 0; p < MAJOR_PROFILES.length; p++) {
      maj += corr(rolled, MAJOR_PROFILES[p]);
      min += corr(rolled, MINOR_PROFILES[p]);
    }
    maj /= MAJOR_PROFILES.length;
    min /= MINOR_PROFILES.length;
    // Small bass-tonic bonus helps break fifth/relative ties on live bands without overriding harmony.
    const bassBonus = bassSum > 0 ? 0.08 * (bass[t] / bassSum) : 0;
    out.push({ tonic: t, mode: "major", score: maj + bassBonus });
    out.push({ tonic: t, mode: "minor", score: min + bassBonus });
  }
  out.sort((a, b) => b.score - a.score);
  return out;
}

export interface KeyDetectorOptions {
  /** How long the key profile remembers, in seconds. */
  halfLifeSec?: number;
  /** Frames in a row a new key must win before it is shown. */
  winsNeeded?: number;
  /** Lead over the runner-up a winning frame needs. */
  minMargin?: number;
}

export class KeyDetector {
  private readonly sampleRate: number;
  private readonly win: Float64Array;
  private readonly decay: number;
  private readonly chordDecay: number;
  private readonly tuningDecay: number;
  private readonly winsNeeded: number;
  private readonly minMargin: number;

  private pending: Float32Array = new Float32Array(0);
  private readonly chroma = new Float64Array(12);
  private readonly bassChroma = new Float64Array(12);
  private readonly chordChroma = new Float64Array(12);
  private readonly re = new Float64Array(FFT_SIZE);
  private readonly im = new Float64Array(FFT_SIZE);
  private readonly mag = new Float64Array(FFT_SIZE / 2);
  private readonly prevMag = new Float64Array(FFT_SIZE / 2);
  private readonly salience = new Float64Array(128);

  // Rolling circular mean of spectral-peak tuning deviation from A440 (in semitones).
  private tuningCos = 1.0;
  private tuningSin = 0.0;

  private silentFrames = SILENT_FRAMES;
  private stable: KeyEstimate | null = null;
  private candidate: KeyEstimate | null = null;
  private candidateWins = 0;
  private chord: ChordEstimate | null = null;

  constructor(sampleRate: number = 16000, options: KeyDetectorOptions = {}) {
    this.sampleRate = sampleRate;
    const halfLife = options.halfLifeSec ?? 8;
    const hopSec = HOP / sampleRate;
    this.decay = Math.pow(0.5, hopSec / halfLife);
    this.chordDecay = Math.pow(0.5, hopSec / 0.5);
    this.tuningDecay = Math.pow(0.5, hopSec / 4.0);
    this.winsNeeded = options.winsNeeded ?? 3;
    this.minMargin = options.minMargin ?? 0.03;
    this.win = new Float64Array(FFT_SIZE);
    for (let i = 0; i < FFT_SIZE; i++) this.win[i] = 0.5 - 0.5 * Math.cos((2 * Math.PI * i) / FFT_SIZE);
  }

  /** Forgets everything heard so far. */
  reset(): void {
    this.pending = new Float32Array(0);
    this.chroma.fill(0);
    this.bassChroma.fill(0);
    this.chordChroma.fill(0);
    this.prevMag.fill(0);
    this.tuningCos = 1.0;
    this.tuningSin = 0.0;
    this.silentFrames = SILENT_FRAMES;
    this.stable = null;
    this.candidate = null;
    this.candidateWins = 0;
    this.chord = null;
  }

  /** Feeds a chunk of mono samples (any length) and returns the status afterwards. */
  push(samples: ArrayLike<number>): KeyStatus {
    const merged = new Float32Array(this.pending.length + samples.length);
    merged.set(this.pending, 0);
    for (let i = 0; i < samples.length; i++) merged[this.pending.length + i] = samples[i];
    let offset = 0;
    while (merged.length - offset >= FFT_SIZE) {
      this.frame(merged, offset);
      offset += HOP;
    }
    this.pending = merged.slice(offset);
    return this.status();
  }

  status(): KeyStatus {
    return {
      hearing: this.silentFrames < SILENT_FRAMES,
      stable: this.stable,
      candidate: this.candidate,
      chord: this.chord,
    };
  }

  private frame(x: Float32Array, offset: number): void {
    const re = this.re;
    const im = this.im;
    let energy = 0;
    for (let i = 0; i < FFT_SIZE; i++) {
      const v = x[offset + i];
      energy += v * v;
      re[i] = v * this.win[i];
      im[i] = 0;
    }
    if (Math.sqrt(energy / FFT_SIZE) < SILENCE_RMS) {
      this.silentFrames = Math.min(SILENT_FRAMES, this.silentFrames + 1);
      if (this.silentFrames >= SILENT_FRAMES) this.chord = null;
      return;
    }
    this.silentFrames = 0;

    fft(re, im);
    const half = FFT_SIZE / 2;
    const binHz = this.sampleRate / FFT_SIZE;
    const mag = this.mag;
    const prev = this.prevMag;
    let totalMag = 0;
    let posFlux = 0;
    for (let k = 0; k < half; k++) {
      const m = Math.sqrt(re[k] * re[k] + im[k] * im[k]);
      mag[k] = m;
      totalMag += m;
      if (m > prev[k]) posFlux += m - prev[k];
      prev[k] = m;
    }
    if (totalMag <= 1e-12) return;

    // Percussive / transient frame attenuation: drums, claps, and plosives spike positive flux
    // across the spectrum; weighting tonal frames higher keeps room noise from smearing the key.
    const fluxRatio = posFlux / totalMag;
    const frameWeight = fluxRatio > 0.65 ? 0.25 : 1.0;

    // Update continuous tuning offset from parabolic-interpolated mid-band spectral peaks (130–2000 Hz).
    const loPeakBin = Math.max(2, Math.floor(130 / binHz));
    const hiPeakBin = Math.min(half - 2, Math.ceil(2000 / binHz));
    let sumCos = 0;
    let sumSin = 0;
    let peakW = 0;
    for (let k = loPeakBin; k < hiPeakBin; k++) {
      const m0 = mag[k - 1];
      const m1 = mag[k];
      const m2 = mag[k + 1];
      if (m1 > m0 && m1 >= m2 && m1 > 0.002 * totalMag) {
        const denom = m0 - 2 * m1 + m2;
        const delta = denom !== 0 ? 0.5 * (m0 - m2) / denom : 0;
        const freq = (k + Math.max(-0.5, Math.min(0.5, delta))) * binHz;
        const midi = 69 + 12 * Math.log2(freq / 440);
        const dev = midi - Math.round(midi); // [-0.5, 0.5] semitones
        const ang = 2 * Math.PI * dev;
        sumCos += m1 * Math.cos(ang);
        sumSin += m1 * Math.sin(ang);
        peakW += m1;
      }
    }
    if (peakW > 0) {
      this.tuningCos = this.tuningCos * this.tuningDecay + sumCos / peakW;
      this.tuningSin = this.tuningSin * this.tuningDecay + sumSin / peakW;
    }
    const tuningNorm = Math.hypot(this.tuningCos, this.tuningSin);
    const tuningSt = tuningNorm > 0.15 ? Math.atan2(this.tuningSin, this.tuningCos) / (2 * Math.PI) : 0;

    // Interpolated magnitude lookup with sub-bin parabolic peak reading around frequency f.
    const at = (f: number): number => {
      const exact = f / binHz;
      const k = Math.round(exact);
      if (k < 1 || k >= half - 1) return 0;
      const frac = exact - k;
      // Linear interpolation between adjacent bins avoids bin-quantization misses on detuned bass notes.
      return frac >= 0 ? mag[k] * (1 - frac) + mag[k + 1] * frac : mag[k] * (1 + frac) + mag[k - 1] * -frac;
    };

    // Harmonic-sum salience per semitone candidate, corrected for live tuning offset.
    const sal = this.salience;
    sal.fill(0);
    for (let m = LOW_MIDI; m <= HIGH_MIDI; m++) {
      const f0 = 440 * 2 ** ((m + tuningSt - 69) / 12);
      let s = 0;
      for (let h = 1; h <= 4; h++) s += at(f0 * h) * 0.8 ** (h - 1);
      sal[m] = s;
    }
    // Suppress 2nd (+12), 3rd (+19, dominant bias), and 5th (+28, major-3rd bias) overtones.
    for (let m = HIGH_MIDI; m >= LOW_MIDI; m--) {
      let sub = 0;
      if (m - 12 >= LOW_MIDI) sub += 0.35 * sal[m - 12];
      if (m - 19 >= LOW_MIDI) sub += 0.50 * sal[m - 19];
      if (m - 28 >= LOW_MIDI) sub += 0.25 * sal[m - 28];
      if (sub > 0) sal[m] = Math.max(0, sal[m] - sub);
    }

    const c = new Float64Array(12);
    const b = new Float64Array(12);
    for (let m = LOW_MIDI; m <= HIGH_MIDI; m++) {
      const w = Math.sqrt(sal[m]);
      c[m % 12] += w;
      if (m <= BASS_HIGH_MIDI) b[m % 12] += w;
    }
    let sum = 0;
    let bSum = 0;
    for (let i = 0; i < 12; i++) {
      sum += c[i];
      bSum += b[i];
    }
    if (sum <= 0) return;
    for (let i = 0; i < 12; i++) {
      const v = (c[i] / sum) * frameWeight;
      this.chroma[i] = this.chroma[i] * this.decay + v;
      this.chordChroma[i] = this.chordChroma[i] * this.chordDecay + c[i] / sum;
      if (bSum > 0) {
        this.bassChroma[i] = this.bassChroma[i] * this.decay + (b[i] / bSum) * frameWeight;
      }
    }

    this.vote();
    this.chord = chordOf(this.chordChroma);
  }

  private vote(): void {
    const ranked = rankKeys(this.chroma, this.bassChroma);
    const best = ranked[0];
    const margin = best.score - ranked[1].score;
    const estimate: KeyEstimate = {
      tonic: best.tonic,
      mode: best.mode,
      confidence: Math.max(0, Math.min(1, best.score * 0.6 + Math.min(margin, 0.2) * 2)),
    };

    if (this.candidate && this.candidate.tonic === best.tonic && this.candidate.mode === best.mode) {
      this.candidateWins += 1;
    } else {
      this.candidateWins = 1;
    }
    this.candidate = estimate;

    const same = this.stable && this.stable.tonic === best.tonic && this.stable.mode === best.mode;
    if (same) {
      this.stable = estimate;
    } else if (this.candidateWins >= this.winsNeeded && margin >= this.minMargin) {
      this.stable = estimate;
    }
  }
}

/**
 * The chord dominating a short-memory chroma: the major or minor triad whose three bins hold the
 * most of the mass, shown only when they hold most of it. Sevenths and suspensions fold into the
 * nearest triad, which is what a singer reading solfa over a tune wants anyway.
 */
export function chordOf(chroma: ArrayLike<number>): ChordEstimate | null {
  let total = 0;
  for (let i = 0; i < 12; i++) total += chroma[i];
  if (total <= 0) return null;
  let best: ChordEstimate | null = null;
  let bestMass = 0;
  for (let root = 0; root < 12; root++) {
    const fifth = chroma[(root + 7) % 12];
    const maj = chroma[root] + chroma[(root + 4) % 12] + fifth;
    const min = chroma[root] + chroma[(root + 3) % 12] + fifth;
    if (maj > bestMass) {
      bestMass = maj;
      best = { root, quality: "maj" };
    }
    if (min > bestMass) {
      bestMass = min;
      best = { root, quality: "min" };
    }
  }
  // Three of twelve bins hold a quarter of flat noise; ask for well over half before naming a chord.
  return best && bestMass / total >= 0.55 ? best : null;
}
