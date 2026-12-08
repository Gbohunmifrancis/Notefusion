/* A free account's weekly transcriptions: how many are left and when they come back.
 *
 * After their trial (the first transcription), free accounts get 1 hummed or recorded transcription a week; the week turns every Friday at 17:00
 * UTC for everyone (FreeTier in the API). The API sends the moment as `freeResetsAtUtc`; this shows it
 * in the reader's own time ("Friday 1pm" in New York), never in another zone's. The mobile app keeps
 * its own copy in src/lib/freeWeek.ts. While pay per song is on, the free one is a take a month instead.
 */
(function () {
  "use strict";

  var DAYS = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];
  /** What to say when the API did not send the moment (an older API): the rule itself, in UTC. */
  var FALLBACK = "Friday 17:00 UTC";

  /** "6pm", "6:30pm", "12am": short, and the same whatever the browser's language. */
  function clock(d) {
    var h = d.getHours(), m = d.getMinutes();
    return (h % 12 || 12) + (m ? ":" + String(m).padStart(2, "0") : "") + (h < 12 ? "am" : "pm");
  }

  /** When the free ones come back, in the reader's time: "Friday 6pm". */
  function when(iso) {
    var d = iso ? new Date(iso) : null;
    if (!d || isNaN(d.getTime())) return FALLBACK;
    return DAYS[d.getDay()] + " " + clock(d);
  }

  var MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
  /** Pay per song: when the month's free take comes back, in the reader's time: "1 Jan, 1am". */
  function monthWhen(iso) {
    var d = iso ? new Date(iso) : null;
    if (!d || isNaN(d.getTime())) return "the 1st of the month";
    return d.getDate() + " " + MONTHS[d.getMonth()] + ", " + clock(d);
  }

  /**
   * The next time the free ones come back after `now` (a Date; the browser's clock when left out), as an ISO
   * string: the coming Friday 17:00 UTC (FreeTier.NextReset). For a page with no account to ask, the pricing card.
   */
  function next(now) {
    var t = now ? now.getTime() : Date.now(), d = new Date(t);
    var at = Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate() + (5 - d.getUTCDay() + 7) % 7, 17);
    return new Date(at > t ? at : at + 7 * 864e5).toISOString();
  }

  /**
   * This week's free ones for a free account, from the subscription the API returned: { left, total, back }.
   * An API from before the weekly fields only sent the totals with bought ones folded in; those are taken
   * apart again so the numbers still read right. With pay per song on (`payPerSong`), the free one is the month's
   * free take instead: one, back on the first of the month (UTC), with `month: true`.
   */
  function free(sub) {
    if (!sub) return null;
    if (sub.payPerSong) return { left: sub.freeTakeAvailable ? 1 : 0, total: 1, back: monthWhen(sub.freeTakeResetsAtUtc), month: true };
    var total = sub.freeTranscriptionsPerWeek, left = sub.freeTranscriptionsRemaining;
    if (typeof total !== "number" || total <= 0) {
      total = Math.max(0, (sub.trialGenerationsTotal || 0) - (sub.boughtTranscriptionsTotal || 0));
      left = Math.max(0, (sub.trialGenerationsRemaining || 0) - (sub.boughtTranscriptionsRemaining || 0));
    }
    return { left: Math.max(0, left || 0), total: total, back: when(sub.freeResetsAtUtc) };
  }

  window.NfFreeWeek = { when: when, next: next, free: free, FALLBACK: FALLBACK };
})();
