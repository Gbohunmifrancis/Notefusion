// assets/theme-boot.js, before the first paint: on the home page, a season remembered from the last visit (season.js's
// "nf.web.season", a week at most) holds the hero (data-season-wait, home.css) until this visit's word, so the year-round
// hero never shows first; nowhere else, and never on a stale or unknown memory.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const code = readFileSync(new URL("../assets/theme-boot.js", import.meta.url), "utf8");

function boot(pathname, stored, now = 1_800_000_000_000) {
  const attrs = {}, timers = [];
  const root = { setAttribute: (k, v) => { attrs[k] = v; }, removeAttribute: (k) => { delete attrs[k]; } };
  const store = { "nf.web.season": stored === undefined ? null : JSON.stringify(stored) };
  vm.runInNewContext(code, {
    document: { documentElement: root, currentScript: { getAttribute: () => "system" } },
    localStorage: { getItem: (k) => store[k] ?? null },
    location: { pathname }, window: {}, Date: { now: () => now }, JSON,
    setTimeout: (f, ms) => timers.push([f, ms]),
  });
  return { attrs, timers };
}
const NOW = 1_800_000_000_000;

test("a remembered Christmas holds the home hero, and lets go within 2.5 s whatever happens", () => {
  const { attrs, timers } = boot("/", { season: "christmas", at: NOW - 3600e3 });
  assert.equal(attrs["data-season-wait"], "christmas");
  assert.equal(timers.length, 1);
  assert.ok(timers[0][1] <= 2500);
  timers[0][0]();
  assert.equal(attrs["data-season-wait"], undefined);
});

test("nothing is held elsewhere, with nothing remembered, a week-old memory or an unknown season", () => {
  assert.equal(boot("/hymns/silent-night", { season: "christmas", at: NOW }).attrs["data-season-wait"], undefined);
  assert.equal(boot("/", undefined).attrs["data-season-wait"], undefined);
  assert.equal(boot("/", { season: "christmas", at: NOW - 8 * 864e5 }).attrs["data-season-wait"], undefined);
  assert.equal(boot("/", { season: "easter", at: NOW }).attrs["data-season-wait"], undefined);
});

test("the theme is set as before", () => {
  const { attrs } = boot("/", undefined);
  assert.ok(attrs["data-theme"] === "light" || attrs["data-theme"] === "dark");
});
