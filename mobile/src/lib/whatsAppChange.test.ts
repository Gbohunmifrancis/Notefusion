// The same cases as web-site/tests/whatsapp-change.test.mjs: the two copies tell alike.
import { test } from "node:test";
import assert from "node:assert/strict";
import { waChangeDue, waChangeMessage, waChatLink, waSeenKey } from "./whatsAppChange.ts";
import type { WhatsAppLinkChange } from "../api/types.ts";

const NOW = Date.parse("2026-11-29T12:00:00Z");
const change = (over: Partial<WhatsAppLinkChange> = {}): WhatsAppLinkChange => ({
  kind: "connected",
  atUtc: "2026-11-29T11:00:00Z",
  number: "+234 •••• 1234",
  previousNumber: null,
  by: "app",
  ...over,
});

test("a change never shown on this phone is due", () => {
  assert.equal(waChangeDue(change(), null, NOW), true);
});

test("a change already shown, or an older one, is not", () => {
  assert.equal(waChangeDue(change(), "2026-11-29T11:00:00Z", NOW), false);
  assert.equal(waChangeDue(change(), "2026-11-29T11:30:00Z", NOW), false);
  assert.equal(waChangeDue(change(), "2026-11-29T10:00:00Z", NOW), true);
});

test("a change over a week old is not shown on a new phone", () => {
  assert.equal(waChangeDue(change({ atUtc: "2026-11-21T11:00:00Z" }), null, NOW), false);
  assert.equal(waChangeDue(change({ atUtc: "2026-11-23T11:00:00Z" }), null, NOW), true);
});

test("no change, an unknown kind or an unreadable time is never shown", () => {
  assert.equal(waChangeDue(null, null, NOW), false);
  assert.equal(waChangeDue(change({ kind: "moved" as WhatsAppLinkChange["kind"] }), null, NOW), false);
  assert.equal(waChangeDue(change({ atUtc: "soon" }), null, NOW), false);
});

test("the three messages", () => {
  assert.deepEqual(waChangeMessage(change()), {
    title: "WhatsApp connected",
    text: "NoteFusion will answer +234 •••• 1234. Send a voice note to try it.",
    open: true,
  });
  assert.deepEqual(waChangeMessage(change({ kind: "replaced", previousNumber: "+234 •••• 5678" })), {
    title: "WhatsApp changed",
    text: "Your account now uses +234 •••• 1234 instead of +234 •••• 5678.",
    open: true,
  });
  assert.deepEqual(waChangeMessage(change({ kind: "disconnected" })), {
    title: "WhatsApp disconnected",
    text: "+234 •••• 1234 is no longer connected to your NoteFusion account. Send \"link\" to NoteFusion on WhatsApp to connect it again.",
    open: false,
  });
});

test("no message uses a dash as punctuation", () => {
  for (const kind of ["connected", "replaced", "disconnected"] as const) {
    const m = waChangeMessage(change({ kind, previousNumber: "+234 •••• 5678" }));
    for (const s of [m.title, m.text]) assert.doesNotMatch(s, /[—–]| - /);
  }
});

test("what was shown is kept per account, and only a wa.me chat is opened", () => {
  assert.equal(waSeenKey("u-1"), "nf.waSeen.u-1");
  assert.equal(waChatLink("https://wa.me/2349157581398?text=hi"), "https://wa.me/2349157581398?text=hi");
  assert.equal(waChatLink("https://evil.example/wa.me/1"), null);
  assert.equal(waChatLink(null), null);
});
