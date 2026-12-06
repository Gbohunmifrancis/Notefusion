// node --test web-site/tests/*.test.mjs
// install-prompt.js is a plain browser script that sets window.NfInstallPrompt;
// its top level touches only `window`, and the browser wiring is skipped here.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/install-prompt.js", import.meta.url), "utf8"), { window, URL });
const P = window.NfInstallPrompt;

const IOS_UA = "Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) AppleWebKit/605.1.15";
const ANDROID_UA = "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Mobile Safari/537.36";

test("iPhone, iPad and iPad-as-Mac are iOS; Android and desktop are not", () => {
  assert.equal(P.isIOS(IOS_UA, "iPhone", 5), true);
  assert.equal(P.isIOS("Mozilla/5.0 (iPad; CPU OS 17_0 like Mac OS X)", "iPad", 5), true);
  assert.equal(P.isIOS("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15)", "MacIntel", 5), true);
  assert.equal(P.isIOS("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15)", "MacIntel", 0), false);
  assert.equal(P.isIOS(ANDROID_UA, "Linux armv8l", 5), false);
});

test("standalone is navigator.standalone or the display-mode media query", () => {
  assert.equal(P.isStandalone({ standalone: true }, null), true);
  assert.equal(P.isStandalone({}, (q) => ({ matches: q === "(display-mode: standalone)" })), true);
  assert.equal(P.isStandalone({}, (q) => ({ matches: false })), false);
  assert.equal(P.isStandalone({}, null), false);
});

test("a dismissal hides the nudge for 30 days, then it may show again", () => {
  const store = new Map();
  const storage = { getItem: (k) => (store.has(k) ? store.get(k) : null), setItem: (k, v) => store.set(k, v) };
  assert.equal(P.dismissed(storage, 1000), false);
  P.remember(storage, 1000);
  assert.equal(P.dismissed(storage, 1000 + 29 * 24 * 60 * 60 * 1000), true);
  assert.equal(P.dismissed(storage, 1000 + 31 * 24 * 60 * 60 * 1000), false);
});

test("the nudge shows iOS steps on iPhone, the install button on Android, nothing when installed or dismissed", () => {
  const base = { ua: ANDROID_UA, platform: "Linux armv8l", maxTouchPoints: 5, standalone: false, dismissed: false, deferredPrompt: false };
  assert.equal(P.mode({ ...base, deferredPrompt: true }), "android");
  assert.equal(P.mode({ ...base, ua: IOS_UA, platform: "iPhone" }), "ios");
  assert.equal(P.mode({ ...base, standalone: true, deferredPrompt: true }), null);
  assert.equal(P.mode({ ...base, dismissed: true, deferredPrompt: true }), null);
  assert.equal(P.mode(base), null);
});
