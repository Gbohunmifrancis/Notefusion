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

// The chat button (owner's call, 7 Dec 2026): dragged to either edge, kept as a share of the room above the bars.
const { snapSpot, spotAt } = createRequire(import.meta.url)("../assets/support.js");

test("a button let go snaps to the nearer edge, its height kept as a share of the room", () => {
  // 390 x 844 phone, the tab bar lifting it 80 px: room from 72 to 844 - 80 - 56 = 708.
  assert.deepEqual(snapSpot(20, 72, 390, 844, 80), { side: "left", y: 0 });
  assert.deepEqual(snapSpot(300, 708, 390, 844, 80), { side: "right", y: 1 });
  assert.deepEqual(snapSpot(300, 390, 390, 844, 80), { side: "right", y: 0.5 });
  // Let go over the tab bar or above the top bar, it stays in the room.
  assert.deepEqual(snapSpot(10, 900, 390, 844, 80), { side: "left", y: 1 });
  assert.deepEqual(snapSpot(10, -20, 390, 844, 80), { side: "left", y: 0 });
});

test("a kept spot is placed on the screen as it is now; none is the right edge above the bars", () => {
  assert.deepEqual(spotAt(null, 390, 844, 80), { left: 322, top: 708 });
  assert.deepEqual(spotAt({ side: "left", y: 0 }, 390, 844, 80), { left: 12, top: 72 });
  assert.deepEqual(spotAt({ side: "right", y: 0.5 }, 390, 844, 80), { left: 322, top: 390 });
  // A turned phone: the same share of a smaller room.
  assert.deepEqual(spotAt({ side: "right", y: 0.5 }, 844, 390, 20), { left: 776, top: 193 });
  // Junk kept from elsewhere falls back to the default.
  assert.deepEqual(spotAt({ side: "up", y: "x" }, 390, 844, 80), { left: 322, top: 708 });
});
