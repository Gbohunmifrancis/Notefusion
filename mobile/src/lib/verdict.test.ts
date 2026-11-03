import { test } from "node:test";
import assert from "node:assert/strict";
import { ANSWERED_KEEP, parseAnswered, rememberAnswered, verdictBody } from "./verdict.ts";

test("spot on goes with no issue or note, as the web sends it", () => {
  assert.deepEqual(verdictBody("j1", 5, "key", "note", "1.2.0"), {
    kind: "transcription", rating: 5, category: undefined, message: undefined, jobId: "j1", client: "app",
    appVersion: "1.2.0", screen: "Result",
  });
});

test("close or off carry the issue and a trimmed note", () => {
  const body = verdictBody("j2", 1, "key", "  the doh was soh  ");
  assert.equal(body.category, "key");
  assert.equal(body.message, "the doh was soh");
  assert.equal(verdictBody("j3", 3, null, "   ").message, undefined);
});

test("answered jobs are remembered once, newest last, and bounded", () => {
  assert.deepEqual(rememberAnswered(["a", "b"], "a"), ["b", "a"]);
  const many = Array.from({ length: ANSWERED_KEEP }, (_, i) => `j${i}`);
  const next = rememberAnswered(many, "new");
  assert.equal(next.length, ANSWERED_KEEP);
  assert.equal(next[next.length - 1], "new");
  assert.deepEqual(parseAnswered("not json"), []);
  assert.deepEqual(parseAnswered('["a",1,"b"]'), ["a", "b"]);
});
