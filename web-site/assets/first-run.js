/* The first run, measured: when a new user first sends something, how long the sheet takes to come back,
 * and which of the first steps they reach. The events go out through the app's own track() (assets/track.js,
 * POST /api/web/events), so the funnel is read where every other web event is read; this file only decides
 * what counts as a first run and remembers it on this browser, once per step.
 * Plain script, no build step. */
(function () {
  "use strict";

  var PREFIX = "nf.web.firstrun.";

  function ls() {
    try { if (typeof window !== "undefined" && window.localStorage) return window.localStorage; } catch (e) { /* no storage */ }
    try { if (typeof localStorage !== "undefined" && localStorage) return localStorage; } catch (e) { /* no storage */ }
    return null;
  }

  function get(key) {
    var store = ls();
    if (!store) return null;
    try { return store.getItem(PREFIX + key); } catch (e) { return null; }
  }

  function set(key, value) {
    var store = ls();
    if (!store) return false;
    try { store.setItem(PREFIX + key, value); return true; } catch (e) { return false; }
  }

  function remove(key) {
    var store = ls();
    if (!store) return;
    try { store.removeItem(PREFIX + key); } catch (e) { /* no storage */ }
  }

  /** The first run starts when the first take goes up. Records the start once, returns its time in ms. */
  function begin(now) {
    var at = get("startedAt");
    if (at) return Number(at);
    var ms = now == null ? Date.now() : now;
    set("startedAt", String(ms));
    return ms;
  }

  /** When the first run started, in ms, or null when no take has gone up on this browser. */
  function startedAt() {
    var at = get("startedAt");
    return at ? Number(at) : null;
  }

  /** Whole seconds from the first take to `now` (one decimal), or null when the run never started. */
  function secondsSinceStart(now) {
    var at = startedAt();
    if (at == null) return null;
    var ms = now == null ? Date.now() : now;
    return Math.max(0, Math.round((ms - at) / 100) / 10);
  }

  /** Whether this step was already marked on this browser. */
  function seen(name) {
    return get("step." + name) === "1";
  }

  /** Marks a step and says whether this is its first time: the funnel counts each step once per browser. */
  function once(name) {
    if (seen(name)) return false;
    set("step." + name, "1");
    return true;
  }

  /** Clears every first-run mark (tests, and a fresh start). */
  function reset() {
    var store = ls();
    if (!store) return;
    try {
      var keys = [];
      for (var i = 0; i < store.length; i++) keys.push(store.key(i));
      keys.forEach(function (k) { if (k && k.indexOf(PREFIX) === 0) store.removeItem(k); });
    } catch (e) { remove("startedAt"); }
  }

  var api = { begin: begin, startedAt: startedAt, secondsSinceStart: secondsSinceStart, seen: seen, once: once, reset: reset };
  if (typeof window !== "undefined") window.NfFirstRun = api;
  if (typeof module !== "undefined" && module.exports) module.exports = api;
})();
