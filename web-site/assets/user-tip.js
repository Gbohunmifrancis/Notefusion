/* "Tips for you": Home's one suggestion card, chosen by the API from the account's own activity (GET /api/me/tip).
 *
 * This is what the client adds: which tip to draw, given what was put away on this browser. A tip's `key` names what it
 * is about (a job, a sheet, a week, a month); × or its action puts that key away, and it stays away until the API's tip
 * is about something else. The mobile app keeps its own copy in src/lib/userTip.ts, with the same tests.
 */
(function () {
  "use strict";

  /** Keys remembered: the newest of these; an older one could not come back by then. */
  var KEPT = 30;
  var TARGETS = ["record", "sheet", "practice", "library"];

  /** The tip to draw, or null: tips off, none to give, one this client cannot act on, or one already put away. */
  function shown(state, away) {
    var tip = state && state.enabled ? state.tip : null;
    if (!tip || !tip.key || !tip.title || TARGETS.indexOf(tip.target) < 0) return null;
    if (tip.target === "sheet" && !tip.sheetId) return null;
    return (away || []).indexOf(tip.key) >= 0 ? null : tip;
  }

  /** `away` with `key` put away, newest last, at most KEPT. */
  function putAway(away, key) {
    var list = (away || []).filter(function (k) { return k !== key; });
    list.push(key);
    return list.slice(-KEPT);
  }

  /** What was put away, as stored for `owner` (the account's id): another account's list is not this one's. */
  function read(json, owner) {
    try {
      var v = JSON.parse(json || "null");
      return v && v.owner === owner && Array.isArray(v.keys) ? v.keys.filter(function (k) { return typeof k === "string"; }).slice(-KEPT) : [];
    } catch (_) { return []; }
  }

  function write(away, owner) { return JSON.stringify({ owner: owner, keys: (away || []).slice(-KEPT) }); }

  window.NfUserTip = { shown: shown, putAway: putAway, read: read, write: write, KEPT: KEPT, TARGETS: TARGETS };
})();
