// node --test web-site/tests/*.test.mjs
// first-run.js is a plain browser script that sets window.NfFirstRun.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

function load() {
  const store = new Map();
  const window = {
    localStorage: {
      getItem: (k) => (store.has(k) ? store.get(k) : null),
      setItem: (k, v) => store.set(String(k), String(v)),
      removeItem: (k) => store.delete(k),
      key: (i) => [...store.keys()][i] ?? null,
      get length() { return store.size; },
    },
  };
  vm.runInNewContext(readFileSync(new URL("../assets/first-run.js", import.meta.url), "utf8"), { window });
  return window.NfFirstRun;
}

test("begin records the first start once, and the seconds since it", () => {
  const F = load();
  assert.equal(F.startedAt(), null);
  assert.equal(F.secondsSinceStart(10_000), null);
  assert.equal(F.begin(1_000), 1_000);
  assert.equal(F.begin(2_000), 1_000, "a second take does not restart the run");
  assert.equal(F.startedAt(), 1_000);
  assert.equal(F.secondsSinceStart(13_450), 12.5);
});

test("once marks each funnel step a single time", () => {
  const F = load();
  assert.equal(F.once("started"), true);
  assert.equal(F.once("started"), false);
  assert.equal(F.seen("started"), true);
  assert.equal(F.seen("ready"), false);
  assert.equal(F.once("ready"), true);
  F.reset();
  assert.equal(F.seen("started"), false);
  assert.equal(F.startedAt(), null);
});

test("with no storage nothing throws and nothing is remembered", () => {
  const window = {};
  vm.runInNewContext(readFileSync(new URL("../assets/first-run.js", import.meta.url), "utf8"), { window });
  const F = window.NfFirstRun;
  assert.equal(F.begin(500), 500);
  assert.equal(F.startedAt(), null, "no storage, so the start does not stick");
  assert.equal(F.once("started"), true);
  assert.equal(F.once("started"), true, "and without storage a step cannot be remembered either");
});
