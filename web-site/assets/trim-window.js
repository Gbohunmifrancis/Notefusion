/* Pro's Trim: the clean part of a recording, transcribed again (the view is assets/trim.js). The rules for the part
 * chosen, its words, the key it is sent under and how long the device keeps a take for it. Mirrored line for line by
 * the phone's mobile/src/lib/trimWindow.ts (the same tests: web-site/tests/trim-window.test.mjs ↔
 * trimWindow.test.ts); the server checks the same rule (TrimWindow.cs, the worker's _trim_window). `peaks` is the
 * web's alone: the phone draws no waveform. Exposes window.NfTrimWindow and module.exports.
 */
(function (root) {
  "use strict";
  /** A part must be longer than this, in seconds (the server's rule). */
  var MIN_SECONDS = 2;
  /** The handles never come closer than this, so a part they leave always passes. */
  var MIN_GAP = 3;
  /** The longest part: what Pro reads of any recording. */
  var MAX_SECONDS = 360;
  /** How long a finished take's audio is kept on the device for Trim. */
  var KEEP_MS = 24 * 60 * 60 * 1000;

  function round(n) { return Math.round(n * 10) / 10; }
  function clamp(n, lo, hi) { return Math.min(hi, Math.max(lo, n)); }
  function len(duration) { return Number.isFinite(duration) && duration > 0 ? duration : 0; }

  /** m:ss, floored to the second, never negative. */
  function clock(seconds) {
    var total = Math.max(0, Math.floor(Number.isFinite(seconds) ? seconds : 0));
    var m = Math.floor(total / 60), s = total % 60;
    return m + ":" + (s < 10 ? "0" : "") + s;
  }

  /** How long the part is, in words: "36 s" under a minute, else "1:05". */
  function lengthLabel(seconds) {
    var s = Math.max(0, Math.round(seconds || 0));
    return s < 60 ? s + " s" : clock(s);
  }

  /** "0:12 – 0:48 · 36 s". */
  function label(win) { return clock(win.start) + " – " + clock(win.end) + " · " + lengthLabel(win.end - win.start); }

  /** The whole recording, up to the longest part. */
  function wholeWindow(duration) { return { start: 0, end: round(Math.min(len(duration), MAX_SECONDS)) }; }

  /** The smallest gap a recording this long allows: MIN_GAP, or the whole of a shorter one. */
  function gapFor(duration) { return Math.min(MIN_GAP, len(duration)); }

  /** The start moved to `to`: on the recording, MIN_GAP before the end; the end follows when the part grows past the longest. */
  function moveStart(win, to, duration) {
    var d = len(duration), start = round(clamp(to, 0, Math.max(0, win.end - gapFor(d)))), end = win.end;
    if (end - start > MAX_SECONDS) end = round(start + MAX_SECONDS);
    return { start: start, end: end };
  }

  /** The end moved to `to`: on the recording, MIN_GAP after the start; the start follows past the longest. */
  function moveEnd(win, to, duration) {
    var d = len(duration), end = round(clamp(to, Math.min(d, win.start + gapFor(d)), d)), start = win.start;
    if (end - start > MAX_SECONDS) start = round(end - MAX_SECONDS);
    return { start: start, end: end };
  }

  /** True while the part is the whole recording as it was sent: nothing to transcribe again. */
  function isWhole(win, duration) { return win.start <= 0.05 && win.end >= Math.min(len(duration), MAX_SECONDS) - 0.05; }

  /** Why the part cannot be sent, in words; null when it can. */
  function problem(win, duration) {
    var d = len(duration);
    if (!win || !Number.isFinite(win.start) || !Number.isFinite(win.end) || win.start < 0) return "Pick a part of the recording.";
    if (win.end - win.start <= MIN_SECONDS) return "Pick a part longer than two seconds.";
    if (win.end - win.start > MAX_SECONDS + 0.01) return "Pick up to " + clock(MAX_SECONDS) + " of the recording.";
    if (d > 0 && win.end > d + 0.05) return "The part runs past the end of the recording.";
    return null;
  }

  /** The Idempotency-Key a trim is sent under: its take's own and the part, so a second tap is the same job. */
  function sendKey(base, win) {
    return String(base || "take").slice(0, 160) + ".trim-" + Math.round(win.start * 10) + "-" + Math.round(win.end * 10);
  }

  /** True once a kept take is past its 24 hours. */
  function expired(keptAt, now) { return !(keptAt > 0) || now - keptAt > KEEP_MS; }

  /**
   * Whether a result can be trimmed: "ok" for an upload or a mic take, "link" for a linked song (its section picker
   * is the way), "page" for a photo, PDF or score file (read off the page, nothing to trim).
   */
  function availability(job) {
    if (!job) return "page";
    if (job.fromLink || job.source || job.from === "link") return "link";
    if (job.page) return "page";
    return "ok";
  }

  /** `buckets` bars of the loudest sample in each slice of `samples`, 0..1 (the waveform the view draws). */
  function peaks(samples, buckets) {
    var out = [], n = samples ? samples.length : 0, size = Math.max(1, Math.floor(n / Math.max(1, buckets))), top = 0;
    for (var b = 0; b < buckets; b++) {
      var peak = 0;
      for (var i = b * size, end = Math.min(n, (b + 1) * size); i < end; i++) {
        var v = Math.abs(samples[i]);
        if (v > peak) peak = v;
      }
      out.push(peak);
      if (peak > top) top = peak;
    }
    return top > 0 ? out.map(function (p) { return p / top; }) : out;
  }

  var api = {
    MIN_SECONDS: MIN_SECONDS, MIN_GAP: MIN_GAP, MAX_SECONDS: MAX_SECONDS, KEEP_MS: KEEP_MS,
    clock: clock, lengthLabel: lengthLabel, label: label, wholeWindow: wholeWindow, moveStart: moveStart, moveEnd: moveEnd,
    isWhole: isWhole, problem: problem, sendKey: sendKey, expired: expired, availability: availability, peaks: peaks
  };
  if (typeof module !== "undefined" && module.exports) module.exports = api;
  else root.NfTrimWindow = api;
})(typeof window !== "undefined" ? window : this);
