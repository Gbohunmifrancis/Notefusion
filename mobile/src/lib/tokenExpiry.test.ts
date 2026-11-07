import { test } from "node:test";
import assert from "node:assert/strict";

import { secondsLeft } from "./tokenExpiry.ts";

const jwt = (claims: object) =>
  `eyJhbGciOiJIUzI1NiJ9.${btoa(JSON.stringify(claims)).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "")}.sig`;

test("reads the seconds left from a token's exp", () => {
  const now = Date.UTC(2026, 10, 7, 9, 0, 0);
  assert.equal(secondsLeft(jwt({ sub: "a", exp: now / 1000 + 600 }), now), 600);
  assert.equal(secondsLeft(jwt({ exp: now / 1000 - 30 }), now), -30);
});

test("a token it cannot read says nothing", () => {
  const now = Date.now();
  assert.equal(secondsLeft(null, now), null);
  assert.equal(secondsLeft("not-a-jwt", now), null);
  assert.equal(secondsLeft("a.%%%.c", now), null);
  assert.equal(secondsLeft(jwt({ sub: "no exp" }), now), null);
});
