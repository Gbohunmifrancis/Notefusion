// "We show you exactly which notes we are least sure about, instead of pretending every note is right":
// the walkthrough after a transcription that steps through only the flagged notes, one at a time, with piano
// playback for each. A note is flagged when the engine is least sure about it (assets/note-fixes.js:
// confidence below the badge's cut). The walkthrough's memory is keyed by a note's start beat, so a note
// fixed between steps (its confidence now full) drops out and is never offered again, and a note already
// passed is not offered again. Plain script, no build step. Exposes window.NfReviewUnsure.
(function () {
  "use strict";

  function unsure(note) {
    var F = window.NfNoteFixes;
    return F ? F.isUnsure(note) : !!note && typeof note.conf === "number" && note.conf < 0.75;
  }
  /** The indices of the flagged notes, in the order they are sung. */
  function flagged(notes) {
    var list = [];
    (notes || []).forEach(function (n, i) { if (unsure(n)) list.push(i); });
    return list;
  }
  function beatsPerBar(ts) { var p = String(ts || "4/4").split("/").map(Number); return p[0] && p[1] ? (p[0] * 4) / p[1] : 4; }
  /** "Note 5 (bar 2, m)": where the flagged note sits, in the words the fix tool uses. */
  function label(notes, i, keyText, timeSignature) {
    var n = notes[i], perBar = beatsPerBar(timeSignature);
    var first = notes.reduce(function (m, x) { return Math.min(m, x.startBeat); }, Infinity);
    var base = Math.floor(first / perBar + 1e-9), pickup = first - base * perBar > 1e-9;
    var bar = Math.floor(n.startBeat / perBar + 1e-9) - base + (pickup ? 0 : 1);
    var order = notes.map(function (_, k) { return k; }).sort(function (a, b) { return notes[a].startBeat - notes[b].startBeat; });
    return { place: order.indexOf(i) + 1, bar: bar, solfa: (n.solfa || "") + (n.octaveMark || ""),
      text: "Note " + (order.indexOf(i) + 1) + " (" + (bar === 0 ? "the pickup" : "bar " + bar) + ", " + (n.solfa || "") + (n.octaveMark || "") + ")" };
  }
  /** The walkthrough's memory for one sheet: the start beats already passed. */
  function create() { return { done: {}, shown: false, current: -1 }; }
  /** The index of the next flagged note not yet passed, or -1 when there is none. */
  function next(state, notes) {
    var list = flagged(notes);
    for (var k = 0; k < list.length; k++) if (!state.done[notes[list[k]].startBeat]) return list[k];
    return -1;
  }
  /** Mark `note` as checked. */
  function pass(state, note) { if (note) state.done[note.startBeat] = true; }
  /** How many flagged notes are still to check. */
  function left(state, notes) {
    return flagged(notes).filter(function (i) { return !state.done[notes[i].startBeat]; }).length;
  }

  window.NfReviewUnsure = { flagged: flagged, label: label, create: create, next: next, pass: pass, left: left };
})();
