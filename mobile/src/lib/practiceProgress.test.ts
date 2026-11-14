import { test } from "node:test";
import assert from "node:assert/strict";
import {
  STREAK_EVENING_HOUR,
  canTakeMarked,
  heartLost,
  heartsA11y,
  heartsLabel,
  heartsShown,
  heartsStartLine,
  nextHeartIn,
  addDays,
  allowanceLine,
  leagueHeadline,
  leagueRows,
  levelFraction,
  nextAction,
  pathLine,
  resetTime,
  unitBarFraction,
  unitFraction,
  unitLine,
  nextLevelLine,
  reminderSlot,
  rewardEvents,
  rewardMoment,
  snapshotAfterTake,
  sortBadges,
  bestStreakLine,
  streakLabel,
  streakLine,
  streakSnapshot,
  weekdayLetter,
  weeklyFraction,
  xpAmount,
} from "./practiceProgress.ts";
import type { Drill, Hearts, PracticeBadge, PracticeLevel, PracticeReward, PracticeStreak } from "../api/types";

const ray: PracticeLevel = { index: 1, name: "Ray", minXp: 100, nextLevelXp: 250, nextName: "Me", xpForNext: 100 };
const top: PracticeLevel = { index: 7, name: "Choir-ready", minXp: 3000, nextLevelXp: null, nextName: null, xpForNext: 0 };

const reward = (over: Partial<PracticeReward> = {}): PracticeReward => ({
  xpGained: 15,
  xp: 115,
  levelUp: false,
  level: ray,
  streak: 1,
  newBadges: [],
  ...over,
});

const badge = (code: string, earned: boolean, progress: number, target: number, earnedAtUtc: string | null = null): PracticeBadge => ({
  code,
  title: code,
  description: "",
  earned,
  earnedAtUtc,
  progress,
  target,
});

const streak = (over: Partial<PracticeStreak>): PracticeStreak => ({
  current: 0,
  best: 0,
  todayDone: false,
  atRisk: false,
  freezeAvailable: true,
  frozenYesterday: false,
  ...over,
});

test("the XP bar fills through the level and is full at the top", () => {
  assert.equal(levelFraction(ray, 100), 0);
  assert.equal(levelFraction(ray, 175), 0.5);
  assert.equal(levelFraction(ray, 999), 1);
  assert.equal(levelFraction(top, 3500), 1);
  assert.equal(nextLevelLine(ray), "100 XP to Me");
  assert.equal(nextLevelLine({ ...ray, xpForNext: 1250 }), "1,250 XP to Me");
  assert.equal(nextLevelLine(top), "Top of the ladder");
  assert.equal(xpAmount(12450), "12,450 XP");
  assert.equal(xpAmount(40), "40 XP");
});

test("the weekly ring is days over the goal, held to 0–1", () => {
  assert.equal(weeklyFraction({ daysDone: 2, target: 5, weekStart: "2026-10-12" }), 0.4);
  assert.equal(weeklyFraction({ daysDone: 7, target: 5, weekStart: "2026-10-12" }), 1);
  assert.equal(weeklyFraction({ daysDone: 1, target: 0, weekStart: "2026-10-12" }), 0);
});

test("a level-up beats a badge beats XP, and nothing earned is no toast", () => {
  assert.deepEqual(rewardMoment(reward({ levelUp: true, newBadges: [badge("a", true, 1, 1)] })), {
    line: "Level up — you're now Ray!",
    big: true,
  });
  assert.deepEqual(rewardMoment(reward({ newBadges: [{ ...badge("streak_3", true, 3, 3), title: "Three in a row" }] })), {
    line: "Badge earned: Three in a row",
    big: true,
  });
  assert.deepEqual(rewardMoment(reward({ streak: 4 })), { line: "+15 XP · 4-day streak", big: false });
  assert.deepEqual(rewardMoment(reward()), { line: "+15 XP", big: false });
  assert.equal(rewardMoment(reward({ xpGained: 0 })), null);
  assert.equal(rewardMoment(null), null);
});

test("a reward is logged as a level-up and one event per badge", () => {
  assert.deepEqual(
    rewardEvents(reward({ levelUp: true, newBadges: [badge("first_drill", true, 1, 1), badge("first_100", true, 1, 1)] })).map((e) => e.name),
    ["level_up", "badge_earned", "badge_earned"],
  );
  assert.deepEqual(rewardEvents(reward()), []);
});

test("earned badges come first, newest first, then the nearest locked ones", () => {
  const sorted = sortBadges([
    badge("far", false, 1, 30),
    badge("old", true, 1, 1, "2026-10-01T10:00:00Z"),
    badge("near", false, 8, 10),
    badge("new", true, 1, 1, "2026-10-15T10:00:00Z"),
  ]);
  assert.deepEqual(sorted.map((b) => b.code), ["new", "old", "near", "far"]);
});

test("labels", () => {
  assert.equal(streakLabel(4), "4-day streak");
  assert.equal(streakLabel(0), "No streak yet");
  assert.equal(streakLabel(0, 30), "No streak now");
  assert.equal(weekdayLetter("2026-10-17"), "S"); // a Saturday
  assert.equal(weekdayLetter("2026-10-12"), "M");
});

test("calendar days add across months and years", () => {
  assert.equal(addDays("2026-10-31", 1), "2026-11-01");
  assert.equal(addDays("2026-12-31", 1), "2027-01-01");
  assert.equal(addDays("2026-03-01", -1), "2026-02-28");
});

test("the streak is remembered as at risk today, or tomorrow once today is done", () => {
  assert.deepEqual(streakSnapshot({ today: "2026-10-17", streak: streak({ current: 4, atRisk: true }) }), {
    streak: 4,
    riskDay: "2026-10-17",
  });
  assert.deepEqual(streakSnapshot({ today: "2026-10-17", streak: streak({ current: 5, todayDone: true }) }), {
    streak: 5,
    riskDay: "2026-10-18",
  });
  assert.deepEqual(streakSnapshot({ today: "2026-10-17", streak: streak({}) }), { streak: 0, riskDay: null });
  assert.deepEqual(snapshotAfterTake(3, "2026-10-17"), { streak: 3, riskDay: "2026-10-18" });
});

const usual = { title: "Time to practise", body: "Play something." };

test("on the day the streak is at risk the one reminder is about it, in the evening", () => {
  const slot = reminderSlot("2026-10-17", 9, { streak: 4, riskDay: "2026-10-17" }, usual);
  assert.equal(slot.hour, STREAK_EVENING_HOUR);
  assert.equal(slot.body, "Keep your 4-day streak — today's drill takes 2 minutes.");
  assert.equal(slot.screen, "Practice");
  // An evening chosen later than seven keeps its hour.
  assert.equal(reminderSlot("2026-10-17", 21, { streak: 4, riskDay: "2026-10-17" }, usual).hour, 21);
});

test("every other day keeps the usual reminder at the chosen hour", () => {
  assert.deepEqual(reminderSlot("2026-10-18", 9, { streak: 4, riskDay: "2026-10-17" }, usual), {
    hour: 9,
    ...usual,
    screen: "Record",
  });
  assert.equal(reminderSlot("2026-10-17", 14, null, usual).screen, "Record");
  assert.equal(reminderSlot("2026-10-17", 14, { streak: 0, riskDay: "2026-10-17" }, usual).screen, "Record");
});

// ── The practice path ─────────────────────────────────────────────────────────

const place = (over: Partial<Pick<Drill, "grade" | "unitIndex" | "drillIndex" | "drillCount" | "adjustment">> = {}) => ({
  grade: "Grade 2",
  unitIndex: 3,
  drillIndex: 4,
  drillCount: 6,
  adjustment: "steady" as const,
  ...over,
});

test("the path line names the grade, the unit and the drill, and says when the last take moved it", () => {
  assert.equal(pathLine(place()), "Grade 2 · Unit 3 · 4 of 6");
  assert.equal(pathLine(place({ adjustment: "easier" })), "Grade 2 · Unit 3 · 4 of 6 · Easier");
  assert.equal(pathLine(place({ adjustment: "harder", grade: "Advanced 1" })), "Advanced 1 · Unit 3 · 4 of 6 · Harder");
  assert.equal(pathLine(place({ grade: "" })), null);
  assert.equal(pathLine(place({ unitIndex: 0 })), null);
});

test("beside the unit bar, the path line without the grade the eyebrow already says", () => {
  assert.equal(unitLine(place()), "Unit 3 · 4 of 6");
  assert.equal(unitLine(place({ adjustment: "easier" })), "Unit 3 · 4 of 6 · Easier");
  assert.equal(unitLine(place({ adjustment: "harder", grade: "Advanced 1" })), "Unit 3 · 4 of 6 · Harder");
  assert.equal(unitLine(place({ grade: "" })), null);
  assert.equal(unitLine(place({ unitIndex: 0 })), null);
});

test("the unit bar fills with the drills behind the singer", () => {
  assert.equal(unitFraction(place({ drillIndex: 1, drillCount: 4 })), 0);
  assert.equal(unitFraction(place({ drillIndex: 3, drillCount: 4 })), 0.5);
  assert.equal(unitFraction(place({ drillIndex: 9, drillCount: 4 })), 1);
  assert.equal(unitFraction(place({ drillCount: 0 })), 0);
});

test("the phone's unit bar starts a tenth in for the drill in hand and fills the rest with the drills behind", () => {
  assert.equal(unitBarFraction(place({ drillIndex: 1, drillCount: 4 })), 0.1);
  assert.equal(unitBarFraction(place({ drillIndex: 3, drillCount: 4 })), 0.55);
  assert.equal(unitBarFraction(place({ drillIndex: 4, drillCount: 6 })), 0.55);
  assert.equal(unitBarFraction(place({ drillIndex: 9, drillCount: 4 })), 1);
  assert.equal(unitBarFraction(place({ drillCount: 0 })), 0);
});

test("the main button moves on, or says try again when the path brings the same drill back", () => {
  assert.deepEqual(nextAction({ id: "a@60" }, { id: "b@62" }, null), { label: "Continue", same: false });
  assert.deepEqual(nextAction({ id: "a@60" }, { id: "a@60" }, "focused"), { label: "Try it again", same: true });
  assert.deepEqual(nextAction({ id: "a@60" }, null, "playful"), { label: "Keep going!", same: false });
  assert.deepEqual(nextAction({ id: "a@60~gentle" }, { id: "a@60~gentle" }, "playful"), { label: "Try again!", same: true });
});

test("the allowance counts down, then says warmly when more come, on the phone's clock", () => {
  const lagosMidnight = "2026-10-17T23:00:00Z";
  // The ceiling is never shown as a game rule: nothing while takes are left, the day's end once they are sung.
  assert.equal(allowanceLine({ used: 3, limit: 10, resetsAtUtc: lagosMidnight }, -60), null);
  assert.equal(allowanceLine({ used: 10, limit: 10, resetsAtUtc: lagosMidnight }, -60), "That's all 10 of today's drills. Well sung! More from midnight.");
  // The same moment on a phone set to UTC is 11 pm.
  assert.equal(resetTime(lagosMidnight, 0), "11:00 pm");
  assert.equal(resetTime("2026-10-18T00:30:00Z", 0), "12:30 am");
  assert.equal(resetTime("2026-10-18T13:05:00Z", 0), "1:05 pm");
  assert.equal(allowanceLine({ used: 12, limit: 10, resetsAtUtc: null }), "That's all 10 of today's drills. Well sung! More tomorrow.");
  assert.equal(resetTime("not a time"), null);
});

test("a lapsed streak says the best kept, never 'No streak yet'", () => {
  const lapsed = { current: 0, best: 30, todayDone: false, atRisk: false };
  assert.equal(bestStreakLine(lapsed), "Your best: 30 days");
  assert.equal(bestStreakLine({ current: 0, best: 1 }), "Your best: 1 day");
  assert.equal(bestStreakLine({ current: 4, best: 30 }), null);
  assert.equal(bestStreakLine({ current: 0, best: 0 }), null);
  assert.equal(streakLine(lapsed), "Your best: 30 days. Start a new one today.");
  assert.equal(streakLine({ ...lapsed, best: 0 }), "Sing a drill to start one");
  assert.equal(streakLine({ current: 3, best: 30, todayDone: false, atRisk: true }), "Sing today to keep it");
  assert.equal(streakLine({ current: 3, best: 30, todayDone: true, atRisk: false }), "Done for today");
});

test("the choir's league: the top five, the singer's own line after a gap, and a plain headline", () => {
  const row = (rank: number, xp: number, isYou = false) => ({ rank, name: "S" + rank, xp, days: 1, isYou, isDirector: false });
  const table = [row(1, 90), row(2, 80), row(3, 70), row(3, 70), row(5, 60), row(6, 50), row(7, 40, true)];
  assert.deepEqual(leagueRows(table).map((r) => [r.entry.rank, r.gapBefore]), [[1, false], [2, false], [3, false], [3, false], [5, false], [7, true]]);
  assert.equal(leagueRows(table.slice(0, 3)).length, 3);
  assert.equal(leagueHeadline(table), "You're 7th of 7 this week");
  assert.equal(leagueHeadline([row(1, 20, true), row(2, 10)]), "You're top of the choir this week");
  assert.equal(leagueHeadline([row(1, 20, true), row(1, 20)]), "You're joint top of the choir this week");
  assert.equal(leagueHeadline([row(1, 20), row(2, 10, true), row(2, 10), row(12, 1)]), "You're joint 2nd of 4 this week");
  assert.equal(leagueHeadline([row(1, 20), row(2, 0, true)]), "Sing a marked take to get on the table this week.");
});

// ── Hearts (web assets/practice-progress.js, same tests) ──

const now = new Date("2026-11-14T12:00:00Z");
const hearts = (over: Partial<Hearts> = {}): Hearts => ({
  hearts: 4,
  max: 5,
  nextHeartAtUtc: null,
  unlimited: false,
  heartAdsLeft: 10,
  doubleXpAdsLeft: 5,
  firstWeekUntilUtc: null,
  ...over,
});

test("the hearts read as a heart and a count, or ∞ on Pro", () => {
  // U+FE0E after the heart: text, never Android's red emoji.
  assert.equal(heartsLabel(hearts(), now), "♥\uFE0E 4");
  assert.equal(heartsLabel(hearts({ hearts: 0 }), now), "♥\uFE0E 0");
  assert.equal(heartsLabel(hearts({ unlimited: true }), now), "∞");
  // The first week shows full, while it lasts.
  assert.equal(heartsLabel(hearts({ hearts: 3, firstWeekUntilUtc: "2026-11-20T09:00:00Z" }), now), "♥\uFE0E 5");
  assert.equal(heartsLabel(null), "");
  assert.equal(heartsLabel(undefined), "");
  assert.equal(heartsShown(hearts({ unlimited: true }), now), null);
  assert.equal(heartsShown(hearts({ hearts: 2 }), now), 2);
});

test("the hearts' spoken label", () => {
  assert.equal(heartsA11y(hearts()), "4 hearts");
  assert.equal(heartsA11y(hearts({ hearts: 1 })), "1 heart");
  assert.equal(heartsA11y(hearts({ hearts: 0 })), "0 hearts");
  assert.equal(heartsA11y(hearts({ unlimited: true })), "Unlimited hearts with Pro");
  assert.equal(heartsA11y(null), "");
});

test("the first week shows full only while it lasts", () => {
  assert.equal(heartsShown(hearts({ hearts: 2, firstWeekUntilUtc: "2026-11-14T12:00:01Z" }), now), 5);
  assert.equal(heartsShown(hearts({ hearts: 2, firstWeekUntilUtc: "2026-11-14T12:00:00Z" }), now), 2);
  assert.equal(heartsShown(hearts({ hearts: 2, firstWeekUntilUtc: "2026-11-10T00:00:00Z" }), now), 2);
  assert.equal(heartsA11y(hearts({ hearts: 2, firstWeekUntilUtc: "2026-11-10T00:00:00Z" }), now), "2 hearts");
});

test("a take that cost a heart says so once, quietly: how many are left", () => {
  assert.deepEqual(heartLost(hearts({ hearts: 4 }), hearts({ hearts: 3 }), now), { left: 3, line: "−1 ♥\uFE0E · 3 left" });
  assert.deepEqual(heartLost(hearts({ hearts: 1 }), hearts({ hearts: 0 }), now), { left: 0, line: "Out of hearts" });
  // Nothing spent, a heart come back, Pro, the first week, or nothing known before or after: no beat.
  assert.equal(heartLost(hearts({ hearts: 3 }), hearts({ hearts: 3 }), now), null);
  assert.equal(heartLost(hearts({ hearts: 2 }), hearts({ hearts: 3 }), now), null);
  assert.equal(heartLost(hearts({ hearts: 4 }), hearts({ hearts: 3, unlimited: true }), now), null);
  assert.equal(heartLost(hearts({ hearts: 4 }), hearts({ hearts: 3, firstWeekUntilUtc: "2026-11-20T00:00:00Z" }), now), null);
  assert.equal(heartLost(null, hearts({ hearts: 3 }), now), null);
  assert.equal(heartLost(hearts({ hearts: 4 }), null, now), null);
  assert.equal(heartLost(hearts({ hearts: 4, unlimited: true }), hearts({ hearts: 3 }), now), null);
});

test("the next heart's clock: m:ss, h:mm:ss past an hour, null when full", () => {
  assert.equal(nextHeartIn(hearts({ nextHeartAtUtc: "2026-11-14T12:00:30Z" }), now), "0:30");
  assert.equal(nextHeartIn(hearts({ nextHeartAtUtc: "2026-11-14T12:03:42Z" }), now), "3:42");
  assert.equal(nextHeartIn(hearts({ nextHeartAtUtc: "2026-11-14T15:59:05Z" }), now), "3:59:05");
  // Part of a second left still reads as a second; past it, 0:00.
  assert.equal(nextHeartIn(hearts({ nextHeartAtUtc: "2026-11-14T12:00:00.400Z" }), now), "0:01");
  assert.equal(nextHeartIn(hearts({ nextHeartAtUtc: "2026-11-14T11:59:00Z" }), now), "0:00");
  assert.equal(nextHeartIn(hearts({ nextHeartAtUtc: null }), now), null);
  assert.equal(nextHeartIn(hearts({ unlimited: true, nextHeartAtUtc: "2026-11-14T12:03:42Z" }), now), null);
  assert.equal(nextHeartIn(hearts({ nextHeartAtUtc: "not a time" }), now), null);
  assert.equal(nextHeartIn(null, now), null);
});

test("a marked take may start with a heart, on Pro, in the first week, or once the next is due", () => {
  assert.equal(canTakeMarked(hearts({ hearts: 1 }), now), true);
  assert.equal(canTakeMarked(hearts({ hearts: 0, nextHeartAtUtc: "2026-11-14T13:00:00Z" }), now), false);
  assert.equal(canTakeMarked(hearts({ hearts: 0, unlimited: true }), now), true);
  assert.equal(canTakeMarked(hearts({ hearts: 0, firstWeekUntilUtc: "2026-11-15T00:00:00Z" }), now), true);
  assert.equal(canTakeMarked(hearts({ hearts: 0, firstWeekUntilUtc: "2026-11-13T00:00:00Z", nextHeartAtUtc: "2026-11-14T13:00:00Z" }), now), false);
  // The clock has passed: a heart is back, as the server will read it.
  assert.equal(canTakeMarked(hearts({ hearts: 0, nextHeartAtUtc: "2026-11-14T11:59:59Z" }), now), true);
  // An older server sends none: the server decides.
  assert.equal(canTakeMarked(null, now), true);
  assert.equal(canTakeMarked(undefined, now), true);
});

test("the first week says when hearts start, in the phone's own date", () => {
  // 23:30 UTC on Thu 19 Nov is Fri 20 Nov in Lagos (UTC+1, offset -60).
  assert.equal(heartsStartLine(hearts({ firstWeekUntilUtc: "2026-11-19T23:30:00Z" }), now, -60), "Hearts start on Fri 20 Nov");
  assert.equal(heartsStartLine(hearts({ firstWeekUntilUtc: "2026-11-19T23:30:00Z" }), now, 0), "Hearts start on Thu 19 Nov");
  assert.equal(heartsStartLine(hearts({ firstWeekUntilUtc: "2026-11-13T00:00:00Z" }), now, 0), null);
  assert.equal(heartsStartLine(hearts({ firstWeekUntilUtc: null }), now, 0), null);
  assert.equal(heartsStartLine(hearts({ unlimited: true, firstWeekUntilUtc: "2026-11-19T23:30:00Z" }), now, 0), null);
  assert.equal(heartsStartLine(null, now, 0), null);
});
