/* Pay per song: what a sheet shows of itself, and the lines that say so (the API's `access`, SongAccessDto).
 *
 * While the server's Pricing:PayPerSong switch is on, a free account's take comes back as one of:
 *   whole     everything (Pro, a choir seat, a gift, or a song unlocked with a credit)
 *   freePart  the month's free take: its first 30 seconds as a sheet, the rest hidden until unlocked
 *   locked    any other take: nothing shown until unlocked
 *   rough     a take under the accuracy floor: every note, kept free, playback locked as today
 *   legacy    made before the switch, or any job while it is off: today's rules for good
 * and a visitor's take, before sign-up, is `hidden` (the job answer carries no result at all).
 * Pure; app.js draws from it. Exposes window.NfSongAccess.
 */
(function () {
  "use strict";

  var STATES = { whole: 1, freePart: 1, locked: 1, rough: 1, legacy: 1 };
  var MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

  /** A job's (or saved sheet's) state; anything unknown or missing reads as legacy, today's rules. */
  function state(job) {
    if (!job) return "legacy";
    if (job.hidden) return "hidden";
    var s = job.access && job.access.state;
    return STATES[s] ? s : "legacy";
  }

  /** A sheet that is short of its song: the free part or the locked take. A rough sheet keeps every note. */
  function isCut(access) { var s = access && access.state; return s === "freePart" || s === "locked"; }

  /** 112 → "1:52". */
  function clock(sec) {
    sec = Math.max(0, Math.round(sec || 0));
    var m = Math.floor(sec / 60), s = sec % 60;
    return m + ":" + (s < 10 ? "0" : "") + s;
  }

  /** What Unlock this song gives, for the bar under a cut sheet; null when nothing is cut. */
  function unlockLine(access) {
    if (!isCut(access)) return null;
    var hidden = Math.round(access.hiddenSeconds || 0);
    if (access.state === "freePart") {
      return hidden >= 1 ? clock(hidden) + " more of this song, its playback and the parts" : "This song's playback and the parts";
    }
    return hidden >= 1 ? "All " + clock(hidden) + " of this song, its playback and the parts" : "This song, its playback and the parts";
  }

  /** "1 Jan, 1am" in time zone `tz` (the reader's own when left out). */
  function moment(iso, tz) {
    var d = iso ? new Date(iso) : null;
    if (!d || isNaN(d.getTime())) return null;
    var parts = {};
    try {
      new Intl.DateTimeFormat("en-GB", { timeZone: tz || undefined, day: "numeric", month: "numeric", hour: "numeric", minute: "numeric", hourCycle: "h23" })
        .formatToParts(d).forEach(function (p) { parts[p.type] = p.value; });
    } catch (e) { return null; }
    var h = Number(parts.hour) % 24, m = Number(parts.minute);
    return Number(parts.day) + " " + MONTHS[Number(parts.month) - 1] + ", " +
      (h % 12 || 12) + (m ? ":" + String(m).padStart(2, "0") : "") + (h < 12 ? "am" : "pm");
  }

  function freeAccount(sub) { return !!(sub && sub.payPerSong && !sub.isActive); }

  /** The month's free take, while pay per song is on for a free account: there to use, or when it comes back. */
  function freeTakeLine(sub, tz) {
    if (!freeAccount(sub)) return null;
    if (sub.freeTakeAvailable) return "This month's free take shows its first " + (sub.freeTakeSeconds || 30) + " seconds";
    var back = moment(sub.freeTakeResetsAtUtc, tz);
    return back ? "Next free take " + back : "Next free take on the 1st of the month";
  }

  /**
   * The day's cap on locked takes (3 a rolling day), said only once it is reached. The API sends no moment for
   * the cap's turn (it rolls with each take), so the line says "tomorrow" rather than a time.
   */
  function lockedLimitLine(sub) {
    if (!freeAccount(sub) || (sub.lockedTakesLeftToday == null ? 1 : sub.lockedTakesLeftToday) > 0) return null;
    return "You've sent 3 songs to unlock today. Unlock one of them, or send more tomorrow";
  }

  /**
   * The song's extras are open to a free account (four parts, the rehearsal kit, the backing, MIDI and MusicXML): the
   * owner's `access.extrasOpen`, true only for a song unlocked with a credit and the sheet its one Trim made. A sheet that
   * is whole for any other reason (made while Pro, a trial, a bought take) keeps today's rules, so this is never read
   * off the state.
   */
  function extrasOpen(access) { return !!(access && access.extrasOpen === true); }

  /** The song's one Trim is still to be had (`access.trimAvailable`); once used, Trim is Pro's as today. */
  function trimAvailable(access) { return !!(access && access.trimAvailable === true); }

  /**
   * The web plays the month's free part with no ad (the web shows none): its notes are already cut at the free part on the
   * server, so the player stops there by itself. The phone opens it after an ad (`access.playbackOpen`). A locked or rough
   * take is never played here.
   */
  function playsFree(access) { return !!access && access.state === "freePart"; }

  /**
   * The month's free take comes with its four parts, written under the free part by the server: read in solfa and on the
   * staff, never played (its tune plays; the parts and Learn my part come with Unlock this song). A locked or rough take
   * keeps today's rules.
   */
  function partsToRead(access) { return !!access && access.state === "freePart"; }

  window.NfSongAccess = { state: state, isCut: isCut, clock: clock, unlockLine: unlockLine, moment: moment,
    freeTakeLine: freeTakeLine, lockedLimitLine: lockedLimitLine, extrasOpen: extrasOpen, trimAvailable: trimAvailable,
    playsFree: playsFree, partsToRead: partsToRead };
})();
