/* A change to the account's WhatsApp link, told once on each browser (GET /api/whatsapp/me's `lastChange`):
 * `{kind: "connected" | "replaced" | "disconnected", atUtc, number, previousNumber, by}`, the numbers masked by the API.
 *
 * `due` says whether this browser should show it: a kind it knows, newer than the last one shown here (`nf.web.waSeen`,
 * kept per account by `read`/`write`) and under a week old, so a new browser does not open on old news. `message` gives
 * the popup's words and whether it offers "Open WhatsApp". The mobile app keeps its own copy in
 * src/lib/whatsAppChange.ts, with the same tests.
 */
(function () {
  "use strict";

  var KEY = "nf.web.waSeen";
  var MAX_AGE_MS = 7 * 24 * 60 * 60 * 1000;
  var KINDS = ["connected", "replaced", "disconnected"];

  function atOf(change) {
    var t = change && typeof change.atUtc === "string" ? Date.parse(change.atUtc) : NaN;
    return isNaN(t) ? null : t;
  }

  /** Whether `change` should be shown, given the `atUtc` this browser last showed (or null) and the time now. */
  function due(change, seenAtUtc, nowMs) {
    if (!change || KINDS.indexOf(change.kind) === -1) return false;
    var at = atOf(change);
    if (at === null || nowMs - at > MAX_AGE_MS) return false;
    var seen = typeof seenAtUtc === "string" ? Date.parse(seenAtUtc) : NaN;
    return isNaN(seen) || at > seen;
  }

  /** The popup: its title, its words and whether it offers to open the chat. */
  function message(change) {
    var number = (change && change.number) || "your WhatsApp number";
    if (change && change.kind === "replaced") {
      return {
        title: "WhatsApp changed",
        text: "Your account now uses " + number + " instead of " + (change.previousNumber || "your old number") + ".",
        open: true,
      };
    }
    if (change && change.kind === "disconnected") {
      return {
        title: "WhatsApp disconnected",
        text: number + " is no longer connected to your NoteFusion account. Send \"link\" to NoteFusion on WhatsApp to connect it again.",
        open: false,
      };
    }
    return { title: "WhatsApp connected", text: "NoteFusion will answer " + number + ". Send a voice note to try it.", open: true };
  }

  /** The `atUtc` last shown to `owner` on this browser, from the stored value (null when none, or another account's). */
  function read(raw, owner) {
    try {
      var v = JSON.parse(raw || "null");
      return v && owner && v[owner] && typeof v[owner] === "string" ? v[owner] : null;
    } catch (_) { return null; }
  }

  /** The stored value with `atUtc` as the last shown to `owner`, other accounts on this browser kept (the newest 5). */
  function write(raw, owner, atUtc) {
    var v;
    try { v = JSON.parse(raw || "null"); } catch (_) { v = null; }
    if (!v || typeof v !== "object" || Array.isArray(v)) v = {};
    delete v[owner];
    var keys = Object.keys(v).slice(-4), out = {};
    keys.forEach(function (k) { out[k] = v[k]; });
    out[owner] = atUtc;
    return JSON.stringify(out);
  }

  window.NfWaChange = { due: due, message: message, read: read, write: write, KEY: KEY, MAX_AGE_MS: MAX_AGE_MS };
})();
