// node --test web-site/tests/*.test.mjs
// instruments.js decides which instrument sounds each part, and which of them are Pro's.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync, existsSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/instruments.js", import.meta.url), "utf8"), { window });
const I = window.NfInstruments;
const same = (actual, expected) => assert.deepEqual(JSON.parse(JSON.stringify(actual)), JSON.parse(JSON.stringify(expected)));
const ALL_PIANO = { soprano: "piano", alto: "piano", tenor: "piano", bass: "piano" };

test("nothing stored, or nonsense stored, is the piano on every part", () => {
  same(I.read(null), ALL_PIANO);
  same(I.read("violin"), ALL_PIANO);
  same(I.read({ soprano: "kazoo", alto: 3 }), ALL_PIANO);
  same(I.read({ soprano: "violin" }), { soprano: "violin", alto: "piano", tenor: "piano", bass: "piano" });
});

test("the piano is everyone's; every other instrument is Pro's", () => {
  assert.equal(I.isLocked("piano", false), false);
  for (const inst of I.INSTRUMENTS.filter((x) => x.id !== "piano")) {
    assert.equal(I.isLocked(inst.id, false), true, inst.id);
    assert.equal(I.isLocked(inst.id, true), false, inst.id);
  }
});

test("a member hears the choice; anyone else hears the piano in place of a Pro instrument, the choice kept", () => {
  const orchestra = I.applyPreset(null, "orchestra");
  same(I.effective(orchestra, true), { soprano: "violin", alto: "trumpet", tenor: "sax", bass: "cello" });
  same(I.effective(orchestra, false), ALL_PIANO);
  same(orchestra, { soprano: "violin", alto: "trumpet", tenor: "sax", bass: "cello" });
});

test("a preset sets every part; changing one part makes it custom", () => {
  const strings = I.applyPreset(ALL_PIANO, "strings");
  assert.equal(I.presetOf(strings), "strings");
  const mixed = I.setPart(strings, "bass", "piano");
  assert.equal(I.presetOf(mixed), null);
  assert.equal(I.setPart(strings, "bass", "kazoo").bass, "cello");
  same(I.applyPreset(strings, "nope"), strings);
  assert.equal(I.presetOf(ALL_PIANO), "piano");
});

test("a tune alone matches a preset on its soprano only", () => {
  const violinTune = I.setPart(ALL_PIANO, "soprano", "violin");
  assert.equal(I.presetOf(violinTune, ["soprano"]), "orchestra");
  assert.equal(I.presetOf(violinTune), null);
});

test("only the piano preset is free", () => {
  assert.equal(I.presetIsPro("piano"), false);
  for (const p of I.PRESETS.filter((x) => x.id !== "piano")) assert.equal(I.presetIsPro(p.id), true, p.id);
  assert.equal(I.usesPro(ALL_PIANO), false);
  assert.equal(I.usesPro(I.setPart(ALL_PIANO, "alto", "guitar")), true);
});

test("every instrument but the piano has its samples, licence and tuning on the site", () => {
  const base = new URL("../assets/instruments/", import.meta.url);
  assert.ok(existsSync(new URL("LICENSE.txt", base)));
  for (const inst of I.INSTRUMENTS.filter((x) => x.id !== "piano")) {
    const meta = JSON.parse(readFileSync(new URL(`${inst.id}/tuning.json`, base), "utf8"));
    const names = Object.keys(meta.centsSharp);
    assert.equal(names.length, 17, inst.id);
    for (const n of names) assert.ok(existsSync(new URL(`${inst.id}/${n}.mp3`, base)), `${inst.id}/${n}`);
    if (meta.loop) for (const n of names) assert.ok(meta.loop[n][1] > meta.loop[n][0] + 0.5, `${inst.id} ${n} loop`);
  }
  for (const p of I.PRESETS) for (const v of I.VOICES) assert.ok(I.find(p.parts[v]), `${p.id} ${v}`);
});
