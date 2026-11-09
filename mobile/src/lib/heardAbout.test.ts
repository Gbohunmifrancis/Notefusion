import { test } from "node:test";
import assert from "node:assert/strict";
import { HEARD_ASK_DELAY_MS, mayAskHeardAbout, resultClosed } from "./heardAbout.ts";

const tabs = { name: "Tabs" };
const result = { name: "Result", params: { sourceJobId: "j1" } };

test("a result is closed when it leaves the stack, not when another screen covers it", () => {
  assert.equal(resultClosed([tabs, result], [tabs]), true);
  // Upgrade opened over the result: still there.
  assert.equal(resultClosed([tabs, result], [tabs, result, { name: "Upgrade" }]), false);
  assert.equal(resultClosed([tabs, result, { name: "Upgrade" }], [tabs]), true);
  // Nothing was open, or one has just opened.
  assert.equal(resultClosed([tabs], [tabs]), false);
  assert.equal(resultClosed([tabs], [tabs, result]), false);
  // One result replaced by another (a push tapped while a sheet is open) is not a close.
  assert.equal(resultClosed([tabs, result], [tabs, { name: "Result", params: { sourceJobId: "j2" } }]), false);
});

test("the bundled example is not a result", () => {
  const example = { name: "Result", params: { example: true } };
  assert.equal(resultClosed([tabs, example], [tabs]), false);
});

test("asked once, only when due, never over another sheet, and never after a Skip", () => {
  const clear = { asked: false, skipped: false, due: true, sheetShowing: false };
  assert.equal(mayAskHeardAbout(clear), true);
  assert.equal(mayAskHeardAbout({ ...clear, sheetShowing: true }), false);
  assert.equal(mayAskHeardAbout({ ...clear, skipped: true }), false);
  assert.equal(mayAskHeardAbout({ ...clear, asked: true }), false);
  assert.equal(mayAskHeardAbout({ ...clear, due: false }), false);
  assert.ok(HEARD_ASK_DELAY_MS >= 300);
});
