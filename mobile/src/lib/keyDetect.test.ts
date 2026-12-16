// Run with `npm test` (node --test): Node strips the types itself, so the module under test must
// stay import-free and use erasable syntax only. The test files are outside the tsc project
// (tsconfig `exclude`) because `@types/node` is not installed.
import { test } from "node:test";
import assert from "node:assert/strict";
import { KeyDetector, chordOf, type KeyEstimate } from "./keyDetect.ts";
import { readFileSync, writeFileSync } from "node:fs";
import { CASES, CHUNK, clipsOf, SAMPLE_RATE } from "./keyDetect.vectors.ts";
import { DOH_NAMES, KEY_CHOICES } from "./solfa.ts";

const SR = 16000;

/** A decaying chord with five harmonics per note, `cents` off concert pitch. */
function chord(midis: number[], sec: number, cents = 0): Float32Array {
  const out = new Float32Array(Math.round(sec * SR));
  for (const m of midis) {
    const f0 = 440 * 2 ** ((m - 69 + cents / 100) / 12);
    for (let h = 1; h <= 5; h++) {
      for (let i = 0; i < out.length; i++) {
        out[i] += (0.2 / h) * Math.sin((2 * Math.PI * f0 * h * i) / SR) * Math.exp(-i / SR / 1.5);
      }
    }
  }
  return out;
}

/** Plays the progression three times through, in 250 ms chunks like the microphone service sends. */
function run(detector: KeyDetector, prog: number[][], cents = 0) {
  let status = detector.status();
  for (let r = 0; r < 3; r++) {
    for (const c of prog) {
      const audio = chord(c, 1.0, cents);
      for (let i = 0; i < audio.length; i += SR / 4) status = detector.push(audio.subarray(i, i + SR / 4));
    }
  }
  return status;
}

/** Test-only mirror of solfa.ts's la-based rule, so a relative-key reading still passes on its doh. */
const dohOf = (k: KeyEstimate) => (k.mode === "major" ? k.tonic : (k.tonic + 3) % 12);

const C_MAJOR = [[48, 64, 67, 72], [53, 65, 69, 72], [55, 62, 67, 71], [48, 64, 67, 72]];
const G_MAJOR = [[43, 59, 62, 67], [48, 60, 64, 67], [50, 57, 62, 66], [43, 59, 62, 67]];
const A_MINOR = [[45, 60, 64, 69], [50, 62, 65, 69], [52, 59, 64, 68], [45, 60, 64, 69]];
const EB_MAJOR = [[51, 67, 70, 75], [56, 68, 72, 75], [58, 65, 70, 74], [51, 67, 70, 75]];

test("C major I-IV-V-I -> doh C, heard", () => {
  const s = run(new KeyDetector(SR), C_MAJOR);
  assert.ok(s.hearing);
  assert.ok(s.stable);
  assert.equal(dohOf(s.stable), 0);
  assert.ok(s.stable.confidence > 0.4);
});

test("G major played 30 cents sharp -> doh G", () => {
  const s = run(new KeyDetector(SR), G_MAJOR, 30);
  assert.ok(s.stable);
  assert.equal(dohOf(s.stable), 7);
});

test("A minor i-iv-V-i -> doh C (la-based minor)", () => {
  const s = run(new KeyDetector(SR), A_MINOR);
  assert.ok(s.stable);
  assert.equal(dohOf(s.stable), 0);
});

test("Eb major -> doh Eb", () => {
  const s = run(new KeyDetector(SR), EB_MAJOR);
  assert.ok(s.stable);
  assert.equal(dohOf(s.stable), 3);
});

test("silence: nothing heard, no key", () => {
  const d = new KeyDetector(SR);
  const s = d.push(new Float32Array(SR * 2));
  assert.equal(s.hearing, false);
  assert.equal(s.stable, null);
  assert.equal(s.chord, null);
});

test("hearing drops after a second of silence and comes back with sound", () => {
  const d = new KeyDetector(SR);
  run(d, C_MAJOR);
  assert.ok(d.status().hearing);
  const quiet = d.push(new Float32Array(SR * 1.5));
  assert.equal(quiet.hearing, false);
  // The key found is kept through the gap rather than thrown away.
  assert.ok(quiet.stable);
  const back = d.push(chord([48, 64, 67, 72], 0.5));
  assert.ok(back.hearing);
});

test("a new key is shown only after it keeps winning", () => {
  const d = new KeyDetector(SR, { halfLifeSec: 2 });
  run(d, C_MAJOR);
  assert.equal(dohOf(d.status().stable!), 0);
  // One short chord from far away does not move the doh…
  const first = d.push(chord([54, 66, 70, 73], 0.3));
  assert.equal(dohOf(first.stable!), 0);
  // …but a sustained change of key does.
  const s = run(d, [[54, 66, 70, 73], [59, 66, 71, 75], [61, 65, 68, 73], [54, 66, 70, 73]]);
  assert.equal(dohOf(s.stable!), 6);
});

test("chordOf names the triad holding the mass and declines flat noise", () => {
  const dMinor = new Array(12).fill(0.02);
  dMinor[2] = 1;
  dMinor[5] = 0.8;
  dMinor[9] = 0.9;
  assert.deepEqual(chordOf(dMinor), { root: 2, quality: "min" });
  assert.equal(chordOf(new Array(12).fill(1)), null);
});

test("a live D minor chord is read from the audio", () => {
  const d = new KeyDetector(SR);
  const audio = chord([50, 57, 62, 65], 1.5);
  let s = d.status();
  for (let i = 0; i < audio.length; i += SR / 4) s = d.push(audio.subarray(i, i + SR / 4));
  assert.deepEqual(s.chord, { root: 2, quality: "min" });
});

test("F major played 35 cents flat -> doh F (tuning tracker)", () => {
  const F_MAJOR = [[41, 57, 60, 65], [46, 58, 62, 65], [48, 55, 60, 64], [41, 57, 60, 65]];
  const s = run(new KeyDetector(SR), F_MAJOR, -35);
  assert.ok(s.stable);
  assert.equal(dohOf(s.stable), 5);
});

test("D minor Afrobeats i-VI-III-VII loop with percussive room clicks -> doh F", () => {
  // Dm - Bb - F - C (typical Afrobeats minor loop, doh is F = 5)
  const AFRO_DM = [[50, 57, 62, 65], [46, 58, 62, 65], [41, 57, 60, 65], [48, 55, 60, 64]];
  const d = new KeyDetector(SR);
  let status = d.status();
  for (let r = 0; r < 3; r++) {
    for (const c of AFRO_DM) {
      const audio = chord(c, 1.0, 0);
      // Inject percussive broadband clicks every 0.25s to simulate drums/claps in a room.
      for (let t = 0; t < audio.length; t += SR / 4) {
        for (let k = 0; k < 40 && t + k < audio.length; k++) {
          audio[t + k] += (k % 2 === 0 ? 0.35 : -0.35) * Math.exp(-k / 12);
        }
      }
      for (let i = 0; i < audio.length; i += SR / 4) status = d.push(audio.subarray(i, i + SR / 4));
    }
  }
  assert.ok(status.stable);
  assert.equal(dohOf(status.stable), 5);
});

// ── The shared vectors (mirrored by the native KeyDetector.kt's JUnit test) ─────────────────────────────────────────

const FIXTURE = new URL("./__fixtures__/keyDetect.json", import.meta.url);

function describeKey(k: KeyEstimate | null) {
  if (!k) return null;
  return {
    tonic: k.tonic,
    mode: k.mode,
    confidence: k.confidence,
    // The words useKeyListener writes (and KeyNames in KeyDetector.kt): "G major", doh "G".
    key: KEY_CHOICES[k.mode === "major" ? k.tonic : 12 + k.tonic],
    doh: DOH_NAMES[dohOf(k)],
  };
}

function trace() {
  return CASES.map((c) => {
    const d = new KeyDetector(SAMPLE_RATE, c.options);
    const after = c.steps.map((step) => {
      let s = d.status();
      for (const clip of clipsOf(step)) {
        for (let i = 0; i < clip.length; i += CHUNK) s = d.push(clip.subarray(i, i + CHUNK));
      }
      return { hearing: s.hearing, stable: describeKey(s.stable), candidate: describeKey(s.candidate), chord: s.chord };
    });
    return { name: c.name, options: c.options, steps: c.steps, after };
  });
}

test("matches the shared vectors the native KeyDetector.kt is held to", () => {
  const now = trace();
  if (process.env.KEY_FIXTURES_WRITE === "1") {
    writeFileSync(FIXTURE, JSON.stringify({ sampleRate: SAMPLE_RATE, chunk: CHUNK, cases: now }, null, 1) + "\n");
  }
  const saved = JSON.parse(readFileSync(FIXTURE, "utf8")) as { cases: ReturnType<typeof trace> };
  assert.equal(saved.cases.length, now.length);
  saved.cases.forEach((want, i) => {
    const got = now[i];
    assert.deepEqual(got.steps, want.steps, `${want.name}: recipe`);
    want.after.forEach((w, j) => {
      const g = got.after[j];
      const where = `${want.name}, step ${j + 1}`;
      assert.equal(g.hearing, w.hearing, where);
      assert.deepEqual(g.chord, w.chord, where);
      for (const field of ["stable", "candidate"] as const) {
        const a = g[field];
        const b = w[field];
        if (!a || !b) {
          assert.equal(a, b, `${where}: ${field}`);
          continue;
        }
        assert.deepEqual({ ...a, confidence: 0 }, { ...b, confidence: 0 }, `${where}: ${field}`);
        assert.ok(Math.abs(a.confidence - b.confidence) < 1e-9, `${where}: ${field} confidence`);
      }
    });
  });
});
