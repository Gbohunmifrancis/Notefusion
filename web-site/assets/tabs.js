/* Guitar and bass tabs under the staff, and chord diagrams for guitar, piano and ukulele on the
 * chord row, from the same note and chord data the sheet already has.
 *
 * A tab is the melody's own notes on the strings: standard tuning, the lowest sensible position
 * (the smallest fret that sounds the note), bars lined up with the solfa grid's bars, four bars
 * to a line (fewer on a phone, so the fret numbers stay readable: barsPerLine). A bass tab is the same rendering on the bass line, where the sheet has one.
 *
 * A chord diagram is drawn from the chord symbol the worker already spelled: the common open
 * shapes first, then a movable barre shape for the rest. A symbol the parser does not know
 * (an add9, say) gets no diagram at all rather than a wrong one, and a slash chord gets a
 * piano diagram only, since its bass note is not the shape's lowest note.
 *
 * Plain script, no build step; needs choir.js first. Exposes window.NfTabs.
 */
(function () {
  "use strict";

  function choir() { return window.NfChoir; }

  // Standard tunings, low string first: E A D G B E, E A D G, G C E A.
  var GUITAR_TUNING = [40, 45, 50, 55, 59, 64];
  var BASS_TUNING = [28, 33, 38, 43];
  var UKE_TUNING = [67, 60, 64, 69];
  var MAX_FRET = { guitar: 22, bass: 22, ukulele: 15 };

  function mod12(n) { return ((n % 12) + 12) % 12; }

  /**
   * Where a note sits on the strings: the smallest fret that sounds it, on the highest string
   * that gives that fret. A note below the lowest open string, or past the last fret, has no
   * place on this tuning and reads as null.
   */
  function noteToTab(midi, tuning, maxFret) {
    if (typeof midi !== "number" || !isFinite(midi) || midi <= 0) return null;
    maxFret = maxFret || 22;
    var best = null;
    for (var s = 0; s < tuning.length; s++) {
      var fret = midi - tuning[s];
      if (fret < 0 || fret > maxFret) continue;
      if (!best || fret < best.fret || (fret === best.fret && s > best.string)) best = { string: s, fret: fret };
    }
    return best;
  }

  /**
   * The notes laid out the way the chord grid lays them out: the same divisions, the same bars,
   * a cell for every half beat (or quarter beat on sixteenths). A cell holds the notes that start
   * in it, and is marked held while a note sounds through it with no new note starting.
   */
  function tabGrid(notes, timeSignature) {
    var C = choir();
    var cellBeats = 1 / C.divisionsFor(notes || []);
    var bpb = C.beatsPerBar(timeSignature);
    var perBar = Math.max(1, Math.round(bpb / cellBeats));
    var bars = C.barCount(notes || [], timeSignature);
    var cells = [];
    for (var i = 0; i < bars * perBar; i++) {
      cells.push({ notes: [], held: false, beat: Math.floor(i / perBar) * bpb + (i % perBar) * cellBeats });
    }
    (notes || []).slice().sort(function (a, b) { return a.startBeat - b.startBeat; }).forEach(function (n) {
      if (!n || n.pitchMidi <= 0 || !cells.length) return;
      var at = Math.min(cells.length - 1, Math.max(0, Math.round(n.startBeat / cellBeats)));
      cells[at].notes.push({ pitchMidi: n.pitchMidi, startBeat: n.startBeat, durBeats: n.durBeats });
      var endCell = Math.min(cells.length - 1, Math.round((n.startBeat + Math.max(0, n.durBeats)) / cellBeats) - 1);
      for (var k = at + 1; k <= endCell; k++) cells[k].held = true;
    });
    var barList = [];
    for (var b = 0; b < cells.length; b += perBar) barList.push(cells.slice(b, b + perBar));
    return { bars: barList, cellsPerBar: perBar, divisions: 1 / cellBeats };
  }

  /** `perLine` bars to a line (four, as the solfa grid prints them, unless the screen is narrow). */
  function tabRows(grid, perLine) {
    var n = perLine > 0 ? Math.floor(perLine) : 4;
    var rows = [];
    for (var r = 0; r < grid.bars.length; r += n) rows.push(grid.bars.slice(r, r + n));
    return rows;
  }

  // The drawing's measures, in viewBox units: the fret numbers are TAB_NUM_FONT high (app.css
  // .tab-num), and a line is scaled to the width of its box, so the more bars a line holds the
  // smaller they print.
  var TAB_NUM_FONT = 11, TAB_MIN_FONT_PX = 10, TAB_MAX_BARS = 4, TAB_WIDE_PX = 641;
  function tabCellWidth(perBar) { return perBar > 8 ? 16 : 26; }
  /** A line's viewBox width for `bars` bars of `perBar` cells: an 8-unit margin either side. */
  function tabLineWidth(bars, perBar) { return 16 + bars * perBar * tabCellWidth(perBar); }

  /**
   * How many bars a line holds in a box `widthPx` wide: four on a wide screen (as it always was),
   * and on a phone the most, up to four, whose fret numbers still print at least TAB_MIN_FONT_PX
   * high once the line is scaled to the box; never fewer than one. An unknown width keeps four.
   */
  function barsPerLine(perBar, widthPx) {
    if (!(widthPx > 0) || widthPx >= TAB_WIDE_PX) return TAB_MAX_BARS;
    var most = widthPx * TAB_NUM_FONT / TAB_MIN_FONT_PX; // the widest line that keeps the numbers readable
    for (var n = TAB_MAX_BARS; n > 1; n--) if (tabLineWidth(n, perBar) <= most) return n;
    return 1;
  }

  function esc(s) { return String(s).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;"); }

  /**
   * One line of tab as SVG: the strings across, a fret number where a note starts, bar lines
   * and bar numbers above them. The lines and numbers take their colour from the page, so the
   * same drawing reads in the day theme and the night theme.
   */
  function tabSvg(rowBars, tuning, startBar, maxFret) {
    var nStrings = tuning.length;
    var perBar = rowBars.length && rowBars[0].length ? rowBars[0].length : 0;
    var cellW = tabCellWidth(perBar);
    var gutter = 8, padTop = 16, padBottom = 8, stringGap = 13;
    var width = tabLineWidth(rowBars.length, perBar);
    var height = padTop + (nStrings - 1) * stringGap + padBottom;
    var s = [];
    s.push('<svg class="tab-svg" viewBox="0 0 ' + width + ' ' + height + '" role="img" aria-label="Tablature">');
    for (var st = 0; st < nStrings; st++) {
      var y = padTop + (nStrings - 1 - st) * stringGap;
      s.push('<line class="tab-line" x1="' + gutter + '" y1="' + y + '" x2="' + (width - 8) + '" y2="' + y + '"/>');
    }
    var x = gutter;
    rowBars.forEach(function (bar, bi) {
      s.push('<line class="tab-bar' + (bi === 0 ? ' tab-bar-first' : '') + '" x1="' + x + '" y1="' + padTop + '" x2="' + x + '" y2="' + (height - padBottom) + '"/>');
      s.push('<text class="tab-bar-no" x="' + (x + 3) + '" y="' + (padTop - 5) + '">' + (startBar + bi + 1) + '</text>');
      x += bar.length * cellW;
    });
    s.push('<line class="tab-bar tab-bar-last" x1="' + x + '" y1="' + padTop + '" x2="' + x + '" y2="' + (height - padBottom) + '"/>');
    var cellIndex = 0;
    rowBars.forEach(function (bar) {
      bar.forEach(function (cell) {
        var cx = gutter + (cellIndex + 0.5) * cellW;
        var seen = {};
        cell.notes.forEach(function (n) {
          var t = noteToTab(n.pitchMidi, tuning, maxFret);
          if (!t || seen[t.string]) return;
          seen[t.string] = true;
          var ny = padTop + (nStrings - 1 - t.string) * stringGap;
          s.push('<text class="tab-num" x="' + cx + '" y="' + ny + '" text-anchor="middle" dominant-baseline="central">' + t.fret + '</text>');
        });
        cellIndex++;
      });
    });
    s.push('</svg>');
    return s.join('');
  }

  /**
   * The width a box will have: its own, or, while it is hidden (the staff view not yet open),
   * the screen's less a card's padding, until it is shown and measured.
   */
  function boxWidth(el) {
    var w = el && el.clientWidth;
    if (w > 0) return w;
    var vw = document.documentElement && document.documentElement.clientWidth;
    return vw > 0 ? Math.max(1, vw - 60) : 0;
  }

  /** The lines of tab, `perLine` bars each; a shorter last line keeps the others' scale. */
  function drawTabRows(box, grid, tuning, maxFret, perLine) {
    box.innerHTML = "";
    var full = tabLineWidth(perLine, grid.cellsPerBar);
    tabRows(grid, perLine).forEach(function (rowBars, r) {
      var wrap = document.createElement("div");
      wrap.innerHTML = tabSvg(rowBars, tuning, r * perLine, maxFret);
      var svg = wrap.firstChild;
      if (rowBars.length < perLine) svg.style.width = (100 * tabLineWidth(rowBars.length, grid.cellsPerBar) / full).toFixed(2) + "%";
      box.appendChild(svg);
    });
  }

  /**
   * The tab block in `container`: a heading, the tuning, one SVG line per few bars (barsPerLine
   * for the box's width), drawn again when the box's width changes that number: a phone turned
   * on its side, or a hidden view opened.
   */
  function renderTab(container, notes, timeSignature, tuning, title, tuningLabel, maxFret) {
    if (!container) return;
    var grid = tabGrid(notes || [], timeSignature);
    if (!grid.bars.length) return;
    var block = document.createElement("div"); block.className = "tab-block";
    var h = document.createElement("h3"); h.textContent = title; block.appendChild(h);
    var p = document.createElement("p"); p.className = "tab-tuning"; p.textContent = tuningLabel; block.appendChild(p);
    var rows = document.createElement("div"); rows.className = "tab-rows"; block.appendChild(rows);
    var perLine = barsPerLine(grid.cellsPerBar, boxWidth(container));
    drawTabRows(rows, grid, tuning, maxFret, perLine);
    container.appendChild(block);
    if (typeof ResizeObserver !== "function") return;
    var queued = false;
    var watch = new ResizeObserver(function () {
      if (!block.isConnected) { watch.disconnect(); return; }
      if (queued) return;
      queued = true;
      // Drawn on the next frame, not inside the observer: a redraw changes the block's height, which
      // inside the callback would be reported as a resize loop.
      requestAnimationFrame(function () {
        queued = false;
        var w = block.clientWidth;
        if (!(w > 0)) return; // hidden: keep what is drawn
        var n = barsPerLine(grid.cellsPerBar, w);
        if (n !== perLine) { perLine = n; drawTabRows(rows, grid, tuning, maxFret, perLine); }
      });
    });
    watch.observe(block);
  }

  // ── Chord symbols ────────────────────────────────────────────────────────
  // The worker spells them as ChordSpeller.cs does: a root letter with an optional sharp or
  // flat, a quality suffix, and an optional slash bass ("Dm", "Bbmaj7", "F#m7", "G/B"). Only
  // those seven qualities are known; anything else is not a chord this can draw.
  var NOTE_PC = { C: 0, D: 2, E: 4, F: 5, G: 7, A: 9, B: 11 };
  var QUALITY_SUFFIX = { "": "maj", maj: "maj", m: "min", min: "min", "7": "7", maj7: "maj7", m7: "min7", min7: "min7", dim: "dim", sus4: "sus4" };
  var QUALITY_TONES = { maj: [0, 4, 7], min: [0, 3, 7], "7": [0, 4, 7, 10], maj7: [0, 4, 7, 11], min7: [0, 3, 7, 10], dim: [0, 3, 6], sus4: [0, 5, 7] };

  function parseRoot(text) {
    if (!text) return null;
    var m = /^([A-G])([#b]|♯|♭)?/.exec(text);
    if (!m) return null;
    var pc = NOTE_PC[m[1]];
    if (m[2] === "#" || m[2] === "♯") pc += 1;
    else if (m[2] === "b" || m[2] === "♭") pc -= 1;
    return { pc: mod12(pc), len: m[0].length };
  }

  /** A symbol as { root, quality, bass } in pitch classes, or null when it is not a known chord. */
  function parseChord(symbol) {
    if (typeof symbol !== "string") return null;
    var s = symbol.trim();
    if (!s) return null;
    var root = parseRoot(s);
    if (!root) return null;
    var rest = s.slice(root.len), bass = null;
    var slash = rest.indexOf("/");
    if (slash >= 0) {
      var b = parseRoot(rest.slice(slash + 1));
      if (!b || slash + 1 + b.len !== rest.length) return null;
      bass = b.pc;
      rest = rest.slice(0, slash);
    }
    var quality = QUALITY_SUFFIX[rest];
    if (!quality) return null;
    return { symbol: s, root: root.pc, quality: quality, bass: bass };
  }

  /** The chord's pitch classes, root first, the slash bass added when it is not already a tone. */
  function chordTones(parsed) {
    var tones = QUALITY_TONES[parsed.quality].map(function (iv) { return (parsed.root + iv) % 12; });
    if (parsed.bass != null && tones.indexOf(parsed.bass) < 0) tones.push(parsed.bass);
    return tones;
  }

  // ── Fingerings ───────────────────────────────────────────────────────────
  // Frets low string first, -1 muted, 0 open. The open shapes are the ones a beginner learns;
  // the movable shapes below cover every other root.
  var GUITAR_OPEN = {
    C: [-1, 3, 2, 0, 1, 0], G: [3, 2, 0, 0, 0, 3], D: [-1, -1, 0, 2, 3, 2],
    E: [0, 2, 2, 1, 0, 0], A: [-1, 0, 2, 2, 2, 0], F: [1, 3, 3, 2, 1, 1],
    Am: [-1, 0, 2, 2, 1, 0], Dm: [-1, -1, 0, 2, 3, 1], Em: [0, 2, 2, 0, 0, 0],
    Bm: [-1, 2, 4, 4, 3, 2],
    G7: [3, 2, 0, 0, 0, 1], C7: [-1, 3, 2, 3, 1, 0], D7: [-1, -1, 0, 2, 1, 2],
    E7: [0, 2, 0, 1, 0, 0], A7: [-1, 0, 2, 0, 2, 0], B7: [-1, 2, 1, 2, 0, 2],
    Fmaj7: [1, 3, 2, 2, 1, 0], Cmaj7: [-1, 3, 2, 0, 0, 0], Gmaj7: [3, 2, 0, 0, 0, 2],
    Am7: [-1, 0, 2, 0, 1, 0], Dm7: [-1, -1, 0, 2, 1, 1], Em7: [0, 2, 0, 0, 0, 0],
    Dsus4: [-1, -1, 0, 2, 3, 3], Asus4: [-1, 0, 2, 2, 3, 0], Esus4: [0, 2, 2, 2, 0, 0], Gsus4: [3, 3, 0, 0, 1, 3]
  };
  // The shapes in that list that are played with a barre: F across fret 1, Bm across fret 2.
  var GUITAR_OPEN_BARRE = { F: true, Bm: true };
  // A movable shape is the semitones above the root each string plays, -1 muted: the E shape
  // roots on the low E string, the A shape on the A string. A diminished chord has no E shape
  // that fits in four frets, so it only lists the A shape.
  var GUITAR_E_FORM = {
    maj: [0, 7, 0, 4, 7, 0], min: [0, 7, 0, 3, 7, 0],
    "7": [0, 7, 10, 4, 7, 0], maj7: [0, 7, 11, 4, 7, 0], min7: [0, 7, 10, 3, 7, 0],
    sus4: [0, 7, 0, 5, 7, 0]
  };
  var GUITAR_A_FORM = {
    maj: [-1, 0, 7, 0, 4, 7], min: [-1, 0, 7, 0, 3, 7],
    "7": [-1, 0, 7, 10, 4, 7], maj7: [-1, 0, 7, 11, 4, 7], min7: [-1, 0, 7, 10, 3, 7],
    dim: [-1, 0, 6, 0, 3, -1], sus4: [-1, 0, 7, 0, 5, 7]
  };
  var UKE_OPEN = {
    C: [0, 0, 0, 3], G: [0, 2, 3, 2], Am: [2, 0, 0, 0], F: [2, 0, 1, 0],
    D: [2, 2, 2, 0], Dm: [2, 2, 1, 0], Em: [0, 4, 3, 2], A: [2, 1, 0, 0],
    E: [1, 4, 0, 2], Bm: [4, 2, 2, 2], Bb: [3, 2, 1, 1],
    G7: [0, 2, 1, 2], C7: [0, 0, 0, 1], D7: [2, 2, 2, 3], A7: [0, 1, 0, 0], E7: [1, 2, 0, 2],
    Am7: [0, 0, 0, 0], Dm7: [2, 2, 1, 3], Cmaj7: [0, 0, 0, 2], Gmaj7: [0, 2, 2, 2],
    Dsus4: [2, 2, 3, 0], Asus4: [2, 2, 0, 0]
  };
  // The ukulele's barred ones: Bm across fret 2, Bb across fret 1.
  var UKE_OPEN_BARRE = { Bm: true, Bb: true };
  // The ukulele's movable shapes: the C shape roots on the C string, the G shape on the G
  // string. The C shape has no minor, major seventh, minor seventh or diminished that fits in
  // four frets, so those only list the G shape.
  var UKE_C_FORM = {
    maj: [7, 0, 4, 0], "7": [10, 0, 4, 0], sus4: [7, 0, 5, 0]
  };
  var UKE_G_FORM = {
    maj: [0, 7, 0, 4], min: [0, 7, 0, 3],
    "7": [0, 7, 10, 4], maj7: [0, 7, 11, 4], min7: [0, 7, 10, 3],
    dim: [0, 6, 0, 3], sus4: [0, 7, 0, 5]
  };

  function minFretted(frets) {
    var m = null;
    frets.forEach(function (f) { if (f > 0 && (m == null || f < m)) m = f; });
    return m == null ? 0 : m;
  }

  /**
   * The lowest movable shape for a root: each form is tried, its frets placed in the window
   * over its root fret, and a form whose frets will not fit in four frets is dropped. The
   * lower root fret wins; a tie keeps the first form listed.
   */
  function solveShape(rootPc, forms, tuning, maxFret) {
    var best = null;
    forms.forEach(function (form) {
      if (!form.intervals) return;
      var f = mod12(rootPc - tuning[form.rootString]);
      var frets = [], ok = true;
      for (var s = 0; s < tuning.length; s++) {
        if (form.intervals[s] < 0) { frets.push(-1); continue; }
        var raw = mod12(rootPc + form.intervals[s] - tuning[s]);
        var placed = raw < f ? raw + 12 : raw;
        if (placed > f + 3 || placed > maxFret) ok = false;
        frets.push(placed);
      }
      if (!ok) return;
      if (!best || f < best.rootFret) best = { frets: frets, rootFret: f };
    });
    return best;
  }

  /**
   * How a chord is fingered on `instrument` ("guitar", "piano" or "ukulele"): { symbol,
   * instrument, frets, rootFret } for the fretted ones, { symbol, instrument, tones } for the
   * piano. Null when the symbol is unknown, or when the shape would not be the chord named:
   * a slash chord has no guitar or ukulele diagram, since its bass note is not the shape's
   * lowest note.
   */
  function diagramFor(symbol, instrument) {
    var parsed = parseChord(symbol);
    if (!parsed) return null;
    if (instrument === "piano") {
      return { symbol: parsed.symbol, instrument: "piano", tones: chordTones(parsed) };
    }
    if (parsed.bass != null) return null;
    if (instrument === "guitar") {
      var open = GUITAR_OPEN[parsed.symbol];
      if (open) return { symbol: parsed.symbol, instrument: "guitar", frets: open.slice(), rootFret: minFretted(open), barre: !!GUITAR_OPEN_BARRE[parsed.symbol] };
      var shape = solveShape(parsed.root, [
        { rootString: 0, intervals: GUITAR_E_FORM[parsed.quality] },
        { rootString: 1, intervals: GUITAR_A_FORM[parsed.quality] }
      ], GUITAR_TUNING, MAX_FRET.guitar);
      if (!shape) return null;
      return { symbol: parsed.symbol, instrument: "guitar", frets: shape.frets, rootFret: shape.rootFret, barre: true };
    }
    if (instrument === "ukulele") {
      var uopen = UKE_OPEN[parsed.symbol];
      if (uopen) return { symbol: parsed.symbol, instrument: "ukulele", frets: uopen.slice(), rootFret: minFretted(uopen), barre: !!UKE_OPEN_BARRE[parsed.symbol] };
      var ushape = solveShape(parsed.root, [
        { rootString: 1, intervals: UKE_C_FORM[parsed.quality] },
        { rootString: 0, intervals: UKE_G_FORM[parsed.quality] }
      ], UKE_TUNING, MAX_FRET.ukulele);
      if (!ushape) return null;
      return { symbol: parsed.symbol, instrument: "ukulele", frets: ushape.frets, rootFret: ushape.rootFret, barre: true };
    }
    return null;
  }

  // ── Diagram drawings ─────────────────────────────────────────────────────
  var WHITE_KEYS = [
    { pc: 0, name: "C" }, { pc: 2, name: "D" }, { pc: 4, name: "E" }, { pc: 5, name: "F" },
    { pc: 7, name: "G" }, { pc: 9, name: "A" }, { pc: 11, name: "B" }, { pc: 0, name: "C" }
  ];
  var BLACK_AFTER = { 0: 1, 1: 3, 3: 6, 4: 8, 5: 10 }; // black key after white index -> pitch class

  function frettedSvg(d, stringGap) {
    var frets = d.frets, n = frets.length;
    var minFret = minFretted(frets);
    var hasOpen = frets.some(function (f) { return f === 0; });
    var baseFret = minFret > 1 && !hasOpen ? minFret : 1;
    var maxFret = 0;
    frets.forEach(function (f) { if (f > maxFret) maxFret = f; });
    if (maxFret > baseFret + 3) return null; // the shape runs past the four frets drawn
    var padTop = 15, padLeft = 16, padRight = 4, padBottom = 3, fretGap = 14;
    var width = padLeft + (n - 1) * stringGap + padRight;
    var height = padTop + 4 * fretGap + padBottom;
    var s = [];
    s.push('<svg class="diagram-svg" viewBox="0 0 ' + width + ' ' + height + '" role="img" aria-label="' + esc(d.symbol) + ' chord on ' + esc(d.instrument) + '">');
    for (var k = 0; k <= 4; k++) {
      var y = padTop + k * fretGap;
      s.push('<line class="' + (k === 0 && baseFret === 1 ? 'dg-nut' : 'dg-fret') + '" x1="' + padLeft + '" y1="' + y + '" x2="' + (width - padRight) + '" y2="' + y + '"/>');
    }
    for (var st = 0; st < n; st++) {
      var x = padLeft + st * stringGap;
      s.push('<line class="dg-string" x1="' + x + '" y1="' + padTop + '" x2="' + x + '" y2="' + (padTop + 4 * fretGap) + '"/>');
    }
    if (baseFret > 1) {
      s.push('<text class="dg-fret-no" x="' + (padLeft - 4) + '" y="' + (padTop + fretGap / 2) + '" text-anchor="end" dominant-baseline="central">' + baseFret + '</text>');
    }
    // The barre: the lowest fretted fret of a movable shape (or of an open shape played barred,
    // F and Bm), when it holds two or more strings. The other open shapes are fingered one
    // finger per string, so they never draw one.
    var atMin = [];
    frets.forEach(function (f, i) { if (f === minFret && minFret > 0) atMin.push(i); });
    var barre = d.barre && atMin.length >= 2 ? { from: atMin[0], to: atMin[atMin.length - 1], fret: minFret } : null;
    frets.forEach(function (f, i) {
      var fx = padLeft + i * stringGap;
      if (f === 0) {
        s.push('<text class="dg-mark" x="' + fx + '" y="' + (padTop - 5) + '" text-anchor="middle">o</text>');
      } else if (f < 0) {
        s.push('<text class="dg-mark" x="' + fx + '" y="' + (padTop - 5) + '" text-anchor="middle">×</text>');
      } else if (barre && f === barre.fret && i >= barre.from && i <= barre.to) {
        // drawn once, below
      } else {
        var cy = padTop + (f - baseFret + 0.5) * fretGap;
        s.push('<circle class="dg-dot" cx="' + fx + '" cy="' + cy + '" r="4.5"/>');
      }
    });
    if (barre) {
      var bx0 = padLeft + barre.from * stringGap - 5, bx1 = padLeft + barre.to * stringGap + 5;
      var by = padTop + (barre.fret - baseFret + 0.5) * fretGap;
      s.push('<rect class="dg-barre" x="' + bx0 + '" y="' + (by - 4.5) + '" width="' + (bx1 - bx0) + '" height="9" rx="4.5"/>');
    }
    s.push('</svg>');
    return s.join('');
  }

  function pianoSvg(d) {
    var whiteW = 20, whiteH = 56, blackW = 12, blackH = 34, pad = 4, labelH = 13;
    var width = pad * 2 + WHITE_KEYS.length * whiteW;
    var height = pad + whiteH + labelH + pad;
    var tones = d.tones;
    var s = [];
    s.push('<svg class="diagram-svg" viewBox="0 0 ' + width + ' ' + height + '" role="img" aria-label="' + esc(d.symbol) + ' chord on piano">');
    WHITE_KEYS.forEach(function (key, i) {
      var x = pad + i * whiteW;
      var on = tones.indexOf(key.pc) >= 0;
      s.push('<rect class="dg-white' + (on ? ' on' : '') + '" x="' + x + '" y="' + pad + '" width="' + whiteW + '" height="' + whiteH + '"/>');
      s.push('<text class="dg-note" x="' + (x + whiteW / 2) + '" y="' + (pad + whiteH + labelH - 3) + '" text-anchor="middle">' + key.name + '</text>');
    });
    Object.keys(BLACK_AFTER).forEach(function (after) {
      var i = Number(after), pc = BLACK_AFTER[after];
      var x = pad + (i + 1) * whiteW - blackW / 2;
      var on = tones.indexOf(pc) >= 0;
      s.push('<rect class="dg-black' + (on ? ' on' : '') + '" x="' + x + '" y="' + pad + '" width="' + blackW + '" height="' + blackH + '"/>');
    });
    s.push('</svg>');
    return s.join('');
  }

  /** The diagram as SVG, or null when the shape cannot be drawn in its window. */
  function diagramSvg(d) {
    if (!d) return null;
    if (d.instrument === "piano") return pianoSvg(d);
    if (d.instrument === "guitar") return frettedSvg(d, 11);
    if (d.instrument === "ukulele") return frettedSvg(d, 12);
    return null;
  }

  // ── The diagram strip ────────────────────────────────────────────────────
  /** Each chord symbol once, in the order it first sounds. */
  function uniqueChords(chords) {
    var seen = {}, out = [];
    (chords || []).slice().sort(function (a, b) { return a.startBeat - b.startBeat; }).forEach(function (ch) {
      var sym = ch.symbol || "";
      if (!sym || seen[sym]) return;
      seen[sym] = true;
      out.push(ch);
    });
    return out;
  }

  var diagramInstrument = "guitar";
  /**
   * The diagrams for the progression, one per chord, with a Guitar / Piano / Ukulele
   * switch. A chord with no diagram on the instrument picked is left out rather than
   * drawn wrong; when none of them draws, the strip says so.
   */
  function renderDiagrams(container, chords) {
    if (!container) return;
    container.innerHTML = "";
    var list = uniqueChords(chords || []);
    if (!list.length) return;
    var pick = document.createElement("div");
    pick.className = "diagram-pick"; pick.setAttribute("role", "group"); pick.setAttribute("aria-label", "Chord diagrams for");
    ["guitar", "piano", "ukulele"].forEach(function (inst) {
      var b = document.createElement("button");
      b.type = "button"; b.className = "btn btn-ghost btn-sm";
      b.textContent = inst.charAt(0).toUpperCase() + inst.slice(1);
      b.setAttribute("aria-pressed", String(inst === diagramInstrument));
      b.addEventListener("click", function () { diagramInstrument = inst; renderDiagrams(container, chords); });
      pick.appendChild(b);
    });
    container.appendChild(pick);
    var strip = document.createElement("div"); strip.className = "diagram-strip";
    var shown = 0;
    list.forEach(function (ch) {
      var svg = diagramSvg(diagramFor(ch.symbol, diagramInstrument));
      if (!svg) return;
      var fig = document.createElement("figure"); fig.className = "diagram";
      var wrap = document.createElement("div"); wrap.innerHTML = svg;
      fig.appendChild(wrap.firstChild);
      var cap = document.createElement("figcaption"); cap.textContent = ch.symbol; fig.appendChild(cap);
      strip.appendChild(fig); shown++;
    });
    if (!shown) {
      var p = document.createElement("p"); p.className = "small muted";
      p.textContent = "No " + diagramInstrument + " diagrams for these chords.";
      strip.appendChild(p);
    }
    container.appendChild(strip);
  }

  window.NfTabs = {
    GUITAR_TUNING: GUITAR_TUNING, BASS_TUNING: BASS_TUNING, UKE_TUNING: UKE_TUNING,
    noteToTab: noteToTab, tabGrid: tabGrid, tabRows: tabRows, tabSvg: tabSvg, renderTab: renderTab,
    barsPerLine: barsPerLine,
    parseChord: parseChord, chordTones: chordTones, diagramFor: diagramFor, diagramSvg: diagramSvg,
    uniqueChords: uniqueChords, renderDiagrams: renderDiagrams
  };
})();
