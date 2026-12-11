/* The first week's practice card, under a fresh result.
 *
 * What brings people back is singing in their first week: of the accounts that joined 30 to 120 days before 11 Dec 2026,
 * those who sang a practice drill in their first 7 days came back 4.9 times as often (20.0% against 4.1%, the Advisor's
 * "What drives paying and coming back", p 0.002). Home's tip already suggests it, but on the web the tip folds away while a
 * sheet is open, which is when a new singer is most likely to try. So a fresh result of an account in its first 7 days
 * carries one quiet card: "Sing it back" to Practice. Gone for good once the singer opens Practice or puts it away.
 * Plain script, no build step. Exposes window.NfFirstWeek.
 */
(function () {
  "use strict";

  var DAY_MS = 24 * 60 * 60 * 1000;
  /** The first week, as the Advisor measured it. */
  var WEEK_MS = 7 * DAY_MS;
  var KEY = "nf.web.firstWeek";

  /** The accounts that have opened Practice or put the card away, by id. */
  function read(raw) {
    try {
      var list = JSON.parse(raw || "[]");
      return Array.isArray(list) ? list.filter(function (id) { return typeof id === "string"; }) : [];
    } catch (e) { return []; }
  }

  /** The list with `userId` added, newest last, at most 20 kept. */
  function done(list, userId) {
    var next = read(JSON.stringify(list)).filter(function (id) { return id !== userId; });
    next.push(userId);
    return JSON.stringify(next.slice(-20));
  }

  /**
   * Whether the card shows: a signed-in account (never a visitor's preview) made under 7 days ago, on a fresh job's result
   * (not a sheet opened from the library), that has not opened Practice or put the card away in this browser.
   */
  function offer(o) {
    if (!o || o.guest || !o.userId || !o.freshJob) return false;
    var made = Date.parse(o.createdAt || "");
    if (isNaN(made)) return false;
    var age = (o.now || Date.now()) - made;
    if (age < 0 || age >= WEEK_MS) return false;
    return read(o.doneRaw).indexOf(o.userId) < 0;
  }

  var WORDS = {
    title: "Sing it back",
    body: "Two minutes of practice: sing a short line and get every note marked. People who practise in their first week come back far more often.",
    action: "Start practising",
  };

  window.NfFirstWeek = { offer: offer, done: done, read: read, KEY: KEY, WORDS: WORDS };
})();
