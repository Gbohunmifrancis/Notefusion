// node --test web-site/tests/*.test.mjs
// practice-look.js: the Practice view's quiet look — the drill as a hymn-book line, the modulator column, the unit
// card's rows and the quests' and a mode path's words. The same cases as the phone's mobile/src/lib/practiceLook.test.ts.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/practice-look.js", import.meta.url), "utf8"), { window });
const L = window.NfPracticeLook;
const plain = (v) => JSON.parse(JSON.stringify(v));

const n = (solfa, pitchMidi, startBeat, durBeats, octaveMark = "") => ({ solfa, pitchMidi, startBeat, durBeats, octaveMark, degree: 0, conf: 1 });
const text = (parts) => (parts ? parts.map((p) => p.text).join("") : null);

test("hymnLine: a drill as a hymn book prints it, bars and beats and held notes", () => {
  const down = [n("m", 64, 0, 1), n("r", 62, 1, 1), n("d", 60, 2, 2)];
  assert.equal(text(L.hymnLine(down, "2/4")), "| m :r | d :– ||");
  assert.equal(text(L.hymnLine(down, "4/4")), "| m :r :d :– ||");
  // A note half a beat in; an octave mark stays on its syllable.
  const run = [n("d", 60, 0, 0.5), n("r", 62, 0.5, 0.5), n("t", 59, 1, 1, ","), n("d", 60, 2, 1)];
  assert.equal(text(L.hymnLine(run, "3/4")), "| d .r :t, :d ||");
  // A rest is a blank beat.
  assert.equal(text(L.hymnLine([n("d", 60, 1, 1)], "2/4")), "|   :d ||");
});

test("hymnLine: every syllable keeps its note's index, for the note due while singing", () => {
  const parts = L.hymnLine([n("r", 62, 1, 1), n("d", 60, 0, 1)], "2/4");
  assert.deepEqual(plain(parts.filter((p) => p.note != null).map((p) => [p.text, p.note])), [["d", 1], ["r", 0]]);
});

test("hymnLine: falls back (null) off the eighths, in eighth-note metres, on chords and when too long", () => {
  assert.equal(L.hymnLine([], "4/4"), null);
  assert.equal(L.hymnLine([n("d", 60, 0.25, 1)], "4/4"), null);
  assert.equal(L.hymnLine([n("d", 60, 0, 1)], "6/8"), null);
  assert.equal(L.hymnLine([n("d", 60, 0, 1), n("m", 64, 0, 1)], "4/4"), null);
  const long = Array.from({ length: 16 }, (_, i) => n("d", 60, i * 0.5, 0.5));
  assert.equal(L.hymnLine(long, "4/4"), null);
});

test("modulatorRungs: m r d shows s f m r d t, with the drill's three lit, a semitone apart in height", () => {
  const rungs = L.modulatorRungs([n("m", 64, 0, 1), n("r", 62, 1, 1), n("d", 60, 2, 1)]);
  assert.deepEqual(plain(rungs.map((r) => r.label)), ["s", "f", "m", "r", "d", "t,"]);
  assert.deepEqual(plain(rungs.filter((r) => r.lit).map((r) => r.label)), ["m", "r", "d"]);
  assert.deepEqual(plain(rungs.map((r) => r.below)), [0, 2, 3, 5, 7, 8]);
});

test("modulatorRungs: an octave drill marks the octaves and shows one step either side; a chromatic lights none", () => {
  const rungs = L.modulatorRungs([n("d", 67, 0, 1), n("s", 74, 1, 1), n("d", 79, 2, 1, "'"), n("fe", 73, 3, 1)]);
  assert.equal(rungs[0].label, "r'");
  assert.equal(rungs[rungs.length - 1].label, "t,");
  assert.deepEqual(plain(rungs.filter((r) => r.lit).map((r) => r.label)), ["d'", "s", "d"]);
  assert.deepEqual(plain(L.modulatorRungs([n("x", 60, 0, 1)])), []);
});

test("unitHeading, drillRow, chestAfter and drillOf", () => {
  const drill = { grade: "Grade 1", unit: "Doh, ray, me", title: "Steps down to doh", unitIndex: 1, unitCount: 3 };
  assert.deepEqual(plain(L.unitHeading(drill)), { meta: "Grade 1 · Unit 1 of 3", title: "Doh, ray, me" });
  assert.equal(L.unitHeading({ ...drill, grade: "" }), null);
  const notes = [n("m", 64, 0, 1), n("r", 62, 1, 1), n("d", 60, 2, 1)];
  assert.deepEqual(plain(L.drillRow({ kind: "current", index: 1 }, { title: "Steps down to doh", notes })), { title: "Steps down to doh", line: "m r d" });
  assert.deepEqual(plain(L.drillRow({ kind: "locked", index: 3 }, { title: "x", notes })), { title: "Drill 3", line: "Locked" });
  assert.deepEqual(plain(L.drillRow({ kind: "done", index: 1 }, { title: "x", notes })), { title: "Drill 1", line: "Done" });
  assert.equal(L.chestAfter(3), "Unit chest after the third drill");
  assert.equal(L.chestAfter(12), "Unit chest after drill 12");
  assert.equal(L.drillOf({ drillIndex: 1, drillCount: 3 }), "Drill 1 of 3");
  assert.equal(L.drillOf({ drillIndex: 0, drillCount: 0 }), null);
});

test("unitBarFraction: a tenth for the drill in hand, the rest for the drills behind (the phone's)", () => {
  assert.equal(L.unitBarFraction({ drillIndex: 1, drillCount: 3 }), 0.1);
  assert.ok(Math.abs(L.unitBarFraction({ drillIndex: 4, drillCount: 6 }) - 0.55) < 1e-9);
  assert.equal(L.unitBarFraction({ drillIndex: 0, drillCount: 0 }), 0);
});

test("the quests' heading and the chest that leads them", () => {
  const q = (done) => ({ code: "c", title: "t", progress: 0, target: 1, done });
  const quests = { quests: [q(true), q(false), q(false)], chestOpened: false, chestXp: 20 };
  assert.equal(L.questsDone(quests), "1 of 3 done");
  assert.deepEqual(plain(L.chestLead(quests)), { title: "Open today's chest", line: "Finish all three for +20 XP" });
  assert.equal(L.chestLead({ ...quests, chestOpened: true }).title, "Chest opened");
});

test("a mode path's subtitle, unit titles, trophy line and stop lines", () => {
  assert.equal(L.pathSubtitle("Hear a rhythm, clap it back", { stars: 0, maxStars: 15 }), "Hear a rhythm, clap it back · 0 of 15 stars");
  assert.equal(L.modeUnitTitle("Steady beats", 0, "Clap it back"), "Unit 1 · Steady beats");
  assert.equal(L.modeUnitTitle("Clap it back", 1, "Clap it back"), "Unit 2");
  assert.equal(L.unitTrophyLine({ complete: false, stops: [1, 2, 3] }, 0, 2), "Star all three to open Unit 2");
  assert.equal(L.unitTrophyLine({ complete: false, stops: [1] }, 1, 2), "Star it to finish the path");
  assert.equal(L.unitTrophyLine({ complete: true, stops: [1, 2] }, 0, 2), "Unit 1 done");
  assert.equal(L.stopLine({ best: null, state: "current" }), "Not tried yet");
  assert.equal(L.stopLine({ best: 84, state: "done" }), "Best 84");
  assert.equal(L.stopLine({ best: null, state: "jump" }), "Locked");
});

test("countAt eases out from one number to the next and lands on it; grouped groups thousands", () => {
  assert.equal(L.countAt(100, 120, 0), 100);
  assert.equal(L.countAt(100, 120, 1), 120);
  assert.equal(L.countAt(100, 120, 2), 120);
  assert.ok(L.countAt(100, 120, 0.5) > 110);
  assert.equal(L.grouped(1240), "1,240");
  assert.equal(L.grouped(80), "80");
});
