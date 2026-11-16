// node --test web-site/tests/*.test.mjs
// support.js's pure helpers: where a message comes from, which token it may carry, and when the button shows a dot.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const src = readFileSync(new URL("../assets/support.js", import.meta.url), "utf8");
const window = {};
vm.runInNewContext(src, { window, URL });
const { sourceOf, liveToken, needsRenewing, hasUnread, pictureProblem, shrinkSize, linkParts, lastSeen } = window.NfSupport;

const decode = (b64) => Buffer.from(b64, "base64").toString("binary");
const jwt = (claims) => `h.${Buffer.from(JSON.stringify(claims)).toString("base64url")}.sig`;

test("the web app is 'web', everything else on the site is 'site'", () => {
  assert.equal(sourceOf("/app"), "web");
  assert.equal(sourceOf("/app/sheet"), "web");
  assert.equal(sourceOf("/apple"), "site");
  assert.equal(sourceOf("/hymns/abide-with-me"), "site");
  assert.equal(sourceOf(""), "site");
});

test("the chat carries the web app's token only while it is good for another minute", () => {
  const now = 1_000_000_000_000;
  assert.equal(liveToken({ accessToken: jwt({ exp: now / 1000 + 600 }) }, now, decode), jwt({ exp: now / 1000 + 600 }));
  assert.equal(liveToken({ accessToken: jwt({ exp: now / 1000 + 30 }) }, now, decode), null);
  assert.equal(liveToken({ accessToken: "not-a-jwt" }, now, decode), null);
  assert.equal(liveToken(null, now, decode), null);
});

test("a signed-in person's token that has run out is renewed before the chat speaks, a visitor's nothing", () => {
  const now = 1_000_000_000_000;
  const good = jwt({ exp: now / 1000 + 600 }), spent = jwt({ exp: now / 1000 - 5 }), nearly = jwt({ exp: now / 1000 + 30 });
  assert.equal(needsRenewing({ accessToken: good, refreshToken: "r" }, now, decode), false);
  assert.equal(needsRenewing({ accessToken: spent, refreshToken: "r" }, now, decode), true);
  assert.equal(needsRenewing({ accessToken: nearly, refreshToken: "r" }, now, decode), true);
  // Nothing to renew with, or nobody signed in: the chat goes on as a visitor.
  assert.equal(needsRenewing({ accessToken: spent }, now, decode), false);
  assert.equal(needsRenewing(null, now, decode), false);
});

test("a dot only for an answer newer than the last message shown", () => {
  const them = { fromAdmin: true, createdAtUtc: "2026-10-25T15:00:00Z" };
  const me = { fromAdmin: false, createdAtUtc: "2026-10-25T15:01:00Z" };
  assert.equal(hasUnread([me, them], null), true);
  assert.equal(hasUnread([me, them], "2026-10-25T15:00:00Z"), false);
  assert.equal(hasUnread([them, me], null), false);
  assert.equal(hasUnread([], null), false);
});

test("the reply-time line rounds up to a plain promise, and says 'a few hours' until there is enough to measure", () => {
  const { replyPromise } = window.NfSupport;
  assert.equal(replyPromise(null), "We usually reply within a few hours");
  assert.equal(replyPromise(undefined), "We usually reply within a few hours");
  assert.equal(replyPromise(3), "We typically reply in under 5 minutes");
  assert.equal(replyPromise(11), "We typically reply in under 15 minutes");
  assert.equal(replyPromise(45), "We typically reply in under an hour");
  assert.equal(replyPromise(61), "We typically reply in under 2 hours");
  assert.equal(replyPromise(60 * 30), "We typically reply within a day or two");
});

test("help search keeps the questions holding every word, in their order", () => {
  const { searchHelp, HELP } = window.NfSupport;
  assert.equal(searchHelp(HELP, "").length, HELP.length);
  assert.deepEqual([...searchHelp(HELP, "YouTube link").map((h) => h.q)], ["How do I transcribe a song from YouTube?"]);
  assert.ok(searchHelp(HELP, "  delete   ACCOUNT ").some((h) => h.q === "How do I delete my account?"));
  assert.equal(searchHelp(HELP, "zzzz").length, 0);
});

test("a stream that keeps ending as it opens is reopened later each time, then left to the poll", () => {
  const { reopenAfter } = window.NfSupport;
  assert.equal(reopenAfter(0), 0, "one that was held and ended (the server's ten minutes) reopens at once");
  assert.equal(reopenAfter(1), 2000);
  assert.equal(reopenAfter(2), 4000);
  assert.equal(reopenAfter(3), null, "three in a row: the 10 s poll takes over");
  assert.equal(reopenAfter(9), null);
  // The poll asks nothing from a tab in the background, and the stream's wait is cleared when the chat closes.
  assert.match(src, /setInterval\(function \(\) \{ if \(!document\.hidden\) refresh\(\); \}, 10000\)/);
  assert.match(src, /if \(reopen\) \{ clearTimeout\(reopen\); reopen = null; \}/);
});

test("a picture may be a JPEG, PNG or WebP; anything else is refused before it is sent", () => {
  for (const type of ["image/jpeg", "image/png", "image/webp", "IMAGE/PNG"]) assert.equal(pictureProblem(type, 1000, true), null);
  for (const type of ["image/svg+xml", "image/gif", "image/heic", "text/html", "application/pdf", "", undefined])
    assert.match(pictureProblem(type, 1000, true), /JPEG, PNG or WebP/);
});

test("a large photo is made smaller here; only one that cannot be is held to 5 MB", () => {
  assert.equal(pictureProblem("image/jpeg", 12 * 1024 * 1024, true), null);
  assert.match(pictureProblem("image/jpeg", 6 * 1024 * 1024, false), /over 5 MB/);
  assert.equal(pictureProblem("image/jpeg", 5 * 1024 * 1024, false), null);
});

test("a picture is sent at most 1600 on its longest side, its shape kept", () => {
  assert.deepEqual({ ...shrinkSize(4032, 3024) }, { width: 1600, height: 1200 });
  assert.deepEqual({ ...shrinkSize(1170, 2532) }, { width: 739, height: 1600 });
  assert.deepEqual({ ...shrinkSize(800, 600) }, { width: 800, height: 600 });
  assert.deepEqual({ ...shrinkSize(20000, 1) }, { width: 1600, height: 1 });
});

const plain = (parts) => JSON.parse(JSON.stringify(parts));

test("web addresses in a message are links; the full stop or bracket after one is not part of it", () => {
  assert.deepEqual(plain(linkParts("See https://notefusion.studio/app.")), [
    { text: "See " }, { text: "https://notefusion.studio/app", href: "https://notefusion.studio/app" }, { text: "." },
  ]);
  assert.deepEqual(plain(linkParts("(www.youtube.com/watch?v=abc), thanks")), [
    { text: "(" }, { text: "www.youtube.com/watch?v=abc", href: "https://www.youtube.com/watch?v=abc" }, { text: "), thanks" },
  ]);
  assert.deepEqual(plain(linkParts("https://en.wikipedia.org/wiki/Doh_(music)!")).map((p) => p.text), ["https://en.wikipedia.org/wiki/Doh_(music)", "!"]);
  assert.deepEqual(plain(linkParts("two: http://a.com and https://b.com")).filter((p) => p.href).map((p) => p.href), ["http://a.com/", "https://b.com/"]);
});

test("only http and https become links; anything else stays words", () => {
  for (const text of ["javascript:alert(1)", "data:text/html,<script>alert(1)</script>", "mail hello@notefusion.studio", "ftp://x.com/a", "https://"]) {
    assert.ok(linkParts(text).every((p) => !p.href), text);
    assert.equal(linkParts(text).map((p) => p.text).join(""), text);
  }
  assert.deepEqual(plain(linkParts("")), [{ text: "" }]);
});

test("the team is online, or was last seen a while ago in words", () => {
  const now = new Date(2026, 10, 16, 15, 0);
  assert.equal(lastSeen(true, null, now), "Online");
  assert.equal(lastSeen(false, null, now), null);
  assert.equal(lastSeen(false, new Date(2026, 10, 16, 14, 59, 40).toISOString(), now), "Last seen just now");
  assert.equal(lastSeen(false, new Date(2026, 10, 16, 14, 48).toISOString(), now), "Last seen 12 min ago");
  assert.equal(lastSeen(false, new Date(2026, 10, 16, 9, 5).toISOString(), now), "Last seen today at 09:05");
  assert.equal(lastSeen(false, new Date(2026, 10, 15, 22, 30).toISOString(), now), "Last seen yesterday at 22:30");
  assert.match(lastSeen(false, new Date(2026, 10, 12, 10, 0).toISOString(), now), /^Last seen on /);
});
