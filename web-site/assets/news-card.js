// news-card.js — the launch card for Write a song (docs/superpowers/specs/2026-12-09-write-a-song-news-card-design.md).
//
// One small card, once, at a quiet moment: the home page's visitors (loaded with data-auto, Try it goes to the tool page)
// and the web app's Home (app.js calls offer(), Try it opens the write view in place). Shown only while GET /api/music
// says Write a song is open, never over the cookie notice, the install nudge, an open chat or a dialog, never on the
// Write a song page, gone for good after Try it or the cross, at most three page views otherwise, and not after 31 Jan
// 2027. Plain script, no build step. Exposes window.NfNewsCard.
(function () {
  "use strict";

  var KEY = "nf.news.writeASong"; // {"done": bool, "views": n}, localStorage
  var MAX_VIEWS = 3;
  var SHOW_AFTER_MS = 6000;
  var ENDS_AT = Date.UTC(2027, 1, 1); // the first moment after 31 Jan 2027
  var PAGE = "/tools/write-a-song";

  function read(storage) {
    var none = { done: false, views: 0 };
    try {
      var raw = storage && storage.getItem(KEY);
      if (!raw) return none;
      var v = JSON.parse(raw);
      if (!v || typeof v !== "object") return none;
      return { done: v.done === true, views: typeof v.views === "number" && v.views > 0 ? Math.floor(v.views) : 0 };
    } catch (e) { return none; }
  }

  function write(storage, v) {
    try { storage.setItem(KEY, JSON.stringify(v)); } catch (e) { /* private mode: it may show again, up to the cap */ }
  }

  /** One more page view it was shown on. */
  function seen(storage) { var v = read(storage); write(storage, { done: v.done, views: v.views + 1 }); }

  /** Try it or the cross: never again on this browser. */
  function done(storage) { var v = read(storage); write(storage, { done: true, views: v.views }); }

  /** Whether this account has already made a song (only a signed-in answer can say). */
  function madeOne(home) {
    if (!home || !home.signedIn) return false;
    if (home.pro) return typeof home.songsLeft === "number" && typeof home.songsPerMonth === "number" && home.songsLeft < home.songsPerMonth;
    return home.trialSong === false;
  }

  /**
   * Whether the card should show now. env: { now (ms), home (GET /api/music, or null unread), stored (read()),
   * path (location.pathname), calm (nothing else floats and the cookie notice is answered) }.
   */
  function due(env) {
    if (!env.home || env.home.enabled !== true) return false;
    if (!env.calm) return false;
    if (env.now >= ENDS_AT) return false;
    var path = String(env.path || "").replace(/\/+$/, "");
    if (path === PAGE) return false;
    if (env.stored.done || env.stored.views >= MAX_VIEWS) return false;
    return !madeOne(env.home);
  }

  function words(home) {
    var pro = !!(home && home.signedIn && home.pro);
    var month = home && typeof home.songsPerMonth === "number" && home.songsPerMonth > 0 ? home.songsPerMonth : 10;
    return {
      title: "New: Write a song",
      body: "Give it your words or an idea. One voice sings it, and you get the solfa, staff and four parts. " +
        (pro ? month + " songs a month are part of your Pro." : "Your first song is free."),
      action: "Try it",
    };
  }

  var api = {
    KEY: KEY, MAX_VIEWS: MAX_VIEWS, SHOW_AFTER_MS: SHOW_AFTER_MS, ENDS_AT: ENDS_AT, PAGE: PAGE,
    read: read, seen: seen, done: done, madeOne: madeOne, due: due, words: words,
  };
  window.NfNewsCard = api;

  // ── Browser wiring: nothing below runs under node ────────────────────────
  if (typeof document === "undefined" || typeof window.addEventListener !== "function") return;

  var me = document.currentScript;
  var offered = false;

  function track(name) {
    try { if (typeof window.nfTrack === "function") window.nfTrack(name); } catch (e) { /* analytics off */ }
  }

  function store() {
    try { return window.localStorage; } catch (e) { return null; }
  }

  /** Nothing else floats: the cookie notice answered and gone, no install nudge, no open chat or dialog. */
  function calm() {
    try {
      if (window.NfConsent && typeof window.NfConsent.state === "function" && window.NfConsent.state() === "unset") return false;
      if (document.querySelector(".nf-consent, .nf-install, .nf-news, dialog[open]")) return false;
      if (window.NfIntercom && typeof window.NfIntercom.isOpen === "function" && window.NfIntercom.isOpen()) return false;
      return true;
    } catch (e) { return false; }
  }

  // The body's class tells the chat button (support.js, which watches classes) to step up over the card and back down.
  function remove(card) {
    if (!card || !card.parentNode) return;
    card.classList.add("nf-news-out");
    setTimeout(function () {
      if (card.parentNode) card.parentNode.removeChild(card);
      document.body.classList.remove("nf-news-on");
    }, 200);
  }

  function show(home, onTry) {
    var w = words(home);
    var card = document.createElement("div");
    card.className = "nf-news";
    card.setAttribute("role", "region");
    card.setAttribute("aria-label", w.title);
    card.innerHTML =
      '<span class="nf-news-mark" aria-hidden="true"><svg class="ic"><use href="/assets/icons.svg#i-music"/></svg></span>' +
      '<div class="nf-news-text"><p class="nf-news-title"></p><p class="nf-news-body"></p>' +
      '<button class="btn-primary nf-news-try" type="button"></button></div>' +
      '<button class="nf-news-close" type="button" aria-label="Dismiss">×</button>';
    card.querySelector(".nf-news-title").textContent = w.title;
    card.querySelector(".nf-news-body").textContent = w.body;
    card.querySelector(".nf-news-try").textContent = w.action;
    card.querySelector(".nf-news-try").addEventListener("click", function () {
      done(store());
      track("Write a song card: tap");
      remove(card);
      onTry();
    });
    card.querySelector(".nf-news-close").addEventListener("click", function () {
      done(store());
      track("Write a song card: hide");
      remove(card);
    });
    document.body.appendChild(card);
    document.body.classList.add("nf-news-on");
    seen(store());
    track("Write a song card: shown");
  }

  /**
   * Shows the card once on this page after SHOW_AFTER_MS, if it is still due then. opts: { home (GET /api/music),
   * onTry (what Try it does), stillOk (optional: the page's own word that the moment is still right) }.
   */
  api.offer = function (opts) {
    if (offered || !opts || !opts.home || opts.home.enabled !== true) return;
    offered = true;
    setTimeout(function () {
      if (opts.stillOk && !opts.stillOk()) return;
      var ok = due({ now: Date.now(), home: opts.home, stored: read(store()), path: location.pathname, calm: calm() });
      if (ok) show(opts.home, opts.onTry);
    }, SHOW_AFTER_MS);
  };

  // The home page: data-auto asks GET /api/music itself (anonymous), and Try it goes to the tool page.
  if (me && me.hasAttribute("data-auto") && window.fetch) {
    var base = location.hostname === "localhost" ? "http://localhost:5080" : "https://api.notefusion.studio";
    if (read(store()).done) return;
    fetch(base + "/api/music", { method: "GET", headers: { Accept: "application/json" }, credentials: "omit", cache: "no-store" })
      .then(function (r) { return r.ok ? r.json() : null; })
      .then(function (home) {
        if (!home) return;
        api.offer({ home: home, onTry: function () { location.href = PAGE + "?utm_source=site&utm_medium=news-card"; } });
      })
      .catch(function () { /* unread: no card */ });
  }
})();
