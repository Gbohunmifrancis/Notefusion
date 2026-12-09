/* The practice groove under the sheet: where each pass of its loop starts in the song and how fast it plays.
 *
 * A groove is a percussion loop of `bars` whole bars fitted to `grooveBpm`, its first beat its bar 1. Under the sheet it
 * plays on the clock the notes play on (assets/backing-clock.js audioTimeOfBeat: the song's own beat times when the sheet
 * has them, else steady at the sheet's tempo from beatOriginSec), its bar 1 on the sheet's bar 1 (notation beat 0) and every
 * pass after it on the bar line `bars` bars on. A pass is read `rate` times as fast as it was made: the groove's length at
 * its own tempo over the time the sheet gives those bars, which is the sheet's tempo ÷ grooveBpm on a steady sheet (after a
 * tempo edit too) and the stretch's own speed on a song that keeps its beat times. Nothing plays under a pickup.
 *
 * Pure and unit-tested (web-site/tests/groove.test.mjs); the player is assets/choir.js. Exposes window.NfGroove and
 * module.exports.
 */
(function (root) {
  "use strict";

  var BC = typeof module !== "undefined" && module.exports ? require("./backing-clock.js") : root.NfBackingClock;
  var EPS = 1e-9;

  function beatsPerBar(meter) {
    var top = parseInt(String(meter || "4/4").split("/")[0], 10);
    return isFinite(top) && top > 0 ? top : 4;
  }

  /** The loop's length in the sheet's beats. */
  function loopBeats(opts) { return Math.max(0, Math.round(Number(opts.bars) || 0)) * beatsPerBar(opts.meter); }

  /**
   * Every pass that sounds in [fromBeat, toBeat): { beat, atSec, rate }, beat the sheet's beat the pass starts on (a bar
   * line), atSec where that falls in the song, rate how fast the loop's file is read for it. A pass already under way at
   * fromBeat comes first; none before bar 1.
   */
  function loopStarts(opts) {
    var L = loopBeats(opts), bpm = Number(opts.grooveBpm);
    var from = Number(opts.fromBeat) || 0, to = Number(opts.toBeat);
    if (!(L > 0) || !(bpm > 0) || !(to > from)) return [];
    var clock = { tempo: opts.tempo, beatOriginSec: opts.beatOriginSec || 0, beatTimesSec: opts.beatTimesSec || null };
    var loopSec = (L * 60) / bpm, out = [];
    for (var k = Math.max(0, Math.floor((from + EPS) / L)); k * L < to - EPS; k++) {
      var beat = k * L, at = BC.audioTimeOfBeat(beat, clock), span = BC.audioTimeOfBeat(beat + L, clock) - at;
      out.push({ beat: beat, atSec: at, rate: span > 0 ? loopSec / span : 1 });
    }
    return out;
  }

  /** How far into the loop's file a pass is when the song is at `audioSec`. */
  function offsetIn(pass, audioSec) { return Math.max(0, (audioSec - pass.atSec) * pass.rate); }

  /**
   * The passes due to start from beat `next` (a bar line where a pass begins) before `untilBeat` (how far ahead the player
   * schedules) and before `stopBeat` (the loop's end, or the song's), and the beat of the pass after them. `next` is kept,
   * never dropped, at `stopBeat`: the loop's end can move later (the loop turned off or made longer while playing), and the
   * groove carries on from that pass with bar 1 still on bar 1. Null `next`: nothing to start.
   */
  function fill(opts, next, stopBeat, untilBeat) {
    var L = loopBeats(opts), passes = [];
    if (next == null || !(L > 0)) return { passes: passes, next: next == null ? null : next };
    while (next < stopBeat - EPS && next < untilBeat - EPS) {
      var pass = loopStarts(Object.assign({}, opts, { fromBeat: next, toBeat: next + 1e-3 }))[0];
      if (!pass) return { passes: passes, next: null };
      passes.push(pass);
      next = pass.beat + L;
    }
    return { passes: passes, next: next };
  }

  var api = { beatsPerBar: beatsPerBar, loopBeats: loopBeats, loopStarts: loopStarts, offsetIn: offsetIn, fill: fill };
  if (typeof module !== "undefined" && module.exports) module.exports = api;
  else root.NfGroove = api;
})(typeof window !== "undefined" ? window : this);
