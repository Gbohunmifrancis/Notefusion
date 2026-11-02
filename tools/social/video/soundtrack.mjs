// The video's music: a hymn's tune played on the site's own piano (web-site/assets/piano, Salamander Grand Piano V3,
// CC BY 3.0, credited on the end card), at the hymn's tempo, looped to the video's length and faded out. Each note
// is its nearest sample re-pitched by resampling, as the web and phone players do, with its tuning offset taken out.
import { execFileSync } from "node:child_process";
import fs from "node:fs";
import path from "node:path";
import { SITE_DIR, hundredthResult, hymnData } from "../lib/shoot.mjs";

const NAMES = { C: 0, Ds: 3, Fs: 6, A: 9 };

/** "Ds4" → 63. */
export function sampleMidi(name) {
  const m = /^([A-G]s?)(\d)$/.exec(name);
  if (!m || NAMES[m[1]] === undefined) throw new Error(`Not a piano sample name: ${name}`);
  return 12 * (Number(m[2]) + 1) + NAMES[m[1]];
}

/** The sample to play a midi note from, and the rate to play it at. */
export function pick(samples, midi) {
  let best = null;
  for (const s of samples) if (!best || Math.abs(s.midi - midi) < Math.abs(best.midi - midi)) best = s;
  return { sample: best, rate: Math.pow(2, (midi - best.midi - best.cents / 100) / 12) };
}

function loadSamples(dir) {
  const tuning = JSON.parse(fs.readFileSync(path.join(dir, "tuning.json"), "utf8"));
  const rate = tuning.sampleRate;
  const samples = Object.entries(tuning.centsSharp).map(([name, cents]) => {
    const raw = execFileSync("ffmpeg", ["-loglevel", "error", "-i", path.join(dir, `${name}.mp3`), "-f", "f32le", "-ac", "1", "-ar", String(rate), "-"], { maxBuffer: 64 << 20 });
    return { name, midi: sampleMidi(name), cents, data: new Float32Array(raw.buffer, raw.byteOffset, raw.length / 4) };
  });
  return { rate, samples };
}

/** The tunes a video can carry: notes as {pitchMidi, startBeat, durBeats}, and the tempo. */
export function tune(id, siteDir = SITE_DIR) {
  if (id === "old-hundredth") { const r = hundredthResult(); return { notes: r.notes, tempo: r.tempo, beatsPerBar: 4 }; }
  // Any other is a hymn page's own tune (amazing-grace, holy-holy-holy…), at its published tempo.
  if (!/^[a-z0-9-]+$/.test(id || "")) throw new Error(`No tune "${id}".`);
  const d = hymnData(id, siteDir);
  const [top, bottom] = String(d.time || "4/4").split("/").map(Number);
  return { notes: d.notes, tempo: d.tempo, beatsPerBar: top && bottom ? (top * 4) / bottom : 4 };
}

/**
 * Mixes the tune into mono samples for `seconds`, looped with a bar's rest between rounds.
 * Exported for the tests: `samples` may be any [{midi, cents, data}] at `rate`.
 */
export function mix({ notes, tempo, beatsPerBar }, seconds, { rate, samples }, { gain = 0.42, startAt = 0.4 } = {}) {
  const out = new Float32Array(Math.ceil(seconds * rate));
  const beat = 60 / tempo;
  const first = Math.min(...notes.map((n) => n.startBeat));
  const last = Math.max(...notes.map((n) => n.startBeat + n.durBeats));
  const round = (last - first + beatsPerBar) * beat;
  const release = 0.25;
  for (let r = 0; startAt + r * round < seconds; r++) {
    for (const n of notes) {
      const at = startAt + r * round + (n.startBeat - first) * beat;
      if (at >= seconds) continue;
      const { sample, rate: step } = pick(samples, n.pitchMidi);
      const held = n.durBeats * beat;
      const length = Math.min(held + release, (sample.data.length - 1) / step / rate);
      const i0 = Math.round(at * rate);
      const count = Math.min(Math.round(length * rate), out.length - i0);
      for (let i = 0; i < count; i++) {
        const t = i / rate;
        const env = t <= held ? 1 : Math.max(0, 1 - (t - held) / release);
        const pos = i * step, j = Math.floor(pos), f = pos - j;
        const v = sample.data[j] * (1 - f) + (sample.data[j + 1] ?? 0) * f;
        out[i0 + i] += v * env * gain;
      }
    }
  }
  return out;
}

/** Writes the soundtrack as a WAV of exactly `seconds`, a little room on it and the last 1.5 s faded out. */
export function writeSoundtrack(id, seconds, file, { siteDir = SITE_DIR } = {}) {
  const bank = loadSamples(path.join(siteDir, "assets/piano"));
  const pcm = mix(tune(id, siteDir), seconds, bank);
  // The samples are level-matched quietly for a page; a video wants the tune at a listening level.
  let peak = 0;
  for (const v of pcm) peak = Math.max(peak, Math.abs(v));
  if (peak > 0) for (let i = 0; i < pcm.length; i++) pcm[i] *= 0.6 / peak;
  const raw = file + ".f32";
  fs.writeFileSync(raw, Buffer.from(pcm.buffer));
  try {
    execFileSync("ffmpeg", ["-y", "-loglevel", "error", "-f", "f32le", "-ar", String(bank.rate), "-ac", "1", "-i", raw,
      "-af", `aecho=0.8:0.6:70|130:0.22|0.12,loudnorm=I=-16:TP=-1.5:LRA=11,afade=t=out:st=${Math.max(0, seconds - 1.5).toFixed(2)}:d=1.5`,
      "-ar", "44100", "-ac", "2", "-t", seconds.toFixed(3), file]);
  } finally {
    fs.rmSync(raw, { force: true });
  }
  return file;
}
