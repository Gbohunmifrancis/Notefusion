// node --test web-site/tests/*.test.mjs
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

function load(userAgentData) {
  const window = { navigator: { userAgentData } };
  vm.runInNewContext(readFileSync(new URL("../assets/client-device.js", import.meta.url), "utf8"), { window, Promise, String });
  return window.NfClientDevice;
}
const chrome = (list, extra = {}) => ({
  platform: "Windows",
  getHighEntropyValues: async () => ({ fullVersionList: list, platformVersion: "15.0.0", model: "", ...extra }),
});

test("Chrome's hints become the header, the real brand first", async () => {
  const d = load(chrome([{ brand: "Not A(Brand", version: "99.0.0.0" }, { brand: "Chromium", version: "131.0.6778.86" }, { brand: "Google Chrome", version: "131.0.6778.86" }]));
  assert.equal(d.header(), null);
  await d.start({ userAgentData: chrome([{ brand: "Not A(Brand", version: "99.0.0.0" }, { brand: "Chromium", version: "131.0.6778.86" }, { brand: "Google Chrome", version: "131.0.6778.86" }]) });
  assert.equal(d.header(), "browser=Google Chrome; browserVersion=131.0.6778.86; platform=Windows; platformVersion=15.0.0");
});

test("no userAgentData: null", async () => {
  const d = load(undefined);
  await d.start({});
  assert.equal(d.header(), null);
});

test("; and = in a brand become spaces", async () => {
  const d = load(undefined);
  await d.start({ userAgentData: chrome([{ brand: "A;B=C", version: "1" }]) });
  assert.equal(d.header(), "browser=A B C; browserVersion=1; platform=Windows; platformVersion=15.0.0");
});

test("a non-ASCII model keeps the header ASCII, and an all non-ASCII value is left out", async () => {
  const d = load(undefined);
  await d.start({ userAgentData: chrome([{ brand: "Chrome", version: "1" }], { model: "Ксиоми 13" }) });
  assert.match(d.header(), /model=13$/);
  assert.match(d.header(), /^[\x20-\x7E]+$/);
  const e = load(undefined);
  await e.start({ userAgentData: chrome([{ brand: "Chrome", version: "1" }], { model: "Ксиоми" }) });
  assert.doesNotMatch(e.header(), /model/);
});
