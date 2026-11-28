/* The rehearsal kit's rules (the view is assets/rehearsal-kit.js): a sheet's four parts as a song the rehearsal piano
 * plays (assets/part-audio.js), which voices a kit can offer, the four parts stacked bar by bar for the parts PDF, and the
 * words that go to the choir with the link. Plain functions over the sheet as the API gives it; tested in
 * web-site/tests/kit-rules.test.mjs. Exposes window.NfKitRules and module.exports.
 */
(function (root) {
  "use strict";
  var VOICES = ["soprano", "alto", "tenor", "bass"];
  var LETTER = { soprano: "S", alto: "A", tenor: "T", bass: "B" };
  var SITE = "https://notefusion.studio";

  function notesOf(result, v) {
    var p = result && result.parts && result.parts[v];
    return p && p.notes && p.notes.length ? p.notes : null;
  }

  /** True when the sheet has parts under its tune (at least alto or tenor), so a kit can be made from it. */
  function hasParts(result) { return !!(notesOf(result, "alto") || notesOf(result, "tenor")); }

  /**
   * The sheet as the rehearsal piano's song: each voice's notes as [pitchMidi, startBeat, durBeats], the soprano the
   * arranged soprano (the tune at a soprano's octave) or the tune itself when there is none.
   */
  function songFromSheet(result, opts) {
    opts = opts || {};
    var parts = {};
    VOICES.forEach(function (v) {
      var notes = notesOf(result, v) || (v === "soprano" ? result.notes || [] : null);
      if (notes) parts[v] = notes.map(function (n) { return [n.pitchMidi, n.startBeat, n.durBeats]; });
    });
    return { id: opts.id || null, title: opts.title || "Untitled", key: result.key, time: result.timeSignature || "4/4", tempo: result.tempo || 100, parts: parts };
  }

  /** The voice sets a kit offers: four (SATB) with a bass part, and three (SAT, a gospel choir's) with a tenor. */
  function setsFor(song) {
    var p = song.parts || {}, out = [];
    if (p.soprano && p.alto && p.tenor && p.bass) out.push("satb");
    if (p.soprano && p.alto && p.tenor) out.push("sat");
    return out;
  }

  /**
   * The four parts in solfa, stacked a system at a time as a hymn book prints them: each bar padded to its widest
   * voice, so the bars line up down the page. `choir` is the solfa engine (window.NfChoir); every part is named from the
   * soprano's doh (partReference), as the sheet names it. Returns the lines, a blank one between systems.
   */
  function stackedLines(result, choir, opts) {
    opts = opts || {};
    var ts = result.timeSignature || "4/4";
    var ref = choir.partReference(result.parts, result.notes);
    var voices = VOICES.filter(function (v) { return v === "soprano" ? (notesOf(result, v) || (result.notes || []).length) : notesOf(result, v); });
    var labelled = {};
    voices.forEach(function (v) { labelled[v] = choir.label(notesOf(result, v) || result.notes || [], result.key, ref); });
    var all = [].concat.apply([], voices.map(function (v) { return labelled[v]; }));
    var barsPerLine = opts.barsPerLine || (choir.divisionsFor(all) === 4 ? 2 : 4);
    var rows = {};
    voices.forEach(function (v) { rows[v] = choir.hymnRows(labelled[v], "", ts, barsPerLine); });
    var systems = Math.max.apply(null, voices.map(function (v) { return rows[v].length; }).concat([0]));
    var lines = [];
    for (var r = 0; r < systems; r++) {
      var bars = Math.max.apply(null, voices.map(function (v) { return (rows[v][r] || []).length; }));
      var text = {};
      voices.forEach(function (v) { text[v] = []; });
      for (var b = 0; b < bars; b++) {
        var cells = {};
        voices.forEach(function (v) {
          var bar = (rows[v][r] || [])[b] || [];
          cells[v] = bar.map(function (c) { return c.solfa; }).join(" ");
        });
        var w = Math.max.apply(null, voices.map(function (v) { return cells[v].length; }));
        voices.forEach(function (v) { text[v].push(cells[v] + new Array(w - cells[v].length + 1).join(" ")); });
      }
      voices.forEach(function (v) { lines.push(LETTER[v] + "  | " + text[v].join(" | ") + " |"); });
      lines.push("");
    }
    return lines;
  }

  /**
   * A carol sheet's systems (the carol pack's PDF): the voices stacked a system at a time as a hymn book prints them,
   * every cell (a beat's division) padded to its widest voice or word, so the notes line up down the page and the words
   * sit under the soprano's. `opts.voices` the voices to print (SATB, or SAT), `opts.words` the tune's underlay
   * ("Si-lent night,_ …", one syllable a note), `opts.maxChars` how wide a line may be: four bars a line, else two, else one,
   * whichever fit. Returns [{ rows: [{ label, text }] }], the words row labelled "".
   */
  function sheetSystems(result, choir, opts) {
    opts = opts || {};
    var ts = result.timeSignature || "4/4", max = opts.maxChars || 92;
    var ref = choir.partReference(result.parts, result.notes);
    var voices = (opts.voices || VOICES).filter(function (v) { return notesOf(result, v); });
    if (!voices.length) return [];
    var labelled = {};
    voices.forEach(function (v) { labelled[v] = choir.label(notesOf(result, v), result.key, ref); });
    var words = opts.words && voices[0] === "soprano" ? opts.words : "";
    var all = [].concat.apply([], voices.map(function (v) { return labelled[v]; }));
    var cap = choir.divisionsFor(all) === 4 ? 2 : 4;
    function build(perLine) {
      var rows = {};
      voices.forEach(function (v) { rows[v] = choir.hymnRows(labelled[v], v === "soprano" ? words : "", ts, perLine); });
      var count = Math.max.apply(null, voices.map(function (v) { return rows[v].length; }));
      var systems = [], widest = 0;
      for (var r = 0; r < count; r++) {
        var bars = Math.max.apply(null, voices.map(function (v) { return (rows[v][r] || []).length; }));
        var text = {}, lyric = [];
        voices.forEach(function (v) { text[v] = []; });
        for (var b = 0; b < bars; b++) {
          var cellCount = Math.max.apply(null, voices.map(function (v) { return ((rows[v][r] || [])[b] || []).length; }));
          var barText = {}, barWords = [];
          voices.forEach(function (v) { barText[v] = []; });
          for (var c = 0; c < cellCount; c++) {
            var cell = function (v) { return (((rows[v][r] || [])[b] || [])[c]) || { solfa: "", lyric: "" }; };
            // A held note's "_" is the underlay's own mark, never printed.
            var said = words ? (cell("soprano").lyric || "").replace(/_/g, "").trim() : "";
            var w = Math.max(said.length, Math.max.apply(null, voices.map(function (v) { return cell(v).solfa.length; })));
            voices.forEach(function (v) { var t = cell(v).solfa; barText[v].push(t + new Array(w - t.length + 1).join(" ")); });
            barWords.push(said + new Array(w - said.length + 1).join(" "));
          }
          voices.forEach(function (v) { text[v].push(barText[v].join(" ")); });
          lyric.push(barWords.join(" "));
        }
        var system = voices.map(function (v) { return { label: LETTER[v], text: "| " + text[v].join(" | ") + " |" }; });
        if (words) system.splice(1, 0, { label: "", text: "  " + lyric.join("   ").replace(/\s+$/, "") });
        system.forEach(function (row) { widest = Math.max(widest, row.text.length + 3); });
        systems.push({ rows: system });
      }
      return { systems: systems, widest: widest };
    }
    // Four bars a line, else two, else one: a phrase is two or four bars, so a line never ends mid-phrase.
    for (var per = cap; per > 1; per = per / 2) {
      var made = build(per);
      if (made.widest <= max) return made.systems;
    }
    return build(1).systems;
  }

  /** The address a singer opens: the shared sheet, straight to "Learn your part". */
  function choirUrl(token) { return SITE + "/app/sheet/?s=" + encodeURIComponent(token) + "&learn=1"; }

  /** What goes to the choir with the link. */
  function choirMessage(title, url) {
    return "Learn your part for “" + title + "”: open the link, choose soprano, alto, tenor or bass, and practise with your part loud. " + url;
  }

  var api = { VOICES: VOICES, hasParts: hasParts, songFromSheet: songFromSheet, setsFor: setsFor, stackedLines: stackedLines, sheetSystems: sheetSystems, choirUrl: choirUrl, choirMessage: choirMessage };
  if (typeof module !== "undefined" && module.exports) module.exports = api;
  else root.NfKitRules = api;
})(typeof window !== "undefined" ? window : this);
