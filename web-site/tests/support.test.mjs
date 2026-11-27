// The support chat (assets/support.js, Intercom's Messenger): who the Messenger is told a person is.
import test from "node:test";
import assert from "node:assert/strict";
import { createRequire } from "node:module";

const { settingsFor, live } = createRequire(import.meta.url)("../assets/support.js");
const decode = (s) => Buffer.from(s, "base64").toString("utf8");
const token = (claims) => "h." + Buffer.from(JSON.stringify(claims)).toString("base64url") + ".s";
const NOW = Date.parse("2026-11-27T09:00:00Z");
const ADA = { id: "8C1D3F7A-0000-4000-8000-000000000001", fullName: "Ada Obi", email: "ada@example.com", createdAt: "2026-11-01T10:20:30Z" };

test("a visitor is the app alone", () => {
  assert.deepEqual(settingsFor(null, null, decode), { api_base: "https://api-iam.intercom.io", app_id: "fvbeyeg4" });
});

test("a signed-in person is their account, created_at in seconds", () => {
  const tokens = { accessToken: token({ sub: ADA.id.toLowerCase(), exp: NOW / 1000 + 900 }) };
  assert.deepEqual(settingsFor(tokens, { me: ADA }, decode), {
    api_base: "https://api-iam.intercom.io",
    app_id: "fvbeyeg4",
    user_id: ADA.id,
    name: "Ada Obi",
    email: "ada@example.com",
    created_at: Date.parse("2026-11-01T10:20:30Z") / 1000,
  });
});

test("an account kept for someone else is never sent", () => {
  const tokens = { accessToken: token({ sub: "someone-else", exp: NOW / 1000 + 900 }) };
  const s = settingsFor(tokens, { me: ADA }, decode);
  assert.equal(s.user_id, undefined);
  assert.equal(s.email, undefined);
});

test("signed out: the kept account alone says nothing", () => {
  assert.equal(settingsFor({}, { me: ADA }, decode).user_id, undefined);
});

test("a token is asked for its signed identity only while it is good for another minute", () => {
  assert.equal(live({ accessToken: token({ exp: NOW / 1000 + 120 }) }, NOW, decode), true);
  assert.equal(live({ accessToken: token({ exp: NOW / 1000 + 30 }) }, NOW, decode), false);
  assert.equal(live(null, NOW, decode), false);
});
