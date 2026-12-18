// practice-lesson.js: the lesson (three drills in a row) and the streak prizes: the hero's words, the reward line, what
// comes after a drill and how a prize unwraps. The same cases as the phone's mobile/src/lib/practiceLesson.test.ts.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/practice-lesson.js", import.meta.url), "utf8"), { window });
const L = window.NfPracticeLesson;
const plain = (v) => JSON.parse(JSON.stringify(v));


const streak = (current, best, todayDone = false, frozenYesterday = false) => ({ current, best, todayDone, frozenYesterday });

test("LESSON_DRILLS is three", () => {
  assert.equal(L.LESSON_DRILLS, 3);
});

test("heroLine: the day's one thing, by streak and lesson", () => {
  assert.deepEqual(plain(L.heroLine(streak(5, 9), false)), { title: "Today", line: "1 drill keeps your 5-day streak" });
  assert.deepEqual(plain(L.heroLine(streak(5, 9, false, true), false)), { title: "Today", line: "Your streak is frozen today: sing to keep it going" });
  assert.deepEqual(plain(L.heroLine(streak(0, 0), false)), { title: "Today", line: "Sing your first drill today" });
  assert.deepEqual(plain(L.heroLine(streak(0, 4), false)), { title: "Today", line: "Start a new streak today" });
  assert.deepEqual(plain(L.heroLine(streak(6, 9, true), true)), { title: "Lesson done", line: "Your 6-day streak is safe" });
  assert.deepEqual(plain(L.heroLine(streak(6, 9, true), false)), { title: "Today", line: "Your 6-day streak is safe. One more lesson?" });
});

const track = (over = {}) => ({
  steps: [], daysToNext: 3, nextKind: "transcription", unusedTranscriptions: 0, waiting: false, ...over,
});
const step = (state) => ({ key: "streak-7", day: 7, kind: "transcription", amount: 1, state });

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

test("prizeLine: a prize already reached is collected by today's drill", () => {
  assert.equal(L.prizeLine(track({ daysToNext: 0 })), "Sing a drill today to collect a free song");
  assert.equal(L.prizeLine(track({ daysToNext: 0, nextKind: "proDays" })), "Sing a drill today to collect a week of Pro");
  assert.equal(L.prizeLine(track({ daysToNext: 0, waiting: true })), "Verify your email to collect your prize");
});

test("prizeLine: songs won and not used, once nothing is more pressing", () => {
  assert.equal(L.prizeLine(track({ daysToNext: null, nextKind: null, unusedTranscriptions: 1, steps: [step("earned"), step("ahead")] })), "1 free song to use");
  assert.equal(L.prizeLine(track({ daysToNext: null, nextKind: null, unusedTranscriptions: 2, steps: [step("earned"), step("earned")] })), "2 free songs to use");
  assert.equal(L.prizeLine(track({ daysToNext: 4, unusedTranscriptions: 2 })), "4 days to a free song");
  assert.equal(L.prizeLine(track({ waiting: true, unusedTranscriptions: 2 })), "Verify your email to collect your prize");
});

const after = (over = {}) => ({ done: 1, heartsLeft: 3, pro: false, marksLeftToday: 20, nextReady: true, error: false, ...over });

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
  assert.equal(L.lessonAfter(after({ refused: true, error: true, nextReady: false })), "summary");
  assert.equal(L.lessonAfter(after({ refused: false })), "next");
});

test("refusedForGood: only what singing again would not change", () => {
  assert.equal(L.refusedForGood("PRACTICE_DAILY_LIMIT"), true);
  assert.equal(L.refusedForGood("PRACTICE_DRILL_UNKNOWN"), true);
  assert.equal(L.refusedForGood("PRACTICE_TAKE_MISSING"), false);
  assert.equal(L.refusedForGood("PRACTICE_LEAD_IN"), false);
  assert.equal(L.refusedForGood("NETWORK_OFFLINE"), false);
  assert.equal(L.refusedForGood(null), false);
});

test("prizeUnwrap: a song is used now, Pro days are just shown", () => {
  const song = { key: "streak-7", kind: "transcription", amount: 1, title: "A free song", line: "Use it any time.", proUntilUtc: null };
  assert.deepEqual(plain(L.prizeUnwrap(song)), { title: "A free song", line: "Use it any time.", action: "record", actionLabel: "Use it now" });
  const pro = { key: "streak-30", kind: "proDays", amount: 7, title: "A week of Pro", line: "Pro runs to Sunday.", proUntilUtc: "2026-12-25T00:00:00Z" };
  assert.deepEqual(plain(L.prizeUnwrap(pro)), { title: "A week of Pro", line: "Pro runs to Sunday.", action: "none", actionLabel: null });
});

test("prizeUnwrap: a Pro member's song is kept for later, with nothing to tap", () => {
  const song = { key: "streak-7", kind: "transcription", amount: 1, title: "A free song", line: "Use it any time.", proUntilUtc: null };
  assert.deepEqual(plain(L.prizeUnwrap(song, true)), { title: "A free song", line: "Kept for you: it's there if your Pro ever ends.", action: "none", actionLabel: null });
  assert.deepEqual(plain(L.prizeUnwrap(song, false)), { title: "A free song", line: "Use it any time.", action: "record", actionLabel: "Use it now" });
  const pro = { key: "streak-30", kind: "proDays", amount: 7, title: "A week of Pro", line: "Pro runs to Sunday.", proUntilUtc: "2026-12-25T00:00:00Z" };
  assert.deepEqual(plain(L.prizeUnwrap(pro, true)), { title: "A week of Pro", line: "Pro runs to Sunday.", action: "none", actionLabel: null });
});

test("homeChipPrize: only 3 days or less and not waiting", () => {
  assert.equal(L.homeChipPrize(null), null);
  assert.equal(L.homeChipPrize(track({ daysToNext: 3 })), "3 days to a free song");
  assert.equal(L.homeChipPrize(track({ daysToNext: 1, nextKind: "proDays" })), "1 day to a week of Pro");
  assert.equal(L.homeChipPrize(track({ daysToNext: 4 })), null);
  assert.equal(L.homeChipPrize(track({ daysToNext: 2, waiting: true })), null);
  assert.equal(L.homeChipPrize(track({ daysToNext: null, nextKind: null, steps: [step("earned")] })), null);
  assert.equal(L.homeChipPrize(track({ daysToNext: 0 })), "A free song today");
  assert.equal(L.homeChipPrize(track({ daysToNext: 0, nextKind: "proDays" })), "A week of Pro today");
  assert.equal(L.homeChipPrize(track({ daysToNext: null, nextKind: null, unusedTranscriptions: 2 })), null);
});

test("prizeToast: one prize as its card says it, several by their titles, none nothing", () => {
  const song = { key: "streak-7", kind: "transcription", amount: 1, title: "A free transcription is yours", line: "7 days in a row. Use it on any song or recording.", proUntilUtc: null };
  const pro = { key: "streak-30", kind: "proDays", amount: 7, title: "7 days of Pro are yours", line: "30 days in a row. Pro until 25 Dec.", proUntilUtc: "2026-12-25T00:00:00Z" };
  assert.equal(L.prizeToast(null), null);
  assert.equal(L.prizeToast([]), null);
  assert.equal(L.prizeToast([song]), "A free transcription is yours. 7 days in a row. Use it on any song or recording.");
  assert.equal(L.prizeToast([song], true), "A free transcription is yours. Kept for you: it's there if your Pro ever ends.");
  assert.equal(L.prizeToast([pro]), "7 days of Pro are yours. 30 days in a row. Pro until 25 Dec.");
  assert.equal(L.prizeToast([song, pro]), "A free transcription is yours. 7 days of Pro are yours.");
});
