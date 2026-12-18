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

/**
 * The reward track's one line, the most pressing first: a prize waiting on the email, one due today (the streak is
 * past it: the next take collects it), the next prize, songs won and not yet used, every prize collected, or none.
 */
export function prizeLine(track: PrizeTrack | null): string | null {
  if (!track) return null;
  if (track.waiting) return "Verify your email to collect your prize";
  if (track.daysToNext != null) {
    const what = track.nextKind === "proDays" ? "a week of Pro" : "a free song";
    if (track.daysToNext <= 0) return `Sing a drill today to collect ${what}`;
    return `${track.daysToNext} ${track.daysToNext === 1 ? "day" : "days"} to ${what}`;
  }
  if (track.unusedTranscriptions > 0) {
    return track.unusedTranscriptions === 1 ? "1 free song to use" : `${track.unusedTranscriptions} free songs to use`;
  }
  return track.steps.length > 0 && track.steps.every((s) => s.state === "earned") ? "Every streak prize collected" : null;
}

/** Home's streak chip: the prize line only when a prize is due today or 3 days away or less and no email check is waiting. */
export function homeChipPrize(track: PrizeTrack | null | undefined): string | null {
  if (!track || track.waiting || track.daysToNext == null || track.daysToNext > 3) return null;
  // Due today, said short: the caption sits under the chip and fits a 360 px phone's header.
  if (track.daysToNext <= 0) return track.nextKind === "proDays" ? "A week of Pro today" : "A free song today";
  return prizeLine(track);
}

/**
 * A take the server turned down for good: singing the same drill again would be turned down too (the day's marked
 * drills are spent, or the drill is gone). The lesson ends at its summary rather than offering Retry.
 */
export function refusedForGood(code: string | null | undefined): boolean {
  return code === "PRACTICE_DAILY_LIMIT" || code === "PRACTICE_DRILL_UNKNOWN";
}

/** What the lesson does after a drill's marks: the next drill, its summary, the out-of-hearts card or a retry. */
export function lessonAfter(s: {
  done: number;
  heartsLeft: number | null;
  pro: boolean;
  marksLeftToday: number;
  nextReady: boolean;
  error: boolean;
  /** The last take was turned down for good (`refusedForGood`). */
  refused?: boolean;
}): "next" | "summary" | "outOfHearts" | "retry" {
  if (s.done >= LESSON_DRILLS || s.refused) return "summary";
  if (!s.pro && s.heartsLeft === 0) return "outOfHearts";
  if (s.marksLeftToday <= 0) return "summary";
  if (s.error && !s.nextReady) return "retry";
  return "next";
}

/**
 * A prize as its unwrap card (or toast) says it: a song is used on Record, Pro days only shown. A Pro member's song is
 * kept for later, as Pro already covers what it would pay for: no Use it now.
 */
export function prizeUnwrap(
  p: PracticePrize,
  pro = false,
): {
  title: string;
  line: string;
  action: "record" | "none";
  actionLabel: string | null;
} {
  if (p.kind !== "transcription") return { title: p.title, line: p.line, action: "none", actionLabel: null };
  return pro
    ? { title: p.title, line: "Kept for you: it's there if your Pro ever ends.", action: "none", actionLabel: null }
    : { title: p.title, line: p.line, action: "record", actionLabel: "Use it now" };
}

/**
 * A take's prizes said in one toast, where no summary unwraps them (a mode, a game, a season's path, Sing it back):
 * one prize its title and line as the unwrap card says them, several their titles; none, null.
 */
export function prizeToast(prizes: PracticePrize[] | null | undefined, pro = false): string | null {
  if (!prizes || prizes.length === 0) return null;
  if (prizes.length === 1) {
    const w = prizeUnwrap(prizes[0], pro);
    return `${w.title}. ${w.line}`;
  }
  return prizes.map((p) => `${p.title}.`).join(" ");
}
