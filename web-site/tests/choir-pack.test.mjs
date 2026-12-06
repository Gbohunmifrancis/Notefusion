import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import vm from "node:vm";

function load() {
  const sandbox = { window: {} };
  vm.createContext(sandbox);
  vm.runInNewContext(readFileSync(new URL("../assets/choir-pack.js", import.meta.url), "utf8"), sandbox);
  return sandbox.window.NfChoirPack;
}

const pack = load();
const track = (name) => ({ name });
const pdf = { name: "amazing-grace-parts.pdf" };

test("the pack is the tracks, then the parts PDF", () => {
  const files = pack.pack([track("soprano.ogg"), track("alto.ogg"), track("tenor.ogg"), track("bass.ogg"), track("all.ogg")], pdf);
  assert.deepEqual(files.map((f) => f.name),
    ["soprano.ogg", "alto.ogg", "tenor.ogg", "bass.ogg", "all.ogg", "amazing-grace-parts.pdf"]);
});

test("without a PDF the tracks still go on their own", () => {
  assert.deepEqual(pack.pack([track("alto.ogg")], null).map((f) => f.name), ["alto.ogg"]);
  assert.deepEqual(pack.pack([], null), []);
});

test("the pack does not move the tracks the caller built", () => {
  const tracks = [track("alto.ogg")];
  pack.pack(tracks, pdf);
  assert.deepEqual(tracks.map((f) => f.name), ["alto.ogg"]);
});

test("the pack's title and text name the song, its key and how many tracks ride along", () => {
  assert.equal(pack.packTitle("Amazing Grace"), "Amazing Grace · choir pack");
  assert.equal(pack.packText("Amazing Grace", "Doh is G", 5),
    "Amazing Grace · Doh is G — choir pack from NoteFusion: 5 rehearsal tracks and the parts PDF");
});
