/**
 * Doh's moves in Practice: what he does, frame by frame, and when. A copy of web-site/assets/doh-moves.js (the same
 * numbers and the same tests: dohMoves.test.ts ↔ web-site/tests/doh-moves.test.mjs), played by
 * components/practice/LiveDoh; pure, no clock of its own.
 *
 * A character studio's craft, kept to Doh's own look: every move turns and squashes about his feet; a big move starts
 * with anticipation and ends with overshoot and settle; a change of pose happens inside a squash; he blinks on his own
 * clock; the effects are in his colours, never Pro's gold. `sample` says where he is t seconds into a move, `effects`
 * the pieces around him (on his 200 box), `moveForMood` the Practice buddy's mood as a move, `tapReaction` one tap's
 * poke or three quick taps' song.
 */

export type MoveName = "idle" | "appear" | "hello" | "think" | "celebrate" | "oops" | "sleep" | "point" | "love" | "sing";
type Ease = "lin" | "in" | "out" | "io";
/** [time, value, ease into it]. */
type Key = readonly [number, number, Ease?];
type Keys = { sx?: readonly Key[]; sy?: readonly Key[]; rot?: readonly Key[]; ty?: readonly Key[] };
type FxKind = "confetti" | "sparkle" | "bubble" | "z" | "heart" | "note";
interface Move {
  dur: number;
  /** A looping move plays on from here after its first pass; null: a one-shot. */
  loopFrom: number | null;
  /** The pose it takes (null keeps his), from poseAt seconds in. */
  pose: string | null;
  poseAt?: number;
  keys: Keys;
  fx?: readonly { kind: FxKind; at: number; every?: number }[];
}
/** Where he is: scale about his feet, rotation (degrees), rise (his 200 box, negative is up), his pose, mid-blink. */
export interface Frame { sx: number; sy: number; rot: number; ty: number; pose: string; blink: boolean }
/** One effect piece on his 200 box: art, centre, scale, rotation (degrees), opacity. */
export interface Piece { art: string; x: number; y: number; s: number; r: number; o: number }
export interface SampleOptions {
  /** The pose he had before this move. */
  pose?: string;
  /** Seconds since the last tap, or null. */
  poke?: number | null;
  /** Seconds since he appeared (his blink clock), or null for no blinks. */
  since?: number | null;
  seed?: number;
}

const EASE: Record<string, (t: number) => number> = {
  lin: (t) => t,
  in: (t) => t * t,
  out: (t) => 1 - (1 - t) * (1 - t),
  io: (t) => 0.5 - 0.5 * Math.cos(Math.PI * t),
};
function clamp01(t: number): number { return t < 0 ? 0 : t > 1 ? 1 : t; }
/** A repeatable "random" number in 0..1 for (i, k): the same on every run and on both clients. */
export function rnd(i: number, k = 0): number { const x = Math.sin(i * 12.9898 + k * 78.233) * 43758.5453; return x - Math.floor(x); }

/** A track's value at t: keys are [time, value, ease into it]. */
export function track(keys: readonly Key[] | undefined, t: number, rest: number): number {
  if (!keys || !keys.length) return rest;
  if (t <= keys[0]![0]) return keys[0]![1];
  for (let i = 1; i < keys.length; i++) {
    if (t <= keys[i]![0]) {
      const a = keys[i - 1]!, b = keys[i]!, span = b[0] - a[0];
      return span <= 0 ? b[1] : a[1] + (b[1] - a[1]) * (EASE[b[2] || "io"]!)(clamp01((t - a[0]) / span));
    }
  }
  return keys[keys.length - 1]![1];
}

/** The poses with open eyes have a blink twin (doh-<pose>-blink). */
export const BLINKS: readonly string[] = ["wave", "encourage", "think", "point"];
const CONFETTI = ["confetti-sparkle", "confetti-quaver", "confetti-dot", "confetti-ribbon", "confetti-tri", "confetti-beamed"];

/**
 * The moves. dur: seconds; loopFrom: a looping move plays on from here after its first pass (null: a one-shot);
 * pose: the pose it takes (null keeps the one he has), from poseAt seconds in (inside the squash);
 * keys: sx, sy, rot (degrees), ty (his box: 200 is his height, negative is up); fx: the effects.
 */
export const MOVES: Record<MoveName, Move> = {
  idle: {
    dur: 4, loopFrom: 0, pose: null,
    keys: {
      sy: [[0, 1], [2, 1.022], [4, 1]], sx: [[0, 1], [2, 0.99], [4, 1]],
      rot: [[0, 0], [1, 0.8], [3, -0.8], [4, 0]],
    },
  },
  appear: {
    dur: 0.9, loopFrom: null, pose: null,
    keys: {
      sy: [[0, 0.3], [0.35, 1.12, "out"], [0.55, 0.92], [0.72, 1.03], [0.9, 1]],
      sx: [[0, 0.3], [0.35, 0.9, "out"], [0.55, 1.08], [0.72, 0.98], [0.9, 1]],
      ty: [[0, 10], [0.35, -14, "out"], [0.55, 0, "in"]],
    },
    fx: [{ kind: "sparkle", at: 0.45 }],
  },
  hello: {
    dur: 2, loopFrom: null, pose: "wave", poseAt: 0.15,
    keys: {
      sy: [[0, 1], [0.18, 0.92], [0.38, 1.06, "out"], [0.55, 0.97], [0.7, 1]],
      sx: [[0, 1], [0.18, 1.06], [0.38, 0.95, "out"], [0.55, 1.03], [0.7, 1]],
      ty: [[0, 0], [0.18, 2], [0.38, -12, "out"], [0.55, 0, "in"]],
      rot: [[0, 0], [0.6, 0], [0.85, -6], [1.1, 6], [1.35, -5], [1.6, 3], [2, 0]],
    },
  },
  think: {
    dur: 2.4, loopFrom: 0.3, pose: "think", poseAt: 0.1,
    keys: {
      sy: [[0, 1], [0.1, 0.95], [0.3, 1], [1.35, 1.015], [2.4, 1]],
      ty: [[0, 0], [0.3, 0], [1.35, -5], [2.4, 0]],
      rot: [[0, 0], [0.3, -3], [1.35, -1.5], [2.4, -3]],
    },
    fx: [{ kind: "bubble", at: 0.25 }],
  },
  celebrate: {
    dur: 2.2, loopFrom: null, pose: "cheer", poseAt: 0.2,
    keys: {
      sy: [[0, 1], [0.22, 0.86, "out"], [0.42, 1.12, "out"], [0.62, 1], [0.86, 0.86, "in"], [1.02, 1.04], [1.15, 1],
        [1.3, 0.94], [1.45, 1.05], [1.62, 0.95, "in"], [1.8, 1.02], [2.2, 1]],
      sx: [[0, 1], [0.22, 1.12, "out"], [0.42, 0.9, "out"], [0.62, 1], [0.86, 1.12, "in"], [1.02, 0.97], [1.15, 1],
        [1.3, 1.05], [1.45, 0.97], [1.62, 1.05, "in"], [1.8, 0.99], [2.2, 1]],
      ty: [[0, 0], [0.22, 3], [0.62, -46, "out"], [0.86, 0, "in"], [1.3, 0], [1.47, -16, "out"], [1.62, 0, "in"]],
      rot: [[0, 0], [0.5, 4], [0.75, -3], [0.9, 0]],
    },
    fx: [{ kind: "confetti", at: 0.5 }, { kind: "sparkle", at: 0.9 }],
  },
  oops: {
    dur: 3.2, loopFrom: 0.8, pose: "worried", poseAt: 0.04,
    keys: {
      sy: [[0, 1], [0.1, 0.9, "out"], [0.3, 1.02], [0.45, 1], [0.8, 1], [2, 1.015], [3.2, 1]],
      sx: [[0, 1], [0.1, 1.08, "out"], [0.3, 0.99], [0.45, 1]],
      ty: [[0, 0], [0.1, 3, "out"], [0.3, 0]],
      rot: [[0, 0], [0.12, -5], [0.2, 5], [0.28, -4], [0.36, 4], [0.44, -2], [0.52, 1.5], [0.6, 0], [0.8, 0],
        [2, -1.5], [3.2, 0]],
    },
  },
  sleep: {
    dur: 4.8, loopFrom: 0.4, pose: "sleepy", poseAt: 0.1,
    keys: {
      sy: [[0, 1], [0.15, 0.95], [0.4, 1], [2.6, 1.035], [4.8, 1]],
      sx: [[0, 1], [0.15, 1.03], [0.4, 1], [2.6, 0.985], [4.8, 1]],
      rot: [[0, 0], [0.4, -2], [2.6, -3], [4.8, -2]],
    },
    fx: [{ kind: "z", at: 0.6, every: 1.6 }],
  },
  point: {
    dur: 2, loopFrom: 0.6, pose: "point", poseAt: 0.1,
    keys: {
      sy: [[0, 1], [0.12, 0.94], [0.35, 1.03], [0.6, 1]],
      rot: [[0, 0], [0.12, -2], [0.35, 7, "out"], [0.45, 8], [0.6, 6], [1.25, 6], [1.38, 10, "out"], [1.52, 6],
        [1.6, 8], [1.75, 6], [2, 6]],
      ty: [[0, 0], [0.35, -3], [0.6, 0]],
    },
    fx: [{ kind: "sparkle", at: 1.38, every: 1.4 }],
  },
  love: {
    dur: 1.6, loopFrom: 0.2, pose: "love", poseAt: 0.08,
    keys: {
      sy: [[0, 1], [0.08, 0.94], [0.2, 1], [0.32, 1.045, "out"], [0.46, 1], [0.6, 1.045, "out"], [0.85, 1], [1.6, 1]],
      sx: [[0, 1], [0.08, 1.04], [0.2, 1], [0.32, 1.035, "out"], [0.46, 1], [0.6, 1.035, "out"], [0.85, 1], [1.6, 1]],
      rot: [[0, 0], [0.8, 2], [1.6, 0]],
    },
    fx: [{ kind: "heart", at: 0.32, every: 0.8 }],
  },
  sing: {
    dur: 1.2, loopFrom: 0, pose: "sing", poseAt: 0.05,
    keys: {
      sy: [[0, 1], [0.3, 1.045, "out"], [0.6, 0.97], [0.9, 1.04, "out"], [1.2, 1]],
      sx: [[0, 1], [0.3, 0.97, "out"], [0.6, 1.025], [0.9, 0.975, "out"], [1.2, 1]],
      rot: [[0, -2], [0.6, 2], [1.2, -2]],
      ty: [[0, 0], [0.3, -4, "out"], [0.6, 0, "in"], [0.9, -3, "out"], [1.2, 0, "in"]],
    },
    fx: [{ kind: "note", at: 0.1, every: 0.6 }],
  },
};

/** A tap: a squish, the eyes squeezed shut, a bounce back, laid over whatever he is doing. */
export const POKE: { dur: number; keys: Keys; squeeze: readonly [number, number] } = {
  dur: 0.42,
  keys: {
    sy: [[0, 1], [0.09, 0.84, "out"], [0.22, 1.07, "out"], [0.33, 0.98], [0.42, 1]],
    sx: [[0, 1], [0.09, 1.13, "out"], [0.22, 0.96, "out"], [0.33, 1.01], [0.42, 1]],
    ty: [[0, 0], [0.09, 0], [0.22, -7, "out"], [0.33, 0, "in"]],
  },
  squeeze: [0.04, 0.26],
};

/** Blinks on his own clock: a blink lasts this long, every 2.6–5.8 s. */
export const BLINK_FOR = 0.14;
export const BLINK_GAP: readonly [number, number] = [2.6, 5.8];
/** Idle moves (breath, sway, blinks) stop this long after his last move or tap; he rests still. */
export const IDLE_FOR = 30;

function moveOf(name: string): Move { return MOVES[name as MoveName] ?? MOVES.idle; }
/** Where t falls in the move's own timeline: a looping move goes round from loopFrom. */
function local(m: Move, t: number): number {
  if (t < m.dur || m.loopFrom == null) return Math.min(t, m.dur);
  const span = m.dur - m.loopFrom;
  return span <= 0 ? m.dur : m.loopFrom + ((t - m.loopFrom) % span);
}
export function finished(name: string, t: number): boolean { const m = moveOf(name); return m.loopFrom == null && t >= m.dur; }

/** Whether he is mid-blink t seconds after he appeared (seed: several Dohs never blink together). */
export function blinkAt(t: number, seed = 0): boolean {
  let at = 1.2 + rnd(seed, 1) * BLINK_GAP[0];
  for (let i = 0; at <= t && i < 10000; i++) {
    if (t < at + BLINK_FOR) return true;
    at += BLINK_GAP[0] + rnd(i, seed + 3) * (BLINK_GAP[1] - BLINK_GAP[0]);
  }
  return false;
}

/**
 * Where he is: t seconds into `name`, `since` seconds since he appeared (his blink clock), `poke` seconds since the
 * last tap (or null), `pose`: the pose he had before this move (kept until the move takes its own).
 */
export function sample(name: string, t: number, o: SampleOptions = {}): Frame {
  const m = moveOf(name), u = local(m, t), k = m.keys;
  const pose = m.pose && u >= (m.poseAt || 0) ? m.pose : (o.pose || m.pose || "wave");
  const out: Frame = { sx: track(k.sx, u, 1), sy: track(k.sy, u, 1), rot: track(k.rot, u, 0), ty: track(k.ty, u, 0), pose: pose, blink: false };
  const p = o.poke;
  if (p != null && p >= 0 && p < POKE.dur) {
    out.sx *= track(POKE.keys.sx, p, 1); out.sy *= track(POKE.keys.sy, p, 1); out.ty += track(POKE.keys.ty, p, 0);
    if (p >= POKE.squeeze[0] && p < POKE.squeeze[1]) out.blink = true;
  }
  if (!out.blink && o.since != null) out.blink = blinkAt(o.since, o.seed);
  if (BLINKS.indexOf(out.pose) < 0) out.blink = false;
  return out;
}

/** One piece of an effect, on his 200 box: art, centre x/y, scale, rotation (degrees), opacity. */
function piece(art: string, x: number, y: number, s: number, r = 0, o = 1): Piece { return { art, x, y, s, r, o }; }

/** An effect's pieces `age` seconds after it started (empty when it is over). */
function burst(kind: FxKind, age: number, n = 0): Piece[] {
  const out: Piece[] = [];
  let i: number;
  if (kind === "confetti") {
    if (age > 1.5) return out;
    for (i = 0; i < 14; i++) {
      const ang = (-90 + (rnd(i, 11) - 0.5) * 150) * Math.PI / 180, speed = 150 + rnd(i, 12) * 140;
      const x = 100 + Math.cos(ang) * speed * age, y = 96 + Math.sin(ang) * speed * age + 260 * age * age;
      out.push(piece(CONFETTI[i % CONFETTI.length]!, x, y, 0.55 + rnd(i, 13) * 0.35, (rnd(i, 14) - 0.5) * 720 * age,
        age < 1.1 ? 1 : 1 - (age - 1.1) / 0.4));
    }
  } else if (kind === "sparkle") {
    if (age > 0.6) return out;
    const grow = age < 0.2 ? EASE.out(age / 0.2) : 1 - EASE.in((age - 0.2) / 0.4);
    for (i = 0; i < 3; i++) {
      const a = (-150 + i * 60 + n * 25) * Math.PI / 180;
      out.push(piece("confetti-sparkle", 100 + Math.cos(a) * 92, 104 + Math.sin(a) * 78, 0.7 * grow, i * 20, 1));
    }
  } else if (kind === "bubble") {
    const pop = age < 0.25 ? EASE.out(age / 0.25) * 1.08 : age < 0.35 ? 1.08 - 0.08 * ((age - 0.25) / 0.1) : 1;
    out.push(piece("fx-bubble", 166, 34 + Math.sin(age * 2.2) * 2.5, 0.95 * pop, 0, 1));
  } else if (kind === "z") {
    if (age > 2.4) return out;
    out.push(piece("fx-z", 150 + age * 16 + Math.sin(age * 3) * 4, 64 - age * 26, 0.45 + age * 0.22, -10 + age * 6,
      age < 0.3 ? age / 0.3 : age > 1.8 ? 1 - (age - 1.8) / 0.6 : 1));
  } else if (kind === "heart") {
    if (age > 1.6) return out;
    const side = n % 2 ? 1 : -1;
    out.push(piece("fx-heart", 100 + side * (18 + age * 22) + Math.sin(age * 5) * 5, 118 - age * 80, 0.35 + age * 0.3,
      side * 8, age < 0.2 ? age / 0.2 : age > 1.1 ? 1 - (age - 1.1) / 0.5 : 1));
  } else if (kind === "note") {
    if (age > 1.4) return out;
    const s2 = n % 2 ? 1 : -1;
    out.push(piece("fx-note", 100 + s2 * (46 + age * 34), 74 - age * 52 + Math.sin(age * 6) * 3, 0.55 + age * 0.15,
      s2 * 12, age < 0.15 ? age / 0.15 : age > 1 ? 1 - (age - 1) / 0.4 : 1));
  }
  return out;
}

/**
 * The pieces around him t seconds into `name`. A held effect (the bubble) stays while the move does; a repeating
 * one starts again every `every` seconds; the rest play once at `at`.
 */
export function effects(name: string, t: number): Piece[] {
  const m = moveOf(name);
  let out: Piece[] = [];
  (m.fx || []).forEach((f) => {
    if (t < f.at) return;
    if (f.kind === "bubble") { out = out.concat(burst("bubble", t - f.at, 0)); return; }
    if (!f.every) { out = out.concat(burst(f.kind, t - f.at, 0)); return; }
    const n = Math.floor((t - f.at) / f.every);
    // Each of the last few is still on its way up.
    for (let i = Math.max(0, n - 3); i <= n; i++) out = out.concat(burst(f.kind, t - f.at - i * f.every, i));
  });
  return out;
}

/** The Practice buddy's mood (practice-track.js mascotMood) as a move, and the pose he keeps resting after it. */
const MOOD: Record<string, { move: MoveName; pose: string }> = {
  wave: { move: "hello", pose: "wave" },
  handoff: { move: "hello", pose: "handoff" },
  sing: { move: "sing", pose: "sing" },
  cheer: { move: "celebrate", pose: "cheer" },
  encourage: { move: "point", pose: "encourage" },
  sleepy: { move: "sleep", pose: "sleepy" },
  worried: { move: "oops", pose: "worried" },
  thinking: { move: "think", pose: "think" },
  love: { move: "love", pose: "love" },
};
export function moveForMood(mood: string | null | undefined): { move: MoveName; pose: string } { const x = MOOD[mood ?? ""] ?? MOOD.wave!; return { move: x.move, pose: x.pose }; }

/** Three taps within this long and he sings. */
export const SING_TAPS = 3, SING_WITHIN_MS = 1500;
/** What he sings when tapped (semitones above doh, a quarter-second each): d m s d', and a single "doh" for a tap. */
export const SING_TUNE: readonly number[] = [0, 4, 7, 12];
export const CHIRP: readonly number[] = [12];
/** How long the sung tune lasts, in seconds, before he goes back to his mood. */
export const SING_FOR = 2.4;

/** A tap, given the times (ms) of the taps before it: a poke, or the third quick one, a song. */
export function tapReaction(times: readonly number[], now: number): "poke" | "sing" {
  const recent = times.filter((x) => now - x <= SING_WITHIN_MS);
  return recent.length + 1 >= SING_TAPS ? "sing" : "poke";
}
