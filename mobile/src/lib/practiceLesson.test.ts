// The lesson (three drills in a row) and the streak prizes: the hero's words, the reward line, what comes after a
// drill and how a prize unwraps. The same cases as the web's web-site/tests/practice-lesson.test.mjs.
import { test } from "node:test";
import assert from "node:assert/strict";
import * as L from "./practiceLesson.ts";

const streak = (current: number, best: number, todayDone = false, frozenYesterday = false) => ({ current, best, todayDone, frozenYesterday });

test("LESSON_DRILLS is three", () => {
  assert.equal(L.LESSON_DRILLS, 3);
});

test("heroLine: the day's one thing, by streak and lesson", () => {
  assert.deepEqual(L.heroLine(streak(5, 9), false), { title: "Today", line: "1 drill keeps your 5-day streak" });
  assert.deepEqual(L.heroLine(streak(5, 9, false, true), false), { title: "Today", line: "Your streak is frozen today: sing to keep it going" });
  assert.deepEqual(L.heroLine(streak(0, 0), false), { title: "Today", line: "Sing your first drill today" });
  assert.deepEqual(L.heroLine(streak(0, 4), false), { title: "Today", line: "Start a new streak today" });
  assert.deepEqual(L.heroLine(streak(6, 9, true), true), { title: "Lesson done", line: "Your 6-day streak is safe" });
  assert.deepEqual(L.heroLine(streak(6, 9, true), false), { title: "Today", line: "Your 6-day streak is safe. One more lesson?" });
});

const track = (over: object = {}) => ({
  steps: [], daysToNext: 3, nextKind: "transcription" as const, unusedTranscriptions: 0, waiting: false, ...over,
});
const step = (state: "earned" | "next" | "ahead") => ({ key: "streak-7", day: 7, kind: "transcription" as const, amount: 1, state });

test("prizeLine: the next prize, waiting, done or nothing", () => {
  assert.equal(L.prizeLine(null), null);
  assert.equal(L.prizeLine(track({ waiting: true })), "Verify your email to collect your prize");
  assert.equal(L.prizeLine(track({ daysToNext: 1 })), "1 day to a free song");
  assert.equal(L.prizeLine(track({ daysToNext: 4 })), "4 days to a free song");
  assert.equal(L.prizeLine(track({ daysToNext: 1, nextKind: "proDays" })), "1 day to a week of Pro");
  assert.equal(L.prizeLine(track({ daysToNext: 12, nextKind: "proDays" })), "12 days to a week of Pro");
  assert.equal(L.prizeLine(track({ daysToNext: null, nextKind: null, steps: [step("earned"), step("earned")] })), "Every streak prize collected");
  assert.equal(L.prizeLine(track({ daysToNext: null, nextKind: null, steps: [step("earned"), step("ahead")] })), null);
  assert.equal(L.prizeLine(track({ daysToNext: null, nextKind: null, steps: [] })), null);
});

const after = (over: object = {}) => ({ done: 1, heartsLeft: 3, pro: false, marksLeftToday: 20, nextReady: true, error: false, ...over });

test("lessonAfter: next, summary, out of hearts or retry", () => {
  assert.equal(L.lessonAfter(after()), "next");
  assert.equal(L.lessonAfter(after({ done: 3 })), "summary");
  assert.equal(L.lessonAfter(after({ done: 3, heartsLeft: 0 })), "summary");
  assert.equal(L.lessonAfter(after({ heartsLeft: 0 })), "outOfHearts");
  assert.equal(L.lessonAfter(after({ heartsLeft: 0, pro: true })), "next");
  assert.equal(L.lessonAfter(after({ heartsLeft: null })), "next");
  assert.equal(L.lessonAfter(after({ marksLeftToday: 0 })), "summary");
  assert.equal(L.lessonAfter(after({ error: true, nextReady: false })), "retry");
  assert.equal(L.lessonAfter(after({ error: true, nextReady: true })), "next");
});

test("prizeUnwrap: a song is used now, Pro days are just shown", () => {
  const song = { key: "streak-7", kind: "transcription" as const, amount: 1, title: "A free song", line: "Use it any time.", proUntilUtc: null };
  assert.deepEqual(L.prizeUnwrap(song), { title: "A free song", line: "Use it any time.", action: "record", actionLabel: "Use it now" });
  const pro = { key: "streak-30", kind: "proDays" as const, amount: 7, title: "A week of Pro", line: "Pro runs to Sunday.", proUntilUtc: "2026-12-25T00:00:00Z" };
  assert.deepEqual(L.prizeUnwrap(pro), { title: "A week of Pro", line: "Pro runs to Sunday.", action: "none", actionLabel: null });
});

test("homeChipPrize: only 3 days or less and not waiting", () => {
  assert.equal(L.homeChipPrize(null), null);
  assert.equal(L.homeChipPrize(track({ daysToNext: 3 })), "3 days to a free song");
  assert.equal(L.homeChipPrize(track({ daysToNext: 1, nextKind: "proDays" })), "1 day to a week of Pro");
  assert.equal(L.homeChipPrize(track({ daysToNext: 4 })), null);
  assert.equal(L.homeChipPrize(track({ daysToNext: 2, waiting: true })), null);
  assert.equal(L.homeChipPrize(track({ daysToNext: null, nextKind: null, steps: [step("earned")] })), null);
});
