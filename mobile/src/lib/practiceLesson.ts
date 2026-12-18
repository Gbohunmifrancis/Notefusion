/**
 * The Practice tab's lesson and prizes: the hero's words, the reward line, what follows a drill in a lesson of three,
 * and how a prize unwraps. Pure, so they are tested; mirrored by the web's assets/practice-lesson.js (same tests).
 * Nothing here reads the clock or the network.
 */

import type { PracticePrize, PracticeStreak, PrizeTrack } from "../api/types";

/** A lesson is this many drills in a row. */
export const LESSON_DRILLS = 3;

/** The hero card's heading and line: today's one thing. */
export function heroLine(
  streak: Pick<PracticeStreak, "current" | "best" | "todayDone" | "frozenYesterday">,
  lessonDone: boolean,
): { title: string; line: string } {
  const n = streak.current;
  if (streak.todayDone) {
    return lessonDone
      ? { title: "Lesson done", line: `Your ${n}-day streak is safe` }
      : { title: "Today", line: `Your ${n}-day streak is safe. One more lesson?` };
  }
  if (streak.frozenYesterday) return { title: "Today", line: "Your streak is frozen today: sing to keep it going" };
  if (n >= 1) return { title: "Today", line: `1 drill keeps your ${n}-day streak` };
  if (streak.best > 0) return { title: "Today", line: "Start a new streak today" };
  return { title: "Today", line: "Sing your first drill today" };
}

/** The reward track's one line: the next prize, a prize waiting on the email, all collected, or none. */
export function prizeLine(track: PrizeTrack | null): string | null {
  if (!track) return null;
  if (track.waiting) return "Verify your email to collect your prize";
  if (track.daysToNext != null) {
    const what = track.nextKind === "proDays" ? "a week of Pro" : "a free song";
    return `${track.daysToNext} ${track.daysToNext === 1 ? "day" : "days"} to ${what}`;
  }
  return track.steps.length > 0 && track.steps.every((s) => s.state === "earned") ? "Every streak prize collected" : null;
}

/** Home's streak chip: the prize line only when a prize is 3 days away or less and no email check is waiting. */
export function homeChipPrize(track: PrizeTrack | null | undefined): string | null {
  if (!track || track.waiting || track.daysToNext == null || track.daysToNext > 3) return null;
  return prizeLine(track);
}

/** What the lesson does after a drill's marks: the next drill, its summary, the out-of-hearts card or a retry. */
export function lessonAfter(s: {
  done: number;
  heartsLeft: number | null;
  pro: boolean;
  marksLeftToday: number;
  nextReady: boolean;
  error: boolean;
}): "next" | "summary" | "outOfHearts" | "retry" {
  if (s.done >= LESSON_DRILLS) return "summary";
  if (!s.pro && s.heartsLeft === 0) return "outOfHearts";
  if (s.marksLeftToday <= 0) return "summary";
  if (s.error && !s.nextReady) return "retry";
  return "next";
}

/** A prize as its unwrap card says it: a song is used on Record, Pro days only shown. */
export function prizeUnwrap(p: PracticePrize): {
  title: string;
  line: string;
  action: "record" | "none";
  actionLabel: string | null;
} {
  return p.kind === "transcription"
    ? { title: p.title, line: p.line, action: "record", actionLabel: "Use it now" }
    : { title: p.title, line: p.line, action: "none", actionLabel: null };
}
