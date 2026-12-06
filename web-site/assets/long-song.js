// Long-song honesty: before a long recording goes up, say how much of it will be read and let the singer
// choose which part. The limits are the API's (FreeTier.UploadSeconds, SongCredits.ProMaxSeconds): a guest's
// preview 30 seconds, a free account's week 1 minute, Pro, a trial or a bought song 15 minutes. A guest's
// preview takes no window (its endpoint reads the first 30 seconds), so a guest is told, not asked.
// Plain script, no build step. Exposes window.NfLongSong.
(function () {
  "use strict";

  var LIMITS = { guest: 30, free: 60, pro: 900 };
  /** The most of a recording this account's next upload reads, in seconds. */
  function limitFor(o) {
    if (o.guest) return LIMITS.guest;
    if (o.isPro || o.trialLeft > 0 || o.boughtLeft > 0) return LIMITS.pro;
    return LIMITS.free;
  }
  function fmt(sec) { sec = Math.max(0, Math.round(sec)); var m = Math.floor(sec / 60), s = sec % 60; return m + ":" + (s < 10 ? "0" : "") + s; }
  function limitWords(limitSec) {
    if (limitSec >= 60) { var m = limitSec / 60; return m + " minute" + (m === 1 ? "" : "s"); }
    return limitSec + " seconds";
  }
  /** True when the recording runs past what will be read, so the singer must be told and choose. */
  function needsChoice(durationSec, limitSec) { return isFinite(durationSec) && durationSec > limitSec; }
  /** The window starting at `startSec`, clamped inside the recording. */
  function windowFor(durationSec, limitSec, startSec) {
    var start = Math.max(0, Math.min(startSec || 0, Math.max(0, durationSec - limitSec)));
    return { start: start, end: Math.min(durationSec, start + limitSec) };
  }
  /** "This recording runs 12:34. Only 15 minutes of it will be transcribed, so pick which 15 minutes to send." */
  function message(durationSec, limitSec) {
    return "This recording runs " + fmt(durationSec) + ". Only " + limitWords(limitSec) + " of it will be transcribed, so pick which " + limitWords(limitSec) + " to send.";
  }

  window.NfLongSong = { LIMITS: LIMITS, limitFor: limitFor, fmt: fmt, limitWords: limitWords,
    needsChoice: needsChoice, windowFor: windowFor, message: message };
})();
