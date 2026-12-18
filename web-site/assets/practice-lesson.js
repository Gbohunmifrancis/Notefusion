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

  /** The reward track's one line: the next prize, a prize waiting on the email, all collected, or none. */
  function prizeLine(track) {
    if (!track) return null;
    if (track.waiting) return "Verify your email to collect your prize";
    if (track.daysToNext != null) {
      var what = track.nextKind === "proDays" ? "a week of Pro" : "a free song";
      return track.daysToNext + " " + (track.daysToNext === 1 ? "day" : "days") + " to " + what;
    }
    return track.steps.length > 0 && track.steps.every(function (s) { return s.state === "earned"; })
      ? "Every streak prize collected" : null;
  }

  /** Home's streak chip: the prize line only when a prize is 3 days away or less and no email check is waiting. */
  function homeChipPrize(track) {
    if (!track || track.waiting || track.daysToNext == null || track.daysToNext > 3) return null;
    return prizeLine(track);
  }

  /** What the lesson does after a drill's marks: "next", "summary", "outOfHearts" or "retry". */
  function lessonAfter(s) {
    if (s.done >= LESSON_DRILLS) return "summary";
    if (!s.pro && s.heartsLeft === 0) return "outOfHearts";
    if (s.marksLeftToday <= 0) return "summary";
    if (s.error && !s.nextReady) return "retry";
    return "next";
  }

  /** A prize as its unwrap card says it: a song is used on Record, Pro days only shown. */
  function prizeUnwrap(p) {
    return p.kind === "transcription"
      ? { title: p.title, line: p.line, action: "record", actionLabel: "Use it now" }
      : { title: p.title, line: p.line, action: "none", actionLabel: null };
  }

  window.NfPracticeLesson = {
    LESSON_DRILLS: LESSON_DRILLS, heroLine: heroLine, prizeLine: prizeLine, homeChipPrize: homeChipPrize, lessonAfter: lessonAfter, prizeUnwrap: prizeUnwrap
  };
})();
