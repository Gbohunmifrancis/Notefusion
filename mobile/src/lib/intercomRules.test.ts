import { test } from "node:test";
import assert from "node:assert/strict";
import { intercomPlan, launcherShownOn, usableJwt } from "./intercomRules.ts";

const ADA = { id: "a1", email: "ada@example.com" };
const JWT = "aaa.bbb.ccc";
const NOBODY = { loggedIn: false, userId: null };
const VISITOR = { loggedIn: true, userId: null };

test("the app's first start, signed out: an unidentified visitor", () => {
  assert.deepEqual(intercomPlan(NOBODY, null, null), ["unidentified"]);
});

test("a visitor already there stays the same visitor (their conversation kept)", () => {
  assert.deepEqual(intercomPlan(VISITOR, null, null), []);
});

test("signing in: the token first, then the login with id and email", () => {
  assert.deepEqual(intercomPlan(VISITOR, ADA, JWT), ["jwt", "identify"]);
  assert.deepEqual(intercomPlan(NOBODY, ADA, JWT), ["jwt", "identify"]);
});

test("signed in with no token from the server: never identified, kept a visitor", () => {
  assert.deepEqual(intercomPlan(VISITOR, ADA, null), []);
  assert.deepEqual(intercomPlan(NOBODY, ADA, null), ["unidentified"]);
});

test("already this account: only the fresh token", () => {
  assert.deepEqual(intercomPlan({ loggedIn: true, userId: "a1" }, ADA, JWT), ["jwt"]);
  assert.deepEqual(intercomPlan({ loggedIn: true, userId: "a1" }, ADA, null), []);
});

test("signing out: logged out, then a visitor again", () => {
  assert.deepEqual(intercomPlan({ loggedIn: true, userId: "a1" }, null, null), ["logout", "unidentified"]);
});

test("another account's session is logged out before anyone else is identified, or left a visitor", () => {
  assert.deepEqual(intercomPlan({ loggedIn: true, userId: "b2" }, ADA, JWT), ["logout", "jwt", "identify"]);
  assert.deepEqual(intercomPlan({ loggedIn: true, userId: "b2" }, ADA, null), ["logout", "unidentified"]);
});

test("a token is used only when it is one and has not run out", () => {
  const now = Date.parse("2026-12-16T10:00:00Z");
  assert.equal(usableJwt({ jwt: JWT, expiresAtUtc: "2026-12-16T11:00:00Z" }, now), JWT);
  assert.equal(usableJwt({ jwt: JWT, expiresAtUtc: "2026-12-16T11:00:00" }, now), JWT);
  assert.equal(usableJwt({ jwt: JWT }, now), JWT);
  assert.equal(usableJwt({ jwt: JWT, expiresAtUtc: "2026-12-16T09:59:00Z" }, now), null);
  for (const jwt of [null, undefined, "", "abc", "a.b", " a.b.c", 42]) assert.equal(usableJwt({ jwt }, now), null, String(jwt));
  assert.equal(usableJwt(null, now), null);
});

test("the launcher stands on Home, Profile and Help only", () => {
  for (const route of ["Home", "Profile", "Help"]) assert.equal(launcherShownOn(route), true, route);
  for (const route of [
    "Record", "Library", "Hymns", "Practice", "Result", "PracticeGame", "PracticeMode", "Assistant", "Upgrade",
    "WelcomePaywall", "Login", "Overview", "Payments", "AdminUser", "Listen", "Link", undefined, null, "",
  ]) {
    assert.equal(launcherShownOn(route), false, String(route));
  }
});
