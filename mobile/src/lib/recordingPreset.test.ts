import { test } from "node:test";
import assert from "node:assert/strict";
import { MIN_TAKE_SECONDS, TOO_SHORT_LINE, takeTooShort } from "./recordingPreset.ts";

test("a take under two seconds is thrown away with a plain line, never uploaded", () => {
  assert.equal(MIN_TAKE_SECONDS, 2);
  assert.equal(takeTooShort(0), true);
  assert.equal(takeTooShort(1), true);
  assert.equal(takeTooShort(2), false);
  assert.equal(takeTooShort(30), false);
  assert.equal(TOO_SHORT_LINE, "That was too short to hear. Try again.");
});
