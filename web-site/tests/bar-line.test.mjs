// Move the bar line (assets/bar-line.js). The same cases as mobile/src/lib/barLine.test.ts; the API's own check is
// tests/NoteFusion.Tests/Library/MoveBarLineTests.cs.
import { test } from "node:test";
import assert from "node:assert/strict";
import { createRequire } from "node:module";

const B = createRequire(import.meta.url)("../assets/bar-line.js");

// d r m | f: a tune that starts on bar 1 in 4/4.
const tune = () => [
  { pitchMidi: 60, startBeat: 0, durBeats: 1, solfa: "d" },
  { pitchMidi: 62, startBeat: 1, durBeats: 1, solfa: "r" },
  { pitchMidi: 64, startBeat: 2, durBeats: 2, solfa: "m" },
  { pitchMidi: 65, startBeat: 4, durBeats: 1, solfa: "f" },
];
const starts = (notes) => notes.map((n) => n.startBeat);

test("beats in a bar are quarter notes", () => {
  assert.equal(B.beatsPerBar("4/4"), 4);
  assert.equal(B.beatsPerBar("3/4"), 3);
  assert.equal(B.beatsPerBar("2/4"), 2);
  assert.equal(B.beatsPerBar("6/8"), 3);
  assert.equal(B.beatsPerBar("12/8"), 6);
  assert.equal(B.beatsPerBar(""), 4);
  assert.deepEqual(B.METERS, ["4/4", "3/4", "2/4", "6/8", "12/8"]);
  assert.deepEqual(B.STEPS, [0.5, 1]);
});

test("the bar line later makes a pickup, earlier takes it away, and the first note stays in the first bar", () => {
  assert.equal(B.moveFor(tune(), "4/4", 0.5), 3.5); // half a beat later: the tune starts half a beat before bar 1
  assert.equal(B.moveFor(tune(), "4/4", 1), 3);
  assert.equal(B.moveFor(tune(), "4/4", -0.5), 0.5); // earlier: the first bar starts with half a beat of rest
  assert.equal(B.moveFor(tune(), "4/4", 0), 0);
  assert.equal(B.moveFor(tune(), "4/4", 4), 0); // a whole bar is no move at all
  assert.equal(B.moveFor(B.shiftNotes(tune(), 3.5), "4/4", -0.5), -3.5); // earlier again: the pickup goes
  assert.equal(B.moveFor(B.shiftNotes(tune(), 3.5), "4/4", 0.5), -0.5);
  assert.equal(B.moveFor(B.shiftNotes(tune(), 3.5), "3/4", 0), -3); // into 3/4: the empty bar before the tune goes
  assert.equal(B.moveFor([], "4/4", 1), 0);
});

test("the pickup in words", () => {
  assert.equal(B.pickupBeats(tune(), "4/4"), 0);
  assert.equal(B.pickupBeats(B.shiftNotes(tune(), 3.5), "4/4"), 0.5);
  assert.equal(B.pickupBeats(B.shiftNotes(tune(), 3), "4/4"), 1);
  assert.equal(B.pickupBeats(B.shiftNotes(tune(), 1.5), "3/4"), 1.5);
  assert.equal(B.describe(tune(), "4/4"), "Bar 1 starts on the first note.");
  assert.equal(B.describe(B.shiftNotes(tune(), 3.5), "4/4"), "The tune starts ½ beat before bar 1.");
  assert.equal(B.describe(B.shiftNotes(tune(), 3), "4/4"), "The tune starts 1 beat before bar 1.");
  assert.equal(B.describe(B.shiftNotes(tune(), 1.5), "3/4"), "The tune starts 1½ beats before bar 1.");
  assert.equal(B.beats(0.25), "¼ beat");
  assert.equal(B.beats(2), "2 beats");
});

test("every note, part and chord moves by the same beats and nothing else changes", () => {
  const sheet = {
    notes: tune(), timeSignature: "4/4", tempo: 120,
    parts: { soprano: { notes: [{ pitchMidi: 72, startBeat: 0, durBeats: 4 }], solfaLines: ["d'"] }, bass: null },
    chords: [{ startBeat: 0, durBeats: 4, root: 0, quality: "maj" }],
    beatOriginSec: 1, beatTimesSec: null,
  };
  const out = B.apply(sheet, 0.5);
  assert.equal(out.move, 3.5);
  assert.equal(out.changed, true);
  assert.equal(out.timeSignature, "4/4");
  assert.deepEqual(starts(out.notes), [3.5, 4.5, 5.5, 7.5]);
  assert.deepEqual(out.notes.map((n) => [n.pitchMidi, n.durBeats, n.solfa]), [[60, 1, "d"], [62, 1, "r"], [64, 2, "m"], [65, 1, "f"]]);
  assert.equal(out.parts.soprano.notes[0].startBeat, 3.5);
  assert.deepEqual(out.parts.soprano.solfaLines, []); // barred afresh
  assert.equal(out.parts.bass, null);
  assert.equal(out.chords[0].startBeat, 3.5);
  assert.equal(out.beatOriginSec, -0.75); // 3.5 beats at 120 BPM earlier
  assert.deepEqual(starts(sheet.notes), [0, 1, 2, 4]); // the sheet given is not touched
});

test("a meter switch bars the same notes again and keeps the pickup as long as it was", () => {
  const out = B.apply({ notes: B.shiftNotes(tune(), 3.5), timeSignature: "4/4", tempo: 120 }, 0, "3/4");
  assert.equal(out.timeSignature, "3/4");
  assert.equal(out.move, -1); // the half-beat upbeat stays half a beat
  assert.deepEqual(starts(out.notes), [2.5, 3.5, 4.5, 6.5]);
  assert.equal(B.describe(out.notes, "3/4"), "The tune starts ½ beat before bar 1.");
  const plain = B.apply({ notes: tune(), timeSignature: "4/4", tempo: 120 }, 0, "3/4");
  assert.equal(plain.move, 0); // no pickup: bar 1 still starts on the first note
  assert.equal(plain.changed, true);
  const long = B.apply({ notes: B.shiftNotes(tune(), 0.5), timeSignature: "4/4", tempo: 120 }, 0, "3/4");
  assert.equal(long.move, 2); // a 3½-beat pickup is longer than a bar of 3/4: what is over a bar stays
  assert.equal(B.pickupBeats(long.notes, "3/4"), 0.5);
  const same = B.apply({ notes: tune(), timeSignature: "4/4", tempo: 120, parts: null }, 0, "4/4");
  assert.equal(same.changed, false);
  assert.equal(same.move, 0);
});

test("the beat clock moves with the notes", () => {
  assert.deepEqual(B.moveClock({ tempo: 120, beatOriginSec: 1, beatTimesSec: null }, 1.5), { beatOriginSec: 0.25, beatTimesSec: null });
  assert.deepEqual(B.moveClock({ tempo: 120, beatOriginSec: 2, beatTimesSec: [2, 2.5, 3, 3.6] }, 1),
    { beatOriginSec: 1.5, beatTimesSec: [1.5, 2, 2.5, 3, 3.6] });
  assert.deepEqual(B.moveClock({ tempo: 120, beatOriginSec: 2, beatTimesSec: [2, 2.5, 3, 3.6] }, -0.5),
    { beatOriginSec: 2.25, beatTimesSec: [2.25, 2.75, 3.3, 3.9] });
  assert.deepEqual(B.moveClock({ tempo: 120, beatOriginSec: 2, beatTimesSec: [2, 2.5] }, 0), { beatOriginSec: 2, beatTimesSec: [2, 2.5] });
  assert.deepEqual(B.moveClock({ tempo: 120, beatOriginSec: null, beatTimesSec: null }, 2), { beatOriginSec: null, beatTimesSec: null });
});
