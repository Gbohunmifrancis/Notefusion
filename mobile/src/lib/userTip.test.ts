// The same cases as web-site/tests/user-tip.test.mjs: the two copies choose alike.
import { test } from "node:test";
import assert from "node:assert/strict";
import { TIPS_KEPT, isChatLink, putTipAway, readTipsAway, shownTip, tipPath, writeTipsAway } from "./userTip.ts";
import type { UserTip } from "../api/types.ts";

const tip = (over: Partial<UserTip> = {}): UserTip => ({
  key: "practise:2026-11",
  title: "Two minutes of practice a day",
  body: "Sing a short drill.",
  action: "Start practising",
  target: "practice",
  sheetId: null,
  ...over,
});

test("a tip is drawn when tips are on and it was not put away", () => {
  assert.equal(shownTip({ enabled: true, tip: tip() }, [])?.key, "practise:2026-11");
  assert.equal(shownTip({ enabled: true, tip: tip() }, ["share:2026-11"])?.key, "practise:2026-11");
});

test("nothing is drawn with tips off, none to give, or one already put away", () => {
  assert.equal(shownTip({ enabled: false, tip: tip() }, []), null);
  assert.equal(shownTip({ enabled: true, tip: null }, []), null);
  assert.equal(shownTip(null, []), null);
  assert.equal(shownTip({ enabled: true, tip: tip() }, ["practise:2026-11"]), null);
});

test("a tip this build cannot act on is left out", () => {
  assert.equal(shownTip({ enabled: true, tip: tip({ target: "upgrade" }) }, []), null);
  assert.equal(shownTip({ enabled: true, tip: tip({ target: "sheet" }) }, []), null);
  assert.equal(shownTip({ enabled: true, tip: tip({ target: "sheet", sheetId: "abc" }) }, [])?.sheetId, "abc");
  assert.equal(shownTip({ enabled: true, tip: tip({ title: "" }) }, []), null);
});

test("the WhatsApp tip is drawn only with a wa.me chat link", () => {
  const chat = tip({ key: "whatsapp", target: "whatsapp", url: "https://wa.me/2349157581398?text=hi" });
  assert.equal(shownTip({ enabled: true, tip: chat }, [])?.url, "https://wa.me/2349157581398?text=hi");
  assert.equal(shownTip({ enabled: true, tip: { ...chat, url: null } }, []), null);
  assert.equal(shownTip({ enabled: true, tip: { ...chat, url: "https://example.com/wa.me/1" } }, []), null);
  assert.equal(shownTip({ enabled: true, tip: { ...chat, url: "javascript:alert(1)" } }, []), null);
  assert.equal(shownTip({ enabled: true, tip: chat }, ["whatsapp"]), null);
  assert.equal(isChatLink("https://wa.me/2349157581398?text=hi"), true);
  assert.equal(isChatLink(undefined), false);
});

test("the WhatsApp tip is asked for until it is put away", () => {
  assert.equal(tipPath([]), "/api/me/tip?targets=whatsapp");
  assert.equal(tipPath(null), "/api/me/tip?targets=whatsapp");
  assert.equal(tipPath(["practise:2026-11"]), "/api/me/tip?targets=whatsapp");
  assert.equal(tipPath(["practise:2026-11", "whatsapp"]), "/api/me/tip");
});

test("putting a key away keeps the newest and never repeats one", () => {
  assert.deepEqual(putTipAway(["a", "b"], "a"), ["b", "a"]);
  let away: string[] = [];
  for (let i = 0; i < TIPS_KEPT + 5; i++) away = putTipAway(away, "k" + i);
  assert.equal(away.length, TIPS_KEPT);
  assert.equal(away[0], "k5");
  assert.equal(away[TIPS_KEPT - 1], "k" + (TIPS_KEPT + 4));
});

test("what was put away belongs to the account that put it away", () => {
  const stored = writeTipsAway(["a", "b"], "user-1");
  assert.deepEqual(readTipsAway(stored, "user-1"), ["a", "b"]);
  assert.deepEqual(readTipsAway(stored, "user-2"), []);
  assert.deepEqual(readTipsAway("not json", "user-1"), []);
  assert.deepEqual(readTipsAway(null, "user-1"), []);
  assert.deepEqual(readTipsAway(JSON.stringify({ owner: "user-1", keys: ["a", 3, null] }), "user-1"), ["a"]);
});
