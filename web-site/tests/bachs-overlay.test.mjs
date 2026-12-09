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

/** A stand-in for the few DOM calls warm() and waiting() make, with a clock the test moves by hand. */
function fakePage({ saveData = false } = {}) {
  const timers = [];
  const listeners = {};
  function el(tag) {
    const e = {
      tag, children: [], attrs: {}, classes: new Set(), handlers: {}, parent: null, focused: false,
      setAttribute(k, v) { e.attrs[k] = v; },
      appendChild(c) { c.parent = e; e.children.push(c); return c; },
      remove() { if (e.parent) { e.parent.children = e.parent.children.filter((c) => c !== e); e.parent = null; } },
      addEventListener(type, fn) { e.handlers[type] = fn; },
      focus() { e.focused = true; },
      classList: { add: (c) => e.classes.add(c) }
    };
    return e;
  }
  const head = el("head"), body = el("body");
  const find = (root, id) => root.id === id ? root : root.children.map((c) => find(c, id)).find(Boolean);
  const document = {
    head, body,
    createElement: el,
    getElementById: (id) => find(head, id) || find(body, id) || null,
    addEventListener: (t, fn) => { listeners[t] = fn; },
    removeEventListener: (t, fn) => { if (listeners[t] === fn) delete listeners[t]; },
    key: (key) => listeners.keydown && listeners.keydown({ key })
  };
  const win = { navigator: { connection: { saveData } } };
  vm.runInNewContext(readFileSync(new URL("../assets/bachs-overlay.js", import.meta.url), "utf8"),
    { window: win, document, URL, Promise, Error, setTimeout: (fn, ms) => timers.push({ fn, ms }) });
  return { O: win.NfBachsOverlay, document, timers, tick: () => timers.splice(0).forEach((t) => t.fn()) };
}

test("warm opens one connection to Bachs's checkout and loads bachs.js once a page", async () => {
  const { O, document } = fakePage();
  const loads = [];
  const load = (url) => { loads.push(url); return Promise.resolve(); };
  assert.equal(await O.warm(load), true);
  assert.equal(await O.warm(load), true);
  assert.deepEqual(loads, ["https://checkout.bachs.io/bachs.js"]);
  const links = document.head.children.filter((c) => c.tag === "link");
  assert.equal(links.length, 1);
  assert.equal(links[0].rel, "preconnect");
  assert.equal(links[0].href, "https://checkout.bachs.io");
});

test("warm tries again after a failed load, and does nothing on Data saver", async () => {
  const { O } = fakePage();
  let n = 0;
  assert.equal(await O.warm(() => { n++; return Promise.reject(new Error("offline")); }), false);
  assert.equal(await O.warm(() => { n++; return Promise.resolve(); }), true);
  assert.equal(n, 2);

  const saver = fakePage({ saveData: true });
  let asked = 0;
  assert.equal(await saver.O.warm(() => { asked++; return Promise.resolve(); }), false);
  assert.equal(asked, 0);
  assert.equal(saver.document.head.children.length, 0);
});

test("waiting holds the overlay's place, and × or Escape cancels it once", () => {
  for (const how of ["x", "escape"]) {
    const { O, document } = fakePage();
    let cancelled = 0;
    const close = O.waiting(() => { cancelled++; });
    const sheet = document.getElementById("nf-bachs-wait");
    assert.ok(sheet, "the sheet is on the page");
    assert.equal(sheet.attrs["aria-label"], "Opening secure checkout");
    assert.ok(document.getElementById("nf-bachs-wait-css"), "its look is on the page");
    const x = sheet.children[0].children.find((c) => c.tag === "button");
    assert.equal(x.focused, true);
    if (how === "x") x.handlers.click(); else document.key("Escape");
    assert.equal(cancelled, 1);
    assert.equal(document.getElementById("nf-bachs-wait"), null);
    document.key("Escape");
    close(true);
    assert.equal(cancelled, 1, "nothing more once it is gone");
  }
});

test("closing the sheet for Bachs's overlay fades it out; for an error it goes at once; neither cancels", () => {
  const { O, document, timers, tick } = fakePage();
  let cancelled = 0;
  const close = O.waiting(() => { cancelled++; });
  close(true);
  const sheet = document.getElementById("nf-bachs-wait");
  assert.ok(sheet.classes.has("nf-leaving"), "fading while Bachs's fades in");
  assert.equal(timers.length, 1);
  tick();
  assert.equal(document.getElementById("nf-bachs-wait"), null);
  document.key("Escape");
  assert.equal(cancelled, 0);

  const again = O.waiting(() => { cancelled++; });
  again(false);
  assert.equal(document.getElementById("nf-bachs-wait"), null);
  assert.equal(document.getElementById("nf-bachs-wait-css") !== null, true, "the look stays for the next one");
  assert.equal(document.head.children.filter((c) => c.id === "nf-bachs-wait-css").length, 1);
  assert.equal(cancelled, 0);
});
