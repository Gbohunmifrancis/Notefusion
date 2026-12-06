// Pro's Trim: the part chosen and its words (assets/trim-window.js). The same cases as mobile/src/lib/trimWindow.test.ts.
import { test } from "node:test";
import assert from "node:assert/strict";
import { createRequire } from "node:module";

const T = createRequire(import.meta.url)("../assets/trim-window.js");

test("clock and lengths read as a player's do", () => {
  assert.equal(T.clock(0), "0:00");
  assert.equal(T.clock(65.9), "1:05");
  assert.equal(T.clock(-3), "0:00");
  assert.equal(T.clock(Number.NaN), "0:00");
  assert.equal(T.lengthLabel(36.4), "36 s");
  assert.equal(T.lengthLabel(65), "1:05");
  assert.equal(T.label({ start: 12, end: 48 }), "0:12 – 0:48 · 36 s");
});

test("the whole recording, up to fifteen minutes, is where the handles start", () => {
  assert.deepEqual(T.wholeWindow(42.34), { start: 0, end: 42.3 });
  assert.deepEqual(T.wholeWindow(500), { start: 0, end: 500 });
  assert.deepEqual(T.wholeWindow(1000), { start: 0, end: 900 });
  assert.deepEqual(T.wholeWindow(Number.NaN), { start: 0, end: 0 });
  assert.equal(T.isWhole({ start: 0, end: 42.3 }, 42.34), true);
  assert.equal(T.isWhole({ start: 1, end: 42.3 }, 42.34), false);
  assert.equal(T.isWhole({ start: 0, end: 500 }, 500), true);
  assert.equal(T.isWhole({ start: 0, end: 900 }, 1000), true);
});

test("the handles stay on the recording, three seconds apart, at most fifteen minutes apart", () => {
  const win = { start: 0, end: 40 };
  assert.deepEqual(T.moveStart(win, 12.34, 40), { start: 12.3, end: 40 });
  assert.deepEqual(T.moveStart(win, 39, 40), { start: 37, end: 40 });
  assert.deepEqual(T.moveStart(win, -5, 40), { start: 0, end: 40 });
  assert.deepEqual(T.moveEnd({ start: 10, end: 40 }, 11, 40), { start: 10, end: 13 });
  assert.deepEqual(T.moveEnd({ start: 10, end: 30 }, 99, 40), { start: 10, end: 40 });
  // A recording longer than fifteen minutes: the other handle follows.
  assert.deepEqual(T.moveEnd({ start: 0, end: 900 }, 950, 1000), { start: 50, end: 950 });
  assert.deepEqual(T.moveStart({ start: 100, end: 1000 }, 50, 1000), { start: 50, end: 950 });
  // A take shorter than the gap keeps all of it.
  assert.deepEqual(T.moveEnd({ start: 0, end: 2 }, 0.5, 2), { start: 0, end: 2 });
});

test("a part the server would refuse is said in words first", () => {
  assert.equal(T.problem({ start: 2, end: 9 }, 40), null);
  assert.equal(T.problem({ start: 5, end: 7 }, 40), "Pick a part longer than two seconds.");
  assert.equal(T.problem({ start: 0, end: 950 }, 1000), "Pick up to 15:00 of the recording.");
  assert.equal(T.problem({ start: 30, end: 45 }, 40), "The part runs past the end of the recording.");
  assert.equal(T.problem({ start: -1, end: 9 }, 40), "Pick a part of the recording.");
  assert.equal(T.problem(null, 40), "Pick a part of the recording.");
});

test("a trim is sent under its take's key and its part, so a second tap is the same job", () => {
  assert.equal(T.sendKey("job-7", { start: 2.5, end: 9 }), "job-7.trim-25-90");
  assert.equal(T.sendKey(null, { start: 0, end: 30 }), "take.trim-0-300");
  assert.ok(T.sendKey("x".repeat(300), { start: 0, end: 30 }).length <= 200);
});

test("a finished take is kept for 24 hours", () => {
  const now = 1_800_000_000_000;
  assert.equal(T.expired(now - 23 * 3600e3, now), false);
  assert.equal(T.expired(now - 25 * 3600e3, now), true);
  assert.equal(T.expired(0, now), true);
});

test("a link has its section picker and a page has nothing to trim", () => {
  assert.equal(T.availability({ from: "upload" }), "ok");
  assert.equal(T.availability({ from: "mic" }), "ok");
  assert.equal(T.availability({ from: "link" }), "link");
  assert.equal(T.availability({ fromLink: true }), "link");
  assert.equal(T.availability({ source: { provider: "youtube" } }), "link");
  assert.equal(T.availability({ from: "upload", page: true }), "page");
  assert.equal(T.availability(null), "page");
});

test("the waveform is each slice's loudest sample, the loudest at 1 (web only)", () => {
  assert.deepEqual(T.peaks([0, 0.5, -0.25, 0.1, 0, -1], 3), [0.5, 0.25, 1]);
  assert.deepEqual(T.peaks([0, 0, 0, 0], 2), [0, 0]);
  assert.deepEqual(T.peaks([], 2), [0, 0]);
});
