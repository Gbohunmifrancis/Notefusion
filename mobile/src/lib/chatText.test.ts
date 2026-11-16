import { test } from "node:test";
import assert from "node:assert/strict";
import { isWebAddress, lastSeen, linkParts } from "./chatText.ts";

test("web addresses in a support message are links, the punctuation after one left outside", () => {
  assert.deepEqual(linkParts("See https://notefusion.studio/app."), [
    { text: "See " }, { text: "https://notefusion.studio/app", href: "https://notefusion.studio/app" }, { text: "." },
  ]);
  assert.deepEqual(linkParts("(www.youtube.com/watch?v=abc), thanks"), [
    { text: "(" }, { text: "www.youtube.com/watch?v=abc", href: "https://www.youtube.com/watch?v=abc" }, { text: "), thanks" },
  ]);
  assert.deepEqual(linkParts("https://en.wikipedia.org/wiki/Doh_(music)!").map((p) => p.text), ["https://en.wikipedia.org/wiki/Doh_(music)", "!"]);
});

test("anything that is not http or https stays words", () => {
  for (const text of ["javascript:alert(1)", "data:text/html,<script>alert(1)</script>", "mail hello@notefusion.studio", "ftp://x.com/a", "https://"]) {
    assert.ok(linkParts(text).every((p) => !p.href), text);
    assert.equal(linkParts(text).map((p) => p.text).join(""), text);
  }
  assert.equal(isWebAddress("https://user@evil.com"), false);
});

test("the team in the chat header is online, or was last seen a while ago in words", () => {
  const now = new Date(2026, 10, 16, 15, 0);
  assert.equal(lastSeen(true, null, now), "Online");
  assert.equal(lastSeen(false, null, now), null);
  assert.equal(lastSeen(false, new Date(2026, 10, 16, 14, 59, 40).toISOString(), now), "Last seen just now");
  assert.equal(lastSeen(false, new Date(2026, 10, 16, 14, 48).toISOString(), now), "Last seen 12 min ago");
  assert.equal(lastSeen(false, new Date(2026, 10, 16, 9, 5).toISOString(), now), "Last seen today at 09:05");
  assert.equal(lastSeen(false, new Date(2026, 10, 15, 22, 30).toISOString(), now), "Last seen yesterday at 22:30");
});
