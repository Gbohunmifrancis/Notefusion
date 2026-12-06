// node --test web-site/tests/*.test.mjs
// tabs.js is a plain browser script that sets window.NfTabs; it is run here in a bare
// context with only `window` defined, after choir.js, which is all either top level touches.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/choir.js", import.meta.url), "utf8"), { window });
vm.runInNewContext(readFileSync(new URL("../assets/tabs.js", import.meta.url), "utf8"), { window });
const T = window.NfTabs;

// Values made inside the vm carry that realm's prototypes, so deepEqual sees them as
// different: compare a plain JSON copy instead.
const plain = (v) => JSON.parse(JSON.stringify(v));

test("a note sits on the lowest sensible fret, open strings first", () => {
  assert.deepEqual(plain(T.noteToTab(40, T.GUITAR_TUNING)), { string: 0, fret: 0 }); // low E open
  assert.deepEqual(plain(T.noteToTab(45, T.GUITAR_TUNING)), { string: 1, fret: 0 }); // A open
  assert.deepEqual(plain(T.noteToTab(55, T.GUITAR_TUNING)), { string: 3, fret: 0 }); // G open
  assert.deepEqual(plain(T.noteToTab(64, T.GUITAR_TUNING)), { string: 5, fret: 0 }); // high E open
  assert.deepEqual(plain(T.noteToTab(60, T.GUITAR_TUNING)), { string: 4, fret: 1 }); // C4: B string, not G string fret 5
  assert.deepEqual(plain(T.noteToTab(62, T.GUITAR_TUNING)), { string: 4, fret: 3 }); // D4: B string fret 3
  assert.deepEqual(plain(T.noteToTab(47, T.GUITAR_TUNING)), { string: 1, fret: 2 }); // B2: A string fret 2
  assert.deepEqual(plain(T.noteToTab(86, T.GUITAR_TUNING)), { string: 5, fret: 22 }); // the last fret
  assert.equal(T.noteToTab(35, T.GUITAR_TUNING), null); // below the low E string
  assert.equal(T.noteToTab(88, T.GUITAR_TUNING), null); // past the last fret
  assert.equal(T.noteToTab(0, T.GUITAR_TUNING), null); // a rest is not a note
});

test("the bass tab uses the bass strings", () => {
  assert.deepEqual(plain(T.noteToTab(28, T.BASS_TUNING)), { string: 0, fret: 0 });
  assert.deepEqual(plain(T.noteToTab(43, T.BASS_TUNING)), { string: 3, fret: 0 });
  assert.deepEqual(plain(T.noteToTab(60, T.BASS_TUNING)), { string: 3, fret: 17 }); // C4: G string, not E string fret 32
  assert.equal(T.noteToTab(27, T.BASS_TUNING), null);
});

const notesOf = (pitches, durBeats = 1) => pitches.map((pitchMidi, i) => ({ pitchMidi, startBeat: i, durBeats }));

test("the tab grid lines its bars up with the solfa grid's bars", () => {
  const grid = T.tabGrid(notesOf([62, 62, 66, 66, 69, 69, 71, 71, 71]), "4/4");
  assert.equal(grid.bars.length, 3); // nine crotchets span three bars
  assert.equal(grid.cellsPerBar, 8);
  assert.equal(grid.bars[0][0].notes[0].pitchMidi, 62);
  assert.equal(grid.bars[1][0].notes[0].pitchMidi, 69); // the note on beat 4 opens bar 2
  assert.equal(grid.bars[0][2].notes[0].pitchMidi, 62); // the note on beat 1 sits in cell 2
  assert.equal(grid.bars[0][1].notes.length, 0); // beat 0.5: nothing starts here
});

test("a note held over cells marks them held, and sixteenths get a cell each", () => {
  const grid = T.tabGrid([{ pitchMidi: 62, startBeat: 0, durBeats: 2 }, { pitchMidi: 66, startBeat: 2, durBeats: 1 }], "4/4");
  assert.equal(grid.bars[0][0].notes.length, 1);
  assert.equal(grid.bars[0][1].held, true);
  assert.equal(grid.bars[0][3].held, true);
  assert.equal(grid.bars[0][4].held, false); // the next note starts here
  assert.equal(grid.bars[0][4].notes[0].pitchMidi, 66);
  const fine = T.tabGrid([{ pitchMidi: 62, startBeat: 0, durBeats: 0.25 }, { pitchMidi: 64, startBeat: 0.25, durBeats: 0.25 }], "4/4");
  assert.equal(fine.cellsPerBar, 16);
  assert.equal(fine.bars[0][1].notes[0].pitchMidi, 64);
});

test("two notes at once share a cell, on their own strings", () => {
  const grid = T.tabGrid([
    { pitchMidi: 64, startBeat: 0, durBeats: 1 },
    { pitchMidi: 59, startBeat: 0, durBeats: 1 },
  ], "4/4");
  assert.equal(grid.bars[0][0].notes.length, 2);
  const svg = T.tabSvg(T.tabRows(grid)[0], T.GUITAR_TUNING, 0);
  assert.match(svg, />0<\/text>/); // both notes are open strings
});

test("the tab drawing has one line per four bars, with bar lines and numbers", () => {
  const grid = T.tabGrid(notesOf([62, 66, 69, 71, 74, 74, 71, 69, 66, 64, 62, 60, 59, 57, 55, 52, 50, 48]), "4/4");
  assert.equal(grid.bars.length, 5);
  const rows = T.tabRows(grid);
  assert.equal(rows.length, 2); // four bars, then one
  assert.equal(rows[0].length, 4);
  assert.equal(rows[1].length, 1);
  const svg = T.tabSvg(rows[0], T.GUITAR_TUNING, 0);
  assert.equal((svg.match(/<line class="tab-bar/g) || []).length, 5); // a line at each bar, plus the last
  assert.match(svg, />1<\/text>/);
  assert.match(svg, />4<\/text>/);
  assert.match(svg, />3<\/text>/); // D4 on the B string, fret 3
  const bassSvg = T.tabSvg(rows[0], T.BASS_TUNING, 0);
  assert.equal((bassSvg.match(/class="tab-line"/g) || []).length, 4); // four bass strings, not six
});

// The chord symbols the worker spells, as ChordSpeller.cs spells them.
test("a chord symbol parses to its root, quality and bass", () => {
  assert.deepEqual(plain(T.parseChord("C")), { symbol: "C", root: 0, quality: "maj", bass: null });
  assert.deepEqual(plain(T.parseChord("Dm")), { symbol: "Dm", root: 2, quality: "min", bass: null });
  assert.deepEqual(plain(T.parseChord("G7")), { symbol: "G7", root: 7, quality: "7", bass: null });
  assert.deepEqual(plain(T.parseChord("Bbmaj7")), { symbol: "Bbmaj7", root: 10, quality: "maj7", bass: null });
  assert.deepEqual(plain(T.parseChord("F#m7")), { symbol: "F#m7", root: 6, quality: "min7", bass: null });
  assert.deepEqual(plain(T.parseChord("Bdim")), { symbol: "Bdim", root: 11, quality: "dim", bass: null });
  assert.deepEqual(plain(T.parseChord("Dsus4")), { symbol: "Dsus4", root: 2, quality: "sus4", bass: null });
  assert.deepEqual(plain(T.parseChord("G/B")), { symbol: "G/B", root: 7, quality: "maj", bass: 11 });
  assert.deepEqual(plain(T.parseChord("Cmaj")), { symbol: "Cmaj", root: 0, quality: "maj", bass: null });
  assert.deepEqual(plain(T.parseChord("Cmin")), { symbol: "Cmin", root: 0, quality: "min", bass: null });
});

test("an unknown symbol parses to nothing, never to a near neighbour", () => {
  assert.equal(T.parseChord("Cadd9"), null);
  assert.equal(T.parseChord("H"), null);
  assert.equal(T.parseChord(""), null);
  assert.equal(T.parseChord("C9"), null);
  assert.equal(T.parseChord("G/"), null);
  assert.equal(T.parseChord("G/H"), null);
  assert.equal(T.parseChord(null), null);
});

test("the chord tones are the root's own, with the slash bass added", () => {
  assert.deepEqual(plain(T.chordTones(T.parseChord("Dm"))), [2, 5, 9]);
  assert.deepEqual(plain(T.chordTones(T.parseChord("G7"))), [7, 11, 2, 5]);
  assert.deepEqual(plain(T.chordTones(T.parseChord("Bdim"))), [11, 2, 5]);
  assert.deepEqual(plain(T.chordTones(T.parseChord("G/B"))), [7, 11, 2]); // B is already the third
  assert.deepEqual(plain(T.chordTones(T.parseChord("C/G"))), [0, 4, 7]); // G is already the fifth
});

test("the common guitar chords are the open shapes a beginner learns", () => {
  assert.deepEqual(plain(T.diagramFor("C", "guitar").frets), [-1, 3, 2, 0, 1, 0]);
  assert.deepEqual(plain(T.diagramFor("G", "guitar").frets), [3, 2, 0, 0, 0, 3]);
  assert.deepEqual(plain(T.diagramFor("Dm", "guitar").frets), [-1, -1, 0, 2, 3, 1]);
  assert.deepEqual(plain(T.diagramFor("Em", "guitar").frets), [0, 2, 2, 0, 0, 0]);
  assert.deepEqual(plain(T.diagramFor("G7", "guitar").frets), [3, 2, 0, 0, 0, 1]);
});

test("every other guitar chord gets a movable barre in four frets", () => {
  const eb = T.diagramFor("Eb", "guitar");
  assert.deepEqual(plain(eb.frets), [-1, 6, 8, 8, 8, 6]); // the A shape at fret 6, not the E shape at 11
  assert.equal(eb.rootFret, 6);
  assert.equal(eb.barre, true);
  assert.deepEqual(plain(T.diagramFor("F#m", "guitar").frets), [2, 4, 4, 2, 2, 2]);
  assert.deepEqual(plain(T.diagramFor("Bdim", "guitar").frets), [-1, 2, 3, 4, 3, -1]); // A shape only
  assert.deepEqual(plain(T.diagramFor("Abm", "guitar").frets), [4, 6, 6, 4, 4, 4]);
  // Each shape sounds its chord: every fretted string is a chord tone.
  for (const sym of ["Eb", "F#m", "Bdim", "Abm", "Db", "Bbmaj7", "Gsus4", "Am7"]) {
    const d = T.diagramFor(sym, "guitar");
    const tones = plain(T.chordTones(T.parseChord(sym)));
    d.frets.forEach((f, s) => {
      if (f < 0) return;
      assert.ok(tones.includes((T.GUITAR_TUNING[s] + f) % 12), `${sym} string ${s} fret ${f} is not a chord tone`);
    });
    const fretted = plain(d.frets).filter((f) => f > 0);
    assert.ok(Math.max(...fretted) - Math.min(...fretted) <= 3, `${sym} spans more than four frets`);
  }
});

test("an unknown chord gets no guitar diagram, and a slash chord gets none either", () => {
  assert.equal(T.diagramFor("Cadd9", "guitar"), null);
  assert.equal(T.diagramFor("H", "guitar"), null);
  assert.equal(T.diagramFor("G/B", "guitar"), null);
  // The piano can still show it: the bass note is one of the keys.
  assert.deepEqual(plain(T.diagramFor("G/B", "piano").tones), [7, 11, 2]);
});

test("the common ukulele chords are the open shapes, the rest movable", () => {
  assert.deepEqual(plain(T.diagramFor("C", "ukulele").frets), [0, 0, 0, 3]);
  assert.deepEqual(plain(T.diagramFor("G", "ukulele").frets), [0, 2, 3, 2]);
  assert.deepEqual(plain(T.diagramFor("Am", "ukulele").frets), [2, 0, 0, 0]);
  assert.deepEqual(plain(T.diagramFor("Eb", "ukulele").frets), [3, 3, 3, 6]); // the C shape at fret 3
  assert.equal(T.diagramFor("Cadd9", "ukulele"), null);
  assert.equal(T.diagramFor("G/B", "ukulele"), null);
  for (const sym of ["Eb", "F#m", "Bdim", "Abm", "Db", "G7", "Em7"]) {
    const d = T.diagramFor(sym, "ukulele");
    const tones = plain(T.chordTones(T.parseChord(sym)));
    d.frets.forEach((f, s) => {
      if (f < 0) return;
      assert.ok(tones.includes((T.UKE_TUNING[s] + f) % 12), `${sym} string ${s} fret ${f} is not a chord tone`);
    });
    const fretted = plain(d.frets).filter((f) => f > 0);
    assert.ok(Math.max(...fretted) - Math.min(...fretted) <= 3, `${sym} spans more than four frets`);
  }
});

test("a piano diagram lights the chord tones in one octave", () => {
  const d = T.diagramFor("Dm", "piano");
  assert.deepEqual(plain(d.tones), [2, 5, 9]);
  const svg = T.diagramSvg(d);
  assert.equal((svg.match(/class="dg-white on"/g) || []).length, 3); // D F A
  assert.equal((svg.match(/class="dg-black on"/g) || []).length, 0);
  const c = T.diagramSvg(T.diagramFor("C", "piano"));
  assert.equal((c.match(/class="dg-white on"/g) || []).length, 4); // C E G, and the C above
  assert.equal((c.match(/class="dg-black on"/g) || []).length, 0);
  const eb = T.diagramSvg(T.diagramFor("Eb", "piano"));
  assert.equal((eb.match(/class="dg-black on"/g) || []).length, 2); // Eb and Bb
});

test("a fretted diagram shows its window: open marks, mutes, barres and fret numbers", () => {
  const c = T.diagramSvg(T.diagramFor("C", "guitar"));
  assert.match(c, /dg-mark/); // the muted low E and the open strings
  assert.match(c, /dg-dot/);
  assert.doesNotMatch(c, /dg-fret-no/); // the window starts at the nut
  assert.doesNotMatch(c, /dg-barre/); // an open shape is fingered one finger per string
  const eb = T.diagramSvg(T.diagramFor("Eb", "guitar"));
  assert.match(eb, /dg-barre/);
  assert.match(eb, />6<\/text>/); // the window starts at fret 6
  const bm = T.diagramSvg(T.diagramFor("Bm", "guitar"));
  assert.match(bm, />2<\/text>/);
  const em = T.diagramSvg(T.diagramFor("Em", "guitar"));
  assert.doesNotMatch(em, /dg-barre/); // open shape, even with two strings on fret 2
});

test("the open F and Bm are drawn with their barre, not a dot a string", () => {
  const f = T.diagramFor("F", "guitar");
  assert.equal(f.barre, true);
  const fSvg = T.diagramSvg(f);
  assert.equal((fSvg.match(/dg-barre/g) || []).length, 1);
  assert.equal((fSvg.match(/dg-dot/g) || []).length, 3); // the 3, 3 and 2 over the barre at fret 1
  assert.doesNotMatch(fSvg, /dg-fret-no/); // at the nut
  const bm = T.diagramFor("Bm", "guitar");
  assert.equal(bm.barre, true);
  const bmSvg = T.diagramSvg(bm);
  assert.equal((bmSvg.match(/dg-barre/g) || []).length, 1); // fret 2, A string to high E
  assert.equal((bmSvg.match(/dg-dot/g) || []).length, 3); // the 4, 4 and 3
  assert.equal(T.diagramFor("C", "guitar").barre, false);
  assert.equal(T.diagramFor("Em", "guitar").barre, false);
  assert.match(T.diagramSvg(T.diagramFor("Bm", "ukulele")), /dg-barre/);
  assert.doesNotMatch(T.diagramSvg(T.diagramFor("Am", "ukulele")), /dg-barre/);
});

test("the diagram strip takes each chord once, in the order it first sounds", () => {
  const chords = [
    { symbol: "G", startBeat: 4, durBeats: 4 },
    { symbol: "C", startBeat: 0, durBeats: 4 },
    { symbol: "G", startBeat: 8, durBeats: 4 },
    { symbol: "D", startBeat: 12, durBeats: 4 },
  ];
  assert.deepEqual(plain(T.uniqueChords(chords).map((c) => c.symbol)), ["C", "G", "D"]);
});

// The width a 360 px phone gives the tab: the screen less main's 14 px and the card's 16 px a side.
const PHONE_BOX = 300;
const DESKTOP_BOX = 880; // main is 1000 px wide at most, less its padding and the card's
const fretPx = (svg, boxPx) => (11 * boxPx) / Number(/viewBox="0 0 (\d+(?:\.\d+)?) /.exec(svg)[1]);

test("on a phone a tab line holds as many bars as keep the fret numbers readable", () => {
  const cases = [
    ["4/4", notesOf([62, 64, 66, 67, 69, 71, 72, 74, 76, 74, 72, 71, 69, 67, 66, 64, 62])],
    ["3/4", notesOf([62, 64, 66, 67, 69, 71, 72, 74, 76, 74, 72, 71])],
    ["2/4", notesOf([62, 64, 66, 67, 69, 71, 72, 74])],
    ["4/4", Array.from({ length: 64 }, (_, i) => ({ pitchMidi: 60 + (i % 12), startBeat: i / 4, durBeats: 0.25 }))], // sixteenths
  ];
  for (const [meter, notes] of cases) {
    const grid = T.tabGrid(notes, meter);
    const phone = T.barsPerLine(grid.cellsPerBar, PHONE_BOX);
    assert.ok(phone >= 1 && phone < 4, `${meter} at ${grid.cellsPerBar} cells a bar: ${phone} bars on a phone`);
    const svg = T.tabSvg(T.tabRows(grid, phone)[0], T.GUITAR_TUNING, 0);
    assert.ok(fretPx(svg, PHONE_BOX) >= 10, `${meter}: fret numbers ${fretPx(svg, PHONE_BOX).toFixed(1)} px on a phone`);
    // One bar more would print them under 10 px: the most that fit, not just one.
    const wider = T.tabSvg(T.tabRows(grid, phone + 1)[0], T.GUITAR_TUNING, 0);
    assert.ok(fretPx(wider, PHONE_BOX) < 10, `${meter}: ${phone + 1} bars would still fit`);
    // The old drawing, four bars at the phone's width, printed them under 10 px (4/4: about 4 px).
    const four = T.tabSvg(T.tabRows(grid, 4)[0], T.GUITAR_TUNING, 0);
    assert.ok(fretPx(four, PHONE_BOX) < 10);
    assert.equal(T.barsPerLine(grid.cellsPerBar, DESKTOP_BOX), 4, `${meter}: four bars on a wide screen, as before`);
  }
  assert.equal(T.barsPerLine(8, 0), 4); // an unmeasured box keeps the old four
  assert.equal(T.barsPerLine(24, PHONE_BOX), 1); // never fewer than one
  assert.equal(T.barsPerLine(6, 400), 2); // a larger phone gets more
});

test("the lines are cut at the bars per line, numbered on from the line before", () => {
  const grid = T.tabGrid(notesOf([62, 66, 69, 71, 74, 74, 71, 69, 66, 64, 62, 60, 59, 57, 55, 52, 50, 48]), "4/4");
  const rows = T.tabRows(grid, 2);
  assert.deepEqual(plain(rows.map((r) => r.length)), [2, 2, 1]);
  assert.deepEqual(plain(T.tabRows(grid).map((r) => r.length)), [4, 1]); // four by default, as before
  assert.match(T.tabSvg(rows[1], T.GUITAR_TUNING, 2), />3<\/text>/); // the second line starts at bar 3
});
