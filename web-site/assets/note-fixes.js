// "The same hymn does not need the same fix twice": corrections remembered per hymn, in this browser.
//
// A correction is {startBeat, from, to}: the note that starts on startBeat was written `from` and should be
// `to` (a syllable, no octave marks: the nearest octave, as the typed fix writes it). Remembered corrections
// are made again, silently, when the same hymn is opened (app.js showResult), and a correction is only made
// while the note still reads `from`, so making it twice changes nothing. Nothing leaves the browser: the
// store is localStorage, keyed by the hymn's slug. Plain script, no build step. Exposes window.NfNoteFixes.
(function () {
  "use strict";

  // The syllables the engine writes, in semitone order (choir.js ASC): the tap picker's row.
  var SYLLABLES = ["d", "de", "r", "re", "m", "f", "fe", "s", "se", "l", "le", "t"];
  // The same cut the confidence badge uses (assets/confidence.js THRESHOLDS.clear): below this, a note is
  // one of the notes we are least sure about.
  var UNSURE_BELOW = 0.75;
  var MAX_PER_HYMN = 100;

  function storeKey(slug) { return "nf.web.notefixes." + slug; }
  function storage() { try { return window.localStorage || null; } catch (e) { return null; } }
  /** The corrections remembered for `slug`, oldest first, or []. */
  function load(slug) {
    var s = storage(); if (!s || !slug) return [];
    try { var list = JSON.parse(s.getItem(storeKey(slug)) || "[]"); return Array.isArray(list) ? list : []; }
    catch (e) { return []; }
  }
  function save(slug, list) {
    var s = storage(); if (!s || !slug) return;
    try { s.setItem(storeKey(slug), JSON.stringify(list.slice(-MAX_PER_HYMN))); } catch (e) { /* private mode */ }
  }
  /** Remember `correction` for `slug`; an identical one already remembered is not kept twice. */
  function remember(slug, correction) {
    if (!slug || !correction || correction.from === correction.to) return;
    var list = load(slug);
    var same = list.some(function (c) { return c.startBeat === correction.startBeat && c.from === correction.from && c.to === correction.to; });
    if (!same) { list.push({ startBeat: correction.startBeat, from: correction.from, to: correction.to }); save(slug, list); }
  }
  /** True when the note carries a confidence and it is below the clear cut. */
  function isUnsure(note) { return !!note && typeof note.conf === "number" && note.conf < UNSURE_BELOW; }

  function placeOf(notes, i) {
    var order = notes.map(function (_, k) { return k; }).sort(function (a, b) { return notes[a].startBeat - notes[b].startBeat; });
    return order.indexOf(i) + 1;
  }
  /**
   * `corrections` made on `notes` (labelled, as the result carries them) in `keyText`/`timeSignature`:
   * {notes, applied, from} with `from[i]` the index in `notes` of the note now at i, or {error}. A correction
   * whose note no longer reads `from` (already made, or the sheet changed) is skipped, not forced.
   */
  function applyRemembered(notes, keyText, timeSignature, corrections) {
    var E = window.NfSheetEdit;
    if (!E) return { error: "The note fixer is not loaded." };
    var now = notes.slice(), from = notes.map(function (_, k) { return k; }), applied = 0;
    (corrections || []).forEach(function (c) {
      var i = now.findIndex(function (n) { return Math.abs(n.startBeat - c.startBeat) < 1e-6 && n.solfa === c.from; });
      if (i < 0 || now[i].solfa === c.to) return;
      var out = E.apply(now, keyText, timeSignature, { target: { place: placeOf(now, i) }, change: { to: { syl: c.to, marks: null } } });
      if (out.error) return;
      now = out.notes; from = out.from.map(function (k) { return from[k]; }); applied++;
    });
    return { notes: now, applied: applied, from: from };
  }
  /**
   * What changed between `before` and `after` (same notes, same order, as a fix leaves them): one correction
   * per note whose pitch moved, named by the note it was. Removals change the order and are not remembered.
   */
  function changed(before, after) {
    if (!before || !after || before.length !== after.length) return [];
    var list = [];
    after.forEach(function (n, i) {
      var old = before[i];
      if (old && n.pitchMidi !== old.pitchMidi && old.solfa && n.solfa) {
        list.push({ startBeat: old.startBeat, from: old.solfa, to: n.solfa });
      }
    });
    return list;
  }

  window.NfNoteFixes = { SYLLABLES: SYLLABLES, UNSURE_BELOW: UNSURE_BELOW, load: load, remember: remember,
    isUnsure: isUnsure, applyRemembered: applyRemembered, changed: changed };
})();
