// node --test web-site/tests/*.test.mjs
// user-tip.js is a plain browser script that sets window.NfUserTip; mobile/src/lib/userTip.test.ts runs the same cases.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/user-tip.js", import.meta.url), "utf8"), { window, JSON, Array });
const { shown, putAway, read, write, path, KEPT } = window.NfUserTip;

const tip = (over = {}) => ({ key: "practise:2026-11", title: "Two minutes of practice a day", body: "Sing a short drill.", action: "Start practising", target: "practice", sheetId: null, ...over });

test("a tip is drawn when tips are on and it was not put away", () => {
  assert.equal(shown({ enabled: true, tip: tip() }, []).key, "practise:2026-11");
  assert.equal(shown({ enabled: true, tip: tip() }, ["share:2026-11"]).key, "practise:2026-11");
});

test("nothing is drawn with tips off, none to give, or one already put away", () => {
  assert.equal(shown({ enabled: false, tip: tip() }, []), null);
  assert.equal(shown({ enabled: true, tip: null }, []), null);
  assert.equal(shown(null, []), null);
  assert.equal(shown({ enabled: true, tip: tip() }, ["practise:2026-11"]), null);
});

test("a tip this client cannot act on is left out", () => {
  assert.equal(shown({ enabled: true, tip: tip({ target: "upgrade" }) }, []), null);
  assert.equal(shown({ enabled: true, tip: tip({ target: "sheet" }) }, []), null);
  assert.equal(shown({ enabled: true, tip: tip({ target: "sheet", sheetId: "abc" }) }, []).sheetId, "abc");
  assert.equal(shown({ enabled: true, tip: tip({ title: "" }) }, []), null);
});

test("the WhatsApp tip is drawn only with a wa.me chat link", () => {
  const chat = tip({ key: "whatsapp", target: "whatsapp", url: "https://wa.me/2349157581398?text=hi" });
  assert.equal(shown({ enabled: true, tip: chat }, []).url, "https://wa.me/2349157581398?text=hi");
  assert.equal(shown({ enabled: true, tip: { ...chat, url: null } }, []), null);
  assert.equal(shown({ enabled: true, tip: { ...chat, url: "https://example.com/wa.me/1" } }, []), null);
  assert.equal(shown({ enabled: true, tip: { ...chat, url: "javascript:alert(1)" } }, []), null);
  assert.equal(shown({ enabled: true, tip: chat }, ["whatsapp"]), null);
});

test("the WhatsApp tip is asked for until it is put away", () => {
  assert.equal(path([]), "/api/me/tip?targets=whatsapp");
  assert.equal(path(null), "/api/me/tip?targets=whatsapp");
  assert.equal(path(["practise:2026-11"]), "/api/me/tip?targets=whatsapp");
  assert.equal(path(["practise:2026-11", "whatsapp"]), "/api/me/tip");
});

test("putting a key away keeps the newest and never repeats one", () => {
  assert.deepEqual([...putAway(["a", "b"], "a")], ["b", "a"]);
  let away = [];
  for (let i = 0; i < KEPT + 5; i++) away = putAway(away, "k" + i);
  assert.equal(away.length, KEPT);
  assert.equal(away[0], "k5");
  assert.equal(away[KEPT - 1], "k" + (KEPT + 4));
});

test("what was put away belongs to the account that put it away", () => {
  const stored = write(["a", "b"], "user-1");
  assert.deepEqual([...read(stored, "user-1")], ["a", "b"]);
  assert.deepEqual([...read(stored, "user-2")], []);
  assert.deepEqual([...read("not json", "user-1")], []);
  assert.deepEqual([...read(null, "user-1")], []);
  assert.deepEqual([...read(JSON.stringify({ owner: "user-1", keys: ["a", 3, null] }), "user-1")], ["a"]);
});
