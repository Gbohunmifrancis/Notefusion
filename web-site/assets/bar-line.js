/* Move the bar line (free, every owner): where bar 1 starts and how many beats a bar holds. A sheet keeps no bar
 * offset of its own: as the worker writes a pickup, bar lines fall at beat 0, one bar, two bars…, and the first note
 * sits somewhere in the first bar (at 0 the tune starts on bar 1, later it starts with a pickup). Moving the bar line
 * moves every note, part note and chord by one and the same number of beats, and the recording's beat clock with them
 * so the backing stays in step; the solfa grid, the staff and the PDF are then barred again from the same notes. A
 * move always leaves the first note in the first bar: no empty bar before the tune, no note before its start.
 *
 * Mirrored line for line by the phone's mobile/src/lib/barLine.ts (the same tests: web-site/tests/bar-line.test.mjs ↔
 * barLine.test.ts); the API checks the move it is sent (src/NoteFusion.Core/Notation/BarLine.cs, PUT
 * /api/library/{id}/bar-line) and moves the stored clock the same way. Exposes window.NfBarLine and module.exports.
 */
(function (root) {
  "use strict";
  /** The meters a sheet may be barred in (the phone's meter chips, the same list). */
  var METERS = ["4/4", "3/4", "2/4", "6/8", "12/8"];
  /** The steps the bar line moves by, in beats: half a beat and a whole one. */
  var STEPS = [0.5, 1];
  var EPS = 1e-6;

  function round(n) { return Math.round(n * 1e6) / 1e6; }

  /** Quarter-note beats in a bar ("6/8" is three, "12/8" six); 4 when it cannot be read. */
  function beatsPerBar(ts) {
    var p = String(ts || "4/4").split("/").map(Number);
    return p[0] > 0 && p[1] > 0 ? (p[0] * 4) / p[1] : 4;
  }

  /** Where the first note starts, in beats (0 with none). */
  function firstBeat(notes) {
    var first = Infinity;
    (notes || []).forEach(function (n) { if (n && Number.isFinite(n.startBeat) && n.startBeat < first) first = n.startBeat; });
    return first === Infinity ? 0 : first;
  }

  /**
   * The beats every note moves when the bar line moves `later` beats (negative: earlier) in `ts`: minus `later`,
   * then whole bars more or less so the first note stays in the first bar.
   */
  function moveFor(notes, ts, later) { return settle(notes, ts, -(later || 0)); }

  /** `by` beats, then whole bars more or less so the first note sits in the first bar of `ts`. */
  function settle(notes, ts, by) {
    if (!notes || !notes.length) return 0;
    var bar = beatsPerBar(ts), at = firstBeat(notes) + by;
    return round(by - Math.floor(at / bar + EPS) * bar) || 0;
  }

  /** The beats of the tune before bar 1 (its pickup); 0 when bar 1 starts on the first note. */
  function pickupBeats(notes, ts) {
    if (!notes || !notes.length) return 0;
    var bar = beatsPerBar(ts), first = firstBeat(notes), phase = round(first - Math.floor(first / bar + EPS) * bar);
    return phase < EPS ? 0 : round(bar - phase);
  }

  /** A number of beats in words: "½ beat", "1 beat", "1½ beats", "¾ beat". */
  function beats(n) {
    var whole = Math.floor(n + EPS), rest = round(n - whole), part = rest === 0.5 ? "½" : rest === 0.25 ? "¼" : rest === 0.75 ? "¾" : "";
    var text = (whole || !part ? String(whole) : "") + part;
    return text + (n > 1 + EPS ? " beats" : " beat");
  }

  /** What the sheet's first bar is, in words: "Bar 1 starts on the first note." or "The tune starts ½ beat before bar 1." */
  function describe(notes, ts) {
    var p = pickupBeats(notes, ts);
    return p ? "The tune starts " + beats(p) + " before bar 1." : "Bar 1 starts on the first note.";
  }

  /** Each note `d` beats later (a copy; the same notes when d is 0). */
  function shiftNotes(notes, d) {
    return (notes || []).map(function (n) { return d ? Object.assign({}, n, { startBeat: round(n.startBeat + d) }) : n; });
  }

  /** The parts moved the same way; their solfa lines are dropped so every view bars them afresh. */
  function shiftParts(parts, d) {
    if (!parts) return parts;
    var out = {};
    Object.keys(parts).forEach(function (k) {
      var p = parts[k];
      out[k] = p ? Object.assign({}, p, { notes: shiftNotes(p.notes || [], d), solfaLines: [] }) : p;
    });
    return out;
  }

  /**
   * The beats that keep a pickup as long in `to` as it was in `from` (a half-beat upbeat stays a half beat in 3/4), or
   * bar 1 on the first note when there was none; a pickup a whole bar of `to` or longer keeps only what is over.
   */
  function keepPickup(notes, from, to) {
    if (!notes || !notes.length) return 0;
    var bar = beatsPerBar(to), p = round(pickupBeats(notes, from) % bar);
    return round((p > EPS ? bar - p : 0) - firstBeat(notes));
  }

  /** Where notation beat `beat` falls in the recording (the backing clock's own mapping, assets/backing-clock.js). */
  function timeOf(beat, times) {
    var last = times.length - 1;
    if (beat <= 0) return times[0] + beat * (times[1] - times[0]);
    if (beat >= last) return times[last] + (beat - last) * (times[last] - times[last - 1]);
    var i = Math.floor(beat);
    return times[i] + (beat - i) * (times[i + 1] - times[i]);
  }

  function usable(times) {
    if (!times || times.length < 2) return false;
    for (var i = 0; i < times.length; i++) if (!Number.isFinite(times[i]) || (i > 0 && !(times[i] > times[i - 1]))) return false;
    return true;
  }

  /**
   * The recording's clock for notes moved `d` beats: notation beat j now is what beat j − d was. Beat times are read
   * again on the same mapping, as many as the notes need; without them beat 0 moves by the tempo's beats.
   */
  function moveClock(clock, d) {
    var origin = clock.beatOriginSec, times = clock.beatTimesSec;
    if (!d) return { beatOriginSec: origin, beatTimesSec: times };
    var spb = 60 / (Number.isFinite(clock.tempo) && clock.tempo > 0 ? clock.tempo : 120);
    if (!usable(times)) return { beatOriginSec: Number.isFinite(origin) ? round(origin - d * spb) : origin, beatTimesSec: times };
    var count = Math.max(2, Math.ceil(times.length - 1 + d - EPS) + 1), moved = [];
    for (var j = 0; j < count; j++) moved.push(round(timeOf(j - d, times)));
    return { beatOriginSec: moved[0], beatTimesSec: moved };
  }

  /**
   * The sheet barred again: in `meter` (its own when none is named; its pickup kept as long as it was) with the bar line
   * `later` beats later (negative: earlier). `sheet` is { notes, timeSignature, tempo, parts, chords, beatOriginSec,
   * beatTimesSec }; the answer has the same fields moved, `move` (the beats every note moved, which the API is sent)
   * and `changed`.
   */
  function apply(sheet, later, meter) {
    var was = sheet.timeSignature || "4/4", ts = meter || was;
    var d = settle(sheet.notes, ts, -(later || 0) + (ts !== was ? keepPickup(sheet.notes, was, ts) : 0));
    var changed = d !== 0 || ts !== sheet.timeSignature;
    var clock = moveClock({ tempo: sheet.tempo, beatOriginSec: sheet.beatOriginSec, beatTimesSec: sheet.beatTimesSec }, d);
    return {
      move: d,
      changed: changed,
      timeSignature: ts,
      notes: shiftNotes(sheet.notes, d),
      parts: changed ? shiftParts(sheet.parts, d) : sheet.parts,
      chords: sheet.chords ? shiftNotes(sheet.chords, d) : sheet.chords,
      beatOriginSec: clock.beatOriginSec,
      beatTimesSec: clock.beatTimesSec
    };
  }

  var api = {
    METERS: METERS, STEPS: STEPS, beatsPerBar: beatsPerBar, moveFor: moveFor, pickupBeats: pickupBeats, beats: beats,
    describe: describe, shiftNotes: shiftNotes, shiftParts: shiftParts, moveClock: moveClock, apply: apply
  };
  if (typeof module !== "undefined" && module.exports) module.exports = api;
  else root.NfBarLine = api;
})(typeof window !== "undefined" ? window : this);
