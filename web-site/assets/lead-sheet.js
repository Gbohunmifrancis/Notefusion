/* The Solfa lead sheet: one sheet's tune the way Lyro prints it, chords above, the solfa in the middle and the
 * lyric below, a syllable a line, so a choir can sing from it without the staff. The sheet's own chord row and
 * words are the source (assets/chords.js grid; hymns already have words from the library, other songs use whatever
 * lyric data the sheet has); a sheet with no chords still gets solfa and words, and one with no words still gets
 * solfa. The lines are plain text in a monospace face, kept short enough for an A4 page: four bars a line, else
 * two, else one, so a long hymn verse never runs off the page.
 *
 * Plain functions over the sheet as the API gives it; tested in web-site/tests/lead-sheet.test.mjs. The solfa
 * engine and the chord grid arrive as `engines` ({ choir, chords }) so the tests can hand them in. Exposes
 * window.NfLeadSheet and module.exports.
 */
(function (root) {
  "use strict";

  var MAX_CHARS = 88; // an A4 page in the PDF's mono face at 9.5 pt holds about 90 columns

  /** The tune as labelled notes: the API's own labels when it sent them, else labelled here against the key. */
  function labelledNotes(result, choir) {
    var notes = result.notes || [];
    if (!notes.length) return [];
    if (notes[0] && notes[0].solfa) return notes;
    return choir.label(notes, result.key);
  }

  /** The widest line, in characters. */
  function widest(lines) {
    return lines.reduce(function (m, l) { return Math.max(m, l.length); }, 0);
  }

  /**
   * The chord rows out of a sheet with no chords: the grid prints two blank rows a system (the symbols, then
   * their solfa), and a lead sheet with no chords has nothing to say there. The grid's rows come out in fixed
   * groups (symbols, solfa, tune, words when there are any, blank), so the first two of each group go.
   */
  function dropChordRows(lines, withLyrics) {
    var per = withLyrics ? 5 : 4, out = [];
    for (var i = 0; i < lines.length; i += per) out.push.apply(out, lines.slice(i, i + per).slice(2));
    return out;
  }

  /**
   * The lead sheet as text lines: the key header first, then a system per row of bars, each with the chord symbols
   * over the solfa and the words under it, every cell padded so the three rows line up column for column. A system
   * is four bars, two, or one, whichever fits the page: a phrase is two or four bars, so a line never ends
   * mid-phrase. A sheet with no chords has no chord rows; one with no words has no words row.
   */
  function lines(result, engines, lyrics) {
    var C = engines.choir, N = engines.chords;
    var notes = labelledNotes(result, C);
    if (!notes.length) return [];
    var words = String(lyrics || "").trim();
    var rows = N.grid(notes, words, result.chords || [], result.timeSignature);
    var header = C.keyHeader(result.key);
    function build(perLine) {
      var chunked = [];
      rows.forEach(function (row) {
        for (var i = 0; i < row.length; i += perLine) chunked.push(row.slice(i, i + perLine));
      });
      var made = N.textRows(chunked, !!words);
      return N.has(result.chords) ? made : dropChordRows(made, !!words);
    }
    var made = build(4);
    if (widest(made) > MAX_CHARS) made = build(2);
    if (widest(made) > MAX_CHARS) made = build(1);
    // A key that cannot be read names no doh: no header line rather than an empty one.
    return header ? [header].concat(made) : made;
  }

  /** "Silent Night · lead sheet": the file the share sheet shows, and the PDF's name. */
  function title(text) { return (text || "Untitled") + " · lead sheet"; }

  /** What goes with the files into WhatsApp. */
  function shareText(text, doh) {
    return "Lead sheet in Tonic Solfa: " + (text || "Untitled") + " · " + (doh || "") +
      ", with the staff score and a rehearsal track, from NoteFusion";
  }

  var api = { MAX_CHARS: MAX_CHARS, lines: lines, title: title, shareText: shareText };
  if (typeof module !== "undefined" && module.exports) module.exports = api;
  else root.NfLeadSheet = api;
})(typeof window !== "undefined" ? window : this);
