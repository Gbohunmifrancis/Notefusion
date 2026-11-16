// carol-tracks.js is the Christmas carol pack's rules: the choir's key, the voices, the tracks and their levels, the
// count-in and length, the file's name, and the bytes (Ogg Opus around the browser's encoder, or WAV).
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
const context = vm.createContext({ window, TextEncoder });
vm.runInContext(readFileSync(new URL("../assets/carol-tracks.js", import.meta.url), "utf8"), context);
const T = window.NfCarolTracks;
const same = (actual, expected) => assert.deepEqual(JSON.parse(JSON.stringify(actual)), JSON.parse(JSON.stringify(expected)));

// Away in a Manger's opening as the pack has it: F major, 3/4, a one-beat pickup on beat 3.
const carol = {
  title: "Away in a Manger", key: "F major", time: "3/4", tempo: 100,
  parts: {
    soprano: [[60, 2, 1], [65, 3, 1], [65, 4, 1]],
    alto: [[57, 2, 1], [60, 3, 1], [60, 4, 1]],
    tenor: [[53, 2, 1], [57, 3, 1], [57, 4, 1]],
    bass: [[41, 2, 1], [41, 3, 1], [41, 4, 2]],
  },
};

test("four voices or three, and a loud track for each with every part even last", () => {
  same(T.voicesOf("satb"), ["soprano", "alto", "tenor", "bass"]);
  same(T.voicesOf("sat"), ["soprano", "alto", "tenor"]);
  same(T.voicesOf("anything"), ["soprano", "alto", "tenor", "bass"]);
  same(T.tracksFor("sat").map((t) => t.label), ["Soprano loud", "Alto loud", "Tenor loud", "All three parts"]);
  same(T.tracksFor("satb").map((t) => t.id), ["soprano", "alto", "tenor", "bass", "all"]);
});

test("a loud track is that part at full and the others soft; the even track has no part over another", () => {
  const [, alto] = T.tracksFor("satb");
  same(T.gainsFor(alto, "satb"), { soprano: 0.3, alto: 1, tenor: 0.3, bass: 0.3 });
  const even = T.tracksFor("sat").at(-1);
  same(T.gainsFor(even, "sat"), { soprano: 0.8, alto: 0.8, tenor: 0.8 });
});

test("the parts move together into the choir's key", () => {
  same(T.notesOf(carol.parts.alto, 2), [
    { pitchMidi: 59, startBeat: 2, durBeats: 1 }, { pitchMidi: 62, startBeat: 3, durBeats: 1 }, { pitchMidi: 62, startBeat: 4, durBeats: 1 },
  ]);
  assert.equal(T.notesOf(carol.parts.alto, 0)[0].pitchMidi, 57);
});

test("keys are named as their signatures name them, and the doh with them", () => {
  assert.equal(T.keyName("F major", 0), "F major");
  assert.equal(T.keyName("F major", 5), "Bb major");
  assert.equal(T.keyName("F major", -5), "C major");
  assert.equal(T.keyName("D major", 1), "Eb major");
  assert.equal(T.keyName("Eb major", -2), "Db major");
  assert.equal(T.keyName("A minor", 1), "Bb minor");
  same(T.keyOptions("G major").map((o) => o.shift), [-5, -4, -3, -2, -1, 0, 1, 2, 3, 4, 5, 6]);
  assert.equal(T.keyOptions("G major").find((o) => o.shift === 0).key, "G major");
  assert.equal(T.dohOf("Bb major"), "Doh is Bb");
  assert.equal(T.dohOf("A minor"), "Doh is C");
});

test("one bar counts in, ending on the beat before the pickup, the bar's first beat accented", () => {
  const t = T.timeline(carol, "satb", 1);
  // A 3/4 bar before beat 2: beats -1, 0, 1, and 0 is the bar's first.
  same(t.clicks, [{ beat: -1, accent: false }, { beat: 0, accent: true }, { beat: 1, accent: false }]);
  assert.equal(t.firstBeat, 2);
  assert.equal(t.endBeat, 6); // the bass holds its last note two beats
  assert.equal(t.secPerBeat, 0.6);
  assert.equal(t.at(-1), 0);
  assert.ok(Math.abs(t.at(2) - 1.8) < 1e-9);
  assert.ok(Math.abs(t.durationSec - (7 * 0.6 + 1.6)) < 1e-9);
});

test("three voices end with the tenor, and slower is longer", () => {
  assert.equal(T.timeline(carol, "sat", 1).endBeat, 5);
  assert.ok(Math.abs(T.timeline(carol, "satb", 0.75).secPerBeat - 0.8) < 1e-9);
  // A 4/4 tune starting on its downbeat counts a whole bar in.
  const four = { ...carol, time: "4/4", parts: { soprano: [[60, 0, 4]], alto: [[57, 0, 4]], tenor: [[53, 0, 4]], bass: [[41, 0, 4]] } };
  same(T.timeline(four, "satb", 1).clicks.map((c) => [c.beat, c.accent]), [[-4, true], [-3, false], [-2, false], [-1, false]]);
});

test("the file says the carol, the track and the doh", () => {
  const [, alto] = T.tracksFor("satb");
  assert.equal(T.fileName("Silent Night", alto, "Bb major"), "silent-night-alto-loud-doh-bb.ogg");
  assert.equal(T.fileName("O Come, All Ye Faithful", T.tracksFor("sat").at(-1), "G major", "wav"), "o-come-all-ye-faithful-all-three-parts-doh-g.wav");
  assert.equal(T.shareText("Silent Night", alto, "Bb major"), "Silent Night · Alto loud · Doh is Bb — rehearsal track from NoteFusion");
});

test("WAV: a RIFF header for 16-bit mono at the rate given, then the samples clipped to ±1", () => {
  const bytes = T.wav(new Float32Array([0, 1, -1, 2]), 22050);
  const v = new DataView(bytes.buffer);
  assert.equal(String.fromCharCode(...bytes.slice(0, 4)), "RIFF");
  assert.equal(String.fromCharCode(...bytes.slice(8, 12)), "WAVE");
  assert.equal(v.getUint32(24, true), 22050);
  assert.equal(v.getUint16(22, true), 1);
  assert.equal(v.getUint32(40, true), 8);
  same([0, 1, 2, 3].map((i) => v.getInt16(44 + i * 2, true)), [0, 32767, -32768, 32767]);
});

test("Ogg's CRC is the standard one (the check value of '123456789' is 0x89A1897F)", () => {
  assert.equal(T.oggCrc(new TextEncoder().encode("123456789")), 0x89a1897f);
});

test("Ogg Opus: head and tags pages, then the frames, the last page marked and trimmed to the audio", () => {
  const packets = Array.from({ length: 60 }, (_, i) => new Uint8Array([i, i, i]));
  const file = T.oggOpus(packets, { frameSamples: 960, preSkip: 312, totalSamples: 960 * 59 + 100, inputRate: 22050 });
  const pages = [];
  for (let at = 0; at < file.length;) {
    const v = new DataView(file.buffer, file.byteOffset + at);
    assert.equal(String.fromCharCode(...file.slice(at, at + 4)), "OggS");
    const segments = file[at + 26];
    const lacing = file.slice(at + 27, at + 27 + segments);
    const body = lacing.reduce((a, b) => a + b, 0);
    const size = 27 + segments + body;
    // Each page's CRC is over the page with its CRC field zeroed.
    const copy = file.slice(at, at + size);
    new DataView(copy.buffer).setUint32(22, 0, true);
    assert.equal(T.oggCrc(copy), v.getUint32(22, true));
    pages.push({ flags: file[at + 5], granule: v.getUint32(6, true), seq: v.getUint32(18, true), body: file.slice(at + 27 + segments, at + size), segments });
    at += size;
  }
  same(pages.map((p) => p.seq), [0, 1, 2, 3]);
  same(pages.map((p) => p.flags), [2, 0, 0, 4]);
  assert.equal(String.fromCharCode(...pages[0].body.slice(0, 8)), "OpusHead");
  const head = new DataView(pages[0].body.buffer, pages[0].body.byteOffset);
  same([pages[0].body[9], head.getUint16(10, true), head.getUint32(12, true)], [1, 312, 22050]);
  assert.equal(String.fromCharCode(...pages[1].body.slice(0, 8)), "OpusTags");
  same([pages[2].segments, pages[2].granule], [50, 50 * 960]);
  // The last page ends at the audio's own length past the pre-skip, not at the padded frame.
  assert.equal(pages[3].granule, 312 + 960 * 59 + 100);
});
