/* The Practice view's quiet look (the phone's unslopped redesign, mobile/src/lib/practiceLook.ts, ported with the same
 * tests in web-site/tests/practice-look.test.mjs): the words and shapes its cards are drawn from. The drill as a line
 * from a hymn book (`| m :r | d :– ||`), the unit's modulator column (the rungs of the scale it sings, a semitone apart
 * in height), the unit card's rows, the quests' and a mode path's lines, and the count a number tweens through.
 * Nothing here reads the clock, the network or the page. Loaded with the Practice view; exposes window.NfPracticeLook.
 */
(function () {
  "use strict";

  // ── The drill as a hymn-book line ─────────────────────────────────────────

  /** Past this the line would not sit on one row of a phone: the card shows the syllables spaced instead. */
  var HYMN_LINE_MAX = 44;

  /**
   * The drill's notes in Curwen's way, as a hymn book prints a line: `| m :r | d :– ||`, as parts `{text, note}` (note:
   * the index of a syllable's note, else null). Each beat after a bar's first opens with `:`, a note starting half a
   * beat in with `.`, a held beat is `–`, the last bar ends `||`. Null when the notes do not sit on eighths, two start
   * together, the metre is not in quarter beats, or the line would be too long (`HYMN_LINE_MAX`).
   */
  function hymnLine(notes, timeSignature) {
    if (!notes || notes.length === 0) return null;
    var m = /^(\d+)\s*\/\s*(\d+)$/.exec(String(timeSignature || "").trim());
    var perBar = m ? Number(m[1]) : 4;
    if (m && Number(m[2]) !== 4) return null;
    if (!(perBar >= 1 && perBar <= 6)) return null;
    var order = notes.map(function (n, i) { return { n: n, i: i }; }).sort(function (a, b) { return a.n.startBeat - b.n.startBeat; });
    var cellOf = {};
    for (var k = 0; k < order.length; k++) {
      var cell = order[k].n.startBeat * 2, round = Math.round(cell);
      if (order[k].n.startBeat < 0 || Math.abs(cell - round) > 0.01 || cellOf[round] != null) return null;
      cellOf[round] = order[k].i;
    }
    var ends = notes.map(function (n) { return n.startBeat + Math.max(0, n.durBeats); });
    var bars = Math.max(1, Math.ceil(Math.max.apply(null, ends) / perBar - 1e-9));
    function sounding(c) {
      return notes.some(function (n, i) { return n.startBeat * 2 < c - 0.01 && ends[i] * 2 > c + 0.01; });
    }
    function syl(i) { return (notes[i].solfa || "") + (notes[i].octaveMark || ""); }

    var parts = [{ text: "| ", note: null }];
    for (var b = 0; b < bars; b++) {
      for (var beat = 0; beat < perBar; beat++) {
        var at = (b * perBar + beat) * 2;
        if (beat > 0) parts.push({ text: " :", note: null });
        var first = cellOf[at];
        if (first != null) parts.push({ text: syl(first), note: first });
        else parts.push({ text: sounding(at) ? "–" : " ", note: null });
        var second = cellOf[at + 1];
        if (second != null) {
          parts.push({ text: " .", note: null });
          parts.push({ text: syl(second), note: second });
        }
      }
      parts.push({ text: b < bars - 1 ? " | " : " ||", note: null });
    }
    return parts.map(function (p) { return p.text; }).join("").length > HYMN_LINE_MAX ? null : parts;
  }

  // ── The modulator column ──────────────────────────────────────────────────

  /** Each syllable's semitones above doh (tonic solfa hymn-book conventions: up de re fe se le, down ra ma sa la ta). */
  var SEMITONES = { d: 0, de: 1, ra: 1, r: 2, re: 3, ma: 3, m: 4, f: 5, fe: 6, sa: 6, s: 7, se: 8, la: 8, l: 9, le: 10, ta: 10, t: 11 };
  var DIATONIC = [["d", 0], ["r", 2], ["m", 4], ["f", 5], ["s", 7], ["l", 9], ["t", 11]];

  function octaves(mark) {
    var n = 0;
    for (var i = 0; i < (mark || "").length; i++) n += mark[i] === "'" ? 1 : mark[i] === "," ? -1 : 0;
    return n;
  }

  /** The fewest rungs the column shows, so a three-note drill still reads as a ladder. */
  var MIN_RUNGS = 6;

  /**
   * The modulator column for a drill, top to bottom, as rungs `{label, lit, below}` (below: semitones under the top
   * rung): the scale's steps the notes span, one more below and above, then more above up to `MIN_RUNGS`, each lit when
   * a note sings it. `m r d` gives s f m r d t, with m r d lit. Empty when no note's syllable is one the engine writes.
   */
  function modulatorRungs(notes) {
    var known = (notes || []).filter(function (n) { return SEMITONES[n.solfa] != null; });
    if (known.length === 0) return [];
    var first = known[0];
    var doh = first.pitchMidi - SEMITONES[first.solfa] - 12 * octaves(first.octaveMark);
    var rels = known.map(function (n) { return n.pitchMidi - doh; });
    var lo = Math.min.apply(null, rels), hi = Math.max.apply(null, rels);
    var steps = [];
    for (var o = -3; o <= 3; o++) DIATONIC.forEach(function (d) { steps.push(o * 12 + d[1]); });
    var under = steps.filter(function (s) { return s < lo; });
    var over = steps.filter(function (s) { return s > hi; });
    var chosen = steps.filter(function (s) { return s >= lo && s <= hi; });
    if (under.length) chosen.unshift(under[under.length - 1]);
    for (var i = 0; i < over.length; i++) {
      if (chosen.length >= MIN_RUNGS && chosen[chosen.length - 1] > hi) break;
      chosen.push(over[i]);
    }
    var top = chosen[chosen.length - 1];
    return chosen.reverse().map(function (rel) {
      var oct = Math.floor(rel / 12), within = rel - oct * 12;
      var name = DIATONIC.filter(function (d) { return d[1] === within; })[0][0];
      return { label: name + (oct > 0 ? repeat("'", oct) : repeat(",", -oct)), lit: rels.indexOf(rel) >= 0, below: top - rel };
    });
  }
  function repeat(ch, n) { var out = ""; for (var i = 0; i < n; i++) out += ch; return out; }

  // ── The unit card ─────────────────────────────────────────────────────────

  /** "Grade 1 · Unit 1 of 3" over the unit's title, in sentence case. Null for a drill with no place on a path. */
  function unitHeading(drill) {
    if (!drill || !drill.grade) return null;
    var unit = drill.unitIndex > 0 ? " · Unit " + drill.unitIndex + (drill.unitCount > 0 ? " of " + drill.unitCount : "") : "";
    return { meta: drill.grade + unit, title: drill.unit || drill.title };
  }

  /** The drill's syllables spaced, as the row under its title and the card's fallback: "m r d". */
  function syllables(notes) {
    return (notes || []).map(function (n) { return (n.solfa || "") + (n.octaveMark || ""); }).join(" ");
  }

  /** A row of the unit card: the drill on screen by its title and notes, the others by their place. */
  function drillRow(stop, drill) {
    if (stop.kind === "current") return { title: drill.title, line: syllables(drill.notes) };
    return { title: "Drill " + stop.index, line: stop.kind === "done" ? "Done" : "Locked" };
  }

  var ORDINALS = ["first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth"];

  /** The chest's line at the unit's end: "Unit chest after the third drill". */
  function chestAfter(drillCount) {
    var n = ORDINALS[drillCount - 1];
    return n ? "Unit chest after the " + n + " drill" : "Unit chest after drill " + drillCount;
  }

  /** "Drill 1 of 3" beside the drill's thin bar; null without a place. */
  function drillOf(drill) {
    return drill.drillIndex > 0 && drill.drillCount > 0 ? "Drill " + drill.drillIndex + " of " + drill.drillCount : null;
  }

  /**
   * The drill card's thin mint bar (the phone's `unitBarFraction`, board n-ux-low Q2a): a tenth for the drill in hand,
   * so a unit's first drill already shows it begun, and the other nine tenths for the drills behind (drill 4 of 6: 55%).
   */
  function unitBarFraction(drill) {
    if (!(drill.drillCount > 0)) return 0;
    var behind = Math.max(0, Math.min(1, (drill.drillIndex - 1) / drill.drillCount));
    return 0.1 + 0.9 * behind;
  }

  // ── The day's quests ──────────────────────────────────────────────────────

  /** "1 of 3 done" beside the heading. */
  function questsDone(quests) {
    return quests.quests.filter(function (q) { return q.done; }).length + " of " + quests.quests.length + " done";
  }

  /** The chest that leads the card: what opens it, or that it opened. */
  function chestLead(quests) {
    if (quests.chestOpened) return { title: "Chest opened", line: "+" + quests.chestXp + " XP today. New quests tomorrow." };
    var all = quests.quests.length === 3 ? "all three" : "all " + quests.quests.length;
    return { title: "Open today's chest", line: "Finish " + all + " for +" + quests.chestXp + " XP" };
  }

  // ── A mode's path ─────────────────────────────────────────────────────────

  /** The path screen's line under the mode's name: "Hear a rhythm, clap it back · 0 of 15 stars". */
  function pathSubtitle(subtitle, path) {
    var stars = path.stars + " of " + path.maxStars + " stars";
    return subtitle ? subtitle + " · " + stars : stars;
  }

  /** "Unit 1 · Steady beats"; just "Unit 1" when the unit is named after the mode (never the mode's name twice). */
  function modeUnitTitle(unitTitle, index, modeTitle) {
    var same = !unitTitle || unitTitle.trim().toLowerCase() === String(modeTitle || "").trim().toLowerCase();
    return same ? "Unit " + (index + 1) : "Unit " + (index + 1) + " · " + unitTitle;
  }

  var COUNTS = ["", "it", "both", "all three", "all four", "all five", "all six", "all seven", "all eight"];

  /** The trophy row at a unit's end: what opens the next, or that it is done. */
  function unitTrophyLine(unit, index, unitCount) {
    if (unit.complete) return "Unit " + (index + 1) + " done";
    var n = COUNTS[unit.stops.length] != null ? COUNTS[unit.stops.length] : "all " + unit.stops.length;
    return index + 1 < unitCount ? "Star " + n + " to open Unit " + (index + 2) : "Star " + n + " to finish the path";
  }

  /** A stop's quiet line: its best mark, or not tried. */
  function stopLine(stop) {
    if (stop.state === "locked" || stop.state === "jump") return "Locked";
    return stop.best == null ? "Not tried yet" : "Best " + stop.best;
  }

  // ── A number on its way ───────────────────────────────────────────────────

  /** The count shown `t` (0–1) of the way from one number to another, easing out so it settles on the new one. */
  function countAt(from, to, t) {
    var k = t <= 0 ? 0 : t >= 1 ? 1 : 1 - Math.pow(1 - t, 3);
    return Math.round(from + (to - from) * k);
  }

  /** "1,240": a number grouped by thousands, as the stats line shows the XP. */
  function grouped(n) {
    return String(Math.round(n)).replace(/\B(?=(\d{3})+(?!\d))/g, ",");
  }

  window.NfPracticeLook = {
    HYMN_LINE_MAX: HYMN_LINE_MAX, MIN_RUNGS: MIN_RUNGS,
    hymnLine: hymnLine, modulatorRungs: modulatorRungs, unitHeading: unitHeading, syllables: syllables, drillRow: drillRow,
    chestAfter: chestAfter, drillOf: drillOf, unitBarFraction: unitBarFraction, questsDone: questsDone, chestLead: chestLead,
    pathSubtitle: pathSubtitle, modeUnitTitle: modeUnitTitle, unitTrophyLine: unitTrophyLine, stopLine: stopLine,
    countAt: countAt, grouped: grouped
  };
})();
