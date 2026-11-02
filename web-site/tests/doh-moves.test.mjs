// node --test web-site/tests/*.test.mjs
// doh-moves.js: Doh's moves in Practice, frame by frame (played by doh-live.js). mobile/src/lib/dohMoves.test.ts holds
// the same cases for the phone's copy.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/doh-moves.js", import.meta.url), "utf8"), { window });
const D = window.NfDohMoves;
const plain = (value) => JSON.parse(JSON.stringify(value));
const near = (a, b, eps = 1e-6) => Math.abs(a - b) <= eps;
const ONE_SHOTS = ["appear", "hello", "celebrate"];
const LOOPS = ["idle", "think", "oops", "sleep", "point", "love", "sing"];

test("every one-shot ends at rest, and every loop goes round from where it loops", () => {
  for (const name of ONE_SHOTS) {
    const m = D.MOVES[name], end = D.sample(name, m.dur);
    assert.ok(near(end.sx, 1) && near(end.sy, 1) && near(end.rot, 0) && near(end.ty, 0), name);
    assert.equal(D.finished(name, m.dur), true, name);
    assert.equal(D.finished(name, m.dur - 0.01), false, name);
  }
  for (const name of LOOPS) {
    const m = D.MOVES[name], span = m.dur - m.loopFrom;
    assert.equal(D.finished(name, 99), false, name);
    for (const x of [0.1, 0.37, span * 0.8]) {
      const a = D.sample(name, m.loopFrom + x), b = D.sample(name, m.loopFrom + 3 * span + x);
      assert.ok(near(a.sy, b.sy, 1e-9) && near(a.rot, b.rot, 1e-9) && near(a.ty, b.ty, 1e-9), `${name} at ${x}`);
    }
  }
});

test("a change of pose happens inside a squash or a stretch, where the eye does not catch it", () => {
  for (const [name, m] of Object.entries(D.MOVES)) {
    if (!m.pose || !m.poseAt) continue;
    const at = D.sample(name, m.poseAt);
    assert.ok(Math.abs(at.sy - 1) > 0.005, `${name}: sy ${at.sy} at the swap`);
    assert.equal(at.pose, m.pose, name);
    assert.equal(D.sample(name, m.poseAt - 0.01, { pose: "wave" }).pose, "wave", `${name} keeps the pose before`);
  }
});

test("the big moves crouch before they jump (anticipation) and squash when they land", () => {
  for (const name of ["hello", "celebrate"]) {
    const m = D.MOVES[name];
    const crouch = m.keys.sy[1], jump = m.keys.ty.find(([, v]) => v < 0);
    assert.ok(crouch[1] < 1 && crouch[0] < jump[0], `${name} crouches first`);
  }
  const top = D.sample("celebrate", 0.62), land = D.sample("celebrate", 0.86);
  assert.ok(top.ty < -40 && land.ty === 0 && land.sy < 0.9 && land.sx > 1.1);
});

test("he blinks on his own clock: about every 2.6–5.8 s, 0.14 s each, and two Dohs not together", () => {
  const blinks = (seed) => {
    let n = 0, was = false;
    for (let t = 0; t < 60; t += 0.01) { const on = D.blinkAt(t, seed); if (on && !was) n++; was = on; }
    return n;
  };
  const n = blinks(0);
  assert.ok(n >= Math.floor(60 / 5.8) - 1 && n <= Math.ceil(60 / 2.6), String(n));
  const together = [];
  for (let t = 0; t < 30; t += 0.01) together.push(D.blinkAt(t, 1) === D.blinkAt(t, 2) && D.blinkAt(t, 1));
  assert.ok(together.filter(Boolean).length < 30, "seeds keep them apart");
  // Only a pose with open eyes blinks.
  const t = (() => { for (let x = 0; x < 20; x += 0.01) if (D.blinkAt(x, 0)) return x; })();
  assert.equal(D.sample("idle", 1, { since: t, pose: "wave" }).blink, true);
  assert.equal(D.sample("sleep", 1, { since: t }).blink, false);
});

test("a tap squishes him, squeezes his eyes, bounces back and leaves him as he was", () => {
  const base = D.sample("idle", 1, { pose: "wave" });
  const squish = D.sample("idle", 1, { pose: "wave", poke: 0.09 });
  assert.ok(squish.sy < base.sy * 0.9 && squish.sx > base.sx * 1.1);
  assert.equal(D.sample("idle", 1, { pose: "wave", poke: 0.1 }).blink, true);
  const after = D.sample("idle", 1, { pose: "wave", poke: D.POKE.dur });
  assert.ok(near(after.sy, base.sy) && near(after.sx, base.sx) && near(after.ty, base.ty));
});

test("the effects: confetti bursts and falls away, the thought bubble stays while he thinks, z's and notes keep coming", () => {
  assert.equal(D.effects("celebrate", 0.4).length, 0);
  const burst = D.effects("celebrate", 0.55).filter((p) => p.art.startsWith("confetti-") && p.art !== "confetti-sparkle");
  assert.ok(burst.length >= 8);
  assert.equal(D.effects("celebrate", 2.2).length, 0);
  for (const t of [0.5, 5, 60]) assert.equal(D.effects("think", t).filter((p) => p.art === "fx-bubble").length, 1);
  assert.ok(D.effects("sleep", 30).some((p) => p.art === "fx-z"));
  assert.ok(D.effects("sing", 30).some((p) => p.art === "fx-note"));
  assert.ok(D.effects("love", 30).some((p) => p.art === "fx-heart"));
  for (const name of Object.keys(D.MOVES)) {
    for (let t = 0; t < 8; t += 0.05) {
      for (const p of D.effects(name, t)) {
        assert.ok(p.o >= -1e-9 && p.o <= 1 + 1e-9 && Number.isFinite(p.x) && Number.isFinite(p.y), `${name} ${t}`);
        assert.ok(!/gold/.test(p.art), "never Pro's gold");
      }
    }
  }
});

test("the buddy's moods are moves, and the pose he rests in after", () => {
  assert.deepEqual(plain(D.moveForMood("wave")), { move: "hello", pose: "wave" });
  assert.deepEqual(plain(D.moveForMood("cheer")), { move: "celebrate", pose: "cheer" });
  assert.deepEqual(plain(D.moveForMood("sing")), { move: "sing", pose: "sing" });
  assert.deepEqual(plain(D.moveForMood("sleepy")), { move: "sleep", pose: "sleepy" });
  assert.deepEqual(plain(D.moveForMood("worried")), { move: "oops", pose: "worried" });
  assert.deepEqual(plain(D.moveForMood("encourage")), { move: "point", pose: "encourage" });
  assert.deepEqual(plain(D.moveForMood("thinking")), { move: "think", pose: "think" });
  assert.deepEqual(plain(D.moveForMood("handoff")), { move: "hello", pose: "handoff" });
  assert.deepEqual(plain(D.moveForMood("anything else")), { move: "hello", pose: "wave" });
});

test("one tap is a poke; the third quick one, and he sings d m s d'", () => {
  assert.equal(D.tapReaction([], 1000), "poke");
  assert.equal(D.tapReaction([400], 1000), "poke");
  assert.equal(D.tapReaction([200, 600], 1000), "sing");
  assert.equal(D.tapReaction([-2000, 600], 1000), "poke");
  assert.deepEqual(plain(D.SING_TUNE), [0, 4, 7, 12]);
});
