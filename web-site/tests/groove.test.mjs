// The practice groove under the sheet (assets/groove.js): where each pass of the loop starts in the recording and how fast
// it plays. Review Focus 4: the loop's bar 1 lands on the sheet's bar 1 and every pass on a bar line, through the song's own
// beat times when the sheet has them (backing-clock.js's mapping, the same one the notes play on), else steady at the
// sheet's tempo from its origin; 3/4 and 4/4; after a tempo edit it plays at sheet tempo ÷ the groove's tempo.
import { test } from "node:test";
import assert from "node:assert/strict";
import { createRequire } from "node:module";

const require = createRequire(import.meta.url);
const G = require("../assets/groove.js");
const BC = require("../assets/backing-clock.js");
const near = (actual, expected, eps = 1e-9, msg = "") => assert.ok(Math.abs(actual - expected) <= eps, `${msg} ${actual} is not ${expected}`);

test("bars of a meter: 4/4 is four beats, 3/4 three", () => {
  assert.equal(G.beatsPerBar("4/4"), 4);
  assert.equal(G.beatsPerBar("3/4"), 3);
  assert.equal(G.loopBeats({ bars: 8, meter: "4/4" }), 32);
  assert.equal(G.loopBeats({ bars: 4, meter: "3/4" }), 12);
});

test("steady at the sheet's tempo from its origin: every pass starts on a bar line, bar 1 first", () => {
  const sheet = { tempo: 96, beatOriginSec: 0.5, meter: "4/4", bars: 8, grooveBpm: 96 };
  const loops = G.loopStarts({ ...sheet, fromBeat: 0, toBeat: 96 });
  assert.deepEqual(loops.map((l) => l.beat), [0, 32, 64]);
  near(loops[0].atSec, 0.5, 1e-9, "bar 1 of the loop on the sheet's bar 1");
  near(loops[1].atSec, 0.5 + 32 * 60 / 96);
  near(loops[2].atSec, 0.5 + 64 * 60 / 96);
  for (const l of loops) near(l.rate, 1);
});

test("3/4: a four-bar loop is twelve beats, its passes on the sheet's bar lines", () => {
  const loops = G.loopStarts({ tempo: 90, beatOriginSec: 0, meter: "3/4", bars: 4, grooveBpm: 90, fromBeat: 0, toBeat: 36 });
  assert.deepEqual(loops.map((l) => l.beat), [0, 12, 24]);
  for (const l of loops) {
    assert.equal(l.beat % 3, 0, "on a 3/4 bar line");
    near(l.atSec, l.beat * 60 / 90);
    near(l.rate, 1);
  }
});

test("after a tempo edit the loop plays at the sheet's tempo ÷ the groove's", () => {
  const loops = G.loopStarts({ tempo: 120, beatOriginSec: 1, meter: "4/4", bars: 4, grooveBpm: 96, fromBeat: 0, toBeat: 32 });
  assert.deepEqual(loops.map((l) => l.beat), [0, 16]);
  for (const l of loops) near(l.rate, 120 / 96, 1e-9, "rate");
  near(loops[1].atSec, 1 + 16 * 0.5, 1e-9, "the second pass at bar 5 of the sheet's new tempo");
  const slower = G.loopStarts({ tempo: 72, beatOriginSec: 0, meter: "3/4", bars: 4, grooveBpm: 96, fromBeat: 0, toBeat: 12 });
  near(slower[0].rate, 72 / 96);
});

test("with the song's beat times every pass starts where its bar falls in the recording, at that stretch's own speed", () => {
  // A band that drifts: 0.5 s a beat for the first eight beats, then 0.6 s.
  const beatTimesSec = [];
  let t = 2.0;
  for (let i = 0; i < 40; i++) { beatTimesSec.push(Number(t.toFixed(6))); t += i < 8 ? 0.5 : 0.6; }
  const clock = { tempo: 120, beatOriginSec: 0, beatTimesSec };
  const loops = G.loopStarts({ ...clock, meter: "4/4", bars: 2, grooveBpm: 120, fromBeat: 0, toBeat: 24 });
  assert.deepEqual(loops.map((l) => l.beat), [0, 8, 16]);
  for (const l of loops) near(l.atSec, BC.audioTimeOfBeat(l.beat, clock), 1e-9, "on the recording's own bar line");
  near(loops[0].atSec, 2.0);
  near(loops[1].atSec, beatTimesSec[8]);
  // The groove's 8 beats at 120 BPM last 4 s; the first stretch is 4 s in the recording, the next 4.8 s.
  near(loops[0].rate, 1);
  near(loops[1].rate, 4 / 4.8);
  // A tempo typed in does not move a song that keeps its beat times: the recording is the clock.
  const edited = G.loopStarts({ ...clock, tempo: 90, meter: "4/4", bars: 2, grooveBpm: 120, fromBeat: 0, toBeat: 8 });
  near(edited[0].atSec, 2.0);
  near(edited[0].rate, 1);
});

test("playing from the middle of a pass hands back that pass, and where in it the recording is", () => {
  const opts = { tempo: 96, beatOriginSec: 0.5, meter: "4/4", bars: 8, grooveBpm: 96 };
  const loops = G.loopStarts({ ...opts, fromBeat: 40, toBeat: 41 });
  assert.deepEqual(loops.map((l) => l.beat), [32]);
  const audioAt40 = 0.5 + 40 * 60 / 96;
  near(G.offsetIn(loops[0], audioAt40), 8 * 60 / 96, 1e-9, "eight beats into the loop's own file");
  // At a faster sheet the file is read faster, so the same eight beats sit further into it per second of recording.
  const fast = G.loopStarts({ ...opts, tempo: 120, fromBeat: 40, toBeat: 41 })[0];
  near(G.offsetIn(fast, 0.5 + 40 * 0.5), 8 * 60 / 96, 1e-9);
});

test("a pickup before bar 1 has no groove: the first pass starts on bar 1", () => {
  const loops = G.loopStarts({ tempo: 100, beatOriginSec: 0, meter: "3/4", bars: 4, grooveBpm: 100, fromBeat: -1, toBeat: 13 });
  assert.deepEqual(loops.map((l) => l.beat), [0, 12]);
  assert.deepEqual(G.loopStarts({ tempo: 100, meter: "4/4", bars: 4, grooveBpm: 100, fromBeat: -2, toBeat: -1 }), []);
});

test("nothing for a groove that cannot be placed", () => {
  assert.deepEqual(G.loopStarts({ tempo: 100, meter: "4/4", bars: 0, grooveBpm: 100, fromBeat: 0, toBeat: 8 }), []);
  assert.deepEqual(G.loopStarts({ tempo: 100, meter: "4/4", bars: 4, grooveBpm: 0, fromBeat: 0, toBeat: 8 }), []);
  assert.deepEqual(G.loopStarts({ tempo: 100, meter: "4/4", bars: 4, grooveBpm: 100, fromBeat: 8, toBeat: 8 }), []);
});
