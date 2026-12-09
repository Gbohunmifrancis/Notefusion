// node --test web-site/tests/*.test.mjs
// bachs-overlay.js is a plain browser script that sets window.NfBachsOverlay.
import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../assets/bachs-overlay.js", import.meta.url), "utf8"), { window, URL, Promise, Error });
const O = window.NfBachsOverlay;

test("only the live Bachs checkout's pages open in the overlay", () => {
  assert.equal(O.opensHere("https://checkout.bachs.io/c/V8xQ2mZpLj9RfTa"), true);
  assert.equal(O.opensHere("https://checkout.bachs.io/c/V8xQ2mZpLj9RfTa/"), true);
  assert.equal(O.opensHere("https://checkout.paystack.com/abc"), false);
  assert.equal(O.opensHere("https://checkout.flutterwave.com/v3/hosted/pay/abc"), false);
  assert.equal(O.opensHere("https://sandbox-checkout.bachs.io/c/abc"), false);
  assert.equal(O.opensHere("http://checkout.bachs.io/c/abc"), false);
  assert.equal(O.opensHere("https://checkout.bachs.io.evil.com/c/abc"), false);
  assert.equal(O.opensHere("https://checkout.bachs.io/elsewhere"), false);
  assert.equal(O.opensHere("not a url"), false);
  assert.equal(O.opensHere(null), false);
});

/** A stand-in for bachs.js: records what it was given and lets the test play its events. */
function fakeBachs({ refuse = false } = {}) {
  const b = { inits: [], opened: [], onEvent: null };
  b.Initialize = (o) => { b.inits.push(o); return b; };
  b.Checkout = {
    open: (args) => {
      b.opened.push(args.checkoutUrl);
      b.onEvent = args.onEvent;
      return refuse ? Promise.reject(new Error("checkoutUrl must be on https://checkout.bachs.io")) : Promise.resolve();
    }
  };
  b.emit = (type, data) => b.onEvent({ type, data: data || {} });
  return b;
}

function calls() {
  const seen = [];
  const opts = { shown: () => seen.push("shown"), paid: () => seen.push("paid"), left: () => seen.push("left"), failed: () => seen.push("failed"), track: (n, d) => seen.push("track:" + d) };
  return { seen, opts };
}

const URL_ = "https://checkout.bachs.io/c/tok";

test("paid, then the overlay closing by itself, is paid once and never left", async () => {
  const b = fakeBachs(), { seen, opts } = calls();
  await O.open(URL_, { ...opts, bachs: b });
  assert.deepEqual(b.opened, [URL_]);
  assert.equal(b.inits[0].baseUrl, "https://checkout.bachs.io");
  b.emit("checkout.ready");
  b.emit("checkout.completed", { reference: "r" });
  b.emit("checkout.closed", { reason: "completed" });
  assert.deepEqual(seen.filter((s) => !s.startsWith("track:")), ["shown", "paid"]);
});

test("closed without paying is left, with the reason counted", async () => {
  const b = fakeBachs(), { seen, opts } = calls();
  await O.open(URL_, { ...opts, bachs: b });
  b.emit("checkout.failed");
  b.emit("checkout.closed", { reason: "user_dismissed" });
  b.emit("checkout.closed", { reason: "user_dismissed" });
  assert.deepEqual(seen, ["shown", "track:payment failed", "track:closed · user_dismissed", "left"]);
});

test("an SDK that does not load, or refuses the URL, falls back to the page", async () => {
  const a = calls();
  await O.open(URL_, { ...a.opts, load: () => Promise.reject(new Error("blocked")) });
  assert.deepEqual(a.seen, ["track:fell back to the page", "failed"]);

  const b = fakeBachs({ refuse: true }), c = calls();
  await O.open(URL_, { ...c.opts, bachs: b });
  assert.deepEqual(c.seen, ["track:fell back to the page", "failed"]);
});

test("the SDK is initialised once, whatever the number of checkouts", async () => {
  const b = fakeBachs();
  await O.open(URL_, { ...calls().opts, bachs: b });
  await O.open(URL_, { ...calls().opts, bachs: b });
  assert.equal(b.inits.length, 1);
  assert.equal(b.opened.length, 2);
});
