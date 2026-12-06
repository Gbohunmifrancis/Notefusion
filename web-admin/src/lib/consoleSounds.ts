/**
 * The console's three live sounds, made with Web Audio so there is no file to ship, and each unlike the others so an
 * admin knows what happened without looking:
 *
 * - someone came online: a soft water-drop "bloop", one note gliding up (a sine, no harmonics);
 * - a transcription started: a wooden marimba run, three quick notes up a major chord (struck, with a woody overtone);
 * - a payment: the cash register, a drawer's rattle then two bright bell strikes, loud on purpose.
 *
 * Each takes a running AudioContext; LiveNotices decides whether to play (sound on, the context unlocked by a tap).
 */

/** Someone came online: one rounded drop, gliding up a sixth, quiet. */
export function playOnline(ctx: AudioContext): void {
  const t0 = ctx.currentTime;
  const drop = (at: number, from: number, to: number, level: number) => {
    const osc = ctx.createOscillator();
    const gain = ctx.createGain();
    osc.type = "sine";
    osc.frequency.setValueAtTime(from, at);
    osc.frequency.exponentialRampToValueAtTime(to, at + 0.09);
    gain.gain.setValueAtTime(0.0001, at);
    gain.gain.exponentialRampToValueAtTime(level, at + 0.012);
    gain.gain.exponentialRampToValueAtTime(0.0001, at + 0.22);
    osc.connect(gain).connect(ctx.destination);
    osc.start(at);
    osc.stop(at + 0.25);
  };
  drop(t0, 420, 700, 0.16);
  drop(t0 + 0.11, 560, 940, 0.1);
}

/** A transcription started: a marimba's quick C–E–G, each bar struck (a short click of overtone) and ringing briefly. */
export function playJob(ctx: AudioContext): void {
  const out = ctx.createGain();
  out.gain.value = 0.5;
  out.connect(ctx.destination);
  const t0 = ctx.currentTime;
  const bar = (at: number, freq: number) => {
    // The bar's body and its woody fourth harmonic, which dies first.
    [
      { ratio: 1, level: 0.42, decay: 0.5 },
      { ratio: 3.98, level: 0.12, decay: 0.07 },
      { ratio: 9.9, level: 0.03, decay: 0.02 },
    ].forEach(({ ratio, level, decay }) => {
      const osc = ctx.createOscillator();
      const gain = ctx.createGain();
      osc.type = "sine";
      osc.frequency.value = freq * ratio;
      gain.gain.setValueAtTime(0.0001, at);
      gain.gain.exponentialRampToValueAtTime(level, at + 0.003);
      gain.gain.exponentialRampToValueAtTime(0.0001, at + decay);
      osc.connect(gain).connect(out);
      osc.start(at);
      osc.stop(at + decay + 0.05);
    });
  };
  bar(t0, 523.25); // C5
  bar(t0 + 0.085, 659.25); // E5
  bar(t0 + 0.17, 783.99); // G5
}

/** A payment: the drawer's short metallic rattle, then two bright bell strikes ("ka-ching"). A compressor keeps it from clipping. */
export function playPayment(ctx: AudioContext): void {
  const out = ctx.createDynamicsCompressor();
  out.threshold.value = -6;
  out.ratio.value = 4;
  const master = ctx.createGain();
  master.gain.value = 0.6; // peaks just under full scale: as loud as it gets without clipping
  out.connect(master).connect(ctx.destination);
  const t0 = ctx.currentTime;

  // "Ka": a burst of filtered noise, the drawer and the key.
  const noise = ctx.createBuffer(1, Math.floor(ctx.sampleRate * 0.09), ctx.sampleRate);
  const samples = noise.getChannelData(0);
  for (let i = 0; i < samples.length; i++) samples[i] = (Math.random() * 2 - 1) * (1 - i / samples.length);
  const rattle = ctx.createBufferSource();
  rattle.buffer = noise;
  const band = ctx.createBiquadFilter();
  band.type = "bandpass";
  band.frequency.value = 3200;
  band.Q.value = 0.9;
  const rattleGain = ctx.createGain();
  rattleGain.gain.value = 0.9;
  rattle.connect(band).connect(rattleGain).connect(out);
  rattle.start(t0);

  // "Ching": two bell strikes, each a few inharmonic partials that ring out.
  const strike = (at: number, base: number, level: number) => {
    [1, 2.76, 5.4, 8.93].forEach((ratio, k) => {
      const osc = ctx.createOscillator();
      const gain = ctx.createGain();
      osc.type = "sine";
      osc.frequency.value = base * ratio;
      const peak = level / (k + 1);
      gain.gain.setValueAtTime(0.0001, at);
      gain.gain.exponentialRampToValueAtTime(peak, at + 0.005);
      gain.gain.exponentialRampToValueAtTime(0.0001, at + 1.4 / (k + 1));
      osc.connect(gain).connect(out);
      osc.start(at);
      osc.stop(at + 1.5);
    });
  };
  strike(t0 + 0.07, 1568, 0.8); // G6
  strike(t0 + 0.19, 2093, 0.9); // C7
}
