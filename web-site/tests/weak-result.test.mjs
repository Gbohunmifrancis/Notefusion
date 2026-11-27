// node --test web-site/tests/*.test.mjs
// weak-result.js is a plain browser script that sets window.NfWeakResult; mobile/src/lib/weakResult.test.ts runs the
// same cases, so the two copies choose and word alike.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
for (const f of ["confidence.js", "weak-result.js"]) {
  vm.runInNewContext(readFileSync(new URL("../assets/" + f, import.meta.url), "utf8"), { window });
}
const { card, cause } = window.NfWeakResult;

test("a clear sheet, or one that says nothing of how sure it is, gets no card", () => {
  assert.equal(card({ confidence: 0.75, input: "mic" }), null);
  assert.equal(card({ confidence: 0.92, input: "mic" }), null);
  assert.equal(card({ confidence: undefined, input: "mic" }), null);
  assert.equal(card({ confidence: NaN }), null);
  assert.equal(card(null), null);
});

test("under the clear line a card names the cause for what was sent", () => {
  assert.equal(card({ confidence: 0.74, input: "mic" }).cause, "mic");
  assert.equal(cause({ input: "upload" }), "upload");
  assert.equal(cause({ input: "upload", separated: true }), "song");
  assert.equal(cause({ input: "link" }), "link");
  assert.equal(cause({ linked: true }), "link");
  assert.equal(cause({ linked: true, preview: true }), "preview");
  assert.equal(cause({ input: "upload", separated: true, instruments: true }), "instruments");
  assert.equal(cause({ input: "mic", mode: "choir" }), "choir");
  assert.equal(cause({ input: "upload", mode: "chords" }), "chords");
  assert.equal(cause({ input: "page", mode: "melody" }), "page");
  assert.equal(cause({}), "recording");
});

test("the cause is the recording's, said plainly, never the app's failing or a number", () => {
  for (const key of ["mic", "upload", "song", "link", "instruments", "choir", "chords", "page", "recording"]) {
    const input = key === "page" ? "page" : key === "link" ? "link" : key === "mic" ? "mic" : key === "recording" ? null : "upload";
    const c = card({ confidence: 0.3, input, mode: key === "choir" ? "choir" : key === "chords" ? "chords" : "melody",
      separated: key === "song" || key === "instruments", instruments: key === "instruments" });
    assert.equal(c.cause, key);
    const words = [c.title, c.why, c.offer, ...c.tips].join(" ");
    assert.doesNotMatch(words, /fail|error|sorry|bug|\d/i);
    assert.match(c.why, /^How well a sheet comes out depends on/);
    assert.equal(c.tips.length, 3);
  }
});

test("a free account is offered Pro to fix the notes and trim the recording", () => {
  const c = card({ confidence: 0.4, input: "mic", pro: false });
  assert.equal(c.title, "Your recording made this one hard to hear");
  assert.equal(c.offer, "Fix every wrong note and trim the recording to the clean part with Pro.");
  assert.equal(c.proButton, "Fix it with Pro");
  assert.equal(c.fixButton, null);
  assert.equal(c.tipsButton, "Tips for a cleaner recording");
  assert.equal(c.trim, true);
});

test("a member hears the same cause and is pointed at Fix a note and Trim, with no upsell", () => {
  const free = card({ confidence: 0.4, input: "upload", separated: true });
  const pro = card({ confidence: 0.4, input: "upload", separated: true, pro: true });
  assert.equal(pro.title, free.title);
  assert.equal(pro.why, free.why);
  assert.equal(pro.proButton, null);
  assert.equal(pro.fixButton, "Fix a note");
  assert.doesNotMatch(pro.offer, /Pro/);
  assert.match(pro.offer, /trim the recording/);
});

test("a photo or PDF has no recording to trim, and its tips are for the photo", () => {
  const free = card({ confidence: 0.7, input: "page" });
  assert.equal(free.title, "Your photo made this page hard to read");
  assert.equal(free.offer, "Fix every wrong note with Pro.");
  assert.equal(free.trim, false);
  assert.equal(free.tipsButton, "Tips for a clearer photo");
  assert.equal(card({ confidence: 0.7, input: "page", pro: true }).offer, "Correct any note that came out wrong with Fix a note.");
});

test("the words for a song from a link", () => {
  const c = card({ confidence: 0.5, linked: true });
  assert.equal(c.title, "The song you linked was hard to hear");
  assert.equal(c.why, "How well a sheet comes out depends on the audio the link plays. A live video, a remix, a crowd or a band louder than the singer all blur the tune.");
  assert.equal(c.tips[0], "Link the official studio version, not a live video, cover or remix.");
});

test("the lock a free account sees on a note-fixing tool", () => {
  assert.equal(window.NfWeakResult.FIX_LOCK.title, "Fixing notes is Pro");
});
