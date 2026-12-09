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

  /** Nothing left to show on this browser (said no, three views, or past the end): the API is not even asked. */
  function spent(stored, now) { return stored.done || stored.views >= MAX_VIEWS || now >= ENDS_AT; }

  /** Whether this browser keeps what it is told. One that cannot would show the card after every no, so it gets none. */
  function storable(storage) {
    if (!storage) return false;
    var probe = KEY + ".probe";
    try {
      storage.setItem(probe, "1");
      var kept = storage.getItem(probe) === "1";
      try { if (typeof storage.removeItem === "function") storage.removeItem(probe); } catch (e) { /* left behind */ }
      return kept;
    } catch (e) { return false; }
  }

  /** A browser signed in to the web app (it keeps nf.web.account): the home page leaves the card to /app, which knows the account. */
  function signedInHere(storage) {
    try { return !!(storage && storage.getItem("nf.web.account")); } catch (e) { return false; }
  }

  var api = {
    KEY: KEY, MAX_VIEWS: MAX_VIEWS, SHOW_AFTER_MS: SHOW_AFTER_MS, ENDS_AT: ENDS_AT, PAGE: PAGE,
    read: read, seen: seen, done: done, madeOne: madeOne, due: due, words: words,
    spent: spent, storable: storable, signedInHere: signedInHere,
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

  /**
   * Nothing else floats: the cookie notice answered and gone, no install nudge, no open chat, dialog or recorder. The card
   * itself does not count, so the same test tells a shown card when to step aside.
   */
  function calm() {
    try {
      if (window.NfConsent && typeof window.NfConsent.state === "function" && window.NfConsent.state() === "unset") return false;
      if (document.querySelector(".nf-consent, .nf-install, dialog[open]")) return false;
      if (document.documentElement.classList.contains("nf-rec-open")) return false;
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

  function show(home, onTry, stillOk) {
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
    // Once shown it keeps watching: a dialog, the recorder, the chat or another screen (stillOk) sends it away, unanswered,
    // so it never sits over them; it may come back on a later page view, within the three.
    if (typeof MutationObserver === "function") {
      var watch = new MutationObserver(function () {
        if (!card.parentNode || card.classList.contains("nf-news-out")) { watch.disconnect(); return; }
        if (!calm() || (stillOk && !stillOk())) { watch.disconnect(); remove(card); }
      });
      watch.observe(document.documentElement, { attributes: true, subtree: true, attributeFilter: ["class", "hidden", "open"] });
    }
  }

  /**
   * Shows the card once on this page after SHOW_AFTER_MS, if it is still due then. opts: { home (GET /api/music),
   * onTry (what Try it does), stillOk (optional: the page's own word that the moment is still right) }.
   */
  api.offer = function (opts) {
    if (offered || !opts || !opts.home || opts.home.enabled !== true || !storable(store())) return;
    offered = true;
    // The six seconds count only while the page is in sight: a tab left in the background spends no view.
    function wait() {
      if (!document.hidden) { setTimeout(fire, SHOW_AFTER_MS); return; }
      document.addEventListener("visibilitychange", function again() {
        if (document.hidden) return;
        document.removeEventListener("visibilitychange", again);
        setTimeout(fire, SHOW_AFTER_MS);
      });
    }
    function fire() {
      if (document.hidden) { wait(); return; }
      if (opts.stillOk && !opts.stillOk()) return;
      var ok = due({ now: Date.now(), home: opts.home, stored: read(store()), path: location.pathname, calm: calm() && !document.querySelector(".nf-news") });
      if (ok) show(opts.home, opts.onTry, opts.stillOk);
    }
    wait();
  };

  /** Whether /app need ask the API at all: not once the card is spent here or offered on this page. */
  api.worthAsking = function () { return !offered && storable(store()) && !spent(read(store()), Date.now()); };

  // The home page: data-auto asks GET /api/music itself (anonymous), and Try it goes to the tool page.
  if (me && me.hasAttribute("data-auto") && window.fetch) {
    var base = location.hostname === "localhost" ? "http://localhost:5080" : "https://api.notefusion.studio";
    if (spent(read(store()), Date.now()) || signedInHere(store()) || !storable(store())) return;
    fetch(base + "/api/music", { method: "GET", headers: { Accept: "application/json" }, credentials: "omit", cache: "no-store" })
      .then(function (r) { return r.ok ? r.json() : null; })
      .then(function (home) {
        if (!home) return;
        api.offer({ home: home, onTry: function () { location.href = PAGE + "?utm_source=site&utm_medium=news-card"; } });
      })
      .catch(function () { /* unread: no card */ });
  }
})();
