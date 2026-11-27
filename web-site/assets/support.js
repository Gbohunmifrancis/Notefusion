/* Support chat: Intercom's Messenger (app fvbeyeg4) on every page of the website and the web app, in place of our own
 * chat. A visitor chats anonymously. A signed-in person (the web app's token in nf.web.tokens and the account it last
 * read in nf.web.account, the same browser storage on the site's pages and /app) is told to Intercom by their account:
 * user_id, name, email and created_at (seconds), and, once the Messenger secret is set on the API, a signed token
 * (GET /api/support/intercom, intercom_user_jwt) so nobody can open the chat as someone else.
 *
 * Intercom's script (widget.intercom.io) is fetched after the page has loaded, so it never holds up the page. The
 * launcher stays above the web app's tab bar and the blog's mini player, and steps aside where our own chat's button
 * did: the piano keys and a quick game on a phone. /app?support=1 (an answer's notification, Notes' "Chat with us")
 * opens the Messenger. window.NfIntercom: identify() after a sign-in, signedOut() after a sign-out, open(), and the
 * pure settingsFor() for the tests (web-site/tests/support.test.mjs).
 */
(function () {
  "use strict";

  var APP_ID = "fvbeyeg4";
  var API = typeof location !== "undefined" && (location.hostname === "localhost" || location.hostname === "127.0.0.1")
    ? "http://localhost:5080" : "https://api.notefusion.studio";
  var TOKENS_KEY = "nf.web.tokens", ACCOUNT_KEY = "nf.web.account";

  // ── Pure helpers ─────────────────────────────────────────────────────────────────────────────────────────────────
  /** The token's claims, or null. */
  function claimsOf(token, decode) {
    try { return JSON.parse(decode(String(token).split(".")[1].replace(/-/g, "+").replace(/_/g, "/"))); }
    catch (e) { return null; }
  }

  /**
   * The Messenger's settings: the app alone for a visitor, and for a signed-in person their account, but only when the
   * kept account is the token's own (a stale copy of someone else's is never sent). created_at is in seconds.
   */
  function settingsFor(tokens, kept, decode) {
    var settings = { api_base: "https://api-iam.intercom.io", app_id: APP_ID };
    var claims = tokens && tokens.accessToken ? claimsOf(tokens.accessToken, decode) : null;
    var me = kept && kept.me;
    if (!claims || !me || String(claims.sub || "").toLowerCase() !== String(me.id || "").toLowerCase()) return settings;
    settings.user_id = String(me.id);
    if (me.fullName) settings.name = me.fullName;
    if (me.email) settings.email = me.email;
    var made = Date.parse(me.createdAtUtc || me.createdAt || "");
    if (!isNaN(made)) settings.created_at = Math.floor(made / 1000);
    return settings;
  }

  /** Whether the token is good for another minute. */
  function live(tokens, nowMs, decode) {
    var c = tokens && tokens.accessToken ? claimsOf(tokens.accessToken, decode) : null;
    return !!(c && c.exp && c.exp * 1000 > nowMs + 60000);
  }

  var api = { settingsFor: settingsFor, live: live };
  if (typeof window === "undefined") { if (typeof module !== "undefined") module.exports = api; return; }
  window.NfIntercom = api;

  // ── The Messenger ────────────────────────────────────────────────────────────────────────────────────────────────
  function read(key) { try { return JSON.parse(localStorage.getItem(key) || "null"); } catch (e) { return null; } }
  function decode(s) { return decodeURIComponent(escape(atob(s))); }

  // Intercom's own queue, so calls made before its script arrives are kept and run once it has.
  var ic = function () { ic.c(arguments); };
  ic.q = [];
  ic.c = function (args) { ic.q.push(args); };
  if (typeof window.Intercom !== "function") window.Intercom = ic;

  var bootedAs = undefined;   // the user_id the Messenger was started for (null: a visitor)
  var launcher = { padding: 20, hidden: false };

  /** The signed token for this person, when the API has a secret; the page goes on without it otherwise. */
  function signed(tokens) {
    if (!live(tokens, Date.now(), decode)) return Promise.resolve(null);
    return fetch(API + "/api/support/intercom", { headers: { Authorization: "Bearer " + tokens.accessToken } })
      .then(function (r) { return r.ok ? r.json() : null; })
      .then(function (d) { return d && d.jwt ? d.jwt : null; })
      .catch(function () { return null; });
  }

  /** Starts the Messenger for whoever this browser holds, again if that changed. */
  function boot() {
    var tokens = read(TOKENS_KEY);
    var renew = !live(tokens, Date.now(), decode) && tokens && tokens.refreshToken && window.NfSession
      ? window.NfSession.renew().then(function () { return read(TOKENS_KEY); }, function () { return tokens; })
      : Promise.resolve(tokens);
    return renew.then(function (t) {
      var settings = settingsFor(t, read(ACCOUNT_KEY), decode);
      var who = settings.user_id || null;
      if (bootedAs === who) return;
      return (who ? signed(t) : Promise.resolve(null)).then(function (jwt) {
        if (jwt) {
          // With a signed token, the token carries the id and email.
          delete settings.user_id;
          delete settings.email;
          settings.intercom_user_jwt = jwt;
        }
        settings.vertical_padding = launcher.padding;
        settings.hide_default_launcher = launcher.hidden;
        if (bootedAs !== undefined) window.Intercom("shutdown");
        window.intercomSettings = settings;
        window.Intercom("boot", settings);
        bootedAs = who;
      });
    });
  }

  function load() {
    if (document.querySelector("script[data-nf-intercom]")) return;
    var s = document.createElement("script");
    s.async = true;
    s.src = "https://widget.intercom.io/widget/" + APP_ID;
    s.setAttribute("data-nf-intercom", "");
    document.head.appendChild(s);
  }

  /** Above the web app's tab bar and the blog's mini player; out of the way of the keys and a game on a phone. */
  function place() {
    var lift = 20;
    var bars = document.querySelectorAll(".tabbar, .mini-player");
    for (var i = 0; i < bars.length; i++) {
      var r = bars[i].getBoundingClientRect();
      if (r.height > 0 && getComputedStyle(bars[i]).position === "fixed" && r.bottom >= window.innerHeight - 2) lift = Math.max(lift, r.height + 16);
    }
    var b = document.body;
    var hidden = window.innerWidth <= 640 && !!b && (b.classList.contains("nf-at-keys") || b.classList.contains("nf-in-game"));
    if (lift === launcher.padding && hidden === launcher.hidden) return;
    launcher.padding = lift;
    launcher.hidden = hidden;
    if (bootedAs !== undefined) window.Intercom("update", { vertical_padding: lift, hide_default_launcher: hidden });
  }
  var placing = false;
  function placeSoon() {
    if (placing) return;
    placing = true;
    requestAnimationFrame(function () { placing = false; place(); });
  }

  api.identify = function () { return boot(); };
  api.signedOut = function () { bootedAs = bootedAs === undefined ? undefined : "?"; return boot(); };
  api.open = function () { window.Intercom("showNewMessage"); };

  function start() {
    place();
    window.addEventListener("resize", placeSoon);
    new MutationObserver(placeSoon).observe(document.documentElement, { attributes: true, subtree: true, attributeFilter: ["class", "hidden"] });
    boot().then(function () {
      if (/[?&]support=1(&|$)/.test(location.search)) window.Intercom("show");
    });
    load();
  }
  if (document.readyState === "complete") start(); else window.addEventListener("load", start);
})();
