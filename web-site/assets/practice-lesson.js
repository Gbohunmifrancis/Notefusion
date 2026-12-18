/* The Practice view's lesson and prizes (mobile/src/lib/practiceLesson.ts, ported with the same tests in
 * web-site/tests/practice-lesson.test.mjs): the hero's words, the reward line, what follows a drill in a lesson of
 * three, and how a prize unwraps. Nothing here reads the clock, the network or the page. Exposes window.NfPracticeLesson.
 */
(function () {
  "use strict";

  /** A lesson is this many drills in a row. */
  var LESSON_DRILLS = 3;

  /** The hero card's heading and line: today's one thing. */
  function heroLine(streak, lessonDone) {
    var n = streak.current;
    if (streak.todayDone) {
      return lessonDone
        ? { title: "Lesson done", line: "Your " + n + "-day streak is safe" }
        : { title: "Today", line: "Your " + n + "-day streak is safe. One more lesson?" };
    }
    if (streak.frozenYesterday) return { title: "Today", line: "Your streak is frozen today: sing to keep it going" };
    if (n >= 1) return { title: "Today", line: "1 drill keeps your " + n + "-day streak" };
    if (streak.best > 0) return { title: "Today", line: "Start a new streak today" };
    return { title: "Today", line: "Sing your first drill today" };
  }

  /**
   * The reward track's one line, the most pressing first: a prize waiting on the email, one due today (the streak is
   * past it: the next take collects it), the next prize, songs won and not yet used, every prize collected, or none.
   */
  function prizeLine(track) {
    if (!track) return null;
    if (track.waiting) return "Verify your email to collect your prize";
    if (track.daysToNext != null) {
      var what = track.nextKind === "proDays" ? "a week of Pro" : "a free song";
      if (track.daysToNext <= 0) return "Sing a drill today to collect " + what;
      return track.daysToNext + " " + (track.daysToNext === 1 ? "day" : "days") + " to " + what;
    }
    if (track.unusedTranscriptions > 0) {
      return track.unusedTranscriptions === 1 ? "1 free song to use" : track.unusedTranscriptions + " free songs to use";
    }
    return track.steps.length > 0 && track.steps.every(function (s) { return s.state === "earned"; })
      ? "Every streak prize collected" : null;
  }

  /** Home's streak chip: the prize line only when a prize is due today or 3 days away or less and no email check is waiting. */
  function homeChipPrize(track) {
    if (!track || track.waiting || track.daysToNext == null || track.daysToNext > 3) return null;
    // Due today, said short: the caption sits under the chip and fits a 360 px phone's header.
    if (track.daysToNext <= 0) return track.nextKind === "proDays" ? "A week of Pro today" : "A free song today";
    return prizeLine(track);
  }

  /**
   * A take the server turned down for good: singing the same drill again would be turned down too (the day's marked
   * drills are spent, or the drill is gone). The lesson ends at its summary rather than offering Retry.
   */
  function refusedForGood(code) {
    return code === "PRACTICE_DAILY_LIMIT" || code === "PRACTICE_DRILL_UNKNOWN";
  }

  /** What the lesson does after a drill's marks: "next", "summary", "outOfHearts" or "retry" (s.refused: turned down for good). */
  function lessonAfter(s) {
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
  function prizeUnwrap(p, pro) {
    if (p.kind !== "transcription") return { title: p.title, line: p.line, action: "none", actionLabel: null };
    return pro
      ? { title: p.title, line: "Kept for you: it's there if your Pro ever ends.", action: "none", actionLabel: null }
      : { title: p.title, line: p.line, action: "record", actionLabel: "Use it now" };
  }

  /**
   * A take's prizes said in one toast, where no summary unwraps them (a mode, a game, a season's path, Sing it back):
   * one prize its title and line as the unwrap card says them, several their titles; none, null.
   */
  function prizeToast(prizes, pro) {
    if (!prizes || prizes.length === 0) return null;
    if (prizes.length === 1) {
      var w = prizeUnwrap(prizes[0], pro);
      return w.title + ". " + w.line;
    }
    return prizes.map(function (p) { return p.title + "."; }).join(" ");
  }

  window.NfPracticeLesson = {
    LESSON_DRILLS: LESSON_DRILLS, heroLine: heroLine, prizeLine: prizeLine, homeChipPrize: homeChipPrize, lessonAfter: lessonAfter, refusedForGood: refusedForGood, prizeUnwrap: prizeUnwrap,
    prizeToast: prizeToast
  };
})();
