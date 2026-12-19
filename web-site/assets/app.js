/* NoteFusion Web: sign in, paste a link, read the sheet, download it on Pro.
 *
 * Plain script, no build step, like the rest of this site. Talks to the C# API only —
 * never to the Python worker — with a bearer token kept in localStorage and one silent
 * refresh-and-retry on a 401, the same way web-admin's client does it.
 */
(function () {
  "use strict";

  var API =
    window.location.hostname === "localhost" || window.location.hostname === "127.0.0.1"
      ? "http://localhost:5080"
      : "https://api.notefusion.studio";
  var TOKENS_KEY = "nf.web.tokens";
  var DEVICE_KEY = "nf.web.device";

  /** The browser's opaque id, sent as X-Device-Id so the free preview is metered per browser. */
  function deviceId() {
    try {
      var id = localStorage.getItem(DEVICE_KEY);
      if (!id) { id = (window.crypto && crypto.randomUUID) ? crypto.randomUUID() : String(Date.now()) + Math.random().toString(16).slice(2); localStorage.setItem(DEVICE_KEY, id); }
      return id;
    } catch (e) { return "anonymous"; }
  }
  /** The browser's IANA time zone, sent as X-Time-Zone so practice days (streaks, the daily drill) are the singer's own. */
  var TIME_ZONE = (function () { try { return Intl.DateTimeFormat().resolvedOptions().timeZone || ""; } catch (e) { return ""; } })();
  /** The headers every API call carries: the device, and the time zone when the browser names one. */
  function baseHeaders() {
    var h = { "X-Device-Id": deviceId() };
    if (TIME_ZONE) h["X-Time-Zone"] = TIME_ZONE;
    return h;
  }

  // ── Session ──────────────────────────────────────────────────────────────
  function tokens() {
    try { return JSON.parse(localStorage.getItem(TOKENS_KEY) || "null"); } catch (e) { return null; }
  }
  function saveTokens(t) { try { localStorage.setItem(TOKENS_KEY, JSON.stringify(t)); } catch (e) { /* private mode */ } }
  /** First-party analytics (assets/track.js): the action shows on the admin dashboard against this account. */
  function track(name, detail) { try { if (window.nfTrack) window.nfTrack(name, detail); } catch (e) { /* never in the way */ } }
  /** For the step right before leaving the page: sent at once, and waited on briefly (see track.js). */
  function trackNow(name, detail) {
    try { if (window.nfTrackNow) return window.nfTrackNow(name, detail); } catch (e) { /* never in the way */ }
    return Promise.resolve();
  }
  /** The first run's funnel (assets/first-run.js): each step counted once per browser, read where every
   * other web event is read. `firstRunBegin` runs when the first take goes up; `firstRunStep` only
   * counts when a run began, so a veteran on a fresh browser is never counted as new. */
  function firstRunBegin() {
    var F = window.NfFirstRun; if (!F) return;
    F.begin(); if (F.once("started")) track("First run: started");
  }
  function firstRunStep(name, detail) {
    var F = window.NfFirstRun; if (!F || F.startedAt() == null) return;
    if (F.once(name)) track("First run: " + name, detail);
  }
  function clearTokens() { try { localStorage.removeItem(TOKENS_KEY); } catch (e) { /* ignore */ } dropAccount(); }

  // ── The account as last seen ─────────────────────────────────────────────
  // /api/me and the subscription as the server last gave them, kept so the next visit paints the shell (name, photo,
  // plan, what is left) at once instead of a skeleton while both are asked again (boot). For the eye only: it is
  // never written from a copy, it is the stored session's own account or it is not used (the token's `sub`), and it
  // goes with the session (clearTokens).
  var ACCOUNT_KEY = "nf.web.account";
  function tokenUser() {
    try { return String(JSON.parse(atob(tokens().accessToken.split(".")[1].replace(/-/g, "+").replace(/_/g, "/"))).sub || "").toLowerCase() || null; }
    catch (e) { return null; }
  }
  function keptAccount() {
    try {
      var k = JSON.parse(localStorage.getItem(ACCOUNT_KEY) || "null"), id = tokenUser();
      return k && k.me && k.sub && id && String(k.me.id || "").toLowerCase() === id ? k : null;
    } catch (e) { return null; }
  }
  // The support chat (support.js, Intercom's Messenger) is told who is signed in, and when they sign out.
  function keepAccount(me, sub) {
    try { localStorage.setItem(ACCOUNT_KEY, JSON.stringify({ me: me, sub: sub })); } catch (e) { /* private mode */ }
    if (window.NfIntercom && window.NfIntercom.identify) window.NfIntercom.identify();
  }
  function dropAccount() {
    try { localStorage.removeItem(ACCOUNT_KEY); } catch (e) { /* ignore */ }
    if (window.NfIntercom && window.NfIntercom.signedOut) window.NfIntercom.signedOut();
  }

  function ApiError(status, body) {
    this.status = status;
    this.code = (body && body.code) || "UNKNOWN";
    this.message = friendlyMessage(status, this.code, body && body.message);
    this.details = (body && body.details) || null;
    lastFailure = { code: failCode(this), at: Date.now() };
  }
  /** The last API failure, so an error put on screen a moment later is counted with its code. */
  var lastFailure = null;
  /** A failure as the analytics detail carries it: the API's code and status, "network", or "error"; never its words. */
  function failCode(err) {
    if (!(err instanceof ApiError)) return "error";
    return err.status ? err.code + " (HTTP " + err.status + ")" : "network";
  }
  /** An error put on screen: counted by where it showed and the API's code just behind it, never what it said. */
  function trackShown(where) {
    var recent = lastFailure && Date.now() - lastFailure.at < 3000 ? lastFailure.code : null;
    track("Error shown", where + (recent ? " · " + recent : ""));
  }
  /**
   * What a person reads when something fails. The API's own messages for expected failures are
   * written for people and pass through; anything else (a server fault, a provider's reply, a
   * database or stack trace, a bare status) becomes a plain sentence. The console keeps the detail.
   */
  var TECHNICAL = /\b(exception|stack|sql|npgsql|postgres|database|db context|entity framework|null reference|object reference|timeout expired|returned \d{3}|status code|http \d{3}|\d{3} \(|bachs|paystack|flutterwave|squad|stripe|resend|traceback|internal server|[A-Z]{3,}_[A-Z_]{3,})/i;
  function friendlyMessage(status, code, message) {
    if (status === 0 || status === undefined) return "We couldn't reach NoteFusion. Check your connection and try again.";
    if (status === 401) return message && !TECHNICAL.test(message) ? message : "Please sign in again to continue.";
    if (status === 429) return "That's a lot of requests at once. Wait a moment and try again.";
    if (!message || status >= 500 || TECHNICAL.test(message)) {
      try { if (message) console.warn("[notefusion]", status, code, message); } catch (e) { /* ignore */ }
      if (/^BILLING_/.test(code || "")) return "We couldn't open the payment page just now. Please try again in a minute.";
      return "Something went wrong on our side. Please try again in a moment.";
    }
    return message;
  }

  var refreshing = null;
  /**
   * Swaps the refresh token for a new pair. Only the API saying no (400/401) ends the session, and
   * then only if no other tab has rotated the token meanwhile: that tab's new pair is used instead.
   * A network failure, a 5xx or a 429 says nothing about the token, so it is kept for the next try
   * and the request fails with a plain connection line. Rejects with status 401 when the session is over.
   */
  function refresh() {
    if (refreshing) return refreshing;
    var t = tokens();
    if (!t || !t.refreshToken) return Promise.reject(new ApiError(401, null));
    var sent = t.refreshToken;
    refreshing = fetch(API + "/api/auth/refresh", {
      method: "POST", headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ refreshToken: sent })
    }).catch(function () { throw new ApiError(0, null); }).then(function (r) {
      if (r.status === 400 || r.status === 401) {
        var latest = tokens();
        if (latest && latest.refreshToken && latest.refreshToken !== sent) return latest;
        throw new ApiError(401, null);
      }
      if (!r.ok) throw new ApiError(r.status === 429 ? 429 : 0, null);
      return r.json().catch(function () { throw new ApiError(0, null); }).then(function (pair) {
        saveTokens({ accessToken: pair.accessToken, refreshToken: pair.refreshToken });
        return pair;
      });
    }).finally(function () { refreshing = null; });
    return refreshing;
  }
  // The support chat (support.js) asks for its signed identity only with a token that is still good, and an access
  // token lasts minutes: it asks here for a new one rather than refresh by itself, so the single-use refresh token is
  // never spent twice at once. It never ends the session: that is this file's call, on its own next request.
  window.NfSession = { renew: function () { return refresh(); } };

  /** After a refresh that failed: the session ends only when the API refused the token. */
  function refreshFailed(err) {
    if (err && err.status === 401) sessionEnded();
    throw err instanceof ApiError ? err : new ApiError(0, null);
  }

  function request(path, opts) {
    opts = opts || {};
    function send() {
      var headers = baseHeaders();
      var body;
      if (opts.form) { body = opts.form; }
      else if (opts.body !== undefined) { headers["Content-Type"] = "application/json"; body = JSON.stringify(opts.body); }
      if (!opts.anonymous) {
        var t = tokens();
        if (t && t.accessToken) headers.Authorization = "Bearer " + t.accessToken;
      }
      if ((path.indexOf("/api/auth/") === 0 || path.indexOf("/api/admin/") === 0) && window.NfClientDevice) {
        var cd = window.NfClientDevice.header();
        if (cd) headers["X-Client-Device"] = cd;
      }
      // keepalive: a request that must reach the API even if the page is being left (a deferred delete).
      return fetch(API + path, { method: opts.method || "GET", headers: headers, body: body, keepalive: !!opts.keepalive })
        .catch(function () { throw new ApiError(0, null); });
    }
    return send().then(function (r) {
      if (r.status === 401 && !opts.anonymous) {
        return refresh().then(send, refreshFailed);
      }
      return r;
    }).then(function (r) {
      if (r.status === 204) return null;
      return r.text().then(function (text) {
        var parsed = null;
        try { parsed = text ? JSON.parse(text) : null; } catch (e) { parsed = null; }
        if (!r.ok) throw new ApiError(r.status, parsed);
        return parsed;
      });
    });
  }
  /**
   * A text/event-stream GET (Notes' conversation stream): the same headers as request() and its one refresh-and-retry on a
   * 401; the Response is handed back for the caller to read, `signal` to let it go.
   */
  function openEventStream(path, signal) {
    function send() {
      var headers = baseHeaders(), t = tokens();
      headers.Accept = "text/event-stream";
      if (t && t.accessToken) headers.Authorization = "Bearer " + t.accessToken;
      return fetch(API + path, { headers: headers, signal: signal, cache: "no-store" });
    }
    return send().then(function (r) { return r.status === 401 ? refresh().then(send, refreshFailed) : r; });
  }
  /** A GET of bytes rather than JSON (a song's backing): the same headers, token refresh and ApiError as request(). */
  function requestBytes(path) {
    function send() {
      var headers = baseHeaders(), t = tokens();
      if (t && t.accessToken) headers.Authorization = "Bearer " + t.accessToken;
      return fetch(API + path, { headers: headers }).catch(function () { throw new ApiError(0, null); });
    }
    return send().then(function (r) {
      return r.status === 401 ? refresh().then(send, refreshFailed) : r;
    }).then(function (r) {
      if (r.ok) return r.arrayBuffer();
      return r.json().catch(function () { return null; }).then(function (body) { throw new ApiError(r.status, body); });
    });
  }

  /**
   * A multipart upload that reports how much of it has gone up: fetch cannot, so this one request
   * goes over XMLHttpRequest. Same headers, same 401 refresh-and-retry and the same ApiError as
   * request(); opts.onProgress(fraction) is called as the bytes leave.
   */
  var uploadsInFlight = 0; // the page asks before closing while one is still sending (beforeunload, below)
  function upload(path, form, opts) {
    opts = opts || {};
    function send() {
      return new Promise(function (resolve, reject) {
        var xhr = new XMLHttpRequest();
        uploadsInFlight++;
        // A connection that stops moving gives up after 45 s of no progress instead of hanging on one percentage.
        var lastMove = Date.now(), watch = setInterval(function () { if (Date.now() - lastMove > 45000) xhr.abort(); }, 5000);
        xhr.addEventListener("loadend", function () { uploadsInFlight--; clearInterval(watch); });
        if (xhr.upload) {
          xhr.upload.addEventListener("progress", function () { lastMove = Date.now(); });
          xhr.upload.addEventListener("load", function () { clearInterval(watch); });
        }
        xhr.open("POST", API + path);
        var base = baseHeaders();
        Object.keys(base).forEach(function (k) { xhr.setRequestHeader(k, base[k]); });
        if (!opts.anonymous) {
          var t = tokens();
          if (t && t.accessToken) xhr.setRequestHeader("Authorization", "Bearer " + t.accessToken);
        }
        if (opts.headers) Object.keys(opts.headers).forEach(function (k) { xhr.setRequestHeader(k, opts.headers[k]); });
        if (opts.onProgress && xhr.upload) {
          xhr.upload.addEventListener("progress", function (e) { if (e.lengthComputable && e.total > 0) opts.onProgress(Math.min(1, e.loaded / e.total)); });
          xhr.upload.addEventListener("load", function () { opts.onProgress(1); });
        }
        xhr.onerror = xhr.onabort = xhr.ontimeout = function () { reject(new ApiError(0, null)); };
        xhr.onload = function () { resolve({ status: xhr.status, text: xhr.responseText || "" }); };
        xhr.send(form);
      });
    }
    return send().then(function (r) {
      if (r.status === 401 && !opts.anonymous) {
        return refresh().then(send, refreshFailed);
      }
      return r;
    }).then(function (r) {
      if (r.status === 204) return null;
      var parsed = null;
      try { parsed = r.text ? JSON.parse(r.text) : null; } catch (e) { parsed = null; }
      if (r.status < 200 || r.status >= 300) throw new ApiError(r.status, parsed);
      return parsed;
    });
  }

  // ── DOM helpers ──────────────────────────────────────────────────────────
  function $(id) { return document.getElementById(id); }
  function show(el) { el.classList.remove("hidden"); }
  function hide(el) { el.classList.add("hidden"); }
  /** How the page scrolls to something: smoothly, unless the device asks for less motion (then it jumps). */
  function glide() { return window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches ? "auto" : "smooth"; }
  function alertIn(el, kind, text) {
    if (kind === "danger") trackShown(el.id || "alert");
    el.className = "alert alert-" + kind;
    el.textContent = text;
    show(el);
  }
  function download(name, blob) {
    var a = document.createElement("a");
    a.href = URL.createObjectURL(blob);
    a.download = name;
    document.body.appendChild(a);
    a.click();
    setTimeout(function () { URL.revokeObjectURL(a.href); a.remove(); }, 1000);
  }
  function base64ToBytes(b64) {
    var bin = atob(b64), out = new Uint8Array(bin.length);
    for (var i = 0; i < bin.length; i++) out[i] = bin.charCodeAt(i);
    return out;
  }
  /** A button's content: an icon from the page's sprite and a label. */
  function label(btn, icon, text) { btn.innerHTML = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-' + icon + '"/></svg>' + text; }
  function initial(name) { return (name || "?").trim().charAt(0).toUpperCase() || "?"; }
  /** "Good morning, Francis" — the time of day, and the first name when there is one. */
  function greeting(name) {
    var h = new Date().getHours();
    var part = h < 12 ? "Good morning" : h < 17 ? "Good afternoon" : "Good evening";
    var first = (name || "").trim().split(/\s+/)[0];
    return first ? part + ", " + first : part;
  }
  /**
   * The account's photo, or the initial of the name when there is none. The initial and the brand
   * gradient stay until the photo has actually loaded, so a link that fails never leaves an empty
   * circle; the latest call wins if an earlier photo finishes loading after it.
   */
  function setAvatar(el, who) {
    var url = (who && who.profilePictureUrl) || "";
    el.textContent = initial(who && (who.fullName || who.email));
    if (url && el.dataset.photo === url && el.classList.contains("has-img")) return;
    el.dataset.photo = url;
    el.style.backgroundImage = "";
    el.classList.remove("has-img");
    if (!url) return;
    var img = new Image();
    img.onload = function () {
      if (el.dataset.photo !== url) return;
      el.style.backgroundImage = 'url("' + url + '")';
      el.classList.add("has-img");
    };
    img.src = url;
  }
  function safeName(text) { return (text || "notefusion").replace(/[^\w\- ]+/g, "").trim().replace(/\s+/g, "-").slice(0, 60) || "notefusion"; }

  // ── Sounds: short synthesised cues for the moments that matter ───────────
  var SOUNDS_KEY = "nf.web.sounds";
  var sfx = {
    ctx: null,
    enabled: function () { try { return localStorage.getItem(SOUNDS_KEY) !== "off"; } catch (e) { return true; } },
    set: function (on) { try { localStorage.setItem(SOUNDS_KEY, on ? "on" : "off"); } catch (e) { /* private mode */ } renderSoundsMenu(); },
    tone: function (freq, at, dur, gain, type) {
      var o = this.ctx.createOscillator(), g = this.ctx.createGain();
      o.type = type || "sine"; o.frequency.setValueAtTime(freq, at);
      g.gain.setValueAtTime(0.0001, at);
      g.gain.exponentialRampToValueAtTime(gain || 0.12, at + 0.012);
      g.gain.exponentialRampToValueAtTime(0.0001, at + dur);
      o.connect(g); g.connect(this.ctx.destination); o.start(at); o.stop(at + dur + 0.02);
    },
    play: function (name) {
      if (!this.enabled()) return;
      try {
        var AC = window.AudioContext || window.webkitAudioContext;
        if (!AC) return;
        this.ctx = this.ctx || new AC();
        if (this.ctx.state === "suspended") this.ctx.resume();
        var t = this.ctx.currentTime + 0.01, s = this;
        ({
          start: function () { s.tone(523, t, 0.12); s.tone(659, t + 0.12, 0.16); },
          stop: function () { s.tone(659, t, 0.12); s.tone(523, t + 0.12, 0.18); },
          ready: function () { s.tone(523, t, 0.14); s.tone(659, t + 0.13, 0.14); s.tone(784, t + 0.26, 0.3); },
          saved: function () { s.tone(880, t, 0.22, 0.1); },
          error: function () { s.tone(220, t, 0.25, 0.1, "triangle"); }
        })[name]();
      } catch (e) { /* a sound is a nicety */ }
    },
    /** Makes (or wakes) the context from a click, whatever the switch says, so a cue can play later from a hidden tab. */
    prime: function () {
      try {
        var AC = window.AudioContext || window.webkitAudioContext;
        if (!AC) return;
        this.ctx = this.ctx || new AC();
        if (this.ctx.state === "suspended") this.ctx.resume();
      } catch (e) { /* a sound is a nicety */ }
    }
  };
  /** The account menu's switch and the settings page's switch say the same thing. */
  function renderSoundsMenu() {
    var on = String(sfx.enabled());
    $("menu-sounds").setAttribute("aria-checked", on);
    $("acct-sounds").setAttribute("aria-checked", on);
  }
  function toggleSounds() { sfx.set(!sfx.enabled()); if (sfx.enabled()) sfx.play("saved"); }
  $("menu-sounds").addEventListener("click", toggleSounds);
  $("acct-sounds").addEventListener("click", toggleSounds);

  // ── The chat button (assets/support.js): shown or hidden on this browser ──
  function renderChatSwitch() {
    var ic = window.NfIntercom;
    $("acct-chat").setAttribute("aria-checked", String(!ic || !ic.buttonShown || ic.buttonShown()));
  }
  $("acct-chat").addEventListener("click", function () {
    var ic = window.NfIntercom;
    if (!ic || !ic.setButton) return;
    var on = !ic.buttonShown();
    ic.setButton(on);
    track(on ? "Chat button: shown" : "Chat button: hidden");
    renderChatSwitch();
  });

  /** An iPhone or iPad (iPadOS says it is a Mac, but has a touch screen): the Android app is never offered there. */
  function appleMobile() {
    var ua = navigator.userAgent || "";
    return /iPhone|iPad|iPod/.test(ua) || (/Macintosh/.test(ua) && (navigator.maxTouchPoints || 0) > 1);
  }
  if (appleMobile()) hide($("acct-app"));

  // ── Theme: Light (the default), Dark, or the same as the device, remembered on this browser ──
  // (the page head applies it before paint)
  var THEME_KEY = "nf.web.theme";
  var darkQuery = window.matchMedia ? window.matchMedia("(prefers-color-scheme: dark)") : null;
  function themePref() {
    var p = null;
    try { p = localStorage.getItem(THEME_KEY); } catch (e) { /* private mode */ }
    return p === "dark" || p === "system" ? p : "light";
  }
  function isDark() { return document.documentElement.getAttribute("data-theme") === "dark"; }
  function applyTheme() {
    var pref = themePref(), next = pref === "system" ? (darkQuery && darkQuery.matches ? "dark" : "light") : pref;
    var root = document.documentElement;
    if (root.getAttribute("data-theme") !== next) {
      // Every colour transition would fire at once and smear the switch: off for the swap, back after a frame.
      var stop = document.createElement("style");
      stop.textContent = "*,*::before,*::after{transition:none!important}";
      document.head.appendChild(stop);
      root.setAttribute("data-theme", next);
      void root.offsetHeight;
      requestAnimationFrame(function () { requestAnimationFrame(function () { stop.remove(); }); });
    }
    var dark = next === "dark";
    var meta = document.querySelector('meta[name="theme-color"]'); if (meta) meta.setAttribute("content", dark ? "#07090E" : "#F4F7FC");
    document.querySelectorAll("[data-theme-pref]").forEach(function (b) {
      var on = b.dataset.themePref === pref;
      b.classList.toggle("on", on); b.setAttribute("aria-checked", String(on));
    });
    var t = $("auth-theme");
    t.innerHTML = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-' + (dark ? "sun" : "moon") + '"/></svg>';
    t.setAttribute("aria-label", dark ? "Switch to light mode" : "Switch to dark mode");
  }
  function setThemePref(pref) {
    var wasDark = isDark();
    try { localStorage.setItem(THEME_KEY, pref); } catch (e) { /* private mode */ }
    applyTheme();
    if (isDark() !== wasDark) track(isDark() ? "Dark mode on" : "Dark mode off");
  }
  document.querySelectorAll("[data-theme-pref]").forEach(function (b) {
    b.addEventListener("click", function (e) { e.stopPropagation(); setThemePref(b.dataset.themePref); });
  });
  $("auth-theme").addEventListener("click", function () { setThemePref(isDark() ? "light" : "dark"); });
  // Following the device: a change there (sunset, a settings switch) follows here too.
  if (darkQuery) {
    var onDeviceTheme = function () { if (themePref() === "system") applyTheme(); };
    darkQuery.addEventListener ? darkQuery.addEventListener("change", onDeviceTheme) : darkQuery.addListener(onDeviceTheme);
  }
  applyTheme();
  renderSoundsMenu();

  // ── State ────────────────────────────────────────────────────────────────
  var me = null;          // { fullName, email }
  var sub = null;         // SubscriptionDto
  var accountFresh = false; // me and sub are the server's answer, not the copy kept from the last visit (boot)
  var current = null;     // { jobId, kind, source, result, savedId, shareToken, semitones }
  var follow = null;      // the job being followed: its event stream and timers (see "Following a job")
  var osmd = null;
  var C = window.NfChoir;
  var N = window.NfChords;
  var H = window.NfHymnbook;
  var P = window.NfParts;
  var NF = window.NfNotify;
  var guest = false;      // a visitor with a preview and no account
  var previewId = new URLSearchParams(location.search).get("preview");
  var sampleAsked = new URLSearchParams(location.search).get("sample") === "amazing-grace";
  var player = null;      // the rehearsal player, made once the first result shows
  var hymnCells = [];     // solfa cells of the hymn layout, for the playback cursor
  var epoch = 0;          // bumped when the work on screen is dropped, so late replies are ignored
  var submitting = false; // an upload is on its way: a second drop or take waits for it
  var checkingLong = false; // a long recording's length is being read: a second drop or take waits for it
  var transposing = false;
  var choir = null;       // ChoirDto: the choir this account directs or sings in, once asked for

  // ── A choir invite: /app?join=CODE ───────────────────────────────────────
  // Kept across the sign-in (or the sign-up and its emailed code) so the join happens once signed in.
  var JOIN_KEY = "nf.web.join", JOIN_TTL = 24 * 60 * 60 * 1000;
  (function rememberInvite() {
    var code = new URLSearchParams(location.search).get("join");
    if (!code) return;
    try { localStorage.setItem(JOIN_KEY, JSON.stringify({ code: code.slice(0, 40), at: Date.now() })); } catch (e) { /* private mode: the join field still works */ }
  })();
  function pendingJoin() {
    try {
      var p = JSON.parse(localStorage.getItem(JOIN_KEY) || "null");
      return p && p.code && Date.now() - p.at < JOIN_TTL ? String(p.code) : null;
    } catch (e) { return null; }
  }
  function clearJoin() { try { localStorage.removeItem(JOIN_KEY); } catch (e) { /* ignore */ } }
  /** The address a director shares: the web app signs the singer in (or up), then joins them. */
  function inviteUrl(code) { return "https://notefusion.studio/app?join=" + encodeURIComponent(code); }

  // ── A referral invite: /app?ref=CODE ────────────────────────────────────
  // Kept for a month across the sign-in (or the sign-up and its emailed code) so the singer who
  // shared it is credited once the new account signs up. The code is public by design; the
  // server still checks it, and an unknown one signs up exactly as if none had been given.
  // assets/referral.js (window.NfReferral) holds the rules; this is the remembering.
  var REF = window.NfReferral;
  (function rememberReferral() {
    if (!REF) return;
    var code = REF.fromUrl(location.href);
    if (!code) return;
    REF.store(localStorage, code, Date.now());
    dropParam("ref");
    // ?ref= is a campaign tag too (?ref=whatsapp): a value that is no one's code is forgotten, so it is never kept a
    // month or filled in on the sign-up form. Asked once the script has loaded (request's settings are below).
    setTimeout(function () {
      request("/api/referrals/validate?code=" + encodeURIComponent(code), { anonymous: true })
        .then(function (v) { if (v && v.valid === false && pendingReferral() === code) clearReferral(); }, function () { /* kept; the server checks it at sign-up */ });
    }, 0);
  })();
  function pendingReferral() {
    if (!REF) return null;
    try { var p = REF.readStored(localStorage.getItem(REF.KEY), Date.now()); return p ? p.code : null; }
    catch (e) { return null; }
  }
  function clearReferral() { if (REF) REF.clearStored(localStorage); }
  /** The invite link a singer shares: the website, where a singer without the app lands. */
  function referralUrl(code) { return REF ? REF.inviteUrl(code) : "https://notefusion.studio/app?ref=" + code; }

  // ── A WhatsApp link: /app?wa=TOKEN (sent in the chat when someone types "link") ──
  // Kept for this tab across the sign-in or sign-up, out of the address bar at once, and spent once signed in.
  var WA_KEY = "nf.web.waLink";
  (function rememberWhatsApp() {
    var token = new URLSearchParams(location.search).get("wa");
    if (!token) return;
    try { sessionStorage.setItem(WA_KEY, token.slice(0, 200)); } catch (e) { /* private mode: the link is opened again */ }
    dropParam("wa");
  })();
  /** Spends a kept link (true when there was one): the code dialog, then the wait for the number to send it. */
  function maybeLinkWhatsApp() {
    var token = null;
    try { token = sessionStorage.getItem(WA_KEY); sessionStorage.removeItem(WA_KEY); } catch (e) { /* nothing kept */ }
    if (!token) return false;
    request("/api/whatsapp/link", { method: "POST", body: { token: token } })
      .then(function (res) {
        if (res && res.linked) { track("Linked WhatsApp"); showToast("WhatsApp linked. Send a voice note to NoteFusion on WhatsApp any time."); return; }
        if (!res || !res.confirmCode) return;
        // Not linked yet: the code has to come from the number itself, so a forwarded link never links someone else's account.
        // One number an account: a link sent from a new number takes the place of the one the account has.
        track("WhatsApp link code shown");
        confirmDialog("One more step",
          "To finish, send the code " + res.confirmCode + " to NoteFusion on WhatsApp from " + (res.number || "your number") +
          ". It works for 10 minutes." +
          (res.replaces ? " Your account will then use this number instead of " + res.replaces + "." : ""),
          "Send it on WhatsApp", function () { window.open(res.confirmUrl, "_blank", "noopener"); }, true);
        confirmKind = "wa-code";
        watchWhatsAppLink(res.confirmByUtc);
      })
      .catch(function (err) { showToast((err && err.message) || "That WhatsApp link didn't work. Send \"link\" on WhatsApp for a new one."); });
    return true;
  }

  // ── WhatsApp connected, changed or disconnected: told once on this browser (GET /api/whatsapp/me `lastChange`) ──
  // Wherever the change was made (here, the phone app, the chat's "unlink", the code sent from the number), the popup
  // shows once per browser and account (whatsapp-change.js, `nf.web.waSeen`).
  var whatsApp = null;
  function waSeenRaw() { try { return localStorage.getItem(window.NfWaChange.KEY); } catch (_) { return null; } }
  /** Shows `state.lastChange` when it is news to this browser; true when it did. */
  function showWhatsAppChange(state) {
    var c = state && state.lastChange, W = window.NfWaChange;
    if (!W || !me || !me.id || !c || !W.due(c, W.read(waSeenRaw(), me.id), Date.now())) return false;
    // Never over another dialog, except the code dialog it answers: it waits for the next look.
    if (dialogOpen && !(dialogOpen === "confirm-dialog" && confirmKind === "wa-code")) return false;
    try { localStorage.setItem(W.KEY, W.write(waSeenRaw(), me.id, c.atUtc)); } catch (_) { /* private mode: shown this visit */ }
    var m = W.message(c);
    var chat = state.chatUrl && /^https:\/\/wa\.me\/[0-9]+/.test(state.chatUrl) ? state.chatUrl : null;
    track("WhatsApp notice", c.kind);
    noticeDialog(m.title, m.text, m.open && chat ? "Open WhatsApp" : null, function () { window.open(chat, "_blank", "noopener"); });
    return true;
  }
  /** Reads the account's WhatsApp link (the Account page's group) and shows its last change if it is news here. */
  function checkWhatsAppChange() {
    var at = epoch;
    request("/api/whatsapp/me").then(function (s) {
      if (at !== epoch || !s) return;
      whatsApp = s; renderWhatsApp(); showWhatsAppChange(s);
    }, function () { /* told next time */ });
  }
  /**
   * After the code is shown: the link is finished on the phone, so this tab looks again when it is back in sight and every
   * 8 s while it is, until the code runs out, and says "WhatsApp connected" (or "changed") once the number has sent it.
   */
  var waWatchStop = null;
  function watchWhatsAppLink(untilUtc) {
    if (waWatchStop) waWatchStop();
    var until = Date.parse(untilUtc) || Date.now() + 10 * 60 * 1000, at = epoch, busy = false, timer = null;
    function stop() { clearInterval(timer); document.removeEventListener("visibilitychange", look); waWatchStop = null; }
    function look() {
      if (at !== epoch || Date.now() > until + 30 * 1000) { stop(); return; }
      if (document.hidden || busy) return;
      busy = true;
      request("/api/whatsapp/me").then(function (s) {
        busy = false;
        if (at !== epoch || !s) return;
        whatsApp = s; renderWhatsApp();
        if (s.linked && showWhatsAppChange(s)) stop();
      }, function () { busy = false; });
    }
    timer = setInterval(look, 8000);
    document.addEventListener("visibilitychange", look);
    waWatchStop = stop;
  }
  function renderWhatsApp() {
    if (!whatsApp || !whatsApp.linked) { hide($("acct-wa-group")); return; }
    show($("acct-wa-group"));
    $("acct-wa-number").textContent = whatsApp.number || "WhatsApp";
    $("acct-wa-disconnect").disabled = false;
  }
  $("acct-wa-disconnect").addEventListener("click", function () {
    if (!whatsApp || !whatsApp.linked) return;
    confirmDialog("Disconnect WhatsApp?",
      "NoteFusion will stop answering " + (whatsApp.number || "your number") + " for this account. You can connect it again any time by sending \"link\" on WhatsApp.",
      "Disconnect", function () {
        $("acct-wa-disconnect").disabled = true;
        request("/api/whatsapp/me", { method: "DELETE" })
          .then(function (s) {
            whatsApp = s || { linked: false }; renderWhatsApp();
            track("Disconnected WhatsApp");
            if (!showWhatsAppChange(whatsApp)) showToast("WhatsApp disconnected.");
            loadSecurityCodes(); // the codes go with the number
          })
          .catch(function (err) { showToast((err && err.message) || "That didn't work. Check your connection and try again."); })
          .finally(renderWhatsApp);
      });
  });

  // ── Auth view ────────────────────────────────────────────────────────────
  /**
   * Drops the sheet, the job being followed and anything playing or recording, so the next person
   * to sign in on this browser sees none of it, and a reply still on its way renders nothing.
   */
  function resetWork() {
    epoch++;
    stopFollowing();
    current = null; keepPreviewJob = null; submitting = false; transposing = false;
    whatsApp = null; if (waWatchStop) waWatchStop(); // the next account reads its own
    if (player) { player.stop(); player.setBacking(null); player.setGroove(null); }
    music.home = null; grooveRun = null; // the next account reads its own
    cancelSinging(); cancelPracticeTake();
    closeTool(); closeFull();
    hide($("result")); hide($("progress"));
    ["lyrics", "save-title", "share-url"].forEach(function (id) { $(id).value = ""; });
    $("sheet").innerHTML = ""; $("sheet-parts").innerHTML = ""; osmd = null;
    hide($("app-alert"));
  }
  /** Signed out here or in another tab, or the session ran out: nothing of the account stays on screen. */
  function forgetAccount() {
    me = null; sub = null; libraryCache = null; libFolder = null; choir = null; pendingDelete = null; dropToast();
    founderNotes = null; renderFounder(); helpImprove = null; renderImprove(); tipState = null; renderTip(); renderTipsSwitch(); closeDialog(); resetChoirPanel(); forgetOffer();
    stopPaymentWatch(); hide($("top-nav")); showTabbar(false); document.body.classList.remove("is-pro");
    $("recents-list").innerHTML = "";
    hide($("practice-chip")); hide($("practice-slot")); hide($("season-carols")); if (window.NfPracticeView) window.NfPracticeView.reset();
    assistantCheck = null; showAssistant(false); if (window.NfAssistantView) window.NfAssistantView.reset();
  }
  /** The API refused the refresh token: back to the sign-in screen. */
  function sessionEnded() { clearTokens(); forgetAccount(); showAuth(); }

  /** Signing in is a screen of its own: the card and nothing else around it. */
  function showAuth() {
    resetWork(); holdShell(false);
    hide($("boot-skel")); hide($("view-app")); showAccountUi(false); show($("view-auth")); hide($("auth-back"));
    document.body.classList.add("guest", "auth-only"); hide($("topbar-signin")); closeDrawer(); hide($("onb"));
    if (new URLSearchParams(location.search).get("signup")) selectAuthTab("register");
    // Opened from a choir invite: say what happens after signing in, so the form is not a dead end.
    if (pendingJoin()) {
      $("auth-join").textContent = "You're invited to join a choir on NoteFusion. Sign in, or create a free account, and you'll join it straight after.";
      show($("auth-join"));
    } else hide($("auth-join"));
    showPickedPlan();
    loadGoogle();
    reopenVerify();
    // Not on taking over the first paint (assets/app-boot.js): whoever scrolled down to the password stays there.
    if (!document.documentElement.classList.contains("nf-boot")) window.scrollTo(0, 0);
  }
  /**
   * Sent here by a plan on the pricing page (?upgrade=<plan id>, or "choir"): the form names it at the price its card
   * showed (an offer's, with &offer=), and says its checkout (the choir plans) opens straight after; the form used to
   * say only "Free to start", and the pick seemed lost. Named at once, priced when the public prices answer.
   */
  function showPickedPlan() {
    var q = new URLSearchParams(location.search), want = q.get("upgrade"), offerKey = q.get("offer");
    var note = $("auth-plan"), choirPick = want === "choir";
    if (!want || want === "1" || pendingJoin()) { hide(note); return; }
    function say(plan, offered) {
      var price = plan ? money(offered ? { amountMinor: offered, currency: plan.currency } : plan) : null;
      var span = !plan || isSinglePlan(plan) ? "" : isYearly(plan) ? " for a year" : " for a month";
      note.textContent = choirPick
        ? "You picked the choir plan" + (price ? ", " + price + " a month," : "") + " for you and up to 25 singers. Create your account or sign in, and the choir plans open next."
        : "You picked " + (plan ? (isSinglePlan(plan) ? "one song" : isYearly(plan) ? "Pro Yearly" : "Pro Monthly") + ", " + price + span + (offered ? " at the offer's price" : "") : "a plan") +
          ". Create your account or sign in, and its secure checkout opens next.";
    }
    say(null, null);
    show(note);
    var offerAsk = offerKey ? request("/api/offers/current?key=" + encodeURIComponent(offerKey), { anonymous: true }).catch(function () { return null; }) : Promise.resolve(null);
    Promise.all([request("/api/billing/public-plans", { anonymous: true }), offerAsk]).then(function (got) {
      var p = got[0] || {}, offer = got[1] && got[1].offer;
      var plan = choirPick
        ? (p.choir || []).filter(function (x) { return !isYearly(x); })[0]
        : (p.plans || []).concat(p.single ? [p.single] : [], p.choir || []).filter(function (x) { return String(x.id) === want || x.code === want; })[0];
      if (!plan) return;
      var priced = offer && Date.parse(offer.endsAtUtc) > Date.now() && (offer.plans || []).filter(function (x) { return x && String(x.planId) === String(plan.id); })[0];
      var offered = priced && Number(priced.offerAmountMinor) > 0 && Number(priced.offerAmountMinor) < plan.amountMinor ? Number(priced.offerAmountMinor) : null;
      say(plan, offered);
    }).catch(function () { /* the plan stays named, unpriced */ });
  }
  function leaveAuth() {
    if (authLayer) { NfBack.done(authLayer); authLayer = null; }
    document.body.classList.remove("auth-only"); hide($("view-auth"));
  }
  var AUTH_COPY = {
    login: ["Welcome back", "Sign in to open your sheets on any device."],
    register: ["Create your account", "Free to start: your first transcription has everything Pro has, then 1 a week (a free preview made before you sign up is that week's one). We'll email you a code to confirm your address."],
    verify: ["Check your email", "One code and you're in."]
  };
  function showAuthForm(name) {
    ["login", "register", "verify"].forEach(function (f) { name === f ? show($("form-" + f)) : hide($("form-" + f)); });
    $("auth-title").textContent = AUTH_COPY[name][0]; $("auth-sub").textContent = AUTH_COPY[name][1];
    // Sign in and Create account are one choice; the code step is neither, so the tabs step aside.
    name === "verify" ? hide($("auth-tabs")) : show($("auth-tabs"));
    document.querySelectorAll("#auth-tabs [data-tab]").forEach(function (t) { t.setAttribute("aria-selected", String(t.dataset.tab === name)); });
    hide($("auth-alert")); clearFieldErrors();
    if (name === "register") prefillReferral();
  }
  /** The referral code a link brought, filled in on the register form and checked as it is typed. */
  function prefillReferral() {
    var field = $("reg-referral-code");
    if (!field || field.value) return;
    var code = pendingReferral();
    if (code) field.value = code;
    checkReferral();
  }
  /** A real code says who invited this singer, so the field is not a leap of faith. A wrong one says nothing at all. */
  function checkReferral() {
    var field = $("reg-referral-code"), note = $("reg-referral-note");
    if (!field || !note) return;
    var code = REF ? REF.normalise(field.value) : null;
    if (!code) { hide(note); note.textContent = ""; return; }
    request("/api/referrals/validate?code=" + encodeURIComponent(code), { anonymous: true })
      .then(function (v) {
        if (!v || !v.valid || !v.referrerFirstName) { hide(note); note.textContent = ""; return; }
        note.textContent = v.referrerFirstName + " invited you. They get a free week of Pro once your first transcription is done.";
        show(note);
      }, function () { hide(note); note.textContent = ""; });
  }
  $("reg-referral-code").addEventListener("input", checkReferral);
  /** "Just trying it out?": the 30-second preview, opened under the form. */
  function openTry() {
    show($("try-free")); hide($("try-open")); $("try-open").setAttribute("aria-expanded", "true");
    $("try-free").scrollIntoView({ behavior: glide(), block: "start" });
  }
  $("try-open").addEventListener("click", openTry);
  /** "See an example sheet": Amazing Grace from the hymn pack, opened as a sheet that is not in the Library
   * (assets/sample-hymn.js, the phone's bundled example). Nothing is sent, spent or filed: the notes are
   * labelled and engraved here, and the sheet plays back from them. */
  function openSample() {
    var S = window.NfSampleHymn;
    if (!S) return;
    track("Sample hymn: tapped");
    var labelled = C.label(S.notes(), S.EXAMPLE.key);
    var words = S.EXAMPLE.words;
    var under = C.lyricsUnderNotes(labelled, words);
    var lyricXml = under.map(function (s) {
      return s ? "<lyric><text>" + s.replace(/&/g, "&amp;").replace(/</g, "&lt;") + "</text></lyric>" : "";
    });
    var result = {
      key: S.EXAMPLE.key, tempo: S.EXAMPLE.tempo, timeSignature: S.EXAMPLE.time,
      musicXml: window.NfMusicXml ? window.NfMusicXml.build(labelled, S.EXAMPLE.key, S.EXAMPLE.time, S.EXAMPLE.tempo, lyricXml) : "",
      midiBase64: "", notes: labelled,
      solfaLines: C.renderLines(labelled, C.keyHeader(S.EXAMPLE.key), S.EXAMPLE.time),
      overallConfidence: 1, lyrics: words, hymn: null, parts: null, partsMusicXml: "", chords: null, source: null
    };
    current = { result: result, kind: "example", title: "Amazing Grace", source: null, savedId: null, lyrics: words };
    showResult(result);
    $("r-credit").textContent = S.EXAMPLE_SUBTITLE + ". " + S.EXAMPLE_NOTICE;
    track("Sample hymn: ready");
  }
  var trySampleBtn = $("try-sample");
  if (trySampleBtn) trySampleBtn.addEventListener("click", openSample);
  function selectAuthTab(name) { showAuthForm(name); }

  // ── Onboarding: three cards on the first visit, and from "How it works" ──
  var ONB_KEY = "nf.web.onboarded";
  var ONB = [
    { title: "Paste a link, hum, or upload",
      body: "A YouTube, Spotify or Apple Music link, a tune you hum into the mic, or a recording from your device. The first 30 seconds are free, no account.",
      art: '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-mic"/></svg>' },
    { title: "Solfa, staff, and the four parts",
      body: "The lead vocal is isolated and written out as movable-do solfa and staff notation. Pro adds alto, tenor and bass under the tune, the way a hymn arranger would.",
      art: '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-music"/></svg>' },
    { title: "Rehearse, transpose, share",
      body: "Play it back, loop a few bars, mute your part and sing against the others. Move the key to fit your singers, then share a link the choir can open.",
      art: '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-choir"/></svg>' }
  ];
  var onbIndex = 0;
  function onbSeen() { try { return !!localStorage.getItem(ONB_KEY); } catch (e) { return true; } }
  function onbMark() { try { localStorage.setItem(ONB_KEY, "1"); } catch (e) { /* private mode */ } }
  function renderOnb() {
    var slide = ONB[onbIndex], last = onbIndex === ONB.length - 1;
    $("onb-art").innerHTML = slide.art;
    $("onb-title").textContent = slide.title;
    $("onb-body").textContent = slide.body;
    var dots = $("onb-dots"); dots.innerHTML = "";
    ONB.forEach(function (_, i) { var d = document.createElement("span"); if (i === onbIndex) d.className = "on"; dots.appendChild(d); });
    onbIndex > 0 ? show($("onb-back")) : hide($("onb-back"));
    $("onb-next").textContent = last ? (me ? "Let's go" : "Try it free") : "Next";
  }
  function openOnb() { onbIndex = 0; renderOnb(); show($("onb")); $("onb-next").focus(); }
  function closeOnb(toTry) {
    onbMark(); hide($("onb"));
    var tryUrl = $("try-url");
    if (toTry && !me && tryUrl && !$("view-auth").classList.contains("hidden")) openTry();
  }
  /** First visit, signed out, no preview in the URL: show the cards once. */
  function maybeOnboard() { if (!onbSeen() && !previewId) openOnb(); }
  $("onb-next").addEventListener("click", function () { if (onbIndex < ONB.length - 1) { onbIndex++; renderOnb(); } else closeOnb(true); });
  $("onb-back").addEventListener("click", function () { if (onbIndex > 0) { onbIndex--; renderOnb(); } });
  $("onb-skip").addEventListener("click", function () { closeOnb(false); });
  $("onb").addEventListener("click", function (e) { if (e.target === $("onb")) closeOnb(false); });
  document.addEventListener("keydown", function (e) { if (e.key === "Escape" && !$("onb").classList.contains("hidden")) closeOnb(false); });
  document.querySelectorAll(".how-link").forEach(function (a) { a.addEventListener("click", function (e) { e.preventDefault(); openOnb(); }); });

  /** The address typed under one tab is there under the other: someone who meant the other form types it once. */
  function carryEmail(to) {
    var from = $(to === "register" ? "login-email" : "reg-email"), into = $(to === "register" ? "reg-email" : "login-email");
    if (!into.value.trim() && from.value.trim()) into.value = from.value.trim();
  }
  document.querySelectorAll("[data-tab]").forEach(function (b) { b.addEventListener("click", function () { carryEmail(b.dataset.tab); showAuthForm(b.dataset.tab); }); });
  document.querySelectorAll("[data-eye]").forEach(function (b) {
    b.addEventListener("click", function () {
      var input = $(b.dataset.eye), showing = input.type === "text";
      input.type = showing ? "password" : "text";
      b.innerHTML = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-' + (showing ? "eye" : "eye-off") + '"/></svg>';
      b.setAttribute("aria-label", showing ? "Show password" : "Hide password");
    });
  });
  // The password rule, ticked off as it is met rather than refused after the fact: a dash until then, a tick once
  // met, so it reads without the colour.
  $("reg-password").addEventListener("input", function () {
    var met = $("reg-password").value.length >= 8, hint = $("reg-password-hint");
    hint.classList.toggle("ok", met);
    hint.querySelector("use").setAttribute("href", "/assets/icons.svg#i-" + (met ? "check" : "minus"));
  });
  /**
   * After Forgot password: the link is on its way by email, and to WhatsApp as a code for an account that turned that on
   * (said for every address alike, so it tells nothing). The code is typed on the reset page.
   */
  function resetSent(email) {
    var box = $("auth-alert");
    alertIn(box, "success", "If that address has an account, a reset link is on its way by email, and a code on WhatsApp if you turned that on.");
    var a = document.createElement("a");
    a.href = "/reset-password?email=" + encodeURIComponent(email);
    a.textContent = "Got a code? Enter it here";
    var p = document.createElement("p");
    p.appendChild(a);
    box.appendChild(p);
  }
  $("forgot").addEventListener("click", function () {
    var email = $("login-email").value.trim(), btn = $("forgot");
    if (!email) { alertIn($("auth-alert"), "info", "Type your email above, then press Forgot password."); $("login-email").focus(); return; }
    if (emailProblem(email)) { stopForm(emailProblem(email), "login-email"); return; }
    if (btn.disabled) return; // one email per press: repeated taps sent one each
    btn.disabled = true;
    request("/api/auth/forgot-password", { method: "POST", anonymous: true, body: { email: email } })
      .then(function () {
        track("Asked for a password reset");
        resetSent(email);
        $("auth-alert").scrollIntoView({ block: "nearest", behavior: glide() }); // asked from under the password, it may be out of sight
      })
      .catch(function (err) { track("Password reset request failed", failCode(err)); alertIn($("auth-alert"), "danger", err.message || "Could not send the reset email."); })
      .finally(function () { btn.disabled = false; });
  });

  // ── Sign in with Google ──────────────────────────────────────────────────
  // The same OAuth web client the API validates ID tokens against (Google__ClientId). The
  // site's origin has to be listed under that client's authorised JavaScript origins in the
  // Google Cloud console, or the button renders and then refuses to sign anyone in.
  var GOOGLE_CLIENT_ID = "21738378819-3prjgka9cpf6c2l3si6q879vgm06kf6h.apps.googleusercontent.com";
  /**
   * A brand-new account (the code just confirmed, or a Google account made a moment ago) is greeted once, at the foot
   * of the screen, rather than landing on the studio without a word.
   */
  function welcome() { if (me && !guest) showToast("You're in. Welcome to NoteFusion."); }
  function welcomeIfNew() {
    var made = me && Date.parse(me.createdAtUtc || me.createdAt || "");
    if (made && Date.now() - made < 10 * 60 * 1000) welcome();
  }
  var googleBusy = false; // Google's popup can hand back a credential twice; one sign-in at a time
  function onGoogleCredential(res) {
    if (!res || !res.credential || googleBusy) return;
    googleBusy = true;
    hide($("auth-alert"));
    var referralCode = pendingReferral();
    var googleBody = { idToken: res.credential };
    // A referral link opened before sign-up: the code is sent only now, when the account is
    // created. A returning Google account is not attributed: the server only takes a code for
    // a brand-new account.
    if (referralCode) googleBody.referralCode = referralCode;
    request("/api/auth/google", { method: "POST", anonymous: true, body: googleBody })
      .then(function (out) { saveTokens({ accessToken: out.accessToken, refreshToken: out.refreshToken }); track("Signed in with Google"); if (referralCode) clearReferral(); return boot().then(welcomeIfNew); })
      .catch(function (err) {
        track("Sign-in failed", "google · " + failCode(err));
        // The server's "token is invalid or has expired" is plumbing; the person only needs to try again.
        var text = /token/i.test(err.message || "") ? "Google sign-in didn't finish. Please try again." : (err.message || "Google sign-in did not go through.");
        alertIn($("auth-alert"), "danger", text); sfx.play("error");
      })
      .finally(function () { googleBusy = false; });
  }
  function initGoogle() {
    if (!window.google || !google.accounts || !google.accounts.id) return;
    try {
      google.accounts.id.initialize({ client_id: GOOGLE_CLIENT_ID, callback: onGoogleCredential, ux_mode: "popup", itp_support: true });
      ["google-btn-login", "google-btn-register"].forEach(function (id) {
        var slot = $(id); slot.innerHTML = "";
        // Google draws its own button at a fixed pixel width: the form's width on a phone, at most 400.
        var width = Math.max(240, Math.min(400, window.innerWidth - 48));
        google.accounts.id.renderButton(slot, { theme: "outline", size: "large", shape: "rectangular", text: "continue_with", width: width, logo_alignment: "center" });
        slot.closest("form").classList.add("has-google");
      });
    } catch (e) { googleRow(false); /* the forms work without it */ }
  }
  // Google's script is only fetched for the sign-in screen: signed out, assets/app-boot.js asks for it before the
  // first paint; a stored session never does, until its sign-in screen opens (loadGoogle, below).
  // The GSI tag is async: it either ran before this file (then google.accounts is here already) or its
  // load event is still to come. A listener, not an onload="" attribute, so the CSP needs no inline script.
  var gsiTag = document.getElementById("gsi-client");
  // The button's row is kept from the start, so the email fields do not jump down when Google's script arrives
  // (seconds later on a phone on 3G); it folds away only if that script cannot load or draw.
  function googleRow(on) { ["form-login", "form-register"].forEach(function (id) { $(id).classList.toggle("has-google", on); }); }
  if (gsiTag) {
    googleRow(true);
    gsiTag.addEventListener("load", initGoogle);
    // The page's load event waits for the async tag, so by then the script has either run or failed (blocked, offline).
    window.addEventListener("load", function () { if (!(window.google && google.accounts && google.accounts.id)) googleRow(false); });
  }
  if (window.google && google.accounts) initGoogle();
  /** The sign-in screen opening in a page that began signed in (signed out, a session ended, a guest signing up). */
  function loadGoogle() {
    if (gsiTag) return;
    gsiTag = document.createElement("script");
    gsiTag.id = "gsi-client"; gsiTag.async = true; gsiTag.src = "https://accounts.google.com/gsi/client";
    googleRow(true);
    gsiTag.addEventListener("load", initGoogle);
    gsiTag.addEventListener("error", function () { googleRow(false); }); // blocked or offline: the forms work without it
    document.head.appendChild(gsiTag);
  }

  /**
   * What is missing or mistyped, said before anything is sent: the server's answer to a blank or broken email was
   * "One or more validation errors occurred." Returns the sentence, or null when the form can go.
   */
  var EMAIL_SHAPE = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
  function emailProblem(value) {
    if (!value) return "Enter your email address.";
    return EMAIL_SHAPE.test(value) ? null : "That email address looks incomplete. Check it reads like you@example.com.";
  }
  function stopForm(text, field) {
    if (field) { fieldError(field, text); $(field).focus(); }
    else alertIn($("auth-alert"), "danger", text);
  }
  /**
   * A problem with one field is said under that field, where the eye is: with the keyboard up and the field centred,
   * the alert above both forms had scrolled out of sight. `action` (a button) may follow the words. The line goes
   * once the field is typed in again.
   */
  function fieldError(field, text, action) {
    var input = $(field), id = field + "-error";
    clearFieldError(field);
    var line = document.createElement("p");
    line.className = "field-error"; line.id = id; line.setAttribute("role", "alert");
    line.innerHTML = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-info"/></svg>';
    var words = document.createElement("span"); words.textContent = text + (action ? " " : "");
    if (action) words.appendChild(action);
    line.appendChild(words);
    input.closest(".field").appendChild(line);
    input.setAttribute("aria-invalid", "true");
    input.setAttribute("aria-describedby", ((input.getAttribute("aria-describedby") || "") + " " + id).trim());
  }
  function clearFieldError(field) {
    var input = $(field), line = $(field + "-error");
    if (line) line.remove();
    input.removeAttribute("aria-invalid");
    var rest = (input.getAttribute("aria-describedby") || "").split(" ").filter(function (x) { return x && x !== field + "-error"; }).join(" ");
    rest ? input.setAttribute("aria-describedby", rest) : input.removeAttribute("aria-describedby");
  }
  /**
   * The button says what it is doing while the request is out ("Signing in…"), then reads as before: on a slow
   * connection a button that only faded looked like a tap that missed.
   */
  function waitLabel(btn, text) {
    var was = btn.textContent;
    btn.textContent = text;
    return function () { btn.textContent = was; };
  }
  var AUTH_FIELDS = ["login-email", "login-password", "reg-name", "reg-email", "reg-password", "verify-code"];
  function clearFieldErrors() { AUTH_FIELDS.forEach(clearFieldError); }
  AUTH_FIELDS.forEach(function (f) { $(f).addEventListener("input", function () { clearFieldError(f); }); });
  // A mistyped address is said as soon as the field is left, not after the whole form is sent; an empty one waits.
  ["login-email", "reg-email"].forEach(function (f) {
    $(f).addEventListener("blur", function () {
      var value = $(f).value.trim(), bad = value && emailProblem(value);
      if (bad) fieldError(f, bad);
    });
  });
  /** Wrong passwords in a row for the address typed: from the second, the line under the field offers the reset. */
  var loginMisses = 0;
  $("login-email").addEventListener("input", function () { loginMisses = 0; });

  $("form-login").addEventListener("submit", function (e) {
    e.preventDefault();
    var btn = e.target.querySelector("button[type=submit]");
    var bad = emailProblem($("login-email").value.trim());
    if (bad) { stopForm(bad, "login-email"); return; }
    if (!$("login-password").value) { stopForm("Enter your password.", "login-password"); return; }
    btn.disabled = true; hide($("auth-alert")); clearFieldErrors();
    var restore = waitLabel(btn, "Signing in…");
    request("/api/auth/login", { method: "POST", anonymous: true, body: { email: $("login-email").value.trim(), password: $("login-password").value } })
      .then(function (res) {
        saveTokens({ accessToken: res.accessToken, refreshToken: res.refreshToken });
        track("Signed in");
        return boot();
      })
      .catch(function (err) {
        track("Sign-in failed", "password · " + failCode(err));
        // The password was right but the address was never confirmed, and a fresh code is on its way:
        // straight to the code boxes, as the phone does, rather than an error with nowhere to type it.
        if (err.code === "AUTH_EMAIL_NOT_VERIFIED") { openVerify($("login-email").value.trim(), "login"); return; }
        var reset = null;
        if (err.code === "AUTH_INVALID_CREDENTIALS" && ++loginMisses >= 2) {
          reset = document.createElement("button");
          reset.type = "button"; reset.className = "btn-link"; reset.textContent = "Forgot your password?";
          reset.addEventListener("click", function () { $("forgot").click(); });
        }
        fieldError("login-password", err.message || "Could not sign in.", reset);
      })
      .finally(function () { btn.disabled = false; restore(); });
  });
  var verifyFrom = "register"; // the form the code step came from, which "Wrong address? Change it" returns to
  /**
   * The code step says once, under its heading, where the code went and why (no alert above saying it again): a new
   * account's code, or a fresh one for an address that was never confirmed.
   */
  var VERIFY_NOTE = {
    register: ["We emailed a six-digit code to ", ". Enter it to finish creating your account."],
    login: ["This address isn't confirmed yet, so we've emailed a new six-digit code to ", ". Enter it to finish setting up your account."]
  };
  /**
   * The code step is kept for ten minutes: a phone that drops the tab while the code is read in the mail app comes
   * back to the code boxes, not to an empty sign-up form. Cleared once signed in, on "Change it", and when stale.
   */
  var VERIFY_KEY = "nf.web.verify", VERIFY_TTL = 10 * 60 * 1000;
  function keptVerify() {
    try {
      var v = JSON.parse(localStorage.getItem(VERIFY_KEY) || "null");
      if (v && v.email && Date.now() - v.sentAt < VERIFY_TTL) return v;
      if (v) clearVerify();
    } catch (e) { /* private mode: the step lives in this page only */ }
    return null;
  }
  function keepVerify(sentAt) {
    try { localStorage.setItem(VERIFY_KEY, JSON.stringify({ email: pendingEmail, from: verifyFrom, sentAt: sentAt })); } catch (e) { /* private mode */ }
  }
  function clearVerify() { try { localStorage.removeItem(VERIFY_KEY); } catch (e) { /* ignore */ } }
  /** The sign-in screen opening with a code still waiting: straight to it. */
  function reopenVerify() { var v = keptVerify(); if (v) openVerify(v.email, v.from === "login" ? "login" : "register", v.sentAt); }
  /** `sentAt`: when the code went, for a step reopened after a reload (now, otherwise). */
  function openVerify(email, from, sentAt) {
    pendingEmail = email; verifyFrom = from || "register";
    sentAt = sentAt || Date.now();
    keepVerify(sentAt);
    var words = VERIFY_NOTE[verifyFrom] || VERIFY_NOTE.register, note = $("verify-note"), who = document.createElement("strong");
    who.id = "verify-email-label"; who.textContent = pendingEmail;
    note.textContent = "";
    note.appendChild(document.createTextNode(words[0])); note.appendChild(who); note.appendChild(document.createTextNode(words[1]));
    showAuthForm("verify");
    resendCooldown(sentAt);
    $("verify-code").focus();
  }
  /**
   * A code was just sent: the server sends no other for a minute (and said nothing when asked), so "Send it again"
   * counts the minute down instead of promising a code that never came.
   */
  var resendTimer = null;
  function resendCooldown(sentAt) {
    var btn = $("verify-resend"), until = (sentAt || Date.now()) + 60000;
    clearInterval(resendTimer);
    function tick() {
      var left = Math.ceil((until - Date.now()) / 1000);
      if (left <= 0) { clearInterval(resendTimer); btn.disabled = false; btn.textContent = "Send it again"; return; }
      btn.disabled = true; btn.textContent = "Send it again in 0:" + String(left).padStart(2, "0");
    }
    tick(); resendTimer = setInterval(tick, 1000);
  }

  $("form-register").addEventListener("submit", function (e) {
    e.preventDefault();
    var btn = e.target.querySelector("button[type=submit]");
    btn.disabled = true; hide($("auth-alert")); clearFieldErrors();
    if (!$("reg-name").value.trim()) { stopForm("Enter your name.", "reg-name"); btn.disabled = false; return; }
    var badEmail = emailProblem($("reg-email").value.trim());
    if (badEmail) { stopForm(badEmail, "reg-email"); btn.disabled = false; return; }
    // One password field: the eye shows what was typed, so a second copy only slowed sign-up down.
    if ($("reg-password").value.length < 8) { stopForm("Use at least 8 characters for the password.", "reg-password"); btn.disabled = false; return; }
    var restore = waitLabel(btn, "Creating your account…");
    var regBody = { fullName: $("reg-name").value.trim(), email: $("reg-email").value.trim(), password: $("reg-password").value, source: "web" };
    // An unknown code signs up exactly as if none had been given; a real one is what pays the
    // singer who shared it a free week of Pro once this account's first transcription is done.
    var regReferral = REF ? REF.normalise($("reg-referral-code").value) : null;
    if (regReferral) regBody.referralCode = regReferral;
    request("/api/auth/register", { method: "POST", anonymous: true, body: regBody })
      .then(function (res) {
        track("Created account");
        if (regReferral) clearReferral();
        openVerify((res && res.email) || $("reg-email").value.trim(), "register");
      })
      .catch(function (err) {
        track("Sign-up failed", failCode(err));
        // The checks above catch what the validator would; its own words ("'Full Name' must not be empty.") stay out.
        if (err.code === "USER_EMAIL_EXISTS" || err.code === "AUTH_DISPOSABLE_EMAIL") { fieldError("reg-email", err.message); return; }
        if (err.code === "AUTH_PASSWORD_WEAK") { fieldError("reg-password", err.message); return; }
        alertIn($("auth-alert"), "danger", err.details ? "Check your name, email and password, then try again." : (err.message || "Could not create the account."));
      })
      .finally(function () { btn.disabled = false; restore(); });
  });

  var pendingEmail = "";
  $("form-verify").addEventListener("submit", function (e) {
    e.preventDefault();
    var btn = e.target.querySelector("button[type=submit]");
    if (!/^\d{6}$/.test($("verify-code").value.replace(/\s+/g, ""))) { stopForm("Enter the 6-digit code from the email.", "verify-code"); return; }
    btn.disabled = true; hide($("auth-alert")); clearFieldErrors();
    var restore = waitLabel(btn, "Checking the code…");
    request("/api/auth/verify-email", { method: "POST", anonymous: true, body: { email: pendingEmail, code: $("verify-code").value.replace(/\s+/g, "") } })
      .then(function (res) {
        saveTokens({ accessToken: res.accessToken, refreshToken: res.refreshToken });
        track("Verified email");
        showAuthForm("login");
        return boot().then(welcome);
      })
      .catch(function (err) { track("Email code failed", failCode(err)); fieldError("verify-code", err.message || "That code did not match."); })
      .finally(function () { btn.disabled = false; restore(); });
  });
  // Six digits in (typed, pasted, or the keyboard's suggestion from the email): sent without a tap, as the phone does.
  $("verify-code").addEventListener("input", function () {
    var form = $("form-verify");
    if (/^\d{6}$/.test($("verify-code").value.replace(/\s+/g, "")) && !form.querySelector("button[type=submit]").disabled && form.requestSubmit) form.requestSubmit();
  });
  $("verify-resend").addEventListener("click", function () {
    if ($("verify-resend").disabled) return;
    resendCooldown();
    keepVerify(Date.now()); // ten minutes from the newest code
    request("/api/auth/resend-verification", { method: "POST", anonymous: true, body: { email: pendingEmail } })
      .then(function () { alertIn($("auth-alert"), "success", "A new code is on its way."); })
      .catch(function (err) { alertIn($("auth-alert"), "danger", err.message || "Could not resend the code."); });
  });
  // A mistyped address: back to the form it was typed in, everything else still filled, the address ready to fix.
  $("verify-change").addEventListener("click", function () {
    $("verify-code").value = "";
    clearVerify();
    showAuthForm(verifyFrom);
    var email = $(verifyFrom === "login" ? "login-email" : "reg-email");
    email.focus(); email.select();
  });

  // Guest → account: the sign-up screen on its own, with a way back to the preview that is waiting.
  var authLayer = null; // a guest's sign-up screen: the browser's Back returns to the preview, as "Back to your preview" does
  function openAuth(tab) {
    if (guest && !authLayer && window.NfBack) authLayer = NfBack.push(function () { authLayer = null; leaveAuth(); show($("view-app")); });
    hide($("view-app")); show($("view-auth"));
    document.body.classList.add("auth-only"); closeDrawer();
    guest ? show($("auth-back")) : hide($("auth-back"));
    showAuthForm(tab);
    loadGoogle();
    reopenVerify();
    window.scrollTo(0, 0);
  }
  $("auth-back").addEventListener("click", function () { leaveAuth(); show($("view-app")); });
  ["guest-signup", "guest-cta-signup"].forEach(function (id) { $(id).addEventListener("click", function () { openAuth("register"); }); });
  ["guest-signin", "guest-cta-signin"].forEach(function (id) { $(id).addEventListener("click", function () { openAuth("login"); }); });

  // The API is told first, while the tokens are still here to say whose session ends; its answer
  // (or none, after a few seconds) does not hold the sign-out up.
  var signingOut = false;
  $("signout").addEventListener("click", function () {
    if (signingOut) return;
    signingOut = true;
    // Sent now, with the tokens still here: what this account did before signing out stays its own.
    trackNow("Signed out");
    flushDelete(); // a sheet deleted a moment ago goes while the session is still here to send it
    var t = tokens();
    var told = t && t.refreshToken
      ? Promise.race([
          Promise.all([
            // Before the session goes: this browser stops getting this account's notifications.
            NF.pushOff(window, request, true),
            request("/api/auth/logout", { method: "POST", body: { refreshToken: t.refreshToken } }).catch(function () { /* best effort */ })
          ]),
          new Promise(function (resolve) { setTimeout(resolve, 3000); })
        ])
      : Promise.resolve();
    told.then(function () {
      signingOut = false;
      pushAskedFor = null;
      clearTokens(); forgetAccount(); clearCheckout(); showAuth();
    });
  });
  // Signed out in another tab: this one follows rather than carrying on with a session that is gone.
  window.addEventListener("storage", function (e) {
    if (e.key !== TOKENS_KEY && e.key !== null) return;
    if (tokens() || guest || document.body.classList.contains("auth-only")) return;
    forgetAccount(); showAuth();
  });

  // ── Views: transcribe / library / practice / account ────────────────────
  var viewNow = "transcribe";
  // The view the address asked for, read before boot settles on the studio (which clears it from the address).
  var viewAsked = new URLSearchParams(location.search).get("view");
  function setView(name) {
    var focusSearch = name === "search";
    if (focusSearch) name = "library";
    if (name === "practice" && (guest || !tokens())) name = "transcribe"; // practice is for a signed-in account
    if (name === "assistant" && (guest || !tokens() || !assistantOn)) name = "transcribe"; // Notes: the accounts it is open to
    if (name !== viewNow) track("Opened view", name);
    if (name === "practice") firstWeekDone(); // Practice found: the result's first-week card has done its work
    viewNow = name;
    try {
      // The view rides in the address, so a reload (or a shared link) opens it again.
      var url = new URL(location.href);
      name === "transcribe" ? url.searchParams.delete("view") : url.searchParams.set("view", name);
      history.replaceState(history.state, "", url.pathname + url.search + url.hash);
    } catch (e) { /* the address keeps the old view; nothing depends on it */ }
    ["transcribe", "library", "practice", "assistant", "carols", "live", "write", "account"].forEach(function (v) { v === name ? show($("view-" + v)) : hide($("view-" + v)); });
    // A sheet Notes changed while it was out of sight is drawn now, in a frame the engraver can measure.
    if (name === "transcribe" && current && current.redraw) { current.redraw = false; showResult(current.result); }
    // A phone's top bar names the section (app.css, under 641 px); Home keeps the logo's name.
    var section = { library: "Library", practice: "Practice", assistant: "Notes", carols: "Carols", live: "Live solfa", write: "Write", account: "Account" }[name] || "";
    $("topbar-title").textContent = section;
    $("topbar-title").parentNode.classList.toggle("has-title", !!section);
    // The nav says where you are, to the eye and to a screen reader; Search lights itself, not Library.
    var navOn = focusSearch ? "search" : name;
    // The phone's tab bar has no Search (the Library's own box is it) and no Account (the photo, top right).
    document.querySelectorAll("#top-nav .top-link, #tabbar [data-view]").forEach(function (b) {
      var on = b.dataset.view === (b.closest("#tabbar") ? name : navOn);
      b.classList.toggle("on", on);
      on ? b.setAttribute("aria-current", "page") : b.removeAttribute("aria-current");
    });
    if (name === "library") loadLibrary().then(function () { if (focusSearch) $("lib-search").focus(); });
    if (name === "account") renderAccount();
    name === "practice" ? openPracticeView() : leavePracticeView();
    name === "assistant" ? openAssistantView() : leaveAssistantView();
    name === "carols" ? openCarolsView() : leaveCarolsView();
    name === "live" ? openLiveView() : leaveLiveView();
    name === "write" ? openWriteView() : leaveWriteView();
    closeDrawer(); closeUserMenu();
    window.scrollTo({ top: 0, behavior: viewGliding ? "auto" : glide() }); // under a view transition the new page is simply at its top
  }
  /** A view chosen in the nav or the menu is a step the browser's Back undoes (assets/back.js). */
  function goView(name) {
    var from = viewNow;
    if (window.NfBack && (name === "search" ? "library" : name) !== from) NfBack.push(function () { setView(from); });
    glideTo((name === "search" ? "library" : name) !== from, function () {
      setView(name);
      // A screen reader hears the new view's heading (Search goes to its field instead): on a phone, the top bar's.
      var h = name !== "search" && document.querySelector("#view-" + viewNow + " h1");
      if (h && h.offsetParent === null) h = $("topbar-title");
      if (h && h.offsetParent !== null) { h.setAttribute("tabindex", "-1"); h.focus({ preventScroll: true }); }
    });
  }
  /** A change of view as a phone app makes it (night.css "Native feel"): the page under the bars fades out and the
   *  new one rises in, by the View Transitions API where the browser has it, else the shown view's .view-in. None
   *  with reduced motion, in a hidden tab, or when the view stays the same. */
  var viewGliding = false;
  function glideTo(moving, update) {
    if (!moving || glide() !== "smooth" || document.hidden) { update(); return; }
    if (document.startViewTransition) {
      try {
        viewGliding = true;
        var t = document.startViewTransition(function () { try { update(); } finally { viewGliding = false; } });
        t.ready.catch(function () { /* skipped: the view has changed all the same */ });
        t.finished.catch(function () { /* likewise */ });
        return;
      } catch (e) { viewGliding = false; }
    }
    update();
    var v = $("view-" + viewNow);
    if (!v) return;
    v.classList.remove("view-in"); void v.offsetWidth; v.classList.add("view-in");
    v.addEventListener("animationend", function done(e) { if (e.target === v) { v.classList.remove("view-in"); v.removeEventListener("animationend", done); } });
  }

  // A light tick under the finger on a primary key (Android Chrome; nothing where navigator.vibrate is missing, as on
  // an iPhone), once a press and never more than one in 120 ms, and only once the page has been tapped (the browser's
  // own rule for vibrate).
  var lastTick = 0;
  document.addEventListener("pointerdown", function (e) {
    if (e.pointerType !== "touch" || typeof navigator.vibrate !== "function") return;
    if (navigator.userActivation && !navigator.userActivation.hasBeenActive) return;
    var key = e.target.closest && e.target.closest(".btn-primary, .btn-pro, .nav-new, .go-pro, .studio-rec, .tab-rec");
    if (!key || key.disabled || key.getAttribute("aria-disabled") === "true") return;
    var now = Date.now();
    if (now - lastTick < 120) return;
    lastTick = now;
    try { navigator.vibrate(8); } catch (err) { /* not allowed here: no tick */ }
  }, { passive: true });
  document.querySelectorAll("#top-nav .top-link, .user-menu-item[data-view], #tabbar [data-view]").forEach(function (b) { b.addEventListener("click", function () { goView(b.dataset.view); }); });
  /** The phone's tab bar (app.css shows it under 641 px): a signed-in account's, never a guest's or the sign-in screen's. */
  function showTabbar(on) { document.body.classList.toggle("has-tabbar", on); }

  // The sidebar is a drawer on phones.
  // Opening it moves focus into it; closing it (Escape too) hands focus back to the menu button. Closed, it is out of
  // the tab order altogether (app.css), not just slid off the screen.
  function openDrawer() {
    document.body.classList.add("drawer-open"); $("drawer-backdrop").hidden = false; $("drawer-toggle").setAttribute("aria-expanded", "true");
    var first = document.querySelector("#top-nav:not(.hidden) .top-link.on") || $("drawer-close");
    setTimeout(function () { first.focus({ preventScroll: true }); }, 0);
  }
  function closeDrawer() {
    var wasOpen = document.body.classList.contains("drawer-open");
    document.body.classList.remove("drawer-open"); $("drawer-backdrop").hidden = true; $("drawer-toggle").setAttribute("aria-expanded", "false");
    if (wasOpen && $("side").contains(document.activeElement)) $("drawer-toggle").focus({ preventScroll: true });
  }
  document.addEventListener("keydown", function (e) { if (e.key === "Escape" && document.body.classList.contains("drawer-open")) closeDrawer(); });
  $("drawer-toggle").addEventListener("click", function () { document.body.classList.contains("drawer-open") ? closeDrawer() : openDrawer(); });
  $("drawer-close").addEventListener("click", closeDrawer);
  $("drawer-backdrop").addEventListener("click", closeDrawer);

  // The photo in the top bar (phones) and the account chip (wide screens) open the same small menu.
  var accountTriggers = document.querySelectorAll(".account-trigger");
  function closeUserMenu() { hide($("user-menu")); accountTriggers.forEach(function (t) { t.setAttribute("aria-expanded", "false"); }); }
  accountTriggers.forEach(function (t) {
    t.addEventListener("click", function (e) {
      e.stopPropagation();
      var open = $("user-menu").classList.contains("hidden");
      closeUserMenu();
      if (open) { show($("user-menu")); t.setAttribute("aria-expanded", "true"); }
    });
  });
  document.addEventListener("click", function (e) { if (!$("user-menu").contains(e.target)) closeUserMenu(); });
  document.addEventListener("keydown", function (e) { if (e.key === "Escape") closeUserMenu(); });
  /** The account's way in (photo, chip, sidebar foot): there only while someone is signed in. */
  function showAccountUi(on) {
    ["topbar-avatar", "app-head", "side-foot"].forEach(function (id) { on ? show($(id)) : hide($(id)); });
    if (!on) closeUserMenu();
    // The logo is the app's home (the studio) for a signed-in account, as the Home tab is; the site's for anyone else.
    appLogos.forEach(function (a) { a.setAttribute("href", on ? "/app" : "/"); });
  }
  var appLogos = document.querySelectorAll(".topbar .brand, .side-head .brand");
  appLogos.forEach(function (a) {
    a.addEventListener("click", function (e) {
      if (a.getAttribute("href") !== "/app" || e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
      e.preventDefault();
      goView("transcribe");
    });
  });
  $("menu-plans").addEventListener("click", function () { closeUserMenu(); openUpgrade(); });
  $("menu-how").addEventListener("click", function (e) { e.preventDefault(); closeUserMenu(); closeDrawer(); openOnb(); });
  $("topbar-signin").addEventListener("click", function () { openAuth("login"); });
  $("recents-all").addEventListener("click", function () { setView("library"); });

  // ── Practice (assets/practice-view.js): the daily drill, the streak, XP and badges ──
  // The view's script, its arithmetic and its stylesheet load the first time it is opened, never with the
  // app; the home chip needs only the numbers, asked for once the app is up and the phone is idle.
  var MOMENT_ASSETS = ["/assets/moments.js?v=1", "/assets/moment-art.js?v=1", "/assets/practice-moments.js?v=1"];
  // The 3D level-up and badge pieces: the Practice view only.
  var MOMENT_3D = "/assets/moment-3d.js?v=1";
  var PRACTICE_ASSETS = ["/assets/practice-view.css?v=25", "/assets/practice-progress.js?v=12", "/assets/practice-track.js?v=6", "/assets/practice-modes.js?v=6", "/assets/practice-games.js?v=3", "/assets/practice-arcade.js?v=3", "/assets/practice-look.js?v=1", "/assets/practice-lesson.js?v=3"]
    .concat(MOMENT_ASSETS, [MOMENT_3D, "/assets/doh-moves.js?v=1", "/assets/doh-live.js?v=1", "/assets/practice-view.js?v=35"]);
  var assetLoads = {};
  /** One stylesheet or script, once per page; a failed one is tried again next time. Scripts run in the order asked. */
  function loadAsset(url) {
    if (!assetLoads[url]) {
      assetLoads[url] = new Promise(function (resolve, reject) {
        var css = /\.css(\?|$)/.test(url), tag = document.createElement(css ? "link" : "script");
        if (css) { tag.rel = "stylesheet"; tag.href = url; } else { tag.src = url; tag.async = false; }
        tag.onload = resolve;
        tag.onerror = function () { tag.remove(); delete assetLoads[url]; reject(new Error("failed " + url)); };
        document.head.appendChild(tag);
      });
    }
    return assetLoads[url];
  }
  var practiceViewOpen = false;
  /** What the Practice view opens on, once: "season" from the home's season link (the carols, the Midnight path), else the hub. */
  var practiceOpensOn = null;
  function openPracticeView() {
    practiceViewOpen = true;
    var at = epoch, root = $("practice-root"), opensOn = practiceOpensOn;
    practiceOpensOn = null;
    var go = function () {
      if (at !== epoch || !practiceViewOpen) return;
      window.NfPracticeView.open(root, { request: request, track: track, choir: C, onProgress: renderPracticeChip, loadAsset: loadAsset, mark: markSpan, show: opensOn, upgrade: function () { openUpgrade(); }, isPro: function () { return isPro(); }, openLive: function () { goView("live"); }, record: function () { goView("transcribe"); } });
    };
    if (window.NfPracticeView) { go(); return; }
    Promise.all(PRACTICE_ASSETS.map(loadAsset)).then(go, function () {
      if (at !== epoch || !practiceViewOpen) return;
      root.innerHTML = "";
      var card = document.createElement("div"); card.className = "card";
      var p = document.createElement("p"); p.textContent = "Practice didn't load. Check your connection and try again.";
      var b = document.createElement("button"); b.type = "button"; b.className = "btn btn-ghost"; label(b, "restart", "Try again");
      b.addEventListener("click", openPracticeView);
      card.appendChild(p); card.appendChild(b); root.appendChild(card);
    });
  }
  function leavePracticeView() {
    practiceViewOpen = false;
    if (window.NfPracticeView) window.NfPracticeView.leave();
  }

  // ── The Christmas carol pack (assets/carols-view.js): every carol's parts as rehearsal tracks ──
  // Open to anyone (a visitor rehearses the free carol); the way in shows while the Christmas season is on
  // (assets/season.js), and /app?view=carols (the pack's receipt) opens it whenever. Its files load on first open.
  var CAROLS_ASSETS = ["/assets/carols-view.css?v=2", "/assets/carol-tracks.js?v=1", "/assets/part-audio.js?v=1", "/assets/kit-rules.js?v=2", "/assets/carols-view.js?v=3"];
  var carolsViewOpen = false;
  function openCarolsView() {
    carolsViewOpen = true;
    var at = epoch, root = $("carols-root");
    var go = function () {
      if (at !== epoch || !carolsViewOpen) return;
      window.NfCarolsView.open(root, {
        request: request, track: track, choir: C, money: money,
        guest: function () { return guest || !tokens(); },
        signUp: function () { openAuth("register"); },
        upgrade: function () { openUpgrade(); },
        // "Get every carol": the pack, through the one song's checkout, return and watch (paymentLanded's `carols`).
        buyPack: function (plan, btn, say) { checkout(plan, btn, { carols: true, say: say }); },
        // The carol's printed sheet, headed "Arranged by NoteFusion Editions".
        sheetPdf: carolSheetPdf
      });
    };
    if (window.NfCarolsView) { go(); return; }
    Promise.all(CAROLS_ASSETS.map(loadAsset)).then(go, function () {
      if (at !== epoch || !carolsViewOpen) return;
      root.innerHTML = "";
      var card = document.createElement("div"); card.className = "card";
      var p = document.createElement("p"); p.textContent = "The carols didn't load. Check your connection and try again.";
      var b = document.createElement("button"); b.type = "button"; b.className = "btn btn-ghost"; label(b, "restart", "Try again");
      b.addEventListener("click", openCarolsView);
      card.appendChild(p); card.appendChild(b); root.appendChild(card);
    });
  }
  function leaveCarolsView() {
    carolsViewOpen = false;
    if (window.NfCarolsView) window.NfCarolsView.leave();
  }
  // ── Live Tonic Solfa (Pro; assets/live-solfa-view.js): every note named in solfa as it is sung ──
  // Reached from Practice's "Live Tonic Solfa" tile and /app?view=live (the tool page's button). The server meters it
  // (api/live-solfa: 3 minutes a session, 30 a day); a free account or a visitor is shown what it is and Pro. Its files
  // load on first open.
  var LIVE_ASSETS = ["/assets/live-solfa.css?v=2", "/assets/pitch-track.js?v=1", "/assets/live-solfa.js?v=1", "/assets/live-solfa-view.js?v=1"];
  var liveViewOpen = false;
  function openLiveView() {
    liveViewOpen = true;
    var at = epoch, root = $("live-root");
    var go = function () {
      if (at !== epoch || !liveViewOpen) return;
      window.NfLiveSolfaView.open(root, {
        request: request, track: track,
        guest: function () { return guest || !tokens(); },
        signUp: function () { openAuth("login"); },
        upgrade: function (why) { openUpgrade("locked", why); }
      });
    };
    if (window.NfLiveSolfaView) { go(); return; }
    Promise.all(LIVE_ASSETS.map(loadAsset)).then(go, function () {
      if (at !== epoch || !liveViewOpen) return;
      root.innerHTML = "";
      var card = document.createElement("div"); card.className = "card";
      var p = document.createElement("p"); p.textContent = "Live Tonic Solfa didn't load. Check your connection and try again.";
      var b = document.createElement("button"); b.type = "button"; b.className = "btn btn-ghost"; label(b, "restart", "Try again");
      b.addEventListener("click", openLiveView);
      card.appendChild(p); card.appendChild(b); root.appendChild(card);
    });
  }
  function leaveLiveView() {
    liveViewOpen = false;
    if (window.NfLiveSolfaView) window.NfLiveSolfaView.leave();
  }

  // ── Write a song (assets/write-song-view.js; /app?view=write, the sidebar and Home's chip) ──
  // Describe a song (or bring its words) and it is written, sung over a band and read into a sheet (api/music). Switched
  // off it says "Coming soon" and sends nothing. A ready song opens as its saved sheet, its recording above it. The files
  // load on first open.
  var WRITE_ASSETS = ["/assets/write-song.css?v=1", "/assets/write-song-view.js?v=1"];
  var writeViewOpen = false;
  /** GET /api/music (on or off, the allowance, the presets, allowDownload), kept a minute for this account. */
  var music = { home: null, at: 0, epoch: -1 };
  function musicHome(fresh) {
    if (music.epoch !== epoch) { music.home = null; music.epoch = epoch; }
    if (!fresh && music.home && Date.now() - music.at < 60000) return Promise.resolve(music.home);
    var at = epoch;
    return request("/api/music").then(function (h) {
      if (at === epoch) { music.home = h; music.at = Date.now(); music.epoch = epoch; }
      return h;
    });
  }
  /** Whether GET /api/music has said Write a song is open (unread, or read for another account: not yet). */
  function musicOpen() { return music.epoch === epoch && !!(music.home && music.home.enabled === true); }
  /**
   * Pro's music perk (the plans, the member's list, the Pro card, the account note) says "coming soon" until GET /api/music
   * says it is open, so nobody pays for what Pro does not yet do. Read through musicHome's own minute's cache.
   */
  function applyMusicPerks() {
    var open = musicOpen();
    document.querySelectorAll("[data-music-perk]").forEach(function (el) { el.textContent = el.getAttribute(open ? "data-open" : "data-soon"); });
  }
  function musicPerks() {
    applyMusicPerks();
    if (musicOpen()) return;
    var at = epoch;
    musicHome().then(function () { if (at === epoch && musicOpen()) { applyMusicPerks(); if (!$("view-account").classList.contains("hidden")) renderAccount(); } }, function () { /* unread: still coming soon */ });
  }
  /**
   * The launch card for Write a song (assets/news-card.js): once, on Home with no sheet or dialog open, for a signed-in
   * account; Try it opens the write view here. The card's own rules decide whether it is due (open, unseen, calm).
   */
  function offerNewsCard() {
    if (guest || !me || !window.NfNewsCard || typeof window.NfNewsCard.offer !== "function") return;
    if (typeof window.NfNewsCard.worthAsking === "function" && !window.NfNewsCard.worthAsking()) return; // spent or offered: no request
    var at = epoch;
    musicHome().then(function (h) {
      if (at !== epoch) return;
      window.NfNewsCard.offer({
        home: h,
        onTry: function () { goView("write"); },
        stillOk: function () {
          return at === epoch && viewNow === "transcribe" && !document.body.classList.contains("is-focus") &&
            !document.querySelector(".modal:not(.hidden), .onb:not(.hidden)");
        },
      });
    }, function () { /* unread: no card */ });
  }
  function openWriteView() {
    writeViewOpen = true;
    var at = epoch, root = $("write-root");
    var go = function () {
      if (at !== epoch || !writeViewOpen) return;
      window.NfWriteSongView.open(root, {
        request: request, stream: openEventStream, track: track,
        guest: function () { return guest || !tokens(); },
        signIn: function () { openAuth("login"); },
        signUp: function () { openAuth("register"); },
        upgrade: function (why) { openUpgrade("locked", why); },
        onHome: function (h) { music.home = h; music.at = Date.now(); music.epoch = epoch; },
        openSheet: function (savedId, songId) { openSaved(savedId, { songId: songId }); }
      });
    };
    if (window.NfWriteSongView) { go(); return; }
    Promise.all(WRITE_ASSETS.map(loadAsset)).then(go, function () {
      if (at !== epoch || !writeViewOpen) return;
      root.innerHTML = "";
      var card = document.createElement("div"); card.className = "card";
      var p = document.createElement("p"); p.textContent = "Write a song didn't load. Check your connection and try again.";
      var b = document.createElement("button"); b.type = "button"; b.className = "btn btn-ghost"; label(b, "restart", "Try again");
      b.addEventListener("click", openWriteView);
      card.appendChild(p); card.appendChild(b); root.appendChild(card);
    });
  }
  function leaveWriteView() {
    writeViewOpen = false;
    if (window.NfWriteSongView) window.NfWriteSongView.leave();
  }
  /**
   * A written song's sheet (the API's writtenSong): its recording shows above it, and whether its files may be handed out
   * waits on GET /api/music's allowDownload, read once here (until it answers, they may not: fail closed).
   */
  function readMusicFor() {
    if (!current || !current.writtenSong || guest) return;
    var owner = current;
    musicHome().then(function () {
      if (current !== owner) return;
      renderRecording(); renderBackingDownload(); syncActions();
    }, function () { /* unread: allowDownload stays off */ });
  }
  /** Whether what NoteFusion's music partner made may be handed out as a file (the API says; off by default). */
  function musicDownloads() { return music.epoch === epoch && !!(music.home && music.home.allowDownload === true); }
  /** The written song's recording, above its sheet: played here; a file only when downloads are allowed. */
  var recording = { songId: null, url: null, loading: false };
  function renderRecording() {
    var box = $("r-recording"), audio = $("r-recording-audio"), id = current && current.writtenSong ? current.musicSongId : null;
    if (!id || guest) { hide(box); if (!audio.paused) audio.pause(); return; }
    show(box);
    if (recording.songId !== id) {
      if (recording.url) URL.revokeObjectURL(recording.url);
      recording = { songId: id, url: null, loading: false };
      audio.removeAttribute("src");
    }
    if (recording.url) { hide($("r-recording-play")); show(audio); if (audio.getAttribute("src") !== recording.url) audio.src = recording.url; }
    else { show($("r-recording-play")); hide(audio); }
    $("r-recording-play").disabled = recording.loading;
    (musicDownloads() ? show : hide)($("r-recording-download"));
  }
  $("r-recording-audio").addEventListener("contextmenu", function (e) { if (!musicDownloads()) e.preventDefault(); });
  $("r-recording-audio").addEventListener("play", function () { if (player) player.pause(); });
  $("r-recording-play").addEventListener("click", function () {
    var id = current && current.musicSongId, at = epoch;
    if (!id || recording.loading) return;
    recording.loading = true; renderRecording();
    requestBytes("/api/music/songs/" + encodeURIComponent(id) + "/audio").then(function (bytes) {
      if (recording.songId !== id) return;
      recording.loading = false;
      recording.url = URL.createObjectURL(new Blob([bytes], { type: "audio/mpeg" }));
      if (at !== epoch) return;
      renderRecording();
      var audio = $("r-recording-audio"), p = audio.play();
      if (p && p.catch) p.catch(function () { /* the controls are there to press */ });
    }, function (err) {
      if (recording.songId === id) recording.loading = false;
      if (at !== epoch) return;
      renderRecording();
      showToast((err && err.message) || "The recording didn't load. Check your connection and try again.");
    });
  });
  $("r-recording-download").addEventListener("click", function () {
    var id = current && current.musicSongId;
    if (!id || !musicDownloads()) return;
    requestBytes("/api/music/songs/" + encodeURIComponent(id) + "/audio?download=1").then(function (bytes) {
      download(safeName($("r-title").textContent) + ".mp3", new Blob([bytes], { type: "audio/mpeg" }));
    }, function (err) { showToast((err && err.message) || "The recording didn't download. Try again."); });
  });
  /** The ways in (the sidebar's Carols, Home's pine line): while the Christmas season is on for this page. */
  function showCarolsWay() {
    var on = !!(window.NfSeason && window.NfSeason.christmas);
    document.querySelectorAll('[data-view="carols"]').forEach(function (b) { b.classList.toggle("hidden", !on); });
    on ? show($("season-tracks")) : hide($("season-tracks"));
  }
  document.addEventListener("nf-season", showCarolsWay);
  showCarolsWay();
  $("season-tracks").addEventListener("click", function () { track("Season: carol tracks link"); goView("carols"); });

  // ── Notes (assets/assistant-view.js): questions about a sheet, a page of music or a hymn ──
  // Only for an account the API lets in: GET /api/assistant answers 200 (in phase 1, the admins), else 404 and nothing
  // shows. The ways in (the sidebar, the account menu) show once it has answered and the view's stylesheet is in; the
  // view's scripts load on first open. The result no longer offers "Ask Notes about this sheet" (owner's call, 7 Dec 2026).
  var ASSISTANT_CSS = "/assets/assistant-view.css?v=4";
  var ASSISTANT_ASSETS = [ASSISTANT_CSS, "/assets/assistant-answer.js?v=6", "/assets/assistant-view.js?v=11"];
  var assistantOn = false, assistantSoon = false, assistantCheck = null, assistantViewOpen = false;
  function checkAssistant() {
    if (guest || !tokens()) return Promise.resolve(false);
    var at = epoch;
    assistantCheck = request("/api/assistant").then(function (h) {
      assistantSoon = !!(h && h.comingSoon);
      return loadAsset(ASSISTANT_CSS).then(function () { return true; }, function () { return false; });
    }, function () { return false; }).then(function (on) {
      if (at !== epoch) return false;
      showAssistant(on);
      if (!on && viewNow === "assistant") setView("transcribe");
      return on;
    });
    return assistantCheck;
  }
  function showAssistant(on) {
    assistantOn = on;
    document.querySelectorAll('[data-view="assistant"]').forEach(function (b) { b.classList.toggle("hidden", !on); });
  }
  /** The Library sheet the result shows: a saved one's, or the copy filed when its job finished; none for a guest's preview. */
  function resultSheetId() {
    return !guest && current && current.result ? current.savedId || current.filedId || null : null;
  }
  function openAssistantView() {
    assistantViewOpen = true;
    var at = epoch, root = $("assistant-root");
    var go = function () {
      if (at !== epoch || !assistantViewOpen) return;
      window.NfAssistantView.open(root, {
        request: request, upload: upload, stream: openEventStream, track: track, sheet: null, comingSoon: assistantSoon,
        onApplied: assistantApplied, onBar: assistantShowBar, liveSheet: assistantLiveSheet, confirm: confirmDialog,
        onOff: function () { showAssistant(false); if (viewNow === "assistant") setView("transcribe"); },
        openUpgrade: function () { openUpgrade(); },
        // "Get 100 more": a Pro member's Notes pack, through the one song's checkout, return and watch (below). `bought` is
        // the credits bought so far (the home's credits.boughtTotal), so the return knows the pack when it lands.
        buyPack: function (plan, btn, bought, say) { checkout(plan, btn, { notesBought: bought, say: say }); },
        money: money
      });
    };
    if (window.NfAssistantView) { go(); return; }
    Promise.all(ASSISTANT_ASSETS.map(loadAsset)).then(go, function () {
      if (at !== epoch || !assistantViewOpen) return;
      root.innerHTML = "";
      var card = document.createElement("div"); card.className = "card";
      var p = document.createElement("p"); p.textContent = "Notes didn't load. Check your connection and try again.";
      var b = document.createElement("button"); b.type = "button"; b.className = "btn btn-ghost"; label(b, "restart", "Try again");
      b.addEventListener("click", function () { openAssistantView(); });
      card.appendChild(p); card.appendChild(b); root.appendChild(card);
    });
  }
  function leaveAssistantView() {
    assistantViewOpen = false;
    if (window.NfAssistantView) window.NfAssistantView.leave();
  }
  /**
   * The result on screen as Notes makes a change on it, when it is that sheet and not yet saved: a fresh result keeps its
   * own fixes (and a key or metre moved here) on the page until Save, so the Library's copy alone would miss them. A saved
   * sheet's are on the server already: null, and Notes reads the Library.
   */
  function assistantLiveSheet(id) {
    if (!current || !current.result || current.savedId || resultSheetId() !== id) return null;
    var r = current.result;
    return { id: id, notes: r.notes || [], key: r.key, timeSignature: r.timeSignature, musicXml: r.musicXml || "", tempo: r.tempo };
  }
  /**
   * A change Notes offered, applied to a sheet (the view has kept it, as Fix a note keeps one): the result takes it when
   * that sheet is the one on screen, drawn when the result is next in sight. A saved sheet's Undo (Fix a note's) takes it
   * back on the server too; a fresh result's copy carries it to Save, as its own fixes do.
   */
  function assistantApplied(sheet) {
    libraryCache = null;
    if (!sheet || resultSheetId() !== sheet.id) return;
    var r = current.result;
    if (current.savedId === sheet.id) (current.fixUndo = current.fixUndo || []).push({ result: r, said: sheet.said });
    // A sheet corrected by hand is not asked which doh or which hymn it is: either answer would undo the correction.
    current.dohAnswered = true; current.hymnAnswered = true;
    current.result = Object.assign({}, r, {
      notes: sheet.notes, musicXml: sheet.musicXml || r.musicXml,
      solfaLines: C.renderLines(sheet.notes, C.keyHeader(r.key), r.timeSignature)
    });
    if ($("view-transcribe").classList.contains("hidden")) current.redraw = true; else showResult(current.result);
  }
  /**
   * A bar chip in an answer (or "About …", `bar` null): the sheet it is about, on its staff, that bar in sight. The sheet on
   * screen is shown again (Back returns to Notes); another is opened from the Library first.
   */
  function assistantShowBar(sheetId, bar) {
    if (!sheetId) return;
    if (resultSheetId() === sheetId) {
      if (window.NfBack) NfBack.push(function () { setView("assistant"); });
      setView("transcribe");
    } else openSaved(sheetId);
    if (bar === null || bar === undefined) return;
    var tries = 0, at = epoch;
    // The staff is drawn (or the sheet opened) in a moment: looked for until it is, for 8 s at most.
    (function look() {
      if (at !== epoch) return;
      if (viewNow === "transcribe" && resultSheetId() === sheetId) {
        if ($("r-staff").classList.contains("hidden")) document.querySelector('.result-tabs [data-view="staff"]').click();
        var measure = $("sheet").querySelector('g.vf-measure[id="' + bar + '"]');
        if (measure && measure.getBoundingClientRect().height > 0) {
          measure.scrollIntoView({ block: "center", inline: "nearest", behavior: glide() });
          return;
        }
      }
      if (++tries < 40) setTimeout(look, 200);
    })();
  }
  /**
   * The home chip: the streak and the XP, a tap from today's drill (the phone's Home chip); "Start practising" for an
   * account that has not practised yet. It fills the place the slot held from the first paint.
   */
  function renderPracticeChip(p) {
    var chip = $("practice-chip");
    hide($("practice-slot"));
    if (!p || !p.streak || !p.level) { hide(chip); hide($("season-carols")); return; }
    var start = !p.xp && !p.streak.current && !p.streak.best;
    chip.classList.toggle("is-start", start);
    chip.classList.toggle("is-on", p.streak.current > 0);
    $("practice-chip-streak").textContent = p.streak.current;
    var xp = String(Math.round(p.xp)).replace(/\B(?=(\d{3})+(?!\d))/g, ","); // "12,450", as Practice writes it
    $("practice-chip-xp").textContent = xp + " XP";
    chip.setAttribute("aria-label", start ? "Start practising: open Practice" : "Practice: " + p.streak.current + "-day streak, " + xp + " XP, level " + p.level.name);
    show(chip);
    renderSeasonCarols(p);
  }
  /**
   * The season's path, while its season is on for this account (the progress carries it): one link under the
   * greeting to the path in Practice, in the season's tint — pine "Sing the carols · 2 of 6" (board d-christmas/06),
   * pumpkin "The Midnight path · 2 of 6" (board j-halloween/06).
   */
  var SEASON_CSS = "/assets/season.css?v=4";
  function renderSeasonCarols(p) {
    var link = $("season-carols"), season = p && p.season;
    if (!season) { hide(link); return; }
    var halloween = season.season === "halloween";
    loadAsset(SEASON_CSS).then(function () {
      link.classList.toggle("season-halloween", halloween);
      link.classList.toggle("season-christmas", !halloween);
      $("season-carols-icon").setAttribute("href", halloween ? "/assets/icons.svg#i-ghost" : "/assets/icons.svg#i-snowflake");
      $("season-carols-text").textContent = (halloween ? season.title : "Sing the carols") + " · " + season.sung + " of " + season.total;
      link.setAttribute("aria-label", season.title + ": " + season.sung + " of " + season.total + " sung. Open " + (halloween ? "the Midnight path" : "the carols") + " in Practice");
      link.setAttribute("data-season-path", halloween ? "halloween" : "christmas");
      show(link);
    }, function () { hide(link); });
  }
  /** The home's question: Halloween's own while it is on (assets/season.js says so); Christmas keeps the everyday one. */
  function homeQuestion() {
    var S = window.NfSeason;
    return S && S.halloween ? "What are we singing this Halloween?" : "What are we writing out today?";
  }
  document.addEventListener("nf-season", function () { if (me && !guest) $("home-sub").textContent = homeQuestion(); });
  $("season-carols").addEventListener("click", function () {
    track($("season-carols").getAttribute("data-season-path") === "halloween" ? "Season: midnight path link" : "Season: carols link");
    practiceOpensOn = "season"; setView("practice");
  });
  function loadPracticeChip() {
    var at = epoch;
    var go = function () {
      if (at !== epoch || guest || !tokens()) return;
      request("/api/practice/progress").then(function (p) { if (at === epoch) renderPracticeChip(p); }, function () { if (at === epoch) hide($("practice-slot")); /* no chip; the menu still leads there */ });
    };
    if (window.requestIdleCallback) window.requestIdleCallback(go, { timeout: 3000 }); else setTimeout(go, 1200);
  }
  $("practice-chip").addEventListener("click", function () { track("Practice chip"); setView("practice"); });

  /** The saved sheets, fetched once and shared by the library, the account view and the sidebar. */
  function fetchLibrary(force) {
    var p = libraryCache && !force ? Promise.resolve(libraryCache) : request("/api/library").then(function (items) {
      // A sheet deleted a moment ago is still on the server until its Undo runs out: it stays out of the list.
      libraryCache = (items || []).filter(function (x) { return !pendingDelete || x.id !== pendingDelete.it.id; });
      return libraryCache;
    });
    return p.then(function (items) { renderRecents(items); return items; });
  }
  function renderRecents(items) {
    var list = $("recents-list"); list.innerHTML = "";
    (items || []).slice(0, 6).forEach(function (it) {
      var b = document.createElement("button"); b.type = "button"; b.className = "recent-item"; b.setAttribute("data-track", "Recent sheet"); b.textContent = it.title || "Untitled"; b.title = it.title || "Untitled";
      b.addEventListener("click", function () { openSaved(it.id); });
      list.appendChild(b);
    });
    (items && items.length) ? show($("recents")) : hide($("recents"));
    renderHomeRecent(items);
  }
  /** Home's Recent, as the phone's: the newest three, each with its opening solfa, key and day; a tap opens it. */
  function renderHomeRecent(items) {
    var list = $("home-recent-list"); list.innerHTML = "";
    var rows = (items || []).slice(0, 3);
    rows.forEach(function (it) {
      var b = document.createElement("button"); b.type = "button"; b.className = "home-recent-row"; b.setAttribute("data-track", "Home recent sheet");
      var ic = document.createElement("span"); ic.className = "home-recent-ic"; ic.innerHTML = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-music"/></svg>';
      var text = document.createElement("span"); text.className = "home-recent-text";
      var t = document.createElement("b"); t.textContent = it.title || "Untitled";
      var sol = document.createElement("span"); sol.className = "home-recent-solfa"; sol.textContent = openingSolfa(it);
      text.appendChild(t); if (sol.textContent) text.appendChild(sol);
      var when = document.createElement("span"); when.className = "home-recent-when"; when.textContent = shortDate(it.createdAtUtc);
      b.appendChild(ic); b.appendChild(text); b.appendChild(when);
      b.addEventListener("click", function () { openSaved(it.id); });
      list.appendChild(b);
    });
    rows.length && !guest ? show($("home-recent")) : hide($("home-recent"));
  }
  $("home-recent-all").addEventListener("click", function () { track("Home recent: see all"); setView("library"); });

  var libraryCache = null;
  var libFolder = null; // the folder chip selected; null is "All"
  function foldersOf(items) {
    var seen = {};
    (items || []).forEach(function (it) { if (it.folder) seen[it.folder] = (seen[it.folder] || 0) + 1; });
    return Object.keys(seen).sort(function (a, b) { return a.localeCompare(b); }).map(function (name) { return { name: name, count: seen[name] }; });
  }
  /** Folder chips over the list, and the bar to share or rename the chosen folder. */
  function renderFolders(items) {
    var folders = foldersOf(items), box = $("lib-folders");
    if (libFolder && !folders.some(function (f) { return f.name === libFolder; })) libFolder = null;
    closeFolderMenu(false);
    box.innerHTML = "";
    if (!folders.length) { hide(box); hide($("lib-folder-bar")); return; }
    [{ name: null, count: items.length }].concat(folders).forEach(function (f) {
      var chip = document.createElement("button"); chip.type = "button"; chip.className = "lib-chip" + (f.name === libFolder ? " on" : "");
      chip.setAttribute("role", "tab"); chip.setAttribute("aria-selected", String(f.name === libFolder)); chip.setAttribute("data-track", f.name ? "Folder chip" : "All folders chip");
      chip.textContent = (f.name || "All") + " · " + f.count;
      chip.addEventListener("click", function () { libFolder = f.name; renderFolders(libraryCache || []); filterLibrary(); });
      box.appendChild(chip);
    });
    show(box);
    if (libFolder) {
      $("lib-folder-name").textContent = libFolder;
      hide($("lib-folder-share-row"));
      show($("lib-folder-bar"));
    } else hide($("lib-folder-bar"));
  }
  /** A saved sheet's opening notes in solfa ("s, d m d m r d l,"), from the preview every read carries; "" without one. */
  function openingSolfa(it) { return (it.preview || []).map(function (n) { return (n.solfa || "") + (n.octaveMark || ""); }).join(" "); }
  /** "18 Oct" this year, "20 Dec 2025" before it: in the reader's own order. */
  function shortDate(iso) {
    var d = new Date(iso);
    if (isNaN(d)) return "";
    var opts = { day: "numeric", month: "short" };
    if (d.getFullYear() !== new Date().getFullYear()) opts.year = "numeric";
    return d.toLocaleDateString(undefined, opts);
  }
  /** Search text as people type it: no accents ("noel" finds "Noël"), no case, punctuation as spaces. */
  function fold(text) {
    return String(text || "").normalize("NFD").replace(/[\u0300-\u036f]/g, "").toLowerCase().replace(/[^a-z0-9]+/g, " ").trim();
  }
  /**
   * A Library action's failure, said in the Library (an alert under its heading), not in the studio's alert, which
   * sits inside the hidden Transcribe view; elsewhere it falls back to that one.
   */
  function libAlert(text) {
    var box = viewNow === "library" ? $("lib-alert") : $("app-alert");
    alertIn(box, "danger", text);
    if (box.scrollIntoView) box.scrollIntoView({ block: "nearest" });
  }
  function filterLibrary() {
    var words = fold($("lib-search").value).split(" ").filter(Boolean), shown = 0;
    document.querySelectorAll("#lib-list .lib-item").forEach(function (card) {
      // Every word typed, anywhere in the title, the folder or the key.
      var match = words.every(function (w) { return card.dataset.search.indexOf(w) >= 0; }) && (!libFolder || card.dataset.folder === libFolder);
      card.classList.toggle("hidden", !match);
      if (match) shown++;
    });
    // A date's heading only over sheets still shown (inside a folder and while searching too).
    document.querySelectorAll("#lib-list .lib-group-h").forEach(function (gh) {
      gh.classList.toggle("hidden", !document.querySelector('#lib-list .lib-item[data-group="' + gh.dataset.group + '"]:not(.hidden)'));
    });
    // A search that hides every sheet says so, rather than leaving an empty page.
    var none = $("lib-no-match");
    if (none) {
      none.textContent = words.length ? "No sheets match \u201c" + $("lib-search").value.trim() + "\u201d. Try fewer words, or clear the search." : "No sheets in this folder.";
      none.hidden = shown > 0 || !document.querySelector("#lib-list .lib-item");
    }
  }
  /**
   * A tap anywhere on a sheet's card opens it (the title is the biggest target there is); the card's own controls and
   * its ⋯ menu keep their jobs, and a tap that only closed that menu opens nothing. Keyboards and screen readers use
   * Open (in the ⋯ menu on the account's own sheets).
   */
  function opensOnTap(card, open) {
    card.addEventListener("click", function (e) {
      if (e !== sheetMenuClosedBy && !e.target.closest("button, select, a, input, label, .lib-menu")) open();
    });
  }
  /**
   * A folder's name, asked in the app's own dialog (it was the browser's prompt): `title` and `action` say what it is
   * for, `name` is what the field starts with, `onName(name)` gets the trimmed name and `onCancel` runs when none is given.
   */
  var folderAsk = null;
  function askFolderName(opts) {
    folderAsk = opts;
    $("folder-dialog-title").textContent = opts.title;
    $("folder-save").textContent = opts.action;
    clearFieldError("folder-input");
    $("folder-input").value = opts.name || "";
    openDialog("folder-dialog", "folder-input", function () {
      var asked = folderAsk; folderAsk = null;
      if (asked && !asked.given && asked.onCancel) asked.onCancel();
    });
    $("folder-input").select();
  }
  $("folder-form").addEventListener("submit", function (e) {
    e.preventDefault();
    var asked = folderAsk, name = $("folder-input").value.trim();
    if (!asked) return;
    if (!name) { fieldError("folder-input", "Give the folder a name."); $("folder-input").focus(); return; }
    asked.given = true;
    closeDialog();
    asked.onName(name);
  });
  $("folder-input").addEventListener("input", function () { clearFieldError("folder-input"); });
  /** Files a sheet: an existing folder, a new one ("__new" asks its name), or none (null). */
  function fileSheet(it, value) {
    if (value === "__new") {
      askFolderName({ title: "New folder", action: "Create", onName: function (name) { fileSheet(it, name); } });
      return;
    }
    var name = value;
    request("/api/library/" + it.id + "/folder", { method: "PUT", body: { folder: name || null } })
      .then(function () {
        it.folder = name || null; track("Filed sheet");
        // Drawn again, the card's ⋯ is a new button: the keyboard goes back to it, unless it went somewhere meanwhile.
        loadLibrary(false).then(function () {
          var card = sheetCard(it.id), more = card && !card.classList.contains("hidden") && card.querySelector(".lib-card-more");
          if (more && (!document.activeElement || document.activeElement === document.body)) more.focus({ preventScroll: true });
        });
      }, function (err) { libAlert("Could not move the sheet: " + (err.message || err)); });
  }
  $("lib-folder-share").addEventListener("click", function () {
    if (!libFolder) return;
    var btn = $("lib-folder-share"); btn.disabled = true;
    request("/api/library/folders/share", { method: "POST", body: { folder: libFolder } })
      .then(function (link) {
        $("lib-folder-url").value = link.url || ("https://notefusion.studio/app/sheet/?f=" + encodeURIComponent(link.token));
        show($("lib-folder-share-row")); $("lib-folder-url").select(); track("Shared folder"); libraryCache = null;
      })
      .catch(function (err) { libAlert("Could not share the folder: " + (err.message || err)); })
      .finally(function () { btn.disabled = false; });
  });
  $("lib-folder-copy").addEventListener("click", function () {
    var url = $("lib-folder-url").value;
    (navigator.clipboard ? navigator.clipboard.writeText(url) : Promise.reject()).then(function () { $("lib-folder-copy").textContent = "Copied"; setTimeout(function () { $("lib-folder-copy").textContent = "Copy"; }, 1500); }, function () { $("lib-folder-url").select(); });
  });
  // ── The folder's ⋯ menu: Rename, and Stop sharing once a link is out (board m-ux-medium W3c) ──
  // A menu button: Enter, Space or a tap opens it on its first item, the arrows move between items, and Escape, Tab or a
  // tap outside closes it (Escape hands the focus back to ⋯).
  function folderMenuItems() {
    return Array.prototype.filter.call($("lib-folder-menu").querySelectorAll("[role=menuitem]"), function (b) { return !b.hidden; });
  }
  function openFolderMenu() {
    var shared = !$("lib-folder-share-row").classList.contains("hidden");
    $("lib-folder-stop").hidden = !shared; $("lib-folder-stop-sep").hidden = !shared;
    show($("lib-folder-menu")); $("lib-folder-more").setAttribute("aria-expanded", "true");
    folderMenuItems()[0].focus();
  }
  function closeFolderMenu(focusBack) {
    if ($("lib-folder-menu").classList.contains("hidden")) return;
    hide($("lib-folder-menu")); $("lib-folder-more").setAttribute("aria-expanded", "false");
    if (focusBack) $("lib-folder-more").focus();
  }
  $("lib-folder-more").addEventListener("click", function (e) {
    e.stopPropagation();
    $("lib-folder-menu").classList.contains("hidden") ? openFolderMenu() : closeFolderMenu(true);
  });
  $("lib-folder-menu").addEventListener("keydown", function (e) {
    var items = folderMenuItems(), at = items.indexOf(document.activeElement);
    if (e.key === "ArrowDown" || e.key === "ArrowUp") { e.preventDefault(); items[(at + (e.key === "ArrowDown" ? 1 : items.length - 1)) % items.length].focus(); }
    else if (e.key === "Home" || e.key === "End") { e.preventDefault(); items[e.key === "Home" ? 0 : items.length - 1].focus(); }
    else if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); closeFolderMenu(true); }
    else if (e.key === "Tab") closeFolderMenu(false);
  });
  document.addEventListener("click", function (e) { if (!$("lib-folder-menu").contains(e.target)) closeFolderMenu(false); });
  $("lib-folder-stop").addEventListener("click", function () {
    closeFolderMenu(true);
    if (!libFolder) return;
    var folder = libFolder;
    // The link dies for everyone who has it, and sharing again makes a new one: asked first, like a delete.
    confirmDialog("Stop sharing \u201c" + folder + "\u201d?", "Everyone with the link loses it, and sharing again makes a new link.", "Stop sharing", function () {
      request("/api/library/folders/share?folder=" + encodeURIComponent(folder), { method: "DELETE" })
        .then(function () { hide($("lib-folder-share-row")); })
        .catch(function (err) { libAlert("Could not stop sharing: " + (err.message || err)); });
    });
  });
  $("lib-folder-rename").addEventListener("click", function () {
    closeFolderMenu(true);
    if (!libFolder) return;
    var from = libFolder;
    askFolderName({ title: "Rename “" + from + "”", action: "Rename", name: from, onName: function (to) {
      if (to === from) return;
      request("/api/library/folders", { method: "PUT", body: { from: from, to: to } })
        .then(function () {
          // Renamed in the list as it stands, without a reload to the skeleton.
          (libraryCache || []).forEach(function (x) { if (x.folder === from) x.folder = to; });
          libFolder = to; loadLibrary(false);
        })
        .catch(function (err) { libAlert("Could not rename the folder: " + (err.message || err)); });
    } });
  });

  // ── A sheet's ⋯ menu (board n-ux-low V2a): Open, Move to a folder…, Share with the choir (in one), Delete ──
  // The folder's menu's ways: Enter, Space or a tap opens it on its first item, the arrows move between items, and
  // Escape, Tab or a tap outside closes it (Escape hands the focus back to ⋯). "Move to a folder…" turns the same menu
  // into the folders, then New folder….
  var sheetMenu = null; // { el, more, it } while one is open
  var sheetMenuClosedBy = null; // the tap that closed it, which opens nothing else (opensOnTap)
  function sheetCard(id) {
    return Array.prototype.filter.call(document.querySelectorAll("#lib-list .lib-item"), function (c) { return c.dataset.id === String(id); })[0];
  }
  /** How the tune opens, in solfa, as the phone's rows show it, then the key and a short date ("18 Oct"). */
  function sheetMeta(it) {
    return [openingSolfa(it), it.key, shortDate(it.createdAtUtc)].filter(Boolean).join(" · ") + (it.shareToken ? " · shared" : "") + (it.sharedWithChoir ? " · in the choir library" : "");
  }
  function sheetMenuItems() { return sheetMenu ? Array.prototype.slice.call(sheetMenu.el.querySelectorAll("[role^=menuitem]")) : []; }
  function closeSheetMenu(focusBack) {
    var m = sheetMenu;
    if (!m) return;
    sheetMenu = null;
    m.el.remove(); m.more.setAttribute("aria-expanded", "false"); m.more.removeAttribute("aria-controls");
    if (focusBack) m.more.focus();
  }
  function openSheetMenu(card, more, it) {
    closeFolderMenu(false);
    var el = document.createElement("span"); el.className = "lib-menu lib-sheet-menu"; el.id = "lib-sheet-menu";
    el.setAttribute("role", "menu"); el.setAttribute("aria-label", it.title || "Untitled");
    el.addEventListener("keydown", function (e) {
      var items = sheetMenuItems(), at = items.indexOf(document.activeElement);
      if (e.key === "ArrowDown" || e.key === "ArrowUp") { e.preventDefault(); items[(at + (e.key === "ArrowDown" ? 1 : items.length - 1)) % items.length].focus(); }
      else if (e.key === "Home" || e.key === "End") { e.preventDefault(); items[e.key === "Home" ? 0 : items.length - 1].focus(); }
      else if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); closeSheetMenu(true); }
      else if (e.key === "Tab") closeSheetMenu(false);
    });
    card.appendChild(el);
    sheetMenu = { el: el, more: more, it: it };
    more.setAttribute("aria-expanded", "true"); more.setAttribute("aria-controls", el.id);
    sheetMenuMain(it);
  }
  function menuItem(text, onPick, opts) {
    var b = document.createElement("button"); b.type = "button"; b.textContent = text;
    b.setAttribute("role", opts && opts.checked != null ? "menuitemradio" : "menuitem");
    if (opts && opts.checked != null) {
      b.setAttribute("aria-checked", String(opts.checked));
      if (opts.checked) b.insertAdjacentHTML("beforeend", '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-check"/></svg>');
    }
    if (opts && opts.danger) b.className = "danger";
    b.addEventListener("click", onPick);
    return b;
  }
  function menuSep() { var s = document.createElement("span"); s.className = "lib-menu-sep"; s.setAttribute("role", "separator"); return s; }
  /** The menu's items, the keyboard on the first, the whole menu on screen (above the tab bar). */
  function fillSheetMenu(items) {
    var el = sheetMenu.el; el.textContent = "";
    items.forEach(function (x) { el.appendChild(x); });
    sheetMenuItems()[0].focus({ preventScroll: true });
    if (el.scrollIntoView) el.scrollIntoView({ block: "nearest" });
  }
  function sheetMenuMain(it) {
    var items = [
      menuItem("Open", function () { closeSheetMenu(false); openSaved(it.id); }),
      menuItem("Move to a folder…", function () { sheetMenuFolders(it); })
    ];
    if (sub && sub.choirName) items.push(menuItem(it.sharedWithChoir ? "Take it out of the choir library" : "Share with " + sub.choirName, function () { closeSheetMenu(true); shareWithChoir(it); }));
    items.push(menuSep(), menuItem("Delete", function () { closeSheetMenu(false); deleteSheet(it); }, { danger: true }));
    fillSheetMenu(items);
  }
  /** The folders as a short list (the sheet's own ticked, and No folder to take it out of one), then New folder…. */
  function sheetMenuFolders(it) {
    var items = (it.folder ? [null] : []).concat(foldersOf(libraryCache).map(function (f) { return f.name; })).map(function (name) {
      return menuItem(name || "No folder", function () {
        closeSheetMenu(true);
        if (name !== (it.folder || null)) fileSheet(it, name);
      }, { checked: name === (it.folder || null) });
    });
    if (items.length) items.push(menuSep());
    items.push(menuItem("New folder…", function () { closeSheetMenu(true); fileSheet(it, "__new"); }));
    fillSheetMenu(items);
  }
  // A tap anywhere else closes it; seen first (capture), so the folder's ⋯ and a card's own tap find it closed.
  document.addEventListener("click", function (e) {
    if (sheetMenu && !sheetMenu.el.contains(e.target) && !sheetMenu.more.contains(e.target)) { sheetMenuClosedBy = e; closeSheetMenu(false); }
  }, true);
  function sheetMore(card, it) {
    var more = document.createElement("button"); more.type = "button"; more.className = "lib-card-more";
    more.setAttribute("aria-haspopup", "menu"); more.setAttribute("aria-expanded", "false"); more.setAttribute("aria-label", "More for " + (it.title || "Untitled"));
    more.innerHTML = '<svg class="ic" viewBox="0 0 24 24" aria-hidden="true"><circle cx="5" cy="12" r="1.8"/><circle cx="12" cy="12" r="1.8"/><circle cx="19" cy="12" r="1.8"/></svg>';
    more.addEventListener("click", function () {
      if (sheetMenu && sheetMenu.more === more) closeSheetMenu(true);
      else openSheetMenu(card, more, it);
    });
    return more;
  }

  function loadLibrary(force) {
    var list = $("lib-list"), empty = $("lib-empty"), skel = $("lib-skel");
    if (!libraryCache || force) { show(skel); hide(list); hide(empty); }
    return fetchLibrary(force).then(function (items) {
      hide(skel);
      closeSheetMenu(false);
      list.innerHTML = "";
      libEmptyState(false);
      if (!items.length) { show(empty); hide(list); return; }
      hide(empty); show(list);
      renderFolders(items);
      // Under Today, This week and Earlier, on the reader's own calendar (board n-ux-low V2b).
      window.NfLibraryGroups.group(items).forEach(function (g) {
        var gh = document.createElement("h2"); gh.className = "lib-group-h"; gh.dataset.group = g.key; gh.textContent = g.title; list.appendChild(gh);
        g.items.forEach(function (it) {
          var card = document.createElement("div"); card.className = "lib-item"; card.dataset.id = it.id; card.dataset.search = fold([it.title || "Untitled", it.folder, it.key].join(" ")); card.dataset.folder = it.folder || ""; card.dataset.group = g.key;
          var badge = document.createElement("span"); badge.className = "lib-key"; badge.textContent = String(it.key || "♪").replace(/\s*(major|minor)$/i, function (m) { return /minor/i.test(m) ? "m" : ""; }); card.appendChild(badge);
          // A level under its date's h2, as the choir's cards are under the choir's own.
          var h = document.createElement("h3"); h.textContent = it.title || "Untitled"; card.appendChild(h);
          var m = document.createElement("div"); m.className = "meta"; m.textContent = sheetMeta(it); card.appendChild(m);
          if (it.folder) { var tag = document.createElement("span"); tag.className = "lib-folder-tag"; tag.textContent = it.folder; card.appendChild(tag); }
          // Its key, title, opening, key and date, and folder; everything else is behind ⋯, and a tap opens it.
          card.appendChild(sheetMore(card, it));
          opensOnTap(card, function () { openSaved(it.id); });
          list.appendChild(card);
        });
      });
      filterLibrary();
    }).catch(function (err) { hide(skel); show(empty); libEmptyState(true, err); })
      .then(renderChoirLibrary);
  }

  // ── A short note at the foot of the screen, with at most one action (board m-ux-medium W3b) ──
  // One at a time: a new note ends the one before, and that one's end runs (a deferred delete is sent).
  var toast = { timer: null, onEnd: null, onAction: null };
  function showToast(text, opts) {
    finishToast();
    opts = opts || {};
    $("app-toast-text").textContent = text;
    var btn = $("app-toast-action");
    btn.hidden = !opts.action;
    btn.textContent = opts.action || "";
    toast.onEnd = opts.onEnd || null; toast.onAction = opts.onAction || null;
    show($("app-toast"));
    toast.timer = setTimeout(finishToast, opts.ms || 4000);
  }
  /** Takes the note away without running its end (the action ran, or the account is gone). */
  function dropToast() {
    clearTimeout(toast.timer); toast.timer = null; toast.onEnd = null; toast.onAction = null;
    var had = $("app-toast").contains(document.activeElement);
    hide($("app-toast"));
    return had;
  }
  /** Its time is up (or another note takes its place): it goes, and its end runs. */
  function finishToast() {
    if (!toast.timer) return;
    var end = toast.onEnd;
    // The keyboard's place was the note's button: it lands on the Library's search rather than on nothing.
    if (dropToast() && viewNow === "library") $("lib-search").focus({ preventScroll: true });
    if (end) end();
  }
  $("app-toast-action").addEventListener("click", function () { var act = toast.onAction; dropToast(); if (act) act(); });

  // ── Delete, then Undo (board m-ux-medium W3b) ──────────────────────────────
  // The card goes at once and a note says so for 6 s with Undo; the DELETE goes when the note ends, or at once when
  // the page is hidden or left (fetch keepalive: an Undo that never ran leaves nothing to take back). No browser confirm.
  var pendingDelete = null; // { it, index, done }
  function deleteSheet(it) {
    var list = libraryCache || [], index = list.indexOf(it);
    var pd = { it: it, index: index < 0 ? list.length : index, done: false };
    showToast("Deleted “" + (it.title || "Untitled") + "”", {
      action: "Undo", ms: 6000,
      onAction: function () { undoDelete(pd); },
      onEnd: function () { sendDelete(pd); }
    });
    pendingDelete = pd;
    libraryCache = list.filter(function (x) { return x.id !== it.id; });
    loadLibrary(false);
    track("Deleted sheet");
    $("app-toast-action").focus({ preventScroll: true });
  }
  function sendDelete(pd) {
    if (pd.done) return;
    pd.done = true;
    if (pendingDelete === pd) pendingDelete = null;
    request("/api/library/" + pd.it.id, { method: "DELETE", keepalive: true })
      .then(function () { refreshUsage(); renderChoirLibrary(); })
      .catch(function (err) { restoreSheet(pd); libAlert("Could not delete: " + (err.message || err)); });
  }
  function undoDelete(pd) {
    if (pd.done) return;
    pd.done = true;
    if (pendingDelete === pd) pendingDelete = null;
    track("Undid delete");
    restoreSheet(pd).then(function () {
      // Back where it was, and the keyboard with it (on its ⋯, where Delete was).
      var open = sheetCard(pd.it.id);
      if (open && open.querySelector(".lib-card-more")) open.querySelector(".lib-card-more").focus({ preventScroll: true });
    });
  }
  function restoreSheet(pd) {
    if (!libraryCache) return loadLibrary(true);
    if (!libraryCache.some(function (x) { return x.id === pd.it.id; })) libraryCache.splice(Math.min(pd.index, libraryCache.length), 0, pd.it);
    return loadLibrary(false);
  }
  /** The page is being hidden or left: a delete still waiting on its Undo goes now. */
  function flushDelete() {
    if (!pendingDelete) return;
    var pd = pendingDelete;
    if (dropToast() && viewNow === "library") $("lib-search").focus({ preventScroll: true });
    sendDelete(pd);
  }
  window.addEventListener("pagehide", flushDelete);
  document.addEventListener("visibilitychange", function () { if (document.visibilityState === "hidden") flushDelete(); });

  // ── The choir's shared library ──────────────────────────────────────────
  /**
   * The ⋯ menu's "Share with <choir>" on one of the account's own sheets, or "Take it out of the choir library": the
   * card's line says which it is now, and a note says it was done.
   */
  function shareWithChoir(it) {
    var on = !it.sharedWithChoir;
    request("/api/choirs/mine/sheets/" + encodeURIComponent(it.id), { method: on ? "PUT" : "DELETE" })
      .then(function () {
        it.sharedWithChoir = on;
        var card = sheetCard(it.id);
        if (card) card.querySelector(".meta").textContent = sheetMeta(it);
        track(on ? "Shared with choir" : "Unshared from choir"); if (on) sfx.play("saved");
        showToast(on ? "Shared with " + ((sub && sub.choirName) || "your choir") : "Taken out of the choir library");
        renderChoirLibrary();
      })
      .catch(function (err) { libAlert("Could not share with your choir: " + (err.message || err)); });
  }
  /** The sheets the choir shared, under the account's own; only while the choir's plan runs. */
  function renderChoirLibrary() {
    var box = $("choir-lib");
    if (!sub || !sub.choirName) { hide(box); return; }
    $("choir-lib-name").textContent = sub.choirName;
    return request("/api/choirs/mine/sheets").then(function (items) {
      var list = $("choir-lib-list"); list.textContent = "";
      items = items || [];
      if (items.length) { hide($("choir-lib-empty")); show(list); } else { show($("choir-lib-empty")); hide(list); }
      items.forEach(function (it) {
        var card = document.createElement("div"); card.className = "lib-item";
        var badge = document.createElement("span"); badge.className = "lib-key"; badge.textContent = String(it.key || "♪").replace(/\s*(major|minor)$/i, function (m) { return /minor/i.test(m) ? "m" : ""; }); card.appendChild(badge);
        var h = document.createElement("h3"); h.textContent = it.title || "Untitled"; card.appendChild(h);
        var m = document.createElement("div"); m.className = "meta";
        m.textContent = [it.mine ? "Shared by you" : "Shared by " + it.sharedBy, it.key, openingSolfa(it)].filter(Boolean).join(" · ");
        card.appendChild(m);
        var a = document.createElement("div"); a.className = "actions";
        var open = document.createElement("button"); open.className = "btn btn-primary btn-sm"; open.type = "button"; open.textContent = "Open";
        open.setAttribute("aria-label", "Open " + (it.title || "Untitled"));
        open.addEventListener("click", function () { openChoirSheet(it.id); });
        opensOnTap(card, function () { openChoirSheet(it.id); });
        a.appendChild(open);
        if (it.canUnshare) {
          var out = document.createElement("button"); out.className = "btn btn-ghost btn-sm"; out.type = "button"; out.textContent = "Take out";
          out.title = it.mine ? "It stays in your own library" : "It stays in " + it.sharedBy + "'s own library";
          out.addEventListener("click", function () {
            out.disabled = true;
            request("/api/choirs/mine/sheets/" + encodeURIComponent(it.id), { method: "DELETE" })
              .then(function () { track("Unshared from choir"); if (it.mine) libraryCache = null; return it.mine ? loadLibrary(true) : renderChoirLibrary(); })
              .catch(function (err) { libAlert("Could not take it out: " + (err.message || err)); out.disabled = false; });
          });
          a.appendChild(out);
        }
        card.appendChild(a);
        list.appendChild(card);
      });
      show(box);
    }).catch(function () { hide(box); });
  }
  /** A choir sheet, read-only, in the result view: saving it makes the singer's own copy, never touches the original. */
  function openChoirSheet(id) {
    stopFollowing(); rememberJob(null);
    var at = epoch;
    request("/api/choirs/mine/sheets/" + encodeURIComponent(id)).then(function (t) {
      if (at !== epoch) return;
      var result = {
        key: t.key, tempo: t.tempoBpm, timeSignature: t.timeSignature, notes: t.notes || [], musicXml: t.musicXml || "",
        overallConfidence: 1, parts: t.parts || null, partsMusicXml: t.partsMusicXml || "",
        chords: t.chords || null, chordsSource: t.chords && t.chords.length ? "heard" : null,
        solfaLines: C.renderLines(t.notes || [], C.keyHeader(t.key), t.timeSignature), source: null, hymn: t.hymn || null
      };
      current = { jobId: null, kind: "choir", source: null, result: result, startedAt: Date.now(), savedId: null, title: t.title, shareToken: null, lyrics: t.lyrics || "", semitones: 0 };
      setView("transcribe");
      hide($("progress"));
      $("sheet-parts").innerHTML = "";
      $("save-title").value = t.title || "";
      track("Opened choir sheet");
      showResult(result);
      $("result").scrollIntoView({ behavior: glide(), block: "start" });
    }).catch(function (err) { if (at === epoch) libAlert("Could not open that sheet: " + (err.message || err)); });
  }
  // To the microphone: what every account can do for free (a song link never is on a free account).
  /**
   * The Library's empty card says one of two things: nothing saved yet (its button to the microphone), or that the list
   * did not load (its button asks again, rather than sending someone off to record).
   */
  var libFailed = false;
  function libEmptyState(failed, err) {
    libFailed = failed;
    $("lib-empty-text").textContent = failed
      ? "Your library didn't load. " + ((err && err.message) || "Check your connection and try again.")
      : "Nothing here yet. Every tune you transcribe lands here by itself, and in the app.";
    label($("lib-empty-go"), failed ? "restart" : "plus", failed ? "Try again" : "New transcription");
  }
  $("lib-empty-go").addEventListener("click", function () {
    if (libFailed) { loadLibrary(true); return; }
    setView("transcribe"); selectSource("record"); $("rec-btn").focus();
  });
  $("lib-search").addEventListener("input", filterLibrary);
  /** A saved sheet, opened into the same result view a fresh transcription uses. */
  /** opts.songId: the written song the sheet was read from (Write a song), so its recording shows above it at once. */
  function openSaved(id, opts) {
    stopFollowing(); rememberJob(null);
    var at = epoch;
    request("/api/library/" + id).then(function (t) {
      if (at !== epoch) return; // signed out while it loaded
      var result = {
        key: t.key, tempo: t.tempoBpm, timeSignature: t.timeSignature, notes: t.notes || [], musicXml: t.musicXml || "",
        overallConfidence: t.overallConfidence || 0, parts: t.parts || null, partsMusicXml: t.partsMusicXml || "",
        chords: t.chords || null, chordsSource: t.chords && t.chords.length ? "heard" : null,
        solfaLines: C.renderLines(t.notes || [], C.keyHeader(t.key), t.timeSignature), source: null, hymn: t.hymn || null,
        // The song's backing, kept with an upload's sheet (fetched apart: loadBacking); where its beats fall in it.
        hasBacking: t.hasBacking === true, beatOriginSec: t.beatOriginSec || 0, beatTimesSec: t.beatTimesSec || null,
        // A practice groove made for this sheet ({feel, bars, bpm}; its audio fetched apart: loadGroove).
        groove: t.groove || null
      };
      current = { jobId: null, kind: "library", source: null, result: result, startedAt: Date.now(), savedId: t.id, title: t.title, shareToken: t.shareToken || null, lyrics: t.lyrics || "", semitones: 0,
        transposedBy: t.transposedBy || 0, fromLink: t.fromLink === true, proFeatures: t.proFeatures,
        // Pay per song: what of it shows, and the job Unlock this song unlocks (never current.jobId: that is a running job's).
        access: t.access || null, unlockJobId: t.sourceJobId || null,
        // Who the song is by (the PDF's "By …"): kept on the sheet, or typed here this session before the PUT landed.
        artist: t.artist || pdfArtistAsked[t.id] || null,
        writtenSong: t.writtenSong === true || !!(opts && opts.songId), musicSongId: t.musicSongId || (opts && opts.songId) || null };
      resultReturnView = viewNow;
      track("Opened saved sheet");
      setView("transcribe");
      hide($("progress"));
      $("sheet-parts").innerHTML = "";
      showResult(result);
      $("result").scrollIntoView({ behavior: glide(), block: "start" });
    }).catch(function (err) { if (at === epoch) libAlert("Could not open that sheet: " + (err.message || err)); });
  }

  function renderAccount() {
    musicPerks();
    renderNotifySettings();
    $("acct-name").textContent = me ? (me.fullName || "—") : "—";
    setAvatar($("acct-avatar"), me);
    (me && me.profilePictureUrl) ? show($("acct-photo-remove")) : hide($("acct-photo-remove"));
    $("acct-email").textContent = me ? (me.email || "—") : "—";
    $("acct-plan").textContent = isPro() ? planLabel() : "Free plan";
    isPro() ? show($("acct-active")) : hide($("acct-active"));
    var badge = $("acct-badge"); badge.textContent = isPro() ? "Pro" : "Free"; badge.className = "pill " + (isPro() ? "pill-pro" : "pill-free");
    var u = usage();
    $("acct-usage-label").textContent = u ? u.label : "This month";
    $("acct-credits").textContent = u ? u.left + " of " + u.total + " left · " + (isPro() ? "resets " + resetDay() : freeNote(u).replace(/^R/, "r")) : "—";
    fillMeter($("acct-usage-fill"), u);
    var play = playBilled();
    var soon = !play && !proViaChoir() ? daysLeft() : null, ended = lapsedOn();
    $("acct-sub-note").textContent = isPro()
      ? periodLine() + (play ? " " + playLine() : sub && (sub.isLifetime || sub.isGift) ? ""
        : webRenews() ? " " + renewLine()
        : soon !== null ? " " + (soon < 1 ? "That's today" : soon === 1 ? "That's tomorrow" : "That's in " + soon + " days") + ": add time to keep it."
        : " Nothing renews by itself; add time whenever you like.")
      : play ? playLine()
      : (ended ? "Your Pro ended on " + longDate(ended) + ". " : "") + "Pro adds 20 songs a month, full songs up to six minutes, four-part harmony, every download format, and " +
        (musicOpen() ? "10 songs a month written for you." : "songs written for you (coming soon).");
    webRenews() ? show($("acct-stop-renew")) : hide($("acct-stop-renew"));
    $("acct-upgrade-label").textContent = play ? (sub.paymentIssue ? "Fix it in Google Play" : "Manage in Google Play")
      : isPro() ? (sub && (sub.isLifetime || sub.isGift) ? "My membership" : "Add another month") : "See the plans";
    var since = me && (me.createdAtUtc || me.createdAt);
    // The month spelled out, as the plan's and the choir's dates on Account are ("October 2026", "20 October 2026").
    $("acct-since").textContent = since ? new Date(since).toLocaleDateString(undefined, { year: "numeric", month: "long" }) : "—";
    fetchLibrary().then(function (items) { $("acct-saved").textContent = String(items.length); }, function () { $("acct-saved").textContent = "—"; });
    renderChoirPanel();
    renderReferralPanel();
    // The Account group (board m-ux-medium W3d): an account that signs in with Google has no password to change.
    $("acct-name-val").textContent = me ? (me.fullName || "—") : "—";
    $("acct-email-val").textContent = me ? (me.email || "—") : "—";
    var google = !!me && me.hasPassword === false;
    google ? hide($("acct-password-row")) : show($("acct-password-row"));
    google ? show($("acct-password-google")) : hide($("acct-password-google"));
    loadEmailPrefs();
    loadHelpImprove();
    loadSecurityCodes();
    renderWhatsApp(); checkWhatsAppChange(); // the WhatsApp group, read afresh
    if (tipState === null) loadTip(); else renderTipsSwitch();
    renderChatSwitch();
  }

  // ── Account: the name, the password, the founder's notes (board m-ux-medium W3d) ──
  // One small dialog each for the name and the password (and the Library's folder name): focus goes in and stays in,
  // Escape, Cancel, a tap outside or the browser's Back close it, and the focus goes back to what opened it.
  // `onClose` runs once it has closed, however it closed.
  var dialogOpen = null, dialogReturn = null, dialogClosed = null;
  function openDialog(id, focusId, onClose) {
    dialogReturn = document.activeElement; dialogOpen = id; dialogClosed = onClose || null;
    show($(id));
    $(focusId).focus();
  }
  function closeDialog() {
    if (!dialogOpen) return;
    hide($(dialogOpen)); dialogOpen = null;
    if (dialogReturn && dialogReturn.focus && document.contains(dialogReturn)) dialogReturn.focus({ preventScroll: true });
    dialogReturn = null;
    var after = dialogClosed; dialogClosed = null;
    if (after) after();
  }
  /**
   * A yes-or-no in the same dialog (never the browser's confirm()): `go` runs only on the button that says what
   * happens (`yes`), red unless `plain`; Cancel, Escape, a tap outside or Back leave everything as it was. The focus
   * starts on Cancel, and the dialog sits over whatever asked (a tool, the account page).
   */
  var confirmGo = null, confirmKind = null;
  function confirmDialog(title, text, yes, go, plain) {
    $("confirm-title").textContent = title; $("confirm-text").textContent = text;
    $("confirm-cancel").textContent = "Cancel";
    var b = $("confirm-yes"); b.textContent = yes; b.className = plain ? "btn btn-primary" : "btn btn-ghost btn-danger";
    confirmGo = go; confirmKind = null;
    openDialog("confirm-dialog", "confirm-cancel", function () { confirmGo = null; confirmKind = null; });
  }
  /**
   * Good news or a plain notice in the same dialog (a bottom sheet on a phone): Done, and beside it one action when
   * `action` is given (`go` runs on it).
   */
  function noticeDialog(title, text, action, go) {
    $("confirm-title").textContent = title; $("confirm-text").textContent = text;
    $("confirm-cancel").textContent = "Done";
    var b = $("confirm-yes");
    b.textContent = action || ""; b.className = action ? "btn btn-primary" : "btn btn-primary hidden";
    confirmGo = action ? go : null; confirmKind = null;
    openDialog("confirm-dialog", action ? "confirm-yes" : "confirm-cancel", function () { confirmGo = null; confirmKind = null; });
  }
  $("confirm-yes").addEventListener("click", function () { var go = confirmGo; closeDialog(); if (go) go(); });
  ["name-dialog", "password-dialog", "codes-dialog", "folder-dialog", "artist-dialog", "confirm-dialog", "ask-dialog"].forEach(function (id) {
    var el = $(id);
    el.addEventListener("click", function (e) { if (e.target === el || e.target.closest("[data-close]")) closeDialog(); });
    el.addEventListener("keydown", function (e) {
      // Stopped here: Escape closes this dialog, not also the tool it was opened over.
      if (e.key === "Escape") { e.preventDefault(); e.stopPropagation(); closeDialog(); return; }
      if (e.key !== "Tab") return;
      var items = Array.prototype.filter.call(el.querySelectorAll("button, input, select"), function (x) { return !x.disabled && x.offsetParent !== null; });
      var at = items.indexOf(document.activeElement), next = e.shiftKey ? (at <= 0 ? items.length - 1 : at - 1) : (at === items.length - 1 ? 0 : at + 1);
      e.preventDefault(); items[next].focus();
    });
    backLayer(el, function () { return !el.classList.contains("hidden"); }, closeDialog);
  });
  $("acct-name-row").addEventListener("click", function () {
    clearFieldError("name-input");
    $("name-input").value = (me && me.fullName) || "";
    openDialog("name-dialog", "name-input");
    $("name-input").select();
  });
  $("name-form").addEventListener("submit", function (e) {
    e.preventDefault();
    var name = $("name-input").value.trim();
    clearFieldError("name-input");
    if (!name) { fieldError("name-input", "Enter your name."); $("name-input").focus(); return; }
    if (me && name === me.fullName) { closeDialog(); return; }
    var btn = $("name-save"), done = waitLabel(btn, "Saving…");
    btn.disabled = true;
    request("/api/me", { method: "PUT", body: { fullName: name } })
      .then(function (profile) {
        me = profile || Object.assign({}, me, { fullName: name });
        renderWho(); renderAccount(); closeDialog();
        showToast("Saved"); track("Changed name");
      })
      .catch(function (err) { fieldError("name-input", (err && err.message) || "We couldn't save that just now. Please try again."); $("name-input").focus(); })
      .finally(function () { done(); btn.disabled = false; });
  });
  function renderNewPasswordHint() {
    var met = $("pw-new").value.length >= 8, hint = $("pw-new-hint");
    hint.classList.toggle("ok", met);
    hint.querySelector("use").setAttribute("href", "/assets/icons.svg#i-" + (met ? "check" : "minus"));
  }
  $("pw-new").addEventListener("input", renderNewPasswordHint);
  // A change wants the current password and a code emailed to the account's own inbox (POST …/change-password/code):
  // whoever has the password alone cannot change it. The first press sends the code, the second changes the password.
  var pwCodeSent = false;
  function showPasswordStep(sent) {
    pwCodeSent = sent;
    $("pw-code-field").classList.toggle("hidden", !sent);
    $("password-save").textContent = sent ? "Update" : "Email me a code";
  }
  function sendPasswordCode() {
    return request("/api/auth/change-password/code", { method: "POST" }).then(function () {
      showPasswordStep(true);
      $("pw-code").value = "";
      $("pw-code").focus();
    });
  }
  $("acct-password-row").addEventListener("click", function () {
    ["pw-current", "pw-new", "pw-code"].forEach(function (id) { clearFieldError(id); $(id).value = ""; });
    ["pw-current", "pw-new"].forEach(function (id) { $(id).type = "password"; });
    showPasswordStep(false);
    renderNewPasswordHint();
    openDialog("password-dialog", "pw-current");
  });
  $("pw-code").addEventListener("input", function () {
    clearFieldError("pw-code");
    var digits = $("pw-code").value.replace(/\D/g, "").slice(0, 6);
    if (digits !== $("pw-code").value) $("pw-code").value = digits;
    // Six digits send themselves, as the sign-up code does.
    if (digits.length === 6 && !$("password-save").disabled) $("password-form").requestSubmit();
  });
  $("pw-code-again").addEventListener("click", function () {
    clearFieldError("pw-code");
    sendPasswordCode().then(function () { showToast("We sent a new code"); },
      function (err) { fieldError("pw-code", (err && err.message) || "We couldn't send a code just now. Please try again."); });
  });
  $("password-form").addEventListener("submit", function (e) {
    e.preventDefault();
    clearFieldError("pw-current"); clearFieldError("pw-new");
    var current = $("pw-current").value, next = $("pw-new").value;
    if (!current) { fieldError("pw-current", "Enter the password you use now."); $("pw-current").focus(); return; }
    if (next.length < 8) { fieldError("pw-new", "Your new password needs at least 8 characters."); $("pw-new").focus(); return; }
    var btn = $("password-save");
    clearFieldError("pw-code");
    if (!pwCodeSent) {
      var sending = waitLabel(btn, "Sending…");
      btn.disabled = true;
      sendPasswordCode()
        .catch(function (err) {
          sending();
          fieldError("pw-current", (err && err.message) || "We couldn't send a code just now. Please try again.");
          $("pw-current").focus();
        })
        .finally(function () { btn.disabled = false; });
      return;
    }
    var code = $("pw-code").value.trim();
    if (code.length !== 6) { fieldError("pw-code", "Enter the 6 digits we emailed you."); $("pw-code").focus(); return; }
    var done = waitLabel(btn, "Updating…");
    btn.disabled = true;
    request("/api/auth/change-password", { method: "POST", body: { currentPassword: current, newPassword: next, code: code } })
      .then(function (pair) {
        // Every other session ended with the old password; the pair that came back is this one's.
        if (pair && pair.accessToken) saveTokens({ accessToken: pair.accessToken, refreshToken: pair.refreshToken });
        closeDialog(); showToast("Password updated"); track("Changed password");
      })
      .catch(function (err) {
        var onCode = err && (err.code === "AUTH_INVALID_PASSWORD_CHANGE_CODE" || err.code === "AUTH_PASSWORD_CHANGE_CODE_REQUIRED");
        var onNew = err && (err.code === "AUTH_PASSWORD_WEAK" || (err.details && (err.details.NewPassword || err.details.newPassword)));
        var field = onCode ? "pw-code" : onNew ? "pw-new" : "pw-current";
        fieldError(field, (err && err.message) || "We couldn't change it just now. Please try again.");
        $(field).focus();
      })
      .finally(function () { done(); btn.disabled = false; });
  });
  /** "Notes and offers from NoteFusion" (the founder's notes and the occasional offer, by email): the account's choice
   * (EmailOptOut), read when Account opens; null until then. */
  var founderNotes = null;
  function renderFounder() {
    var s = $("acct-founder");
    s.disabled = founderNotes === null;
    s.setAttribute("aria-checked", String(!!founderNotes));
  }
  function loadEmailPrefs() {
    var at = epoch;
    request("/api/me/email-preferences").then(function (p) {
      if (at !== epoch || !p) return;
      founderNotes = !!p.founderNotes; renderFounder();
    }, function () { /* the switch keeps what it showed */ });
  }
  // ── "Tips for you": Home's one suggestion (GET/PUT /api/me/tip, user-tip.js) ──
  // The API chooses it from the account's own activity; this draws it under the studio, remembers what was put away
  // on this browser (per account), and keeps the Account switch, which is the account's on every device.
  var TIPS_AWAY_KEY = "nf.web.tips.away";
  /** `{enabled, tip}` as the API last said; null until it has answered (the switch waits, no card is drawn). */
  var tipState = null;
  function tipsAway() { try { return window.NfUserTip.read(localStorage.getItem(TIPS_AWAY_KEY), me ? me.id : null); } catch (_) { return []; } }
  function renderTip() {
    var box = $("home-tip"), tip = me && !guest && window.NfUserTip ? window.NfUserTip.shown(tipState, tipsAway()) : null;
    if (!tip) { hide(box); box.removeAttribute("data-key"); return; }
    $("home-tip-title").textContent = tip.title;
    $("home-tip-body").textContent = tip.body || "";
    $("home-tip-action").textContent = tip.action || "Open";
    if (box.getAttribute("data-key") !== tip.key) track("Tip shown", tip.key.split(":")[0]);
    box.setAttribute("data-key", tip.key);
    show(box);
  }
  function renderTipsSwitch() {
    var s = $("acct-tips");
    s.disabled = tipState === null;
    s.setAttribute("aria-checked", String(!!(tipState && tipState.enabled)));
  }
  function loadTip() {
    var at = epoch;
    if (guest || !tokens()) return;
    request(window.NfUserTip ? window.NfUserTip.path(tipsAway()) : "/api/me/tip").then(function (state) {
      if (at !== epoch || !state) return;
      tipState = state; renderTip(); renderTipsSwitch();
    }, function () { /* no card; the switch keeps what it showed */ });
  }
  /** Puts the tip on Home away on this browser: it does not come back until the API's tip is about something else. */
  function putTipAway() {
    var tip = window.NfUserTip.shown(tipState, tipsAway());
    if (!tip) return null;
    try { localStorage.setItem(TIPS_AWAY_KEY, window.NfUserTip.write(window.NfUserTip.putAway(tipsAway(), tip.key), me ? me.id : null)); } catch (_) { /* private mode: it is hidden for this visit */ }
    tipState = { enabled: true, tip: null };
    renderTip();
    return tip;
  }
  $("home-tip-close").addEventListener("click", function () { var tip = putTipAway(); if (tip) track("Tip hidden", tip.key.split(":")[0]); });
  $("home-tip-action").addEventListener("click", function () {
    var tip = putTipAway();
    if (!tip) return;
    track("Tip taken", tip.key.split(":")[0]);
    if (tip.target === "whatsapp") window.open(tip.url, "_blank", "noopener");
    else if (tip.target === "sheet") openSaved(tip.sheetId);
    else if (tip.target === "practice") setView("practice");
    else if (tip.target === "library") setView("library");
    else { setView("transcribe"); selectSource("record", true); $("studio").scrollIntoView({ block: "start", behavior: "smooth" }); }
  });
  $("acct-tips").addEventListener("click", function () {
    if (tipState === null) return;
    var want = !tipState.enabled, before = tipState;
    tipState = { enabled: want, tip: null }; renderTip(); renderTipsSwitch(); $("acct-tips").disabled = true;
    request(window.NfUserTip ? window.NfUserTip.path(tipsAway()) : "/api/me/tip", { method: "PUT", body: { enabled: want } })
      .then(function (state) { tipState = state || { enabled: want, tip: null }; track(want ? "Tips on" : "Tips off"); })
      .catch(function () { tipState = before; showToast("That didn't save. Check your connection and try again."); })
      .finally(function () { renderTip(); renderTipsSwitch(); });
  });

  /**
   * "Security codes on WhatsApp too" (GET/PUT /api/me/security-codes): `{available, enabled, number}`, null until read. The
   * group shows only while the account has a linked WhatsApp number to send codes to.
   */
  var securityCodes = null;
  function renderSecurityCodes() {
    var s = $("acct-codes"), on = !!(securityCodes && securityCodes.enabled);
    if (!securityCodes || !securityCodes.available) { hide($("acct-codes-group")); return; }
    show($("acct-codes-group"));
    s.disabled = false;
    s.setAttribute("aria-checked", String(on));
    $("acct-codes-note").textContent = "A code to reset your password also goes to your WhatsApp" +
      (securityCodes.number ? " (" + securityCodes.number + ")" : "") + ". The email still comes too.";
  }
  function loadSecurityCodes() {
    var at = epoch;
    request("/api/me/security-codes").then(function (p) {
      if (at !== epoch || !p) return;
      securityCodes = p; renderSecurityCodes();
    }, function () { /* the group stays as it was */ });
  }
  /**
   * Saves the switch. Off needs nothing more; on proves the person: the password (asked in #codes-dialog) or, for an
   * account without one, a sign-in in the last 10 minutes (REAUTH_REQUIRED: "Sign in again to turn this on").
   */
  function saveSecurityCodes(want, password) {
    var before = securityCodes, body = { enabled: want };
    if (password) body.password = password;
    $("acct-codes").disabled = true;
    return request("/api/me/security-codes", { method: "PUT", body: body })
      .then(function (p) {
        securityCodes = p || { available: true, enabled: want, number: before.number, asksPassword: before.asksPassword };
        track(want ? "WhatsApp codes on" : "WhatsApp codes off");
        if (want) showToast("Your security codes now go to WhatsApp too.");
      })
      .catch(function (err) {
        securityCodes = before;
        if (err && err.code === "REAUTH_REQUIRED") {
          confirmDialog("Sign in again to turn this on",
            "For your security, this needs a sign-in from the last 10 minutes. Sign out, sign in again, then turn it on.",
            "Sign out", function () { $("signout").click(); }, true);
          return;
        }
        throw err;
      })
      .finally(renderSecurityCodes);
  }
  $("acct-codes").addEventListener("click", function () {
    if (!securityCodes || !securityCodes.available) return;
    var want = !securityCodes.enabled;
    if (want && securityCodes.asksPassword) {
      clearFieldError("codes-password"); $("codes-password").value = ""; $("codes-password").type = "password";
      openDialog("codes-dialog", "codes-password");
      return;
    }
    saveSecurityCodes(want).catch(function (err) {
      showToast((err && err.message) || "That didn't save. Check your connection and try again.");
    });
  });
  $("codes-form").addEventListener("submit", function (e) {
    e.preventDefault();
    clearFieldError("codes-password");
    var password = $("codes-password").value;
    if (!password) { fieldError("codes-password", "Enter your password."); $("codes-password").focus(); return; }
    var btn = $("codes-save"), done = waitLabel(btn, "Turning on…");
    btn.disabled = true;
    saveSecurityCodes(true, password)
      .then(function () { closeDialog(); })
      .catch(function (err) {
        if (err && (err.code === "AUTH_CURRENT_PASSWORD_INCORRECT" || err.code === "AUTH_PASSWORD_REQUIRED")) {
          fieldError("codes-password", err.code === "AUTH_PASSWORD_REQUIRED" ? "Enter your password." : "That password isn't right.");
          $("codes-password").focus();
          return;
        }
        closeDialog();
        showToast((err && err.message) || "That didn't save. Check your connection and try again.");
      })
      .finally(function () { done(); btn.disabled = false; });
  });

  /** "Help improve NoteFusion" (GET/PUT /api/me/help-improve): null until Account has read it. */
  var helpImprove = null;
  function renderImprove() {
    var s = $("acct-improve");
    s.disabled = helpImprove === null;
    s.setAttribute("aria-checked", String(!!helpImprove));
  }
  function loadHelpImprove() {
    var at = epoch;
    request("/api/me/help-improve").then(function (p) {
      if (at !== epoch || !p) return;
      helpImprove = !!p.helpImprove; renderImprove();
    }, function () { /* the switch keeps what it showed */ });
  }
  $("acct-improve").addEventListener("click", function () {
    if (helpImprove === null) return;
    var want = !helpImprove, before = helpImprove;
    helpImprove = want; renderImprove(); $("acct-improve").disabled = true;
    request("/api/me/help-improve", { method: "PUT", body: { helpImprove: want } })
      .then(function (p) { helpImprove = p ? !!p.helpImprove : want; track(want ? "Help improve on" : "Help improve off"); })
      .catch(function () { helpImprove = before; showToast("That didn't save. Check your connection and try again."); })
      .finally(renderImprove);
  });
  $("acct-founder").addEventListener("click", function () {
    if (founderNotes === null) return;
    var want = !founderNotes, before = founderNotes;
    founderNotes = want; renderFounder(); $("acct-founder").disabled = true;
    request("/api/me/email-preferences", { method: "PUT", body: { founderNotes: want } })
      .then(function (p) { founderNotes = p ? !!p.founderNotes : want; track(want ? "Founder notes on" : "Founder notes off"); })
      .catch(function () { founderNotes = before; showToast("That didn't save. Check your connection and try again."); })
      .finally(renderFounder);
  });
  $("acct-upgrade").addEventListener("click", function () {
    if (playBilled()) { openPlayManage(); return; }
    openUpgrade();
    // "Add another month" goes straight to the month: the plans open under the membership with Monthly chosen.
    if (isPro() && !(sub && (sub.isLifetime || sub.isGift))) openExtend(true);
  });
  // The deletion page fills in the signed-in address (handed over in this tab only, never in the URL).
  $("acct-delete").addEventListener("click", function () {
    try { if (me && me.email) sessionStorage.setItem("nf.deleteEmail", me.email); } catch (e) { /* typed there instead */ }
  });

  // ── My choir (Account & settings) ───────────────────────────────────────
  /** The account's choir, as director or singer; null when it is in none (the API answers 404). */
  function fetchChoir() {
    return request("/api/choirs/mine").then(function (c) { choir = c; return c; }, function (err) {
      if (err && err.status === 404) { choir = null; return null; }
      throw err;
    });
  }
  function longDate(iso) { return iso ? new Date(iso).toLocaleDateString(undefined, { year: "numeric", month: "long", day: "numeric" }) : ""; }
  /** My choir before the account's choir is known: the waiting line, neither card (a new account's, or a sign-out's). */
  function resetChoirPanel() {
    hide($("choir-none")); hide($("choir-card"));
    show($("choir-wait")); show($("choir-wait-skel")); hide($("choir-wait-text"));
    choirCodeOpen(false);
  }
  /** In no choir, the code field waits behind "Have a choir code?" (board n-ux-low V2c): no filled button until asked. */
  function choirCodeOpen(open, focus) {
    $("choir-code-ask").setAttribute("aria-expanded", String(open));
    $("choir-code-box").classList.toggle("hidden", !open);
    if (open && focus) $("choir-join-code").focus();
  }
  $("choir-code-ask").addEventListener("click", function () { choirCodeOpen($("choir-code-ask").getAttribute("aria-expanded") !== "true", true); });
  function renderChoirPanel() {
    return fetchChoir().then(function (c) {
      hide($("choir-wait")); hide($("choir-msg-row"));
      if (!c) { show($("choir-none")); hide($("choir-card")); return; }
      hide($("choir-none")); show($("choir-card"));
      var director = c.role === "director";
      $("choir-title").textContent = director ? c.name + " · you direct it" : c.name + " · directed by " + c.directorName;
      var st = $("choir-status"); st.textContent = c.isActive ? "Active" : "Ended"; st.className = "pill " + (c.isActive ? "pill-active" : "pill-ended");
      if (director) { show($("choir-rename-row")); if (document.activeElement !== $("choir-name")) $("choir-name").value = c.name; }
      else hide($("choir-rename-row"));
      $("choir-seats").textContent = c.seatsUsed + " of " + c.seatsTotal;
      fillMeter($("choir-seats-fill"), { left: c.seatsUsed, total: c.seatsTotal });
      $("choir-note").textContent = c.isActive
        ? "Pro for " + (director ? "you and " : "") + "every singer until " + longDate(c.currentPeriodEndUtc) + ". " + c.songCreditsRemaining + " of " + c.songCreditsTotal + " choir songs left this month."
        : "The choir's plan ended on " + longDate(c.currentPeriodEndUtc) + "." + (director ? " Renew it to give your singers Pro again." : " Ask your director to renew it.");
      if (director && c.inviteCode) {
        $("choir-invite-url").value = inviteUrl(c.inviteCode);
        // Read out or copied by hand in fours ("ABCD 2345"); the API takes it with or without the space.
        $("choir-invite-code").textContent = c.inviteCode.replace(/(.{4})(?=.)/g, "$1 ");
        show($("choir-invite-row"));
      } else hide($("choir-invite-row"));
      director && !c.isActive ? show($("choir-renew")) : hide($("choir-renew"));
      director ? hide($("choir-leave")) : show($("choir-leave"));
      if (director) loadChoirMembers(); else hide($("choir-members-row"));
    }).catch(function () {
      // The panel keeps what it showed; the next visit asks again. Never answered yet, it says so rather than wait.
      if ($("choir-wait").classList.contains("hidden")) return;
      hide($("choir-wait-skel"));
      $("choir-wait-text").textContent = "Your choir didn't load. Check your connection, then open Account again.";
      show($("choir-wait-text"));
    });
  }
  /** A choir action that failed, said in the choir's own card on Account (the studio's alert is in another view). */
  function choirProblem(text) {
    trackShown("choir-msg");
    $("choir-msg").textContent = text;
    show($("choir-msg-row"));
    $("choir-msg").scrollIntoView({ block: "nearest", behavior: glide() });
  }
  function loadChoirMembers() {
    request("/api/choirs/mine/members").then(function (list) {
      var ul = $("choir-members"); ul.textContent = "";
      (list || []).forEach(function (m) {
        var li = document.createElement("li");
        var name = document.createElement("span"); name.textContent = m.name || "A singer";
        var rm = document.createElement("button"); rm.type = "button"; rm.className = "btn btn-ghost btn-sm btn-danger"; rm.textContent = "Remove";
        rm.setAttribute("aria-label", "Remove " + (m.name || "this singer") + " from the choir");
        rm.addEventListener("click", function () {
          confirmDialog("Remove " + (m.name || "this singer") + " from the choir?", "They lose Pro through it, and the sheets they shared leave the choir library.", "Remove from the choir", function () {
            rm.disabled = true;
            request("/api/choirs/mine/members/" + encodeURIComponent(m.userId), { method: "DELETE" })
              .then(function () { track("Removed choir singer"); renderChoirPanel(); })
              .catch(function (err) { choirProblem("Could not remove the singer: " + (err.message || err)); rm.disabled = false; });
          });
        });
        li.appendChild(name); li.appendChild(rm); ul.appendChild(li);
      });
      if (!list || !list.length) {
        var none = document.createElement("li"); none.className = "muted"; none.textContent = "No one has joined yet. Send your singers the invite link.";
        ul.appendChild(none);
      }
      show($("choir-members-row"));
    }).catch(function () { hide($("choir-members-row")); });
  }
  /** Joins with a code; once in, the account is Pro, so everything that shows the plan is read again. */
  function joinChoir(code) {
    $("choir-join-status").textContent = "";
    return request("/api/choirs/join", { method: "POST", body: { code: code } }).then(function (c) {
      choir = c;
      track("Joined choir");
      $("choir-join-code").value = "";
      return loadAccount().then(function () {
        // Said over Account, where the choir now shows (the studio's alert is in another view).
        setView("account");
        showToast("You've joined " + c.name + ".");
        sfx.play("saved");
      });
    }).catch(function (err) {
      var text = (err && err.message) || "We couldn't join that choir just now.";
      $("choir-join-status").textContent = text;
      choirCodeOpen(true); // the reason shows under the field, which is open to try again
      // From an invite link the studio is showing, not the join form: the alert there says it.
      if (viewNow !== "account") alertIn($("app-alert"), "danger", "Could not join the choir: " + text);
    });
  }
  /** After signing in from an invite link: asked once, because an account sings in one choir. */
  function maybeJoinFromInvite() {
    var code = pendingJoin();
    dropParam("join");
    if (!code) return;
    clearJoin();
    confirmDialog("Join the choir with code " + code + "?", "You'll have Pro while its plan runs. An account can be in one choir at a time.", "Join the choir", function () { joinChoir(code); }, true);
  }
  $("choir-join-form").addEventListener("submit", function (e) {
    e.preventDefault();
    var code = $("choir-join-code").value.trim();
    // A pasted invite link works as well as the bare code.
    var fromLink = /[?&]join=([^&#\s]+)/.exec(code);
    if (fromLink) code = decodeURIComponent(fromLink[1]);
    if (!code) { $("choir-join-status").textContent = "Enter the code your choir director gave you."; return; }
    var btn = $("choir-join-btn"); btn.disabled = true;
    joinChoir(code).finally(function () { btn.disabled = false; });
  });
  $("choir-rename-form").addEventListener("submit", function (e) {
    e.preventDefault();
    var name = $("choir-name").value.trim();
    if (!name || (choir && name === choir.name)) return;
    var btn = $("choir-name-save"); btn.disabled = true;
    request("/api/choirs/mine", { method: "PUT", body: { name: name } })
      .then(function (c) { choir = c; track("Renamed choir"); showToast("Choir renamed"); return loadAccount().then(renderChoirPanel); })
      .catch(function (err) { choirProblem("Could not rename the choir: " + (err.message || err)); })
      .finally(function () { btn.disabled = false; });
  });
  $("choir-invite-copy").addEventListener("click", function () {
    var url = $("choir-invite-url").value, btn = $("choir-invite-copy");
    (navigator.clipboard ? navigator.clipboard.writeText(url) : Promise.reject()).then(function () {
      track("Copied choir invite"); btn.textContent = "Copied"; setTimeout(function () { btn.textContent = "Copy link"; }, 1500);
    }, function () { $("choir-invite-url").select(); });
  });
  // One request per press: the button rests while it is out, so a second tap on a slow line sends nothing twice.
  $("choir-invite-new").addEventListener("click", function () {
    var btn = $("choir-invite-new");
    if (btn.disabled) return;
    confirmDialog("Make a new invite code?", "The old code and link stop working at once. Singers already in the choir stay in.", "Make a new code", function () {
      btn.disabled = true;
      request("/api/choirs/mine/invite", { method: "POST" })
        .then(function (c) { choir = c; track("New choir invite code"); renderChoirPanel(); })
        .catch(function (err) { choirProblem("Could not make a new code: " + (err.message || err)); })
        .finally(function () { btn.disabled = false; });
    });
  });

  // ── Invite singers (Account & settings) ─────────────────────────────────
  // Every 10 invited people who sign up and use NoteFusion as real users for a week earn a free week of
  // Pro; a director whose choir holds 5 of them gets a free month of the Choir plan (the server counts).
  /** The referral status, as GET /api/referrals/me answers it; null while it has not loaded. */
  var referral = null;
  function renderReferralPanel() {
    return request("/api/referrals/me").then(function (s) {
      referral = s;
      hide($("referral-wait")); show($("referral-card"));
      $("referral-invite-url").value = s.inviteUrl;
      // Read out or copied by hand in fours ("ABCD 2345"); the API takes it with or without the space.
      $("referral-invite-code").textContent = s.code.replace(/(.{4})(?=.)/g, "$1 ");
      $("referral-note").textContent = REF ? REF.statusLines(s).join(" ") : "";
      renderReferralInvites(REF ? REF.inviteRows(s) : []);
    }).catch(function () {
      // The panel keeps what it showed; the next visit asks again. Never answered yet, it says so rather than wait.
      if ($("referral-wait").classList.contains("hidden")) return;
      hide($("referral-wait-skel"));
      $("referral-wait-text").textContent = "Your invite link didn't load. Check your connection, then open Account again.";
      show($("referral-wait-text"));
    });
  }
  /** Each person invited, newest first: first name, when they joined, and where they stand (the server's words). */
  function renderReferralInvites(rows) {
    var ul = $("referral-invites"); ul.textContent = "";
    rows.forEach(function (r) {
      var li = document.createElement("li");
      var top = document.createElement("div"); top.className = "referral-invite-top";
      var name = document.createElement("strong"); name.textContent = r.name;
      var badge = document.createElement("span"); badge.className = "referral-invite-state is-" + r.state; badge.textContent = r.label;
      top.appendChild(name); top.appendChild(badge);
      var note = document.createElement("p"); note.className = "small muted";
      note.textContent = [r.joined, r.reason].filter(Boolean).join(" · ");
      li.appendChild(top); li.appendChild(note); ul.appendChild(li);
    });
    (rows.length ? show : hide)($("referral-invites-row"));
  }
  $("referral-invite-copy").addEventListener("click", function () {
    var url = $("referral-invite-url").value, btn = $("referral-invite-copy");
    (navigator.clipboard ? navigator.clipboard.writeText(url) : Promise.reject()).then(function () {
      track("Copied referral invite"); btn.textContent = "Copied"; setTimeout(function () { btn.textContent = "Copy link"; }, 1500);
    }, function () { $("referral-invite-url").select(); });
  });
  $("referral-invite-share").addEventListener("click", function () {
    if (!referral || !me) return;
    var message = REF ? REF.shareMessage(me.fullName || "A singer", referral.code) : referral.inviteUrl;
    track("Shared referral invite");
    window.open("https://wa.me/?text=" + encodeURIComponent(message), "_blank", "noopener");
  });
  $("choir-leave").addEventListener("click", function () {
    var btn = $("choir-leave");
    if (btn.disabled) return;
    confirmDialog("Leave the choir?", "You lose Pro through it, and the sheets you shared leave its library. They stay in yours.", "Leave the choir", function () {
      btn.disabled = true;
      request("/api/choirs/leave", { method: "POST" })
        .then(function () { choir = null; track("Left choir"); libraryCache = null; return loadAccount().then(renderAccount); })
        .catch(function (err) { choirProblem("Could not leave the choir: " + (err.message || err)); })
        .finally(function () { btn.disabled = false; });
    });
  });
  $("choir-plan-open").addEventListener("click", function () { openUpgrade("choir"); });
  $("choir-renew").addEventListener("click", function () { openUpgrade("choir"); });
  $("acct-photo").addEventListener("change", function (e) {
    var file = e.target.files && e.target.files[0];
    if (!file) return;
    var form = new FormData(); form.append("image", file, file.name);
    $("acct-photo-status").textContent = "Uploading…";
    request("/api/me/picture", { method: "POST", form: form })
      .then(function (profile) { return profile || request("/api/me"); })
      .then(function (profile) { me = profile; $("acct-photo-status").textContent = ""; renderWho(); renderAccount(); sfx.play("saved"); track("Added photo"); })
      .catch(function (err) { track("Photo upload failed", failCode(err)); $("acct-photo-status").textContent = (err instanceof ApiError && err.message) || "We couldn't upload that photo. Please try again."; sfx.play("error"); })
      .finally(function () { e.target.value = ""; });
  });
  // The photo is gone for good once removed (there is no copy to put back), so it is asked first, like the choir's code.
  $("acct-photo-remove").addEventListener("click", function () {
    var btn = $("acct-photo-remove");
    if (btn.disabled) return;
    confirmDialog("Remove your photo?", "Your initial shows in its place until you add another.", "Remove photo", function () {
      btn.disabled = true;
      request("/api/me/picture", { method: "DELETE" })
        .then(function () { return request("/api/me"); })
        .then(function (profile) { me = profile; renderWho(); renderAccount(); track("Removed photo"); })
        .catch(function (err) { track("Photo remove failed", failCode(err)); $("acct-photo-status").textContent = err.message || "Could not remove the photo."; })
        .finally(function () { btn.disabled = false; });
    });
  });

  // ── Upgrade dialog ──────────────────────────────────────────────────────
  /**
   * The plans dialog. reason "limit" is the free allowance running out (the refusal after the last one): Pro Monthly
   * leads there as everywhere the one-song purchase is on sale, the song under "Just this one song?" (pro-first.js). Reason
   * "choir" (My choir's links) opens on the choir plans rather than on their folded row. `want` is a plan's id or code
   * picked on the pricing page: that plan is the one chosen here.
   */
  // The plans' own lead, read once as the page loads: Unlock this song writes its own line there, and may open first.
  var UPGRADE_LEAD = $("upgrade-lead") ? $("upgrade-lead").textContent : "";
  function openUpgrade(reason, why, want) {
    // The dialog as Unlock this song left it: back to the plans' own words.
    if ($("upgrade-panel").classList.contains("is-unlock")) $("upgrade-lead").textContent = UPGRADE_LEAD;
    $("upgrade-panel").classList.remove("is-unlock");
    track("Opened plans");
    musicPerks();
    track("Plans viewed", "app"); // the checkout funnel's top step (CheckoutSteps in the API)
    // A refusal's own sentence ("back Friday at 6pm…") heads the dialog; the sales line steps aside for it.
    var said = (reason === "limit" || reason === "locked") && why;
    $("upgrade-reason-text").textContent = said ? why : "";
    said ? show($("upgrade-reason")) : hide($("upgrade-reason"));
    said ? hide($("upgrade-lead")) : show($("upgrade-lead"));
    if (isPro()) {
      renderMembership(); show($("upgrade-panel"));
      // A member the offer was sent to (web-billed Pro): more time at the offer's price, Monthly chosen.
      if (reason === "offer" && offerLive() && !playBilled() && !(sub && sub.isLifetime)) openExtend(true);
      syncOfferLine();
      return;
    }
    $("upgrade-title-text").textContent = "Do more with NoteFusion";
    show($("upgrade-free")); hide($("upgrade-pro"));
    // At the free limit the choir plans stay out of it, unless this is a director.
    // From the offer (reason "offer": its email's button, Home's strip) Pro leads with Monthly chosen.
    loadPlans($("upgrade-panel"), $("plans-standalone"), { single: true, choir: reason !== "limit" || leadsChoir(), choirFirst: reason === "choir", want: want, fromOffer: reason === "offer" });
  }
  /** Pro through a choir alone: the plan shown is the choir's, renewed by its director. */
  function proViaChoir() { return !!(sub && sub.choirRole && String(sub.planCode || "").indexOf("choir_") === 0); }
  /** What a member's plan is called: the server's plan name, or the kind of access when nothing was bought. */
  function planLabel() {
    if (!sub) return "NoteFusion Pro";
    if (sub.isLifetime) return "NoteFusion Pro — Lifetime";
    if (sub.isGift) return "NoteFusion Pro — Complimentary";
    return sub.planName || "NoteFusion Pro";
  }
  /** One sentence on how long the membership runs. */
  function periodLine() {
    if (!sub) return "";
    if (sub.isLifetime) return "Yours for life; nothing renews.";
    var when = sub.currentPeriodEndUtc ? new Date(sub.currentPeriodEndUtc).toLocaleDateString(undefined, { year: "numeric", month: "long", day: "numeric" }) : "";
    if (sub.isGift) return when ? "A gift from the NoteFusion team, Pro until " + when + "." : "A gift from the NoteFusion team.";
    if (!when) return "Your membership is active.";
    return "Pro until " + when + ".";
  }
  /** Whole days until a membership that runs out (not for life) ends, when that is three or fewer; null otherwise. */
  function daysLeft() {
    var end = isPro() && sub && !sub.isLifetime && sub.currentPeriodEndUtc ? Date.parse(sub.currentPeriodEndUtc) : NaN;
    if (isNaN(end)) return null;
    var days = Math.floor((end - Date.now()) / 86400000);
    return days <= 3 ? Math.max(0, days) : null;
  }
  /** When Pro of the account's own ended, for an account that had it and is free again; null otherwise. */
  function lapsedOn() {
    var end = !isPro() && sub && !sub.isLifetime && sub.currentPeriodEndUtc ? Date.parse(sub.currentPeriodEndUtc) : NaN;
    return !isNaN(end) && end <= Date.now() ? sub.currentPeriodEndUtc : null;
  }
  function creditsLine() { return sub ? sub.songCreditsRemaining + " of " + sub.songCreditsTotal + " songs left · resets " + resetDay() : "—"; }
  /**
   * A membership Google Play bills (bought in the Android app): Google renews it and it is managed there, so this page
   * neither says nothing renews nor offers more time (the website's checkout refuses it: BILLING_MANAGED_BY_GOOGLE_PLAY).
   * The words are the phone's (mobile lib/playBilling).
   */
  function playBilled() { return !!(sub && sub.billedThrough === "googlePlay"); }
  function playLine() {
    if (sub.paymentIssue === "hold") return "Pro is paused. Google Play still couldn't take the payment. Fix it in Google Play and Pro comes back at once.";
    if (sub.paymentIssue === "grace") return "Google Play couldn't take this period's payment. Update your card in Google Play and Pro carries on.";
    return sub.autoRenews
      ? "Google Play charges you again at the end of each period until you cancel there. Receipts come from Google Play."
      : "You cancelled in Google Play. Pro stays on until the end of the period you paid for.";
  }
  /**
   * Pro bought on the website as a renewing dollar plan: Bachs charges the card at the end of each period (API
   * SubscriptionDto.autoRenews with billedThrough "web"; renewsOnUtc the next charge, paymentIssue "retrying" while a
   * renewal is being tried again).
   */
  function webRenews() { return !!(sub && sub.billedThrough === "web" && sub.autoRenews); }
  function renewLine() {
    if (sub.paymentIssue === "retrying") return "We couldn't charge your card for the next period and will try again over the next few days. If it keeps failing, Pro ends when your paid time does.";
    return (sub.renewsOnUtc ? "Renews automatically on " + longDate(sub.renewsOnUtc) : "Renews automatically at the end of each period")
      + " on your card. Stop auto-renew whenever you like; you keep the time you've paid for.";
  }
  /** Stops a renewal at the end of the period paid for (POST /api/billing/auto-renew/stop); nothing is refunded or cut short. */
  function stopAutoRenew() {
    confirmDialog("Stop auto-renew?",
      "Your card won't be charged again. Pro stays on until " + (sub && sub.currentPeriodEndUtc ? longDate(sub.currentPeriodEndUtc) : "the end of the time you've paid for") + ", and you can add time whenever you like.",
      "Stop auto-renew", function () {
        track("Auto-renew: stopped");
        request("/api/billing/auto-renew/stop", { method: "POST", body: {} })
          .then(function () { showToast("Auto-renew is off. Pro stays on until the end of your period."); return refreshUsage(); })
          .catch(function (err) {
            showToast((err instanceof ApiError && err.message) || "That didn't go through. Check your connection and try again.");
            refreshUsage();
          });
      });
  }
  $("acct-stop-renew").addEventListener("click", stopAutoRenew);
  /** Google's page for the subscription: cancel, change card, switch plan. */
  function openPlayManage() {
    track("Opened Google Play subscriptions");
    var sku = sub && sub.storeProductId ? "sku=" + encodeURIComponent(sub.storeProductId) + "&" : "";
    window.open("https://play.google.com/store/account/subscriptions?" + sku + "package=com.notefusion.com", "_blank", "noopener");
  }
  /** The plans dialog for a member: the membership, with nothing for sale. */
  function renderMembership() {
    $("upgrade-title-text").textContent = "Your Pro membership";
    hide($("upgrade-free")); show($("upgrade-pro"));
    $("upgrade-pro-plan").textContent = planLabel();
    $("upgrade-pro-period").textContent = periodLine();
    $("upgrade-pro-credits").textContent = creditsLine();
    // A singer's Pro is the choir's: the director renews it, so a singer is shown it rather than offered more of it.
    var singer = proViaChoir() && sub.choirRole === "member";
    if (singer) $("upgrade-pro-period").textContent = "Pro through " + sub.choirName + ". " + periodLine() + " Your choir director renews it.";
    var play = playBilled();
    $("upgrade-pro-note").textContent = play ? playLine() : webRenews() && !proViaChoir() ? renewLine()
      : "Each payment covers one period and nothing renews without you. Add more time whenever you like; it starts when your current time ends. Receipts come by email.";
    if (play) label($("upgrade-extend"), "arrow-right", sub.paymentIssue ? "Fix it in Google Play" : "Manage in Google Play");
    else label($("upgrade-extend"), "plus", proViaChoir() ? (singer ? "Get Pro of my own" : "Add choir time") : "Add more Pro time");
    sub && sub.isLifetime ? hide($("upgrade-extend")) : show($("upgrade-extend"));
    hide($("plans-extend"));
    syncOfferLine();
  }
  /** A member's plans for more time, under the membership; `monthly` starts on the monthly plan (Account's "Add another month"). */
  function openExtend(monthly) {
    track("Opened plans to extend");
    track("Plans viewed", "app · extend");
    show($("plans-extend"));
    loadPlans($("upgrade-panel"), $("plans-extend"), { choir: true, monthly: !!monthly });
    $("plans-extend").scrollIntoView({ behavior: glide(), block: "nearest" });
  }
  $("upgrade-extend").addEventListener("click", function () {
    if (playBilled()) { openPlayManage(); return; }
    openExtend(false);
  });
  $("upgrade-account").addEventListener("click", function () { hide($("upgrade-panel")); setView("account"); });
  /** The pricing page sends a plan id along: once signed in, open its checkout without another click. */
  function autoCheckout(planId) {
    Promise.all([request("/api/billing/plans"), request("/api/billing/plans/single?packs=true").catch(function () { return []; })]).then(function (lists) {
      var plan = (lists[0] || []).concat(lists[1] || []).find(function (p) { return String(p.id) === String(planId) || p.code === planId; });
      if (!plan) {
        // The pricing page prices by where the browser is; an account buys at its own country's prices. A plan from
        // the other set is not this account's, so the dialog says why it shows other prices rather than nothing.
        $("upgrade-reason-text").textContent = "The plan you picked isn't sold for the country on your account, so these are your account's prices.";
        show($("upgrade-reason")); hide($("upgrade-lead"));
        return;
      }
      checkout(plan, document.createElement("button"));
    }).catch(function () { /* the dialog is open; the user can pick a plan */ });
  }
  $("upgrade-close").addEventListener("click", function () { hide($("upgrade-panel")); });
  $("upgrade-panel").addEventListener("click", function (e) { if (e.target === $("upgrade-panel")) hide($("upgrade-panel")); });
  document.addEventListener("keydown", function (e) { if (e.key === "Escape") hide($("upgrade-panel")); });
  /**
   * The plans dialog behaves as one: whichever of its many openers shows it, focus moves to its title, Tab stays
   * inside it while it is open, and closing it hands focus back to what opened it. Watched rather than wired into
   * each show/hide, so a new opener cannot forget it.
   */
  (function trapUpgradeFocus() {
    var panel = $("upgrade-panel"), title = $("upgrade-title"), opener = null;
    title.setAttribute("tabindex", "-1");
    new MutationObserver(function () {
      var open = !panel.classList.contains("hidden");
      if (open && !opener) {
        opener = document.activeElement && document.activeElement !== document.body ? document.activeElement : null;
        opener = opener || document.body;
        title.focus({ preventScroll: true });
      } else if (!open && opener) {
        var back = opener; opener = null;
        if (back !== document.body && document.contains(back) && (panel.contains(document.activeElement) || document.activeElement === document.body)) {
          try { back.focus({ preventScroll: true }); } catch (err) { /* gone */ }
        }
      }
    }).observe(panel, { attributes: true, attributeFilter: ["class"] });
    panel.addEventListener("keydown", function (e) {
      if (e.key !== "Tab") return;
      // Out of the Tab order (tabindex -1: the plans not chosen, reached with the arrows) is out of this list too.
      var items = Array.prototype.filter.call(panel.querySelectorAll("button, a[href], input, select, textarea, [tabindex]:not([tabindex='-1'])"),
        function (x) { return !x.disabled && x.offsetParent !== null && x.tabIndex >= 0; });
      if (!items.length) return;
      var at = items.indexOf(document.activeElement), next;
      if (at === -1) {
        // On the title (or anything outside the list): the next control after it in reading order, wrapping round.
        var after = items.filter(function (x) { return document.activeElement.compareDocumentPosition(x) & Node.DOCUMENT_POSITION_FOLLOWING; });
        var before = items.filter(function (x) { return document.activeElement.compareDocumentPosition(x) & Node.DOCUMENT_POSITION_PRECEDING; });
        next = e.shiftKey ? (before[before.length - 1] || items[items.length - 1]) : (after[0] || items[0]);
      } else {
        next = items[(at + (e.shiftKey ? -1 : 1) + items.length) % items.length];
      }
      e.preventDefault(); next.focus();
    });
  })();
  $("acct-signout").addEventListener("click", function () { $("signout").click(); });

  // ── App view ─────────────────────────────────────────────────────────────
  function isPro() { return !!(sub && sub.isActive); }
  /**
   * Pay per song (the server's Pricing:PayPerSong, sent as sub.payPerSong) for a free account: one free take a month shows
   * its first 30 seconds, every other take waits behind Unlock this song (assets/song-access.js). Off, every screen reads
   * as it did.
   */
  function payPerSong() { return !!(sub && sub.payPerSong) && !isPro(); }
  /** The sheet showing's access ("legacy" when the API said nothing of it: before the switch, or with it off). */
  function songState() { return window.NfSongAccess && current ? window.NfSongAccess.state({ access: current.access }) : "legacy"; }
  /** A sheet short of its song for this account: the month's free part or a locked take. */
  function songCut() { return !guest && !isPro() && (songState() === "freePart" || songState() === "locked"); }
  /**
   * A song this free account unlocked with a credit (or the sheet its one Trim made): its sheet opens the four parts, the
   * kit, MIDI, MusicXML and the backing, for it alone. The server says so (access.extrasOpen); a sheet whole for another
   * reason (made while Pro by a member who lapsed) keeps today's rules.
   */
  function songUnlocked() { return !guest && !isPro() && !!window.NfSongAccess && !!current && window.NfSongAccess.extrasOpen(current.access); }
  /** That song's one Trim, while unused (access.trimAvailable); after it Trim is Pro's, as today. */
  function songTrimOpen() { return !guest && !isPro() && !!window.NfSongAccess && !!current && window.NfSongAccess.trimAvailable(current.access); }
  /** No PDF of a cut or rough sheet (pay per song); a legacy sheet's PDF is free with the mark, as before. */
  function pdfLocked() { return songCut() || (!guest && !isPro() && songState() === "rough"); }
  /** Song credits held and not yet spent (bought one at a time or in fives). */
  function songCredits() { return !isPro() && sub ? (sub.songCredits || 0) : 0; }
  /**
   * Playback and Learn my part are Pro's (and the piano's play-along). A free account's trial transcriptions and the
   * ones it bought keep them: the API says so per sheet (proFeatures). A visitor's 30-second preview is never locked,
   * and a sheet the API said nothing about (a choir's, an older answer) is not either.
   */
  function playLocked() {
    if (guest || isPro() || !current) return false;
    // The month's free part plays (its notes stop at the cut); the rest of the song comes with Unlock this song.
    if (window.NfSongAccess && window.NfSongAccess.playsFree(current.access)) return false;
    return current.proFeatures === false;
  }
  /** A locked play or tool: the plans, headed by why. */
  function pitchLocked() {
    closeTool(); closeFull();
    track("Tapped locked playback");
    // A cut sheet's playback comes with the song: Unlock this song, under it.
    if (songCut()) { startUnlock(); return; }
    if (payPerSong()) { openUpgrade("locked", "Playback and Learn my part are Pro's, and come with every song you unlock."); return; }
    openUpgrade("locked", (trialTotal() === 1 ? "Playback and Learn my part are Pro. Your first transcription has them" : "Playback and Learn my part are Pro. Your first " + trialTotal() + " transcriptions have them") + ", and so does a song you buy.");
  }
  /** The trial: a free account's first transcriptions, each with everything Pro has (FreeTrial in the API). */
  function trialLeft() { return !isPro() && sub ? (sub.freeTrialRemaining || 0) : 0; }
  function trialTotal() { return sub && sub.freeTrialTotal ? sub.freeTrialTotal : 1; }
  /** A free account's one four-part harmony, until it is used. The API decides; this mirrors it. */
  function freeHarmonyLeft() { return !isPro() && !!(sub && sub.freeHarmonyAvailable); }
  /** The month's free take: its four parts are written under the free part, to read and never to hear (song-access.js). */
  function freeTakeParts() { return !guest && !isPro() && !!window.NfSongAccess && !!current && window.NfSongAccess.partsToRead(current.access); }
  /** A free account's one Learn my part session this week, on the weekly free sheet (assets/learn-my-part.js). */
  function freeLearnMyPartLeft() { return window.NfLearnMyPart ? window.NfLearnMyPart.freeLeft(sub, isPro()) : !isPro() && !!(sub && sub.freeLearnMyPartAvailable); }
  function learnMyPartTaste() { return window.NfLearnMyPart ? window.NfLearnMyPart.taste(guest, isPro(), current && current.proFeatures, sub) : false; }

  /**
   * What this month (Pro) or this week (free) has left, as numbers for the meters. A free account's meter is
   * this week's free hums and recordings (back every Friday 17:00 UTC, `back` in the reader's time); the songs
   * it bought are counted apart (boughtLeft), since they never expire.
   */
  function usage() {
    if (!sub) return null;
    if (isPro()) return { label: "Songs this month", left: sub.songCreditsRemaining, total: sub.songCreditsTotal, unit: "left" };
    if (trialLeft() > 0) return { label: "Your trial", left: trialLeft(), total: trialTotal(), unit: "left", trial: true };
    var f = window.NfFreeWeek.free(sub);
    return { label: f.month ? "Free take this month" : "Free this week", left: f.left, total: f.total, unit: "left", back: f.back, month: !!f.month };
  }
  /** The free meter's second line: when they come back, and any extra songs (bought or earned in Practice) beside them. */
  function freeNote(u) {
    if (u.trial) return "Everything Pro has, songs included · then " + window.NfFreeWeek.free(sub).total + " free a week";
    // Pay per song: the month's free take, then the songs held to unlock.
    if (u.month) {
      var credits = songCredits();
      return (window.NfSongAccess ? window.NfSongAccess.freeTakeLine(sub) || "" : "") + (credits > 0 ? " · " + credits + " song" + (credits === 1 ? "" : "s") + " to unlock" : "");
    }
    var bought = boughtLeft();
    return "Resets " + u.back + (bought > 0 ? " · " + bought + " extra song" + (bought === 1 ? "" : "s") + " left" : "");
  }
  /** Pro's songs come back on the first of the month (UTC, as the API counts them): "1 Nov". */
  function resetDate() { var now = new Date(); return new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth() + 1, 1)); }
  function resetDay(month) { return resetDate().toLocaleDateString(undefined, { day: "numeric", month: month || "short", timeZone: "UTC" }); }
  /** A free account's bought songs not yet used: each one can be a whole linked song. */
  function boughtLeft() { return !isPro() && sub ? (sub.boughtTranscriptionsRemaining || 0) : 0; }
  /** The next transcription is the week's free one (the trial and Pro come first), which reads its first minute. */
  function freeWeekNext() { return !!sub && !isPro() && !sub.payPerSong && trialLeft() <= 0 && window.NfFreeWeek.free(sub).left > 0; }
  function fillMeter(el, u) { el.style.width = u && u.total > 0 ? Math.max(0, Math.min(100, (u.left / u.total) * 100)) + "%" : "0%"; }

  function renderWho() {
    ["topbar-avatar-img", "chip-avatar", "menu-avatar"].forEach(function (id) { setAvatar($(id), me); });
    $("chip-name").textContent = me ? ((me.fullName || "").trim().split(/\s+/)[0] || me.email || "") : "";
    $("greeting").textContent = greeting(me && me.fullName);
    $("home-date").textContent = new Date().toLocaleDateString(undefined, { weekday: "long", day: "numeric", month: "long" });
    $("home-sub").textContent = homeQuestion(); $("home-sub").classList.remove("home-sub-long");
    document.body.classList.toggle("is-pro", isPro());
    isPro() ? show($("greeting-pro")) : hide($("greeting-pro"));
    $("menu-plans-label").textContent = isPro() ? "My membership" : "Plans & billing";
    renderOfferBanner(); // free accounts only: it goes the moment the account is Pro
    renderProNudges();
    offerNewsCard();
    if (current && current.result && !$("result").classList.contains("hidden")) renderWeak(current.result);
    // Until a kind is picked, the picker shows what the tab showing would send (defaultKind).
    if (!guest && !chosenKind()) selectKind(defaultKind(sourceShowing()));
    renderStudioCredits();
    $("menu-name").textContent = me ? (me.fullName || "") : "";
    $("menu-email").textContent = me ? (me.email || "") : "";
    var plan = $("menu-plan");
    plan.className = "pill " + (isPro() ? "pill-pro" : "pill-free");
    plan.textContent = isPro() ? "Pro" : "Free";
    // The sidebar's foot: one quiet line and a bar, not a card.
    var u = usage();
    $("usage-plan").textContent = u ? u.label : isPro() ? "Pro" : "Free plan";
    $("usage-left").textContent = u ? u.left + " of " + u.total + " left" : "";
    $("usage-note").textContent = isPro() ? "Resets " + resetDay() : u ? freeNote(u) : "";
    fillMeter($("usage-fill"), u);
    if (accountFresh && me && sub) keepAccount(me, sub); // what the next visit paints first (boot)
  }

  /**
   * Asks again what is left: when a job is accepted (a running song holds its place), when it
   * finishes or fails (a failed one gives the place back), after a delete, and when the tab comes
   * back into view (a song may have finished elsewhere, or the month turned).
   */
  var usageAskedAt = 0;
  function refreshUsage() {
    if (guest || !tokens()) return Promise.resolve();
    usageAskedAt = Date.now();
    var at = epoch;
    return request("/api/billing/my-subscription").then(function (s) {
      if (at !== epoch || !s) return;
      sub = s; renderWho();
      if (!$("view-account").classList.contains("hidden")) renderAccount();
    }).catch(function () { /* the meter keeps what it showed; the next ask corrects it */ });
  }
  document.addEventListener("visibilitychange", function () {
    if (document.visibilityState === "visible" && sub && Date.now() - usageAskedAt > 30000) refreshUsage();
  });

  function loadAccount() {
    return Promise.all([
      request("/api/me").catch(function () { return null; }),
      request("/api/billing/my-subscription").catch(function () { return null; })
    ]).then(function (pair) { me = pair[0]; sub = pair[1]; accountFresh = true; renderWho(); });
  }
  /**
   * A shell painted from the kept copy of a Pro account is for the eye until the server has answered: nothing in
   * it takes a tap or the keyboard, so nothing Pro is used on the word of a copy (a free copy unlocks nothing).
   */
  function holdShell(on) {
    var shell = document.querySelector(".shell");
    ["inert", "aria-busy"].forEach(function (a) { on ? shell.setAttribute(a, a === "inert" ? "" : "true") : shell.removeAttribute(a); });
  }

  function boot() {
    if (!tokens()) {
      if (previewId) { startGuest(); return Promise.resolve(); }
      if (sampleAsked) { dropParam("sample"); startGuest(); openSample(); return Promise.resolve(); }
      showAuth(); return Promise.resolve();
    }
    clearVerify(); // signed in: a sign-up's code step left waiting is done with
    leaveAuth();
    // Beside the account, so Home's strip and the plans' prices are ready with it (the seasonal offer, below).
    readOffer();
    var wasGuest = guest, painted = false;
    /** The app's shell, once: from the kept copy of the account when there is one, else when the server answers. */
    function paint() {
      if (painted) return;
      painted = true;
      guest = false;
      // The practice chip's place, until its numbers come (loadPracticeChip, below).
      if ($("practice-chip").classList.contains("hidden")) show($("practice-slot"));
      hide($("boot-skel")); leaveAuth(); hide($("guest-bar")); show($("view-app")); show($("top-nav")); showTabbar(true); showAccountUi(true); setView("transcribe"); libraryCache = null;
      warmEngraver();
      document.body.classList.remove("guest"); hide($("topbar-signin")); show($("recents"));
      fetchLibrary().catch(function () { return []; });
    }
    /** A link to a view (/app?view=practice, or a reload on the Library): that view, once. */
    function openAskedView() {
      var viewToOpen = viewAsked; viewAsked = null;
      if (viewToOpen === "assistant") {
        (assistantCheck || checkAssistant()).then(function (on) { if (on && viewNow === "transcribe") setView("assistant"); });
        return;
      }
      if (["library", "practice", "carols", "live", "write", "account"].indexOf(viewToOpen) !== -1) setView(viewToOpen);
    }
    // The account as this browser last saw it paints the shell now, instead of a skeleton until /api/me and the
    // subscription answer. It is shown, not acted on: a Pro copy is held (holdShell) and everything below that
    // reads the plan (the invite, a checkout, the plans) waits for the server's answer.
    var kept = keptAccount();
    if (kept) {
      me = kept.me; sub = kept.sub; accountFresh = false;
      renderWho(); paint(); holdShell(isPro());
      // A reload on the Library paints the Library, not Home first; with a job to open, the job decides (below).
      if (!new URLSearchParams(location.search).get("job")) openAskedView();
    } else show($("boot-skel"));
    return loadAccount().then(function () {
      holdShell(false);
      // The API refused the session while the account loaded: the sign-in screen is already up.
      if (!tokens()) { showAuth(); return; }
      paint();
      if (kept && !$("view-account").classList.contains("hidden")) renderAccount(); // drawn from the copy: now the answer
      // Signed in from a choir invite (or already signed in when it was opened): join now.
      maybeJoinFromInvite();
      // Signed in from the link sent on WhatsApp: the code that makes that number this account's. Otherwise, a change to
      // the account's WhatsApp made elsewhere (the chat, the phone app, another browser) is told here once.
      if (!maybeLinkWhatsApp()) checkWhatsAppChange();
      var upgradeTo = new URLSearchParams(location.search).get("upgrade");
      // The offer's email button (?offer=<key>&m=<token>), or the pricing page's card during an offer (&offer=<key>).
      var fromOffer = offerLinkKey;
      // Handled once: the checkout leaves this tab, and Back must not land on a page that starts it again.
      if (upgradeTo) dropParam("upgrade");
      if (fromOffer) { dropParam("offer"); dropParam("m"); }
      if ((upgradeTo && (!isPro() || upgradeTo === "choir")) || fromOffer) {
        // The plans open once the offer's answer is in (at most 4 s), at the prices that apply: the offer's, or the usual
        // ones with the line that says it has ended.
        var opening = epoch;
        offerSettled().then(function () {
          offerLinkKey = null;
          if (opening !== epoch || !tokens()) return;
          // "choir": the pricing page's choir line, which opens the choir plans (a Pro member's too) rather than a checkout.
          var choirPick = upgradeTo === "choir";
          var want = upgradeTo && upgradeTo !== "1" && !choirPick ? upgradeTo : null;
          if (isPro()) { openUpgrade(choirPick ? "choir" : "offer"); return; }
          if (fromOffer) track("Offer: opened from a link", fromOffer);
          openUpgrade(fromOffer ? "offer" : choirPick ? "choir" : null, null, want);
          // A plan picked at an offer's price whose offer has ended by now: the plans, never a checkout at a price the
          // person was not shown.
          if (want && !(fromOffer && !offerLive())) autoCheckout(want);
        });
      }
      // Back from checkout (the provider's return page adds ?paid=1), or a checkout started here not long ago.
      // Only the provider's return says a payment was made; otherwise the check runs out of sight.
      var paidReturn = !!new URLSearchParams(location.search).get("paid");
      if (paidReturn || readCheckout()) watchPayment(!paidReturn, paidReturn || cameBack());
      // A notification's link (/app?job=<id>): the finished sheet, or why it failed.
      var jobToOpen = new URLSearchParams(location.search).get("job");
      if (jobToOpen) { dropParam("job"); openJob(jobToOpen); }
      // A link to a view (/app?view=practice, or a reload on the Library): that view, once signed in.
      openAskedView();
      // A link to the sample sheet (/app?sample=amazing-grace, from the home page's try box): open it once.
      if (sampleAsked) { dropParam("sample"); openSample(); }
      if (!assistantCheck) checkAssistant();
      loadPracticeChip();
      loadTip();
      // A recording that did not get in last time (a closed tab, a lost connection) is offered again.
      if (!readCheckout()) readKeptTake().then(function (k) { if (k && !submitting) offerResend(k, "A recording from earlier didn't send. It's kept on this browser.", "info"); });
      syncPush();
      if (previewId) claimPreview(previewId, wasGuest);
    }, function () { holdShell(false); showAuth(); });
  }

  /**
   * The preview that brought this person here is now theirs: the funnel's conversion. With pay per song the claim answers
   * the job it became ({ jobId }: the account's take, its month's free one or locked), opened as any job is (/app?job=<id>);
   * before it (204), the preview's own sheet is shown and kept as it always was. A visitor's take kept past 30 days is gone
   * (PREVIEW_NO_LONGER_AVAILABLE), said in the API's words.
   */
  function claimPreview(id, wasGuest) {
    keepPreviewJob = id;
    function asBefore() {
      if (wasGuest && current && current.result) { showResult(current.result); keepClaimedPreview(); }
      else if (!current) startJob({ jobId: id, stage: "transcribing" }, "preview");
    }
    request("/api/preview/jobs/" + encodeURIComponent(id) + "/claim", { method: "POST" }).then(function (got) {
      if (!got || !got.jobId) { asBefore(); return; }
      // Filed in the Library by the server as the account's own take: nothing for keepClaimedPreview to save.
      keepPreviewJob = null; previewId = null; dropParam("preview");
      try { localStorage.removeItem("nf.web.previewHidden"); } catch (e) { /* private mode */ }
      hide($("hidden-ready"));
      if (current && current.jobId === got.jobId) { stopFollowing(); current = null; }
      track("Unlock: claimed take");
      openJob(got.jobId);
    }, function (err) {
      if (err && err.code === "PREVIEW_NO_LONGER_AVAILABLE") {
        keepPreviewJob = null; previewId = null; dropParam("preview");
        try { localStorage.removeItem("nf.web.previewHidden"); } catch (e) { /* private mode */ }
        hide($("hidden-ready"));
        if (current && current.preview) { stopFollowing(); current = null; hide($("progress")); }
        alertIn($("app-alert"), "info", err.message);
        return;
      }
      asBefore(); // best effort, as before
    });
  }
  /** A visitor's take is ready but shown only to an account: "Your song is ready. Sign up free to see it." */
  function showHiddenReady() {
    hide($("progress"));
    announce("ready");
    track("Preview ready", "hidden");
    // The try box says so next time (assets/preview.js), with the way back to this take.
    try { localStorage.setItem("nf.web.previewUsed", "1"); localStorage.setItem("nf.web.previewHidden", previewId || ""); } catch (e) { /* private mode */ }
    hide($("guest-bar")); // the card carries the sign-up
    show($("hidden-ready"));
    rise($("hidden-ready"));
    window.scrollTo({ top: 0, behavior: glide() });
    $("hidden-ready-signup").focus();
  }
  $("hidden-ready-signup").addEventListener("click", function () { track("Unlock: hidden sign-up"); openAuth("register"); });
  $("hidden-ready-signin").addEventListener("click", function () { openAuth("login"); });

  /** A visitor with a preview and no account: the app, read-only, with the sign-up card ready. */
  function startGuest() {
    guest = true;
    hide($("link-read")); // a visitor's free preview is always the singer's; the choice is an account's
    hide($("boot-skel")); leaveAuth(); show($("view-app")); show($("guest-bar")); hide($("upgrade-panel")); hide($("top-nav")); showTabbar(false); showAccountUi(false); setView("transcribe");
    warmEngraver();
    document.body.classList.add("guest"); show($("topbar-signin"));
    $("greeting").textContent = greeting(""); $("home-sub").textContent = "Your free preview is on its way. Create a free account to keep transcribing.";
    $("home-sub").classList.add("home-sub-long"); // two lines: read from the left (app.css)
    if (previewId) startJob({ jobId: previewId, stage: "transcribing" }, "preview");
  }

  // ── Submitting ───────────────────────────────────────────────────────────
  function linkHint(text) {
    $("link-hint").textContent = text;
    (/upload/i.test(text || "") ? show : hide)($("link-upload-row"));
  }
  $("link-upload").addEventListener("click", function () { linkHint(""); selectSource("upload", true); });
  /**
   * "Switch to Upload" beside an alert that says a link could not be fetched. `main`: YouTube refused it, and the two
   * ways on are the alert's buttons: record the song as it plays (the Record tab), or upload its file.
   */
  function addUploadInstead(alertEl, main) {
    function go(source) { return function () { hide(alertEl); setView("transcribe"); selectSource(source, true); }; }
    if (main) {
      var rec = document.createElement("button"); rec.type = "button"; rec.className = "btn btn-primary btn-sm";
      label(rec, "mic", "Record it here");
      rec.addEventListener("click", go("record"));
      alertEl.appendChild(rec);
    }
    var b = document.createElement("button"); b.type = "button"; b.className = "btn btn-ghost btn-sm";
    label(b, "upload", main ? "Upload the audio file" : "Switch to Upload");
    if (main) b.style.marginLeft = "0"; // beside Record, not pushed to the far edge (app.css .alert .btn)
    b.addEventListener("click", go("upload"));
    alertEl.appendChild(b);
  }
  // As soon as the box holds a song link, the API is asked what it is and how long it runs, and a
  // card under the form lets the person pick the part to transcribe (assets/rangepicker.js). The
  // selection is sent with the link; with no card (length unknown, lookup failed) the song is
  // transcribed from the start as before.
  var linkInfo = { url: null, card: null, timer: null, seq: 0, pending: false, slow: false, sending: false, wanted: null };
  function clearLinkCard() {
    linkInfo.seq++; // an answer still on its way is for a link no longer in the box
    if (linkInfo.card) linkInfo.card.destroy();
    linkInfo.card = null; linkInfo.url = null; linkInfo.pending = false; linkInfo.slow = false; $("link-section").innerHTML = "";
    syncLinkSubmit();
  }
  /** Transcribe waits while the song is being looked up (for GRACE_MS at most) and while a link is being sent. */
  function syncLinkSubmit() { $("link-submit").disabled = (linkInfo.pending && !linkInfo.slow) || linkInfo.sending; }
  /** The plain line about the limit, beside what is selected. */
  function allowanceLine(maxSeconds) {
    var fmt = window.NfRangePicker.formatTime;
    if (guest) return maxSeconds + " s preview — sign up for a minute, Pro for six";
    // Pay per song: every take is read whole; what shows is the free part or nothing until it is unlocked.
    if (payPerSong()) return "up to " + fmt(maxSeconds) + (sub.freeTakeAvailable ? " — this month's free take shows its first 30 seconds" : " — its sheet opens with Unlock this song");
    if (!isPro() && maxSeconds > 60 && trialLeft() > 0) return "up to " + fmt(maxSeconds) + " — one of your trial songs";
    if (!isPro() && maxSeconds > 60 && boughtLeft() > 0) return "up to " + fmt(maxSeconds) + " — uses one of your extra songs";
    return isPro() || maxSeconds > 60 ? "up to " + fmt(maxSeconds) + " on Pro" : "up to " + fmt(maxSeconds) + " on a free account — Pro gets six minutes";
  }
  function lookupLink(now) {
    clearTimeout(linkInfo.timer);
    linkInfo.timer = setTimeout(function () {
      var found = window.NfSongLink.extract($("link-url").value.trim());
      if (!found) { clearLinkCard(); return; }
      if (found.url === linkInfo.url) return;
      clearLinkCard();
      linkInfo.url = found.url; linkInfo.pending = true; syncLinkSubmit();
      var seq = linkInfo.seq, host = $("link-section");
      var looking = document.createElement("p"); looking.className = "small studio-status link-looking"; looking.textContent = "Finding the song…"; host.appendChild(looking);
      // A lookup that runs on stops holding Transcribe; pressed meanwhile, the song goes now, from the start.
      setTimeout(function () {
        if (seq !== linkInfo.seq || !linkInfo.pending) return;
        linkInfo.slow = true; syncLinkSubmit();
        looking.textContent = "Still finding the song… Transcribe takes it from the start.";
        if (linkInfo.wanted === found.url) { linkInfo.wanted = null; clearLinkCard(); submitLink(found.url); }
      }, window.NfSongLink.GRACE_MS);
      request(guest ? "/api/preview/link/info" : "/api/transcriptions/link/info", { method: "POST", anonymous: guest, body: { url: found.url } })
        .then(function (info) {
          if (seq !== linkInfo.seq) return;
          host.innerHTML = "";
          linkInfo.card = window.NfRangePicker.card(host, info, { allowance: allowanceLine(info.maxSeconds) });
        })
        .catch(function (err) {
          if (seq !== linkInfo.seq) return;
          host.innerHTML = "";
          if (window.NfSongLink.notNow(err.code)) { linkHint(window.NfSongLink.NOT_NOW); return; }
          if (err.code === "TRANS_INVALID_LINK" || err.status === 422) { linkInfo.url = null; linkHint(err.message); return; }
          linkHint("We couldn't read the song's length just now. We'll transcribe it from the start.");
        })
        .then(function () {
          if (seq !== linkInfo.seq) return;
          linkInfo.pending = false; syncLinkSubmit();
          // Transcribe was pressed before the song was known: it goes on by itself only when there is
          // nothing to pick (length unknown, lookup failed); a picker waits for the person.
          var wanted = linkInfo.wanted === found.url; linkInfo.wanted = null;
          if (wanted && linkInfo.url === found.url && !(linkInfo.card && linkInfo.card.selection())) submitLink(found.url);
        });
    }, now ? 0 : 350);
  }
  window.NfSongLink.wire($("link-url"), $("link-paste"), linkHint, lookupLink);
  $("form-link").addEventListener("submit", function (e) {
    e.preventDefault();
    var raw = $("link-url").value.trim();
    if (!raw) { linkHint(window.NfSongLink.hint()); $("link-url").focus(); return; }
    var found = window.NfSongLink.extract(raw);
    if (!found) { linkHint(window.NfSongLink.hint(raw)); $("link-url").focus(); return; }
    $("link-url").value = found.url; linkHint("");
    // The song's card comes first, so the part to transcribe is seen and picked before it is sent; a lookup
    // still going after GRACE_MS (`slow`) no longer holds it: its late answer is dropped and the song goes from the start.
    if (linkInfo.url !== found.url || (linkInfo.pending && !linkInfo.slow)) { linkInfo.wanted = found.url; if (linkInfo.url !== found.url) lookupLink(true); return; }
    if (linkInfo.pending) clearLinkCard();
    submitLink(found.url);
  });
  function submitLink(url) { askBeforeSending("link", function () { sendLinkNow(url); }); }
  function sendLinkNow(url) {
    var body = { url: url, mode: "melody", audioPreview: false };
    // The instruments, not the singer (a sax intro, a guitar solo); a visitor's preview is the singer's.
    if (!guest && linkReadsInstruments()) body.instruments = true;
    // The part of the song that was picked, when the card is showing for this very link.
    var section = linkInfo.card && linkInfo.url === url ? linkInfo.card.selection() : null;
    if (section) { body.startSeconds = section.startSeconds; body.endSeconds = section.endSeconds; }
    // Only when set: the sheet is then written in the keys pressed on a transposed keyboard.
    if (kbTranspose() !== 0) body.keyboardTranspose = kbTranspose();
    var meter = chosenMeter();
    if (meter) body.timeSignature = meter;
    sendLink(body);
  }
  /** Whether the link card asks for the instruments rather than the singing. */
  function linkReadsInstruments() { var el = document.querySelector('input[name="link-read"]:checked'); return !!el && el.value === "instruments"; }
  (function () {
    document.querySelectorAll('input[name="link-read"]').forEach(function (r) {
      r.addEventListener("change", function () {
        if (!r.checked) return;
        r.value === "instruments" ? show($("link-read-hint")) : hide($("link-read-hint"));
        track("Link reads " + (r.value === "instruments" ? "instruments" : "singing"));
      });
    });
  })();
  /** The link as it was sent, kept so "Try again" on a job that never finishes can send the same again (`again`). */
  function sendLink(body, again) {
    sfx.prime(); // from the click that sent it: the chime for a job that finishes out of sight can play
    if (!again) firstRunBegin();
    linkInfo.sending = true; syncLinkSubmit(); hide($("app-alert"));
    track(guest ? "Preview started (link)" : "Song link submitted");
    if (!again && window.NfMeter) track(window.NfMeter.eventName(body.timeSignature));
    var following = !!follow, before = current;
    request(guest ? "/api/preview/link" : "/api/transcriptions/link", { method: "POST", anonymous: guest, body: body })
      .then(function (job) {
        if (again && doneMeanwhile(before)) return;
        if (!again) { clearLinkCard(); $("link-url").value = ""; resetMeter(); }
        startJob(job, guest ? "preview" : "link", "link", function () { sendLink(body, true); });
      })
      .catch(function (err) {
        track("Song link failed", (guest ? "preview · " : "") + failCode(err));
        if (following) resetRetry();
        explain(err);
        if (/upload/i.test(err.message || "")) addUploadInstead($("app-alert"));
      })
      .finally(function () { linkInfo.sending = false; syncLinkSubmit(); });
  }

  // ── What's in it: asked after a take, a file or a link, before anything is sent (as the phone asks) ──
  // The kinds (a recording's only) and the beats in a bar, the last kind already picked; the cost of this one under them.
  // Closing it sends nothing: a take is kept on the page with "Send it again", a file or a link is simply not sent.
  var ask = { source: null, go: null, sent: false };
  var FEW_KINDS = ["hum", "song"];
  function askBeforeSending(source, go, take) {
    if (submitting || checkingLong) return;
    var recording = source !== "link";
    ask.source = source; ask.go = go; ask.sent = false;
    if (recording) uploadKind(source === "record");
    $("kind-block").hidden = $("ask-more").hidden = !recording;
    $("meter-block").hidden = $("meter-hint").hidden = false;
    // The rarer kinds wait behind "More", unless one of them is the choice.
    var few = FEW_KINDS.indexOf(checkedKind()) >= 0;
    $("ask-dialog").querySelector(".ask-card").classList.toggle("ask-few", few);
    $("ask-more").hidden = !recording || !few;
    $("ask-title").textContent = recording ? "What\u2019s in it?" : "Beats in a bar";
    $("ask-lead").textContent = recording ? "So we read it the right way. We keep your last choice." : "Leave it on Not sure and we\u2019ll count them.";
    renderKindOptions(); renderStudioCredits();
    track("Asked what's in it", source);
    openDialog("ask-dialog", "ask-go", function () {
      var sent = ask.sent; ask.source = null; ask.go = null; ask.sent = false; renderStudioCredits();
      if (sent) return;
      track("Closed what's in it", source);
      if (take) offerResend({ blob: take.blob, name: take.name, fromMic: take.fromMic }, "Not sent yet. Your take is still here.", "info");
    });
  }
  $("ask-go").addEventListener("click", function () {
    var go = ask.go;
    ask.sent = true;
    closeDialog();
    if (go) go();
  });
  $("ask-more").addEventListener("click", function () {
    $("ask-dialog").querySelector(".ask-card").classList.remove("ask-few");
    $("ask-more").hidden = true;
    track("Asked what's in it: more");
  });

  // ── What is in the recording ─────────────────────────────────────────────
  // Until the picker is touched, a file is taken for a song with instruments (the voice is isolated,
  // the better road for anything with a band) and a take recorded here for a voice. Once someone
  // picks, that choice is kept on this browser for both.
  var KIND_KEY = "nf.web.uploadKind", CHOIR_BAND_KEY = "nf.web.choirBand", KB_KEY = "nf.web.kbTranspose";
  var KINDS = ["hum", "song", "instruments", "choir", "chords"];
  /** A kind with a band to take apart (a song's voice, or its lead instrument): both are separated, and both are songs to pay for. */
  function separatedKind(kind) { return kind === "song" || kind === "instruments" || (kind === "choir" && $("choir-band").checked); }
  function stored(key) { try { return localStorage.getItem(key); } catch (e) { return null; } }
  function store(key, value) { try { localStorage.setItem(key, value); } catch (e) { /* private mode */ } }
  function chosenKind() { var k = stored(KIND_KEY); return KINDS.indexOf(k) >= 0 ? k : null; }
  // ── Sheet music: is the page staff notation or tonic solfa (kept on this browser) ──
  var SHEET_NOTATION_KEY = "nf.web.sheetNotation";
  function sheetNotation() {
    var el = document.querySelector('input[name="sheet-notation"]:checked');
    return el ? el.value : "staff";
  }
  (function () {
    var saved = stored(SHEET_NOTATION_KEY), el = saved && document.querySelector('input[name="sheet-notation"][value="' + saved + '"]');
    if (el) el.checked = true;
    document.querySelectorAll('input[name="sheet-notation"]').forEach(function (r) {
      r.addEventListener("change", function () { if (r.checked) { store(SHEET_NOTATION_KEY, r.value); track("Sheet notation " + r.value); } });
    });
  })();
  function checkedKind() { var el = document.querySelector('input[name="upload-kind"]:checked'); return el ? el.value : "song"; }
  function selectKind(kind) { var el = document.querySelector('input[name="upload-kind"][value="' + kind + '"]'); if (el) el.checked = true; renderKindOptions(); }
  /**
   * Until someone picks, the one default for where the audio comes from, used both for what the picker shows and
   * for what is sent (they used to differ: a free account's file showed "Voice with instruments" and went as a voice,
   * a Pro take showed it and went as a hum). A take is a voice; a file is a song where songs are open.
   */
  function defaultKind(source) { return source === "record" || !songsOpen() ? "hum" : "song"; }
  /** The kind a submission goes as: the person's choice, else the default for where the audio came from. */
  function uploadKind(fromMic) { var k = chosenKind() || defaultKind(fromMic ? "record" : "upload"); selectKind(k); return k; }
  /**
   * Whether a recording with instruments is open to this account: Pro, or a free account with a bought song
   * left (the free weekly ones are hums and recordings). A guest's preview is as before.
   */
  function songsOpen() { return guest || !sub || isPro() || payPerSong() || trialLeft() > 0 || boughtLeft() > 0; }
  /** "Beats in a bar" (assets/meter.js): the meter to send, or null for Not sure. Not kept between songs. */
  function chosenMeter() { return window.NfMeter ? window.NfMeter.chosen($("meter")) : null; }
  function resetMeter() { if (window.NfMeter) window.NfMeter.reset($("meter")); }
  /** The keyboard's transpose setting, −11 to +11; 0 when it is off. */
  function kbTranspose() { var n = parseInt(stored(KB_KEY), 10); return n >= -11 && n <= 11 ? n : 0; }
  /** What a kind does, said under the kinds when it needs saying (board n-ux-low V1f); the voice kinds say it already. */
  var KIND_HINTS = {
    instruments: "The lead instrument is lifted out of the band and written: a sax intro, a guitar solo. Pick a recording where no one sings over it.",
    choir: "Soprano, alto, tenor and bass come back as they were sung.",
    chords: "Piano or guitar: the chords as they were played, with the top line as the tune."
  };
  /** A choir with instruments behind it, and the keyboard's transpose, only where they apply (or are set). */
  function renderKindOptions() {
    var kind = checkedKind();
    kind === "choir" ? show($("choir-band-row")) : hide($("choir-band-row"));
    var kb = kind === "chords" || kbTranspose() !== 0;
    kb ? show($("kb-row")) : hide($("kb-row"));
    kb ? show($("kb-hint")) : hide($("kb-hint"));
    $("kind-hint").textContent = KIND_HINTS[kind] || "";
    KIND_HINTS[kind] ? show($("kind-hint")) : hide($("kind-hint"));
  }
  (function () {
    var select = $("kb-transpose");
    [0, -1, -2, -3, -4, -5, -6, -7, -8, -9, -10, -11, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11].forEach(function (n) {
      var opt = document.createElement("option"); opt.value = String(n); opt.textContent = n > 0 ? "+" + n : n < 0 ? "\u2212" + -n : "0"; select.appendChild(opt);
    });
    select.value = String(kbTranspose());
    select.addEventListener("change", function () { store(KB_KEY, select.value); renderKindOptions(); });
    $("choir-band").checked = stored(CHOIR_BAND_KEY) === "1";
    $("choir-band").addEventListener("change", function () { store(CHOIR_BAND_KEY, $("choir-band").checked ? "1" : "0"); renderStudioCredits(); });
    if (chosenKind()) selectKind(chosenKind()); else renderKindOptions();
    document.querySelectorAll('input[name="upload-kind"]').forEach(function (r) {
      r.addEventListener("change", function () { store(KIND_KEY, r.value); renderKindOptions(); renderStudioCredits(); });
    });
  })();
  /**
   * What the next transcription from the tab showing costs, or null when it costs nothing: a chip
   * beside the work ("Uses 1 song · 16 of 20 left") and, behind (i), why. A Pro song is a link or a
   * recording with instruments; on a free account a hum or a recording without instruments to take out is
   * one of the week's free ones, and a song (a link, or a recording with instruments) is the one short link
   * preview or a bought song.
   */
  function studioCost() {
    if (!sub || guest) return null;
    var tab = document.querySelector(".source-tab[aria-selected=true]"), source = (ask && ask.source) || (tab && tab.getAttribute("data-source"));
    // A sheet is one tune whatever the picker says (submitAudio): it costs what a hum does.
    var link = source === "link", kind = source === "sheet" ? "hum" : checkedKind();
    var kept = ", and deleting its sheet doesn't give it back.";
    if (isPro()) {
      if (!link && !separatedKind(kind)) return null;
      var left = sub.songCreditsRemaining, total = sub.songCreditsTotal;
      return {
        text: left > 0 ? "Uses 1 song \u00b7 " + left + " of " + total + " left" : "No songs left until " + resetDay(),
        out: left <= 0,
        why: "Song links and recordings with instruments use one of your " + total + " songs a month. A song is used only when it finishes: one that fails costs nothing" + kept +
          " Hummed tunes, chords and unaccompanied choirs are free. Your songs reset on " + resetDay("long") + "."
      };
    }
    // Pay per song: every take runs; the month's free take shows its first 30 seconds, the rest wait behind Unlock this
    // song. Past the day's 3 locked takes, the next waits for tomorrow (BILLING_LOCKED_TAKES_LIMIT on the server too).
    if (sub.payPerSong) {
      var A = window.NfSongAccess, credits = songCredits();
      var how = "Every take is written out in full. This month's free take shows its first " + (sub.freeTakeSeconds || 30) +
        " seconds; any other take waits behind Unlock this song, which uses a song you buy (one, or five at a time). Nothing is spent when you send it.";
      if (sub.freeTakeAvailable) return { text: "Free take \u00b7 first " + (sub.freeTakeSeconds || 30) + " seconds shown", why: how };
      var capped = A && A.lockedLimitLine(sub);
      if (capped) return { text: "3 songs sent today", out: true, capped: true, say: capped + ".", why: capped + ". " + how };
      return { text: credits > 0 ? credits + " song" + (credits === 1 ? "" : "s") + " to unlock" : "Unlock it when it's ready", why: (A ? A.freeTakeLine(sub) + ". " : "") + how };
    }
    if (link) {
      var bought = boughtLeft();
      if (bought > 0) return { text: "Uses 1 extra song \u00b7 " + bought + " left", why: "An extra song, bought or earned in Practice, transcribes up to six minutes of a linked song and never expires. It's used only when the song finishes: one that fails costs nothing" + kept };
      return sub.songCreditsRemaining > 0
        ? { text: "Free 1-minute preview", why: "A free account can try one song link: a preview of one minute of the song. It's used only when the preview finishes, so a link that fails costs nothing. Pro transcribes whole songs." }
        : { text: "Free preview used", out: true, why: "Your one free song-link preview has been used. Pro, or one bought song, transcribes whole songs; hums and recordings use your free transcriptions each week." };
    }
    var u = usage(), bought = boughtLeft();
    var weekly = "Hums and recordings use your " + u.total + " free transcriptions a week. They come back each week, next on " + u.back + ".";
    if (separatedKind(kind)) {
      // A recording with instruments has its voice isolated first: a song, which the free weekly ones do not cover.
      return bought > 0
        ? { text: "Uses 1 extra song \u00b7 " + bought + " left", why: "A recording with instruments has its voice isolated first, so it's a song: an extra song or Pro pays for it. An extra song never expires and is used only when it finishes: one that fails costs nothing" + kept }
        : { text: "Songs need Pro or a bought song", out: true, why: "A recording with instruments has its voice isolated first, so it's a song: that takes Pro or a bought song. " + weekly + " Choose \u201cJust a voice\u201d (or untick \u201cInstruments are playing too\u201d) to use one of those." };
    }
    if (u.left > 0) return { text: "Uses 1 free \u00b7 " + u.left + " of " + u.total + " left this week", why: weekly + " One is used only when a transcription finishes: one that fails costs nothing" + kept };
    if (bought > 0) return { text: "Uses 1 extra song \u00b7 " + bought + " left", why: "This week's free transcriptions are used, so this one uses one of your extra songs, which never expire. " + weekly };
    return { text: "No free ones left until " + u.back, out: true, why: "You've used this week's " + u.total + " free transcriptions. " + weekly + " Go Pro for unlimited, or buy just this one." };
  }
  function renderStudioCredits() {
    var row = $("studio-cost");
    if (!row) return;
    var cost = studioCost();
    if (!cost) { hide(row); setCostInfo(false); return; }
    $("cost-chip").textContent = cost.text;
    // Used up: neutral, with a clock for its shape (amber is Pro's alone, board n-ux-low V1i).
    if (cost.out) $("cost-chip").insertAdjacentHTML("afterbegin", '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-clock"/></svg>');
    $("cost-chip").classList.toggle("is-out", !!cost.out);
    $("cost-pop").textContent = cost.why;
    show(row);
  }
  function setCostInfo(open) {
    $("cost-pop").hidden = !open;
    $("cost-info").setAttribute("aria-expanded", String(open));
  }
  $("cost-info").addEventListener("click", function (e) { e.stopPropagation(); setCostInfo($("cost-pop").hidden); });
  document.addEventListener("click", function (e) { if (!$("cost-pop").hidden && !$("studio-cost").contains(e.target)) setCostInfo(false); });
  document.addEventListener("keydown", function (e) {
    if (e.key === "Escape" && !$("cost-pop").hidden) { setCostInfo(false); $("cost-info").focus(); }
  });
  /** A file or take's length in seconds, from its metadata only; NaN when the browser cannot read it. */
  function audioDuration(file) {
    return new Promise(function (res) {
      try {
        var url = URL.createObjectURL(file), a = new Audio();
        a.preload = "metadata";
        var done = function (d) { URL.revokeObjectURL(url); res(d); };
        a.onloadedmetadata = function () { done(a.duration); };
        a.onerror = function () { done(NaN); };
        a.src = url;
      } catch (e) { res(NaN); }
    });
  }
  /** The long-song choice (assets/long-song.js): the honesty line, a slider over the minutes, and the send. */
  function showLongSong(file, name, fromMic, again, meter, sheet, dur, limit) {
    var L = window.NfLongSong, box = $("long-song");
    $("long-song-title").textContent = L.message(dur, limit);
    var start = $("long-song-start"), go = $("long-song-go"), first = $("long-song-first");
    var canChoose = !guest; // a guest's preview reads the first 30 seconds, window or not
    start.disabled = !canChoose;
    start.max = Math.max(0, Math.floor(dur - limit));
    start.value = 0;
    first.hidden = !canChoose;
    var render = function () {
      var win = L.windowFor(dur, limit, parseFloat(start.value) || 0);
      $("long-song-window").textContent = canChoose
        ? "Sending " + L.fmt(win.start) + " to " + L.fmt(win.end) + " of " + L.fmt(dur) + "."
        : "The preview reads the first 30 seconds.";
      go.textContent = canChoose ? "Transcribe this part" : "Transcribe the first 30 seconds";
    };
    start.oninput = render;
    render();
    show(box);
    track("Long song: shown", L.fmt(dur));
    go.onclick = function () {
      hide(box);
      var win = canChoose ? L.windowFor(dur, limit, parseFloat(start.value) || 0) : null;
      track("Long song: sent", canChoose ? L.fmt(win.start) + "-" + L.fmt(win.end) : "first 30 seconds");
      submitAudio(file, name, fromMic, again, meter, true, sheet, win, true);
    };
    first.onclick = function () {
      hide(box);
      track("Long song: sent", "from the start");
      submitAudio(file, name, fromMic, again, meter, true, sheet, { start: 0, end: limit }, true);
    };
  }
  function submitAudio(file, name, fromMic, again, meter, costChecked, sheet, win, longChecked) {
    // One recording goes up at a time: a second drop or take while the first is uploading is ignored.
    if (submitting || checkingLong) return Promise.resolve();
    firstRunBegin();
    // Told by the picker, or read off the file (a kept take sent again, Try again).
    if (sheet === undefined) sheet = !fromMic && isSheet({ type: file.type, name: name });
    sfx.prime(); // from the click that sent it: the chime for a job that finishes out of sight can play
    // On a free account whose chip already says this one cannot go (the week's free ones used, or a song with nothing
    // to pay for it), the plans come first and the take is kept for after (keepTake, songBought), rather than a whole
    // upload over 3G only to be refused. The count is read again first, in case the week has turned since.
    // (A sheet is a tune whatever the picker shows, so the picker's cost is not its cost: the server decides.)
    if (!again && !costChecked && !guest && !isPro() && !sheet) {
      uploadKind(fromMic);
      var cost = studioCost();
      if (cost && cost.out) {
        return refreshUsage().then(function () {
          var still = studioCost();
          if (!still || !still.out || isPro()) return submitAudio(file, name, fromMic, false, undefined, true, sheet, win);
          keepTake(file, name, fromMic, chosenMeter(), win);
          // The day's locked takes are sent: nothing to buy, it goes tomorrow (pay per song).
          if (still.capped) { alertIn($("app-alert"), "info", still.say + " Your recording is kept on this browser."); return; }
          openUpgrade("limit", still.text + ". Your recording is kept, and goes once it's paid for.");
        });
      }
    }
    // A long recording is read for only its first minutes: say so before it goes up, and let the singer
    // choose which minutes (assets/long-song.js). A sheet is a page, not a recording; a take with its window
    // already chosen is not asked again.
    if (!win && !sheet && !longChecked && window.NfLongSong) {
      var limit = window.NfLongSong.limitFor({ guest: guest, isPro: isPro() || payPerSong(), trialLeft: trialLeft(), boughtLeft: boughtLeft() });
      checkingLong = true;
      return audioDuration(file).then(function (dur) {
        checkingLong = false;
        if (!window.NfLongSong.needsChoice(dur, limit)) return submitAudio(file, name, fromMic, again, meter, true, sheet, win, true);
        showLongSong(file, name, fromMic, again, meter, sheet, dur, limit);
        return undefined;
      });
    }
    // Read once: "Try again" sends the meter this recording went with, not what the box says now.
    // A sheet's meter is the page's own, so none is sent with it.
    if (!again) meter = sheet ? null : chosenMeter();
    // A sheet is read, not heard: one tune, never separated, whatever the picker says.
    var kind = sheet ? "hum" : uploadKind(fromMic), song = !sheet && separatedKind(kind);
    var form = new FormData();
    form.append("audio", file, name);
    // A choir in parts keeps every voice; chords keep the harmony, with the top line as the tune; anything else is one line.
    form.append("mode", kind === "choir" ? "choir" : kind === "chords" ? "chords" : "melody");
    // A song with a band behind the voice (or the voices) is separated first; a hummed tune is not.
    form.append("separate", song ? "true" : "false");
    // The instruments, not the singer: the lead instrument's line, lifted out of the band.
    if (!sheet && kind === "instruments") form.append("instruments", "true");
    // The sheet in the keys pressed on a transposed keyboard: always sent for chords, otherwise only when set.
    if (!sheet && (kind === "chords" || kbTranspose() !== 0)) form.append("keyboardTranspose", String(kbTranspose()));
    if (meter) form.append("timeSignature", meter);
    // A page of tonic solfa is read by the server's solfa reader; staff notation by the worker's own.
    if (sheet && sheetNotation() === "solfa") form.append("notation", "solfa");
    // The browser renders its own playback from the notes: the server's piano WAV (about
    // 10 MB and nine seconds of synthesis for a three-minute song) is not wanted here.
    form.append("audioPreview", "false");
    // A long recording's chosen minutes (assets/long-song.js; Trim sends the same two fields).
    if (win) { form.append("startSeconds", String(win.start)); form.append("endSeconds", String(win.end)); }
    hide($("app-alert"));
    track(guest ? "Preview started (audio)" : sheet ? "Sheet music uploaded" : kind === "instruments" ? "Instruments uploaded" : song ? "Song uploaded" : kind === "choir" ? "Choir uploaded" : kind === "chords" ? "Chords uploaded" : "Tune uploaded");
    if (!again && window.NfMeter) track(window.NfMeter.eventName(meter));
    // The recording's own journey up is the first stage on the card, with a real percentage. When a
    // job is still being followed (Try again), that card is left alone and the button carries the count.
    var following = !!follow, before = current;
    if (!following) {
      openProgress(sheet ? "Uploading your sheet music" : "Uploading your recording");
      setStage("uploading", "upload", null, song);
    }
    function onProgress(fraction) {
      if (following) $("p-retry-btn").textContent = "Sending again… " + Math.round(fraction * 100) + "%";
      else setPercent(fraction * UPLOAD_SHARE);
    }
    submitting = true;
    var at = epoch;
    return upload(guest ? "/api/preview" : "/api/transcriptions", form, { anonymous: guest, onProgress: onProgress })
      .then(function (job) {
        if (at !== epoch) return; // signed out while it went up
        submitting = false;
        forgetTake();
        if (again && doneMeanwhile(before)) return;
        if (!again) resetMeter();
        if (!guest && !sheet) keepForTrim(job.jobId, { blob: file, name: name, fromMic: !!fromMic, song: song, form: form });
        startJob(Object.assign({}, job, { stage: job.stage || "queued", fileName: fromMic ? null : name, separates: song, page: sheet,
          input: sheet ? "page" : fromMic ? "mic" : "upload", mode: kind === "choir" ? "choir" : kind === "chords" ? "chords" : "melody" }),
          guest ? "preview" : "upload", "upload", function () { submitAudio(file, name, fromMic, true, meter, undefined, undefined, win); });
      })
      .catch(function (err) {
        if (at !== epoch) return;
        submitting = false;
        track("Upload failed", (guest ? "preview · " : "") + failCode(err));
        if (following) resetRetry();
        else { hide($("progress")); if (current && current.result) show($("result")); }
        keepTake(file, name, fromMic, meter, win);
        // A failure on the way (no connection, a server fault, too many at once) can simply go again; a refusal
        // (the week's free ones, a song not paid for) waits for the purchase, which sends it on (songBought).
        if (!following && (!err.status || err.status === 408 || err.status === 429 || err.status >= 500)) {
          sfx.play("error");
          offerResend({ blob: file, name: name, fromMic: fromMic, meter: meter }, "Couldn't send it. Your take is kept. " + (err.message || ""));
          return;
        }
        explain(err);
      });
  }
  /**
   * A take or file that did not get in is kept on this browser (IndexedDB) until it goes (board l-ux-high/06e):
   * a failed send offers "Send it again", a song paid for after a refusal sends it on, and a reload or a later visit
   * still has it. It used to be gone with the error, and the singing with it.
   */
  var KEPT_DB = "nf-kept-take", KEPT_FOR_MS = 6 * 60 * 60 * 1000;
  function keptStore(mode, op) {
    return new Promise(function (resolve) {
      try {
        var open = indexedDB.open(KEPT_DB, 1);
        open.onupgradeneeded = function () { open.result.createObjectStore("take"); };
        open.onerror = function () { resolve(null); };
        open.onsuccess = function () {
          try {
            var db = open.result, tx = db.transaction("take", mode), req = op(tx.objectStore("take"));
            tx.oncomplete = function () { db.close(); resolve(req ? req.result : null); };
            tx.onerror = tx.onabort = function () { db.close(); resolve(null); };
          } catch (e) { resolve(null); }
        };
      } catch (e) { resolve(null); }
    });
  }
  function keepTake(file, name, fromMic, meter, win) {
    keptStore("readwrite", function (st) { return st.put({ blob: file, name: name, fromMic: !!fromMic, meter: meter || null, win: win || null, at: Date.now() }, "last"); });
  }
  function forgetTake() { keptStore("readwrite", function (st) { return st.delete("last"); }); }
  function readKeptTake() {
    return keptStore("readonly", function (st) { return st.get("last"); })
      .then(function (k) { return k && k.blob && Date.now() - k.at < KEPT_FOR_MS ? k : null; });
  }
  function sendKept(k) { forgetTake(); setView("transcribe"); submitAudio(k.blob, k.name, k.fromMic, true, k.meter, undefined, undefined, k.win || null); }
  /** "Send it again" under a note in the studio's alert. */
  function offerResend(k, note, kind) {
    alertIn($("app-alert"), kind || "danger", note);
    var again = document.createElement("button");
    again.type = "button"; again.className = "btn btn-primary btn-sm alert-action"; again.textContent = "Send it again";
    again.addEventListener("click", function () { hide($("app-alert")); sendKept(k); });
    $("app-alert").appendChild(again);
  }
  /**
   * A file the server would refuse, said before it is sent: over 25 MB (the API's limit) or not audio at all.
   * Over 3G the whole file used to go up first, only to come back refused.
   */
  var MAX_UPLOAD_BYTES = 25 * 1024 * 1024;
  /** A photo or PDF of printed music: read off the page by the worker, never listened to. */
  function isSheet(file) {
    return /^(image\/(jpeg|png|webp)|application\/pdf)$/.test(file.type || "") || /\.(jpe?g|png|webp|pdf)$/i.test(file.name || "");
  }
  function fileProblem(file) {
    if (file.size > MAX_UPLOAD_BYTES) return "That file is over 25 MB. Choose a shorter recording, or one saved as MP3 or M4A.";
    if (isSheet(file)) return guest ? "Create a free account to turn a photo of sheet music into solfa." : null;
    var audio = /^(audio\/|video\/(mp4|quicktime)$)/.test(file.type || "") || /\.(wav|mp3|m4a|aac|flac|ogg|oga|opus|webm|mp4|mov)$/i.test(file.name || "");
    return audio ? null : "That doesn't look like a recording. Choose an MP3, WAV, M4A, FLAC, OGG or WebM file, or a video.";
  }
  function submitFile(file) {
    var problem = fileProblem(file);
    if (problem) { alertIn($("app-alert"), "info", problem); return; }
    if (isSheet(file)) { submitAudio(file, file.name, false, false, undefined, false, true); return; }
    askBeforeSending("upload", function () { submitAudio(file, file.name, false, false, undefined, false, false); });
  }
  ["file-input", "sheet-input"].forEach(function (id) {
    $(id).addEventListener("change", function (e) {
      var file = e.target.files && e.target.files[0];
      if (!file) return;
      submitFile(file);
      e.target.value = "";
    });
  });
  // ── Where the music comes from: Record, Upload, a Song link or Sheet music, one panel at a time ──
  // The three used to stack in one block with the recording options between them; asking one thing
  // at a time is calmer, and the last choice is kept for the next visit. Sheet music (a photo or PDF of
  // printed music) was a button under Upload's drop box, where nobody found it: it is a tab of its own.
  var SOURCE_KEY = "nf.web.source", SOURCES = ["record", "upload", "link", "sheet"];
  function sourceShowing() { var on = SOURCES.filter(function (s) { return !$("src-" + s).hidden; })[0]; return on || "record"; }
  function selectSource(name, focus) {
    if (SOURCES.indexOf(name) < 0) name = "record";
    SOURCES.forEach(function (s) {
      var tab = $("src-tab-" + s), on = s === name;
      tab.setAttribute("aria-selected", String(on));
      tab.tabIndex = on ? 0 : -1;
      $("src-" + s).hidden = !on;
    });
    // Record shows the other ways in under it; Upload's drop zone, a link or a page shows a way back. What is in the
    // recording and its beats are asked after, in the sheet (askBeforeSending). Transcribe is the link's own action.
    $("home-ways").hidden = name !== "record";
    $("src-back").hidden = name === "record";
    $("link-submit").hidden = name !== "link";
    // Until someone picks, the picker shows what this tab sends (defaultKind).
    if (!chosenKind() && name !== "link" && name !== "sheet") selectKind(defaultKind(name));
    renderStudioCredits();
    try { localStorage.setItem(SOURCE_KEY, name); } catch (e) { /* private mode */ }
    if (focus) $("src-tab-" + name).focus();
  }
  document.querySelectorAll(".source-tab").forEach(function (tab) {
    tab.addEventListener("click", function () { selectSource(tab.getAttribute("data-source")); track("Source: " + tab.getAttribute("data-source")); });
    tab.addEventListener("keydown", function (e) {
      var i = SOURCES.indexOf(tab.getAttribute("data-source"));
      if (e.key === "ArrowRight" || e.key === "ArrowLeft") {
        e.preventDefault();
        selectSource(SOURCES[(i + (e.key === "ArrowRight" ? 1 : SOURCES.length - 1)) % SOURCES.length], true);
      }
    });
  });
  // ?source=sheet (the home page's, the tools' and the blog's links) opens that tab, and is kept like a tap on it, so a
  // visitor who signs up first lands on it.
  // Home opens on Record, as the phone's does; ?source= still opens a panel.
  selectSource(new URLSearchParams(location.search).get("source") || "record");
  document.querySelectorAll(".home-way").forEach(function (b) {
    b.addEventListener("click", function () {
      var way = b.getAttribute("data-way");
      track("Home way: " + way);
      if (way === "upload") { $("file-input").click(); return; }
      if (way === "write") { goView("write"); return; }
      selectSource(way);
      if (way === "link") $("link-url").focus();
    });
  });
  $("src-back").addEventListener("click", function () { selectSource("record"); $("rec-btn").focus(); });
  // A file dragged over the studio is an upload, whichever tab is showing; a picture or a PDF is sheet music.
  $("studio").addEventListener("dragenter", function (e) {
    var dt = e.dataTransfer;
    if (!dt || Array.prototype.indexOf.call(dt.types || [], "Files") < 0) return;
    var item = dt.items && dt.items[0];
    selectSource(item && isSheet({ type: item.type }) ? "sheet" : "upload");
  });

  ["drop", "sheet-drop"].forEach(function (id) {
    var drop = $(id);
    ["dragenter", "dragover"].forEach(function (ev) { drop.addEventListener(ev, function (e) { e.preventDefault(); drop.classList.add("is-over"); }); });
    ["dragleave", "drop"].forEach(function (ev) { drop.addEventListener(ev, function (e) { e.preventDefault(); drop.classList.remove("is-over"); }); });
    drop.addEventListener("drop", function (e) {
      var file = e.dataTransfer && e.dataTransfer.files && e.dataTransfer.files[0];
      if (file) submitFile(file);
    });
  });

  // ── Record a tune in the browser ─────────────────────────────────────────
  // The same recording pop-up as the home page (assets/recorder.js): the level meter and the
  // clock while the microphone is open, then the take to listen back to. Nothing is sent
  // until it has been approved.
  function openRecorder() {
    $("rec-status").textContent = "";
    window.NfRecorder.open({
      // A guest gets the same thirty seconds as on the home page, the week's free one its first minute (FreeTier.UploadSeconds).
      maxSeconds: guest ? 30 : freeWeekNext() ? 60 : 180,
      track: track,
      sounds: function (name) { sfx.play(name); },
      onError: function (text, kind) { track("Recording problem", kind || null); $("rec-status").textContent = kind === "short" ? text : text + " Upload a file instead."; },
      onTake: function (blob, name) { askBeforeSending("record", function () { submitAudio(blob, name, true); }, { blob: blob, name: name, fromMic: true }); }
    });
  }
  $("rec-btn").addEventListener("click", openRecorder);
  /**
   * The tab bar's Record, from any tab: the studio with the recorder open over it. While a recording is going up or a job
   * runs, its card instead (a second take then would be sent as that job's "Try again"); a sheet showing steps aside for
   * the studio, as New transcription does (it is in the library).
   */
  $("tab-record").addEventListener("click", function () {
    track("Tab: record");
    if (viewNow !== "transcribe") goView("transcribe");
    if (submitting || follow) { $("progress").scrollIntoView({ behavior: glide(), block: "start" }); return; }
    if (!$("result").classList.contains("hidden")) newTranscription();
    selectSource("record");
    openRecorder();
  });

  function explain(err) {
    var text = err.message || "Something went wrong.";
    if (err.code === "BILLING_SONG_PREVIEW_USED" || err.code === "BILLING_FREE_TIER_LIMIT" || err.code === "BILLING_SONG_NOT_FREE") {
      hide($("app-alert"));
      openUpgrade("limit", text);
      return;
    }
    if (err.code === "BILLING_SONG_CREDITS_EXHAUSTED" || err.code === "BILLING_LOCKED_TAKES_LIMIT") { alertIn($("app-alert"), "info", text); return; }
    if (err.code === "PREVIEW_LIMIT_REACHED") { alertIn($("app-alert"), "info", text); openAuth("register"); return; }
    sfx.play("error");
    alertIn($("app-alert"), "danger", text);
  }

  // ── A job that finishes out of sight: a notification, a chime, the tab's title (assets/notify.js) ──
  function prefStore() { try { return window.localStorage; } catch (e) { return null; } }
  function trackPermission(answer) { track("Notify permission", answer === "default" ? "dismissed" : answer); }

  /**
   * A job settled. Someone looking at the page gets its own sound; someone in another tab or window gets the
   * chime (unless muted), "(1) Sheet ready" on the tab until they look, and a notification when that is on.
   */
  function announce(outcome, error) {
    var p = NF.prefs(prefStore());
    var todo = NF.plan({ away: NF.isAway(document), permission: NF.permission(window), notifyPref: p.notify, sound: p.sound });
    if (!todo.cue) { sfx.play(outcome === "failed" ? "error" : "ready"); return; }
    if (todo.chime) NF.chime(sfx.ctx, outcome);
    NF.cue(document, outcome);
    if (!todo.notify) return;
    var jobId = current.jobId, words = NF.message(outcome, NF.nameOf(current.source, current.fileName), error);
    // Through the push worker when there is one, under the job's tag: a push for this job that got here
    // first is replaced, not doubled. Its click comes back as an "nf-open" message (below).
    NF.showVia(window, {
      title: words.title, body: words.body, tag: NF.tag(jobId), jobId: jobId, kind: outcome === "failed" ? "failed" : "ready",
      url: "/app?job=" + encodeURIComponent(jobId),
      onOpen: function () { openedFromNotification(jobId, outcome); }
    }).then(function (note) {
      if (!note) return;
      track("Notified", outcome);
      // Looking at the tab closes it; if they already came back while it was being shown, it goes now.
      if (NF.cued()) NF.holdNote(note); else note.close();
    });
  }
  /** The sheet (or why it failed) is on the studio's page, unless another job has started since. */
  function openedFromNotification(jobId, outcome) {
    track("Notification opened", outcome);
    if (current && current.jobId === jobId) { if ($("view-transcribe").classList.contains("hidden")) setView("transcribe"); }
    else openJob(jobId);
  }

  // ── Web push: the notification when the tab is closed (assets/notify.js, /sw.js) ──
  var pushAskedFor = null; // the account this page has already saved its subscription for
  /** Notifications are on for a signed-in account: (re)subscribe this browser and tell the API, once per page and account. */
  function syncPush() {
    if (guest || !me || !tokens() || !NF.notifyOn(NF.permission(window), NF.prefs(prefStore()).notify)) return;
    var who = me.id || me.email || "me";
    if (pushAskedFor === who) return;
    pushAskedFor = who;
    NF.pushOn(window, request).then(function (state) { if (state !== "on") pushAskedFor = null; });
  }
  NF.onWorkerMessage(window, function (msg) {
    if (msg.type === "nf-open") {
      // An offer's notification opens the offer (its ?offer=&m= counts the tap; offer.js shows the plans).
      if (msg.kind === "offer" && typeof msg.url === "string" && /^\/app\?offer=/.test(msg.url)) { location.assign(msg.url); return; }
      openedFromNotification(msg.jobId, msg.kind);
      return;
    }
    // A push while this page is in front: the job on the card is read now rather than when its stream says so.
    if (current && current.jobId === msg.jobId) { if (follow) readJob(follow); return; }
    if (!msg.jobId || guest || !tokens()) return;
    var said = msg.body && !TECHNICAL.test(msg.body) ? msg.body : msg.kind === "failed" ? "That could not be transcribed." : "Open it in NoteFusion.";
    alertIn($("app-alert"), msg.kind === "failed" ? "danger" : "info", msg.title + ". " + said);
    if (msg.kind !== "failed") {
      var b = document.createElement("button"); b.type = "button"; b.className = "btn btn-ghost btn-sm";
      b.textContent = "Open it";
      b.addEventListener("click", function () { hide($("app-alert")); openJob(msg.jobId); });
      $("app-alert").appendChild(b);
    }
  });

  /**
   * Opens a job by its id, as a notification's click and /app?job=<id> do: the result if it finished, its
   * progress if not. Signed out, the id waits in the address until boot() can open it.
   */
  function openJob(jobId) {
    if (!jobId) return;
    if (guest || !tokens()) {
      try { var u = new URL(location.href); u.searchParams.set("job", jobId); history.replaceState(history.state, "", u.pathname + u.search + u.hash); } catch (e) { /* nothing depends on it */ }
      return;
    }
    if (current && current.jobId === jobId) { setView("transcribe"); return; }
    setView("transcribe");
    request("/api/transcriptions/jobs/" + encodeURIComponent(jobId) + "?backing=false").then(function (job) {
      startJob({ jobId: jobId, stage: job && job.stage, queuePosition: job && job.queuePosition, source: job && job.source }, "job");
    }, function (err) {
      alertIn($("app-alert"), "info", err.status === 404 ? "That transcription isn't available any more." : err.message);
    });
  }
  /**
   * The job on the card rides in the address (?job=<id>, which boot() opens), so a reload, or a closed tab brought
   * back, finds it running or finished instead of an empty studio. A new transcription or a saved sheet drops it.
   */
  function rememberJob(jobId) {
    try {
      var u = new URL(location.href);
      jobId ? u.searchParams.set("job", jobId) : u.searchParams.delete("job");
      history.replaceState(history.state, "", u.pathname + u.search + u.hash);
    } catch (e) { /* only the address; nothing depends on it */ }
  }
  // Looking at the tab again puts its own title and icon back (and closes a notification still showing).
  function backInView() { if (NF.cued() && !NF.isAway(document)) NF.clearCue(document); }
  document.addEventListener("visibilitychange", backInView);
  window.addEventListener("focus", backInView);

  /**
   * The chime plays on the page's AudioContext, which a browser lets start only from a click: the submit
   * made it; a guest who arrived from the home page has not clicked here yet, so the next click does.
   */
  function primeAudio() {
    sfx.prime();
    if (!sfx.ctx || sfx.ctx.state === "running") return;
    function once() {
      sfx.prime();
      document.removeEventListener("pointerdown", once, true);
      document.removeEventListener("keydown", once, true);
    }
    document.addEventListener("pointerdown", once, true);
    document.addEventListener("keydown", once, true);
  }

  /** The browser's answer, remembered: on when allowed, off when blocked; a prompt closed unanswered leaves it unasked. */
  function rememberAnswer(answer) {
    if (answer === "unsupported") return;
    trackPermission(answer);
    if (answer === "granted" || answer === "denied") NF.setNotify(prefStore(), answer === "granted");
    if (answer === "granted") { pushAskedFor = null; syncPush(); }
    renderNotifySettings();
  }
  // "Notify me when it's ready" on the progress card: the browser asks from this click, never on page load.
  $("p-notify-btn").addEventListener("click", function () {
    var btn = $("p-notify-btn");
    sfx.prime();
    btn.disabled = true;
    NF.request(window).then(function (answer) {
      btn.disabled = false;
      rememberAnswer(answer);
      $("p-notify").hidden = true;
      $("p-notify-status").textContent = answer === "granted" ? "We'll send you a notification when it's ready."
        : answer === "denied" ? "Notifications are blocked for this site in your browser. We'll still play a sound and mark this tab."
        : "";
    });
  });
  $("p-notify-no").addEventListener("click", function () {
    NF.setNotify(prefStore(), false);
    $("p-notify").hidden = true;
    $("p-notify-status").textContent = guest ? "" : "You can turn this on in Account & settings.";
    renderNotifySettings();
  });

  /** Account & settings: the notification switch says what the browser allows, the sound switch what was chosen. */
  function renderNotifySettings() {
    var perm = NF.permission(window), p = NF.prefs(prefStore()), sw = $("acct-notify");
    sw.setAttribute("aria-checked", String(NF.notifyOn(perm, p.notify)));
    sw.disabled = perm === "unsupported";
    $("acct-notify-sound").setAttribute("aria-checked", String(p.sound));
    var support = NF.pushSupport(window);
    var text = support === "home-screen" ? "On iPhone and iPad, add NoteFusion to your Home Screen to get these (Share, then Add to Home Screen). Here, the sound and the tab's title tell you when it's ready."
      : perm === "unsupported" ? "This browser can't show notifications. The sound and the tab's title still tell you when it's ready."
      : perm === "denied" ? "Notifications are blocked for this site in your browser's settings. Allow them there to turn this on; the sound and the tab's title still work."
      : support === "push" ? "For a transcription that finishes in another tab or window, or after you've closed this one."
      : "For a transcription that finishes while you're in another tab or window.";
    // The note is aria-live: written only when it changes.
    if ($("acct-notify-note").textContent !== text) $("acct-notify-note").textContent = text;
  }
  $("acct-notify").addEventListener("click", function () {
    var perm = NF.permission(window), p = NF.prefs(prefStore());
    if (NF.notifyOn(perm, p.notify)) { NF.setNotify(prefStore(), false); pushAskedFor = null; NF.pushOff(window, request); }
    else if (perm === "granted") { NF.setNotify(prefStore(), true); pushAskedFor = null; syncPush(); }
    else if (perm === "default") { sfx.prime(); NF.request(window).then(rememberAnswer); return; }
    renderNotifySettings(); // blocked: the note says where to allow it
  });
  $("acct-notify-sound").addEventListener("click", function () {
    var on = !NF.prefs(prefStore()).sound;
    NF.setSound(prefStore(), on);
    renderNotifySettings();
    if (on) { sfx.prime(); NF.chime(sfx.ctx, "ready"); } // what it will sound like
  });
  renderNotifySettings();
  // A switch's whole row turns it, not only the small switch at its end; the switch keeps the focus and says the state.
  document.querySelectorAll("#view-account .lrow").forEach(function (row) {
    var sw = row.querySelector(".switch");
    if (!sw) return;
    row.classList.add("lrow-switch");
    row.addEventListener("click", function (e) { if (!sw.contains(e.target) && !sw.disabled) sw.click(); });
  });

  // ── Progress ─────────────────────────────────────────────────────────────
  // The card says where the job really is: the recording going up, its place in the worker's
  // line, then the worker's own stages with a percentage. When nothing moves for a while it says
  // so; when the API cannot be reached it says that; after twelve minutes it offers to send again.
  var STAGE_ORDER = ["uploading", "queued", "fetching", "separating", "transcribing"];
  var STAGE_COPY = { uploading: "Uploading your recording", queued: "Waiting in line", fetching: "Fetching audio", separating: "Isolating the voice", transcribing: "Writing the solfa" };
  var STALL_MS = 90 * 1000, RETRY_AFTER_MS = 12 * 60 * 1000, OFFLINE_AFTER = 3;

  /** The progress card, blank: a title, no song art, the bar at zero and none of the warnings. */
  function openProgress(title) {
    $("save-title").value = "";
    closeTool(); closeFull();
    hide($("result"));
    show($("progress"));
    rise($("progress"));
    $("p-title").textContent = title;
    $("p-artist").textContent = "";
    hide($("p-thumb"));
    setPercent(0);
    $("p-status").textContent = "";
    hide($("p-slow")); hide($("p-offline")); hide($("p-retry"));
    resetRetry();
    $("p-notify").hidden = !NF.shouldAsk(NF.permission(window), NF.prefs(prefStore()).notify);
    $("p-notify-status").textContent = "";
  }
  function resetRetry() { $("p-retry-btn").textContent = "Try again"; $("p-retry-btn").disabled = false; }
  /**
   * True when the job that was being followed as a resend went out has finished since: its sheet is
   * showing and stays; the second copy is not followed. A job that failed meanwhile is replaced.
   */
  function doneMeanwhile(before) { return !!(before && current === before && before.result); }
  /** The stage a snapshot stands in. A job the API still calls pending, with no stage yet, is waiting in line. */
  function stageOf(job, fallback) {
    if (job.stage) return job.stage;
    return String(job.status || "").toLowerCase() === "pending" ? "queued" : fallback;
  }
  /**
   * For a recording, the upload is the bar's first stretch and the job the rest, so the bar runs once from 0 to 100
   * (it used to fill for the upload, then drop back to nothing as the job began).
   */
  var UPLOAD_SHARE = 0.15;
  function jobPercent(progress) { return current && current.from === "upload" ? UPLOAD_SHARE + (1 - UPLOAD_SHARE) * (progress || 0) : progress; }
  function setPercent(fraction) {
    var pct = Math.max(0, Math.min(100, Math.round((fraction || 0) * 100)));
    $("p-bar").style.width = Math.max(3, pct) + "%";
    $("p-pct").textContent = pct + "%";
  }

  /**
   * Follows a job the API accepted. `from` is where the audio came from ("upload", "link", or
   * nothing when unknown, as for a preview opened by its id); `retry` sends the same thing again.
   */
  function startJob(job, kind, from, retry) {
    stopFollowing();
    current = { jobId: job.jobId, kind: kind, from: from || null, retry: retry || null, source: job.source || null, fileName: job.fileName || null, result: null, startedAt: Date.now(), savedId: null, shareToken: null, lyrics: "", semitones: 0, failures: 0, seen: "", seenAt: Date.now(),
      separates: job.separates == null ? null : !!job.separates, page: !!job.page,
      // What was sent, for the weak-result card's cause (assets/weak-result.js): a take, a file, a page, a link; its mode.
      input: job.input || (from === "link" ? "link" : null), mode: job.mode || null };
    openProgress(kind === "link" ? "Reading the link…" : kind === "preview" ? "Making your free preview…" : "Transcribing your recording…");
    current.preview = kind === "preview";
    if (current.preview) previewId = job.jobId; else rememberJob(job.jobId);
    setStage(stageOf(job, kind === "link" ? "fetching" : "transcribing"), current.from, job.queuePosition, current.separates);
    setPercent(jobPercent(0));
    primeAudio();
    follow = {
      jobId: job.jobId, ctrl: null, away: false, timer: null, clock: null, noStream: !streamable(), streamFails: 0, authRetries: 0,
      fallback: false, ended: false, getting: false, again: false, lastByteAt: 0, lastEventAt: Date.now(), lastGetAt: 0
    };
    followView();
    // A song (or a free transcription) still running holds its place in the count: the meter shows it at once.
    if (!guest && kind !== "preview") refreshUsage();
  }

  /**
   * Lights the row and writes the plain line under the bar. A stage this page has no name for is the last one.
   * `separates` is false for a recording sent without its voice taken out (a hum, chords, a choir alone).
   */
  function setStage(stage, from, queuePosition, separates) {
    if (STAGE_ORDER.indexOf(stage) < 0) stage = "transcribing";
    var idx = STAGE_ORDER.indexOf(stage);
    document.querySelectorAll("#p-stages .stage").forEach(function (el) {
      var i = STAGE_ORDER.indexOf(el.dataset.stage);
      el.classList.remove("on", "done");
      // A recording that was uploaded is never "fetched"; a link is never "uploaded".
      if (el.dataset.stage === "uploading") (from === "upload" ? show : hide)(el);
      if (el.dataset.stage === "fetching") (from === "upload" ? hide : show)(el);
      // Nor is a hum "isolated": only a song's voice is taken out of its band (unless the worker says it is doing so).
      if (el.dataset.stage === "separating") (separates === false && stage !== "separating" ? hide : show)(el);
      if (i < idx) el.classList.add("done");
      if (i === idx) el.classList.add("on");
    });
    var text = STAGE_COPY[stage];
    if (stage === "queued" && queuePosition > 0) text += " · " + queuePosition + " ahead";
    // Written only when it changes: the line is aria-live, and an update that found nothing new should say nothing.
    if ($("p-status").textContent !== text) $("p-status").textContent = text;
  }

  /** The lines under the bar, from how long the job has sat still and how long it has run. */
  function reviewWait() {
    var now = Date.now();
    (now - current.seenAt >= STALL_MS ? show : hide)($("p-slow"));
    if (now - current.startedAt >= RETRY_AFTER_MS && current.retry) show($("p-retry"));
  }
  $("p-retry-btn").addEventListener("click", function () {
    if (!current || !current.retry) return;
    $("p-retry-btn").disabled = true; $("p-retry-btn").textContent = "Sending again…";
    current.retry(); // the old job is still followed until the new one is accepted
  });

  // ── Following a job: the API's event stream, not a poll (assets/sse.js) ──
  // `ready` says the stream is subscribed, and the job is read once; `job` is its progress; `ended` says it finished,
  // and it is read once more for the outcome. In view the stream is a plain one: the API sends no push for a job
  // whose end it delivered, because the page shows it. Out of view it is an away stream (?away=true), which the API
  // does not count as someone looking, so the push still goes, and the page gives its own cues too (the title, the
  // chime, its notification under the push's nf-job-<id> tag, so the two are one). In view, a browser that cannot
  // read a stream, or a stream that keeps failing, reads the job every 10 s instead, and a stream quiet for 90 s gets
  // one read to be sure; out of view there are no such reads.
  var FALLBACK_POLL_MS = 10 * 1000, QUIET_CHECK_MS = 90 * 1000, STREAM_SILENT_MS = 45 * 1000, CLOCK_MS = 5 * 1000, FALLBACK_AFTER = 3;
  function streamable() { return !!(window.fetch && window.ReadableStream && window.TextDecoder && window.AbortController && window.NfSse); }
  function inView() { return document.visibilityState !== "hidden"; }
  function jobPath(jobId) { return (current.preview ? "/api/preview/jobs/" : "/api/transcriptions/jobs/") + encodeURIComponent(jobId); }

  function stopFollowing() {
    var f = follow;
    follow = null;
    if (!f) return;
    closeStream(f);
    clearTimeout(f.timer); f.timer = null;
    clearInterval(f.clock); f.clock = null;
  }
  function closeStream(f) {
    var ctrl = f.ctrl;
    f.ctrl = null;
    if (ctrl) { try { ctrl.abort(); } catch (e) { /* already closed */ } }
  }
  /**
   * The stream this tab's view wants: a plain one in view, an away one out of it, swapped at once when the view
   * changes. A job told to have ended, or a browser without streams, is read every 10 s instead, in view only.
   */
  function followView() {
    var f = follow;
    if (!f) return;
    if (!f.clock) f.clock = setInterval(function () { tick(f); }, CLOCK_MS);
    if (inView()) reviewWait();
    if (f.noStream || f.ended) { f.fallback = true; if (inView()) readJob(f); return; }
    if (f.ctrl && f.away === !inView()) return;
    closeStream(f);
    if (f.fallback && inView()) readJob(f);
    openStream(f);
  }
  document.addEventListener("visibilitychange", followView);
  window.addEventListener("pageshow", function (e) { if (e.persisted) followView(); });

  /**
   * Every few seconds: a stream gone silent is opened again; in view, also the lines under the bar and the reads a
   * quiet or missing stream needs. Out of view the away stream alone follows the job, and the push covers the person.
   */
  function tick(f) {
    if (follow !== f) return;
    var now = Date.now();
    if (f.ctrl && now - f.lastByteAt > STREAM_SILENT_MS) { closeStream(f); streamFailed(f, 0); return; }
    if (!inView()) return;
    reviewWait();
    // Half a tick early is on time: the clock's own drift would otherwise push every read to the tick after.
    var since = f.fallback ? now - f.lastGetAt : now - Math.max(f.lastEventAt, f.lastGetAt);
    if (since >= (f.fallback ? FALLBACK_POLL_MS : QUIET_CHECK_MS) - CLOCK_MS / 2) readJob(f);
  }

  function openStream(f) {
    if (follow !== f || f.ctrl || f.noStream || f.ended) return;
    clearTimeout(f.timer); f.timer = null;
    var ctrl = new AbortController(), anonymous = current.preview && guest, subscribed = false;
    f.away = !inView();
    var headers = baseHeaders();
    headers.Accept = "text/event-stream";
    if (!anonymous) {
      var t = tokens();
      if (t && t.accessToken) headers.Authorization = "Bearer " + t.accessToken;
    }
    f.ctrl = ctrl; f.lastByteAt = Date.now();
    /** Still this page's stream: not let go of (hidden, stopped, reconnecting) since it was opened. */
    function mine() { return follow === f && f.ctrl === ctrl; }
    fetch(API + jobPath(f.jobId) + "/events" + (f.away ? "?away=true" : ""), { headers: headers, signal: ctrl.signal, cache: "no-store" })
      .then(function (r) {
        if (!mine()) return;
        if (r.status === 401 && !anonymous && f.authRetries < 1) {
          f.ctrl = null; f.authRetries++;
          return refresh().then(function () { openStream(f); }, function (err) {
            if (err && err.status === 401) { sessionEnded(); return; }
            streamFailed(f, 0);
          });
        }
        if (!r.ok || !r.body) { f.ctrl = null; streamFailed(f, r.status); return; }
        var reader = r.body.getReader(), decoder = new TextDecoder(), parse = window.NfSse.parser();
        function pump() {
          return reader.read().then(function (chunk) {
            if (!mine()) return;
            if (chunk.done) { f.ctrl = null; streamClosed(f, subscribed); return; }
            f.lastByteAt = Date.now();
            var events = parse.feed(decoder.decode(chunk.value, { stream: true }));
            for (var i = 0; i < events.length && mine(); i++) {
              if (events[i].event === "ready") subscribed = true;
              heard(f, events[i]);
            }
            if (mine()) return pump();
          });
        }
        return pump();
      })
      .catch(function () {
        if (!mine()) return; // let go of on purpose
        f.ctrl = null;
        streamFailed(f, 0);
      });
  }

  /** One event off the stream. The outcome is never taken from an event: the job is read for it. */
  function heard(f, e) {
    if (e.event === "ready") {
      f.streamFails = 0; f.authRetries = 0; f.fallback = false;
      current.failures = 0; hide($("p-offline"));
      readJob(f);
      return;
    }
    if (e.event === "job") {
      var job = window.NfSse.json(e);
      if (!job) return;
      f.lastEventAt = Date.now();
      var status = String(job.status || "").toLowerCase();
      if (status === "done" || status === "failed") { readJob(f); return; }
      render(job);
      reviewWait();
      return;
    }
    if (e.event === "ended") {
      f.lastEventAt = Date.now();
      f.ended = true;
      closeStream(f);
      readJob(f);
    }
  }

  /** The stream would not open, or broke: open it again after a wait; after three in a row, in view, read the job every 10 s meanwhile. */
  function streamFailed(f, status) {
    if (follow !== f) return;
    f.streamFails++;
    // No answer at all is the connection; an answer (a 5xx, a 429) is the API, which a read would say for itself.
    if (status === 0) {
      current.failures++;
      if (current.failures >= OFFLINE_AFTER) show($("p-offline"));
    }
    if (f.streamFails >= FALLBACK_AFTER && !f.fallback) { f.fallback = true; if (inView()) readJob(f); }
    clearTimeout(f.timer);
    f.timer = setTimeout(function () { f.timer = null; openStream(f); }, window.NfSse.reconnectDelay(f.streamFails));
  }
  /** The API closed the stream (its ten minutes are up, or it restarted): open it again at once, unless it never said ready. */
  function streamClosed(f, subscribed) {
    if (follow !== f) return;
    if (!subscribed) { streamFailed(f, null); return; }
    clearTimeout(f.timer);
    f.timer = setTimeout(function () { f.timer = null; openStream(f); }, window.NfSse.RECONNECT_MS[0]);
  }

  /** What a read or an event says about the job so far: its song, its stage, the bar and the line ahead. */
  function render(job) {
    if (job.source) {
      current.source = job.source;
      $("p-title").textContent = job.source.title || "Untitled";
      $("p-artist").textContent = job.source.artist || "";
      if (job.source.thumbnailUrl) { $("p-thumb").src = job.source.thumbnailUrl; show($("p-thumb")); }
    }
    var stage = stageOf(job, "transcribing"), progress = job.progress || 0;
    setStage(stage, current.from, job.queuePosition, current.separates);
    setPercent(jobPercent(progress));
    // Something moved: the stage, the bar or the line ahead. Otherwise the clock keeps running.
    var seen = stage + "|" + Math.round(progress * 100) + "|" + (job.queuePosition == null ? "" : job.queuePosition);
    if (seen !== current.seen) { current.seen = seen; current.seenAt = Date.now(); }
  }

  /** Reads the job once: on `ready`, on `ended`, after a push, and on the fallback's clock. One read at a time. */
  function readJob(f) {
    if (follow !== f) return;
    if (f.getting) { f.again = true; return; }
    f.getting = true; f.lastGetAt = Date.now();
    var jobId = f.jobId, at = epoch;
    /** The reply is still wanted: nobody signed out meanwhile and this is still the job on the card. */
    function wanted() { return at === epoch && (guest || !!tokens()) && follow === f && !!current && current.jobId === jobId; }
    // Without the backing's audio in it: the sheet opens at once and the audio comes on its own (loadBacking). A preview,
    // and an API from before that, carry it inline as they always did.
    request(jobPath(jobId) + (current.preview ? "" : "?backing=false"), { anonymous: current.preview && guest }).then(function (job) {
      if (!wanted()) return;
      current.failures = 0; hide($("p-offline"));
      render(job);
      var status = String(job.status || "").toLowerCase();
      // Pay per song: a visitor's take is written out but shown only to an account (the answer carries no sheet).
      if (job.hidden && current.preview) {
        $("p-title").textContent = "Writing out your song…";
        $("home-sub").textContent = "Your song is being written out. Sign up free to see it when it's ready.";
        if (status === "done") {
          stopFollowing();
          if (guest) showHiddenReady();
          else claimPreview(jobId); // signed in meanwhile: the claim makes it this account's take
          return;
        }
      }
      if (status === "done" && job.result) {
        stopFollowing();
        current.result = job.result;
        current.proFeatures = job.proFeatures;
        current.access = job.access || null;
        // Write a song's reading: the API says so (its band and recording stay in the app unless allowDownload).
        current.writtenSong = job.writtenSong === true; current.musicSongId = job.musicSongId || null;
        // Filed in the Library the moment it finished (LibraryFiling): the page says so, and Save keeps the edits made
        // here by replacing that copy. Seeing it counts as opening it, as on the phone.
        if (!guest && job.savedId) {
          current.filedId = job.savedId; current.filedTitle = job.savedTitle || ""; libraryCache = null;
          request("/api/library/" + encodeURIComponent(job.savedId) + "/opened", { method: "POST" }).catch(function () { /* only the Library's new-sheet dot */ });
        }
        hide($("progress"));
        announce("ready");
        track(current && current.kind === "preview" ? "Preview ready" : "Sheet ready");
        var firstSecs = window.NfFirstRun ? window.NfFirstRun.secondsSinceStart(Date.now()) : null;
        if (firstSecs != null) firstRunStep("sheet ready", firstSecs + "s");
        if (current.from === "link" && !current.preview) track("Song link transcribed");
        // One preview a device: the try box says so next time, before anything is recorded (assets/preview.js).
        if (current.preview && guest) { try { localStorage.setItem("nf.web.previewUsed", "1"); } catch (e) { /* private mode */ } }
        showResult(job.result);
        if (current.filedId) alertIn($("app-alert"), "success", "Saved to your Library as “" + (current.filedTitle || "your recording") + "”. Lyrics or a new doh added here are kept when you press Save changes.");
        keepClaimedPreview();
        if (!guest) loadAccount();
        return;
      }
      if (status === "failed") {
        stopFollowing();
        hide($("progress"));
        // YouTube refused the download: one line with the two ways on, as the phone says it (assets/songlink.js).
        var refused = current.from === "link" && window.NfSongLink.youTubeRefusal(job.errorCode);
        var failed = refused ? window.NfSongLink.YOUTUBE_REFUSED : job.error && !TECHNICAL.test(job.error) ? job.error
          : current.from === "link" ? "That link could not be transcribed." : "That could not be transcribed. Try a cleaner recording or a different link.";
        // A link that fails is most often a download YouTube refused: the way round is the file itself.
        if (current.from === "link" && !/upload/i.test(failed)) failed += " YouTube sometimes blocks our downloads; upload the audio file instead.";
        announce("failed", failed);
        track("Transcription failed", (current.preview ? "preview · " : "") + (current.from || current.kind || "job") + (job.errorCode ? " · " + job.errorCode : ""));
        alertIn($("app-alert"), "danger", failed);
        // Refused: Record it here and Upload the audio file are the alert's buttons.
        if (refused) addUploadInstead($("app-alert"), true);
        else if (/upload/i.test(failed)) addUploadInstead($("app-alert"));
        // A failed job costs nothing: the place it held comes back.
        if (!guest) refreshUsage();
        return;
      }
      reviewWait();
      // Said to have ended, or done without its sheet, yet not finished here: nothing more comes on a stream, so it is read every 10 s.
      if (f.ended || status === "done") f.fallback = true;
    }).catch(function (err) {
      if (err.status === 401) { stopFollowing(); return; }
      if (!wanted()) return;
      // Whatever the API or the network said stays in the console; the card gets one plain line.
      current.failures++;
      if (current.failures >= OFFLINE_AFTER) show($("p-offline"));
      reviewWait();
    }).then(function () {
      f.getting = false;
      if (f.again && follow === f) { f.again = false; readJob(f); }
    });
  }

  // ── Result ───────────────────────────────────────────────────────────────
  function providerName(p) { return { youtube: "YouTube", spotify: "Spotify", apple_music: "Apple Music", instagram: "Instagram", tiktok: "TikTok" }[p] || p; }

  // A song's singing score and the words heard (worker singing.py / lyrics.py; sentences in song-words.js).
  function renderSongWords(result) {
    var W = window.NfSongWords;
    var line = W ? (W.instrumentsLine(result) || W.singingLine(result.singing)) : null;
    if (line) alertIn($("r-singing"), "info", line); else hide($("r-singing"));
    var lines = W ? W.wordLines(result.words) : [];
    var list = $("song-words-list");
    list.innerHTML = "";
    lines.forEach(function (l) {
      var li = document.createElement("li");
      var t = document.createElement("time"); t.textContent = l.time; li.appendChild(t);
      var p = document.createElement("span"); p.textContent = l.text; li.appendChild(p);
      if (l.rapped) { var r = document.createElement("span"); r.className = "rapped"; r.textContent = "Rapped"; li.appendChild(r); }
      list.appendChild(li);
    });
    var unheard = W ? W.unheardNote(result.words) : null;
    if (unheard) { $("song-words-unheard").textContent = unheard; show($("song-words-unheard")); } else hide($("song-words-unheard"));
    if (lines.length || unheard) show($("song-words")); else hide($("song-words"));
  }

  function showResult(result) {
    var src = result.source || current.source;
    $("r-title").textContent = src ? (src.title || "Untitled") : (current.title || "Your recording");
    $("r-artist").textContent = src ? (src.artist || "") : "";
    if (src && src.thumbnailUrl) { $("r-thumb").src = src.thumbnailUrl; show($("r-thumb")); } else hide($("r-thumb"));
    $("r-credit").textContent = src
      ? "Lead vocal transcribed from “" + (src.title || "Untitled") + "”" + (src.artist ? " by " + src.artist : "") + " (" + providerName(src.provider) + ")" + sectionNote(src) + " with NoteFusion."
      : "Transcribed with NoteFusion.";
    if (result.hymn) creditHymn($("r-credit"), result.hymn);
    // A hymn fixed once is not fixed again: corrections remembered for this hymn (assets/note-fixes.js)
    // are made again on the notes as they arrive, before anything is drawn from them. A saved sheet's copy
    // is kept the same way, quietly; a fresh sheet carries them into Save.
    if (result.hymn && result.hymn.slug && window.NfNoteFixes && window.NfSheetEdit) {
      var remembered = window.NfNoteFixes.applyRemembered(result.notes || [], result.key, result.timeSignature, window.NfNoteFixes.load(result.hymn.slug));
      if (remembered.applied) {
        var X0 = window.NfMusicXml;
        result = Object.assign({}, result, {
          notes: remembered.notes,
          musicXml: X0.build(remembered.notes, result.key, result.timeSignature, result.tempo, staffWords(current && current.lyrics, remembered.notes, result.notes, result.musicXml, remembered.from)) || result.musicXml,
          solfaLines: C.renderLines(remembered.notes, C.keyHeader(result.key), result.timeSignature)
        });
        if (current) current.result = result;
        if (current && current.savedId) request("/api/library/" + current.savedId + "/notes", { method: "PUT", body: { notes: result.notes, musicXml: result.musicXml } }).catch(function () { /* the fix still shows; Save keeps it */ });
      }
    }
    // A pay-per-song sheet with notes and no staff of its own (the server sends none past a cut): one is
    // written from the notes it has, as Fix a note writes it (assets/musicxml.js).
    if (!result.musicXml && songState() !== "legacy" && (result.notes || []).length && window.NfMusicXml) {
      result = Object.assign({}, result, { musicXml: window.NfMusicXml.build(result.notes, result.key, result.timeSignature, result.tempo) || "" });
      if (current) current.result = result;
    }
    var chips = $("r-chips");
    chips.innerHTML = "";
    [result.key, result.tempo + " BPM", result.timeSignature].forEach(function (text) {
      var c = document.createElement("span"); c.className = "chip"; c.textContent = text; chips.appendChild(c);
    });
    // No percentage: a plain note, and only when there is something to do (assets/confidence.js).
    // This page does not mark individual notes, so the note never points at highlights.
    hide($("r-confidence")); // no "hard to hear" line over the sheet (owner's call, 7 Dec 2026)
    renderWeak(result);
    renderReview(result);
    var trunc = $("r-truncated");
    if (songCut()) {
      hide(trunc); // the bar under the sheet says what is hidden
    } else if (result.source && result.source.preview && result.source.notice) {
      alertIn(trunc, "info", result.source.notice);
    } else if (result.truncated && src && src.startSeconds != null) {
      alertIn(trunc, "info", "The part you picked was longer than " + (guest ? "30 seconds" : isPro() ? "six minutes" : "a minute") + ", so only its first " + (guest ? "30 seconds" : isPro() ? "six minutes" : "minute") + " transcribed.");
    } else if (result.truncated) {
      alertIn(trunc, "info", guest
        ? "Free preview: the first 30 seconds of " + formatSec(result.songDurationSec) + ". Create a free account for more."
        : isPro()
          ? "This song runs " + formatSec(result.songDurationSec) + "; the first six minutes were transcribed."
          : result.source
            ? "Free preview: the first minute of a " + formatSec(result.songDurationSec) + " song. Upgrade to Pro for the whole song and the download."
            // The week's free one is read for its first minute; a trial or bought one (proFeatures) for six, as Pro's.
            : current && current.proFeatures === true
              ? "This recording runs " + formatSec(result.songDurationSec) + "; the first six minutes were transcribed."
              : "This recording runs " + formatSec(result.songDurationSec) + "; the free one transcribes its first minute. Pro, or a song you buy, transcribes up to six minutes.");
    } else hide(trunc);

    renderHymnAsk(result);
    renderDohAsk(result);
    renderSolfa(result);
    renderChords(result);
    renderSongWords(result);
    if (window.NfSongWords) current.lyrics = window.NfSongWords.startingLyrics(current.lyrics, result.words);
    $("lyrics").value = current.lyrics || "";
    setupRehearsal(result);
    setupSing(result);
    setupPractice(result);
    renderTranspose();
    renderBarLine();
    renderFixUndo();
    fixPicked = -1; renderFixPicker();
    renderSave();

    isPro() ? hide($("r-watermark")) : show($("r-watermark"));
    // A free sheet's way to Pro is one row under it; the plans themselves are the dialog's.
    isPro() || songCut() ? hide($("r-upgrade")) : (renderUnlock(result), show($("r-upgrade")));
    renderSongBar();
    renderVerdict();
    renderFirstWeek();
    hide($("upgrade-panel"));
    // Four parts are written on request, never assumed: the tab appears once they exist (a saved
    // sheet that already carries them, or after "Write the four parts" below).
    hide($("r-parts"));
    var hasParts = P.hasParts(result);
    hasParts ? show($("tab-parts")) : hide($("tab-parts"));
    // "Parts" on a narrow phone, where the full name would push the tabs past one row; the full name is the tab's name.
    var partsName = result.partsSource === "heard" ? "Parts as sung" : "Four parts", partsTab = $("tab-parts");
    partsTab.textContent = ""; partsTab.setAttribute("aria-label", partsName);
    [[partsName, "tab-long"], ["Parts", "tab-short"]].forEach(function (w) {
      var span = document.createElement("span"); span.className = w[1]; span.textContent = w[0]; span.setAttribute("aria-hidden", "true"); partsTab.appendChild(span);
    });
    hasParts ? hide($("harmony")) : show($("harmony"));
    trimmable() ? show($("trim-section")) : hide($("trim-section"));
    // Moving the bar line is every account's (a visitor's preview is only read, as on the phone).
    !guest && (result.notes || []).length && !songCut() ? show($("barline-section")) : hide($("barline-section"));
    grooveAvailable() ? show($("groove-section")) : hide($("groove-section"));
    hide($("harmony-alert"));
    renderHarmonyOffer();
    if ($("r-staff").classList.contains("hidden") && $("r-solfa").classList.contains("hidden")) document.querySelector('.result-tabs [data-view="staff"]').click();
    [$("dl-pdf"), $("dl-xml"), $("dl-midi"), $("dl-backing")].forEach(function (b) {
      var text = b.textContent.trim();
      b.innerHTML = (b.id === "dl-pdf" ? '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-download"/></svg>' : "") + text + (isPro() || (b.id === "dl-pdf" ? !pdfLocked() : songUnlocked()) ? "" : ' <svg class="ic lock" role="img" aria-label="Pro"><use href="/assets/icons.svg#i-lock"/></svg>');
    });

    // A guest reads and rehearses; saving, sharing, transposing, singing and downloads are the account's.
    // An example sheet is not in the Library: nothing to save, and nothing to sing back against.
    var isExample = current && current.kind === "example";
    [$("save-section"), $("sing")].forEach(function (el) { guest || isExample ? hide(el) : show(el); });
    if (isExample) { hide($("r-upgrade")); hide($("r-watermark")); }
    guest ? hide(document.getElementById("tr-apply").closest(".section")) : show(document.getElementById("tr-apply").closest(".section"));
    guest ? show($("guest-cta")) : hide($("guest-cta"));
    if (guest) { hide($("r-upgrade")); show($("r-watermark")); }

    renderRecording();
    readMusicFor();
    show($("result"));
    rise($("result"));
    engrave(result.musicXml);
    showParts(result);
    syncActions();
    window.scrollTo({ top: 0, behavior: glide() });
  }

  /**
   * "Which doh is it?" When the worker was unsure of the doh it sends the other keys the voice fits
   * nearly as well, each with the notes and the sheet written in its scale: a note the singer left
   * between two tones becomes that key's tone rather than an accidental. Asked once, before saving,
   * so the answer is what gets saved; a sheet with parts is written against one key and is not asked.
   */
  function renderDohAsk(result) {
    var box = $("r-doh");
    var count = (result.notes || []).length;
    var alts = (result.keyAlternatives || []).filter(function (a) {
      return a.musicXml && a.pitches && a.pitches.length === count && C.keyHeader(a.key) !== C.keyHeader(result.key);
    });
    if (!current || current.savedId || current.dohAnswered || result.parts || !alts.length) { hide(box); return; }
    // A hymn on offer comes first: its version brings its own key, which settles the doh.
    if (H.ask(result, current) === "version") { hide(box); return; }
    box.innerHTML = "";
    var text = document.createElement("span");
    text.textContent = "Your tune fits more than one doh about as well. Which one did you sing in?";
    var row = document.createElement("span");
    row.className = "doh-choices";
    function choice(label, primary, onPick) {
      var b = document.createElement("button");
      b.type = "button";
      b.className = "btn btn-sm " + (primary ? "btn-primary" : "btn-ghost");
      b.textContent = label;
      b.addEventListener("click", onPick);
      row.appendChild(b);
    }
    choice(C.keyHeader(result.key), true, function () { current.dohAnswered = true; hide(box); track("Kept doh"); });
    alts.forEach(function (alt) { choice(C.keyHeader(alt.key), false, function () { pickDoh(alt); }); });
    box.appendChild(text);
    box.appendChild(row);
    show(box);
  }

  function pickDoh(alt) {
    var r = current.result;
    var notes = C.label((r.notes || []).map(function (n, i) { return Object.assign({}, n, { pitchMidi: alt.pitches[i] }); }), alt.key);
    var chords = r.chords ? r.chords.map(function (ch) {
      return Object.assign({}, ch, { solfa: C.label([{ pitchMidi: 60 + ch.root, startBeat: 0 }], alt.key, [{ pitchMidi: 60 }])[0].solfa });
    }) : r.chords;
    current.dohAnswered = true;
    track("Chose another doh");
    var next = Object.assign({}, r, {
      key: alt.key, notes: notes, musicXml: alt.musicXml, chords: chords,
      solfaLines: C.renderLines(notes, C.keyHeader(alt.key), r.timeSignature)
    });
    current.result = next;
    showResult(next);
    offerUndo($("r-doh"), C.keyHeader(alt.key) + " now: the notes are written in its scale.", function () {
      current.dohAnswered = false; current.result = r; showResult(r);
    });
  }
  /**
   * A choice that rewrote the notes (another doh, the hymnbook's version) is said in the box that asked, with Undo
   * putting the sheet back as it was and the question with it. Gone once the sheet is saved.
   */
  function offerUndo(box, text, undo) {
    box.innerHTML = "";
    var said = document.createElement("span"); said.textContent = text;
    var row = document.createElement("span"); row.className = "doh-choices";
    var b = document.createElement("button");
    b.type = "button"; b.className = "btn btn-sm btn-ghost"; b.textContent = "Undo";
    b.addEventListener("click", function () { hide(box); track("Undid a sheet choice"); undo(); });
    row.appendChild(b); box.appendChild(said); box.appendChild(row);
    show(box);
  }

  /**
   * "This sounds like Amazing Grace (hymnbook, 3/4). Use the hymnbook version?" The worker recognised a
   * hymn we hold (assets/hymnbook.js decides when to ask); Yes swaps the sheet to the published score in
   * the key that was sung, and saving then keeps the hymn's credit. A recognition-only match is named and
   * linked, with nothing to swap. Asked once, before saving, like the doh.
   */
  function renderHymnAsk(result) {
    var box = $("r-hymnbook");
    var what = current ? H.ask(result, current) : null;
    if (!what) { hide(box); return; }
    var m = result.hymnMatch;
    box.innerHTML = "";
    var text = document.createElement("span");
    text.appendChild(document.createTextNode("This sounds like "));
    // A piece we hold may have no page to link (only hymns have ours; a piece links its Wikipedia article when it has one).
    var name = document.createElement(m.url ? "a" : "span");
    if (m.url) { name.href = m.url; name.target = "_blank"; name.rel = "noopener"; }
    // The page's printed words named the hymn: it is offered as itself, sung to the matched tune.
    var named = what === "version" ? H.chosen(m) : null;
    if (named) {
      text.textContent = "";
      text.appendChild(document.createTextNode("This page is "));
      name = document.createElement(named.url ? "a" : "span");
      if (named.url) { name.href = named.url; name.target = "_blank"; name.rel = "noopener"; }
      name.textContent = named.title;
    } else {
      name.textContent = what === "version" ? H.label(m) : m.title;
    }
    var em = document.createElement("em"); em.appendChild(name);
    text.appendChild(em);
    text.appendChild(document.createTextNode(named ? ", sung to " + m.title + ". Use the hymnbook version, with its words?"
      : what === "version" ? ". Use the " + H.noun(m) + "?" : "."));
    var row = document.createElement("span");
    row.className = "doh-choices";
    function choice(label, primary, onPick) {
      var b = document.createElement("button");
      b.type = "button";
      b.className = "btn btn-sm " + (primary ? "btn-primary" : "btn-ghost");
      b.textContent = label;
      b.addEventListener("click", onPick);
      row.appendChild(b);
    }
    var sung = what === "version" ? H.settings(m) : [];
    if (sung.length) box.appendChild(hymnPicker(m, sung));
    if (what === "version") {
      // Each answer says what it does, so neither needs the question read again to be sure.
      choice("Use the " + H.noun(m), true, function () { pickHymn(m, named || undefined); });
      choice("Keep mine", false, function () { current.hymnAnswered = true; track("Kept transcription over hymnbook", m.slug); showResult(current.result); });
    } else {
      choice("Dismiss", false, function () { current.hymnAnswered = true; hide(box); });
    }
    box.appendChild(text);
    box.appendChild(row);
    show(box);
    if (!current.hymnShown) { current.hymnShown = true; track("Hymn recognised", m.slug); }
  }

  /**
   * "Which hymn is it?": the hymns we hold sung to the matched tune, typed to find (a page's words are not read, and a
   * tune like OLD HUNDREDTH carries a hundred and more); the one picked brings its words and its credit.
   */
  function hymnPicker(match, sung) {
    var wrap = document.createElement("span");
    wrap.className = "hymn-pick";
    var id = "hymn-pick-list";
    var label = document.createElement("label");
    label.setAttribute("for", "hymn-pick");
    var total = match.settingsTotal || sung.length;
    var named = H.chosen(match);
    label.textContent = named ? "Not this hymn? " + total + " we hold are sung to this tune."
      : total > 1 ? "Which hymn is it? " + total + " we hold are sung to this tune." : "Which hymn is it?";
    var input = document.createElement("input");
    input.type = "search"; input.id = "hymn-pick"; input.setAttribute("list", id); input.autocomplete = "off";
    // A job's own result can be asked about in any words (POST …/jobs/{id}/hymn: Claude chooses among these hymns only).
    var canAsk = !!(current && current.jobId);
    input.placeholder = canAsk ? "Its title, or a line you remember" : "Type the hymn's title";
    var list = document.createElement("datalist");
    list.id = id;
    sung.forEach(function (s) { var o = document.createElement("option"); o.value = s.title; list.appendChild(o); });
    var go = document.createElement("button");
    go.type = "button"; go.className = "btn btn-sm btn-primary"; go.textContent = "Use its words"; go.disabled = true;
    var said = document.createElement("span");
    said.className = "hymn-pick-said"; said.setAttribute("role", "status");
    function ready() {
      var exact = H.findSetting(match, input.value);
      go.textContent = exact || !canAsk ? "Use its words" : "Find it";
      go.disabled = !(exact || (canAsk && input.value.trim().length >= 2));
      said.textContent = "";
    }
    input.addEventListener("input", ready);
    go.addEventListener("click", function () {
      var s = H.findSetting(match, input.value);
      if (s) { pickHymn(match, s); return; }
      if (!canAsk) return;
      var jobId = current.jobId, typed = input.value.trim();
      go.disabled = true; go.textContent = "Finding…"; said.textContent = "";
      request("/api/transcriptions/jobs/" + encodeURIComponent(jobId) + "/hymn", { method: "POST", body: { text: typed } }).then(function (found) {
        if (!current || current.jobId !== jobId) return;
        var hit = found && found.slug ? sung.filter(function (x) { return x.slug === found.slug; })[0] : null;
        track(hit ? "Hymn found from words" : "Hymn not found from words", hit ? hit.slug : match.slug);
        if (hit) { pickHymn(match, hit); return; }
        ready();
        said.textContent = "We couldn't tell which hymn that is. Try its title or another line.";
      }).catch(function (e) {
        ready();
        said.textContent = (e && e.message) || "That didn't work. Try again.";
      });
    });
    wrap.appendChild(label); wrap.appendChild(input); wrap.appendChild(list); wrap.appendChild(go); wrap.appendChild(said);
    if (total > sung.length && /\/hymns\/tunes\//.test(match.url || "")) {
      var more = document.createElement("a");
      more.href = match.url; more.target = "_blank"; more.rel = "noopener";
      more.textContent = "Not listed? See all " + total + " on the tune's page";
      wrap.appendChild(more);
    }
    return wrap;
  }

  function pickHymn(match, setting) {
    var before = { result: current.result, lyrics: current.lyrics, dohAnswered: current.dohAnswered };
    current.hymnAnswered = true;
    current.dohAnswered = true;
    // The first verse goes under the notes, unless words were typed already; a hymn picked by name brings its own.
    var words = setting ? setting.lyrics : match.lyrics;
    if (!(current.lyrics || "").trim() && words) current.lyrics = words;
    track("Took hymnbook version", setting ? setting.slug : match.slug);
    var next = H.swap(current.result, match, setting), given = current.lyrics;
    current.result = next;
    showResult(next);
    offerUndo($("r-hymnbook"), H.isPiece(match) ? "This is the published version now, with its notes." : setting ? "This is “" + setting.title + "” now, with the hymnbook's notes and its words." : "This is the hymnbook's version now, with its notes and words.", function () {
      current.hymnAnswered = false; current.dohAnswered = before.dohAnswered;
      if (current.lyrics === given) current.lyrics = before.lyrics; // words typed since are kept
      current.result = before.result; showResult(before.result);
    });
  }

  /** "Hymnbook version of “Amazing Grace”. Melody and words from …", with the hymn's page linked. */
  function creditHymn(el, hymn) {
    el.textContent = H.credit(hymn) + " ";
    if (hymn.url) {
      var a = document.createElement("a");
      a.href = hymn.url; a.target = "_blank"; a.rel = "noopener"; a.textContent = H.isPiece(hymn) ? "Read about it" : "See the hymn";
      el.appendChild(a);
    }
  }

  function formatSec(s) {
    s = Math.round(s || 0);
    return Math.floor(s / 60) + ":" + String(s % 60).padStart(2, "0");
  }
  /** ", 1:05–1:35 of 3:33" when a part of the song was picked; nothing otherwise. */
  function sectionNote(src) {
    if (!src || src.startSeconds == null || src.endSeconds == null) return "";
    var fmt = window.NfRangePicker.formatTime;
    return ", " + fmt(src.startSeconds) + "–" + fmt(src.endSeconds) + (src.durationSeconds ? " of " + fmt(src.durationSeconds) : "") + ",";
  }

  /**
   * The solfa lines, and under them the hymn-book layout once there are words. When chords were
   * heard, the layout is drawn whatever the words, with each chord over the bar it starts in: the
   * letter name with its root in solfa beneath ("F" over "d", "Dm" over "l").
   */
  function renderSolfa(result) {
    var lines = result.solfaLines && result.solfaLines.length > 1 ? result.solfaLines : C.renderLines(result.notes || [], C.keyHeader(result.key), result.timeSignature);
    var hasLyrics = !!(current.lyrics && current.lyrics.trim()), hasChords = N.has(result.chords);
    var solfa = $("r-solfa-text");
    solfa.innerHTML = "";
    (hasLyrics || hasChords ? lines.slice(0, 1) : lines).forEach(function (line, i) {
      var div = document.createElement("div");
      if (i === 0 && /^Doh is/i.test(line)) div.className = "doh";
      div.textContent = line;
      solfa.appendChild(div);
    });
    var hymn = $("r-hymn"); hymn.innerHTML = ""; hymnCells = [];
    if (hasChords) { hymnCells = N.renderGrid(hymn, N.grid(result.notes || [], current.lyrics, result.chords, result.timeSignature), hasLyrics); return; }
    if (!hasLyrics) return;
    var bpb = C.beatsPerBar(result.timeSignature), cellBeats = 1 / C.divisionsFor(result.notes || []);
    C.hymnRows(result.notes || [], current.lyrics, result.timeSignature).forEach(function (bars, r) {
      var table = document.createElement("table"); table.className = "hymn"; var tr = document.createElement("tr");
      bars.forEach(function (bar, b) {
        var td = document.createElement("td");
        bar.forEach(function (cell, c) {
          var span = document.createElement("span"); span.className = "cell";
          var bEl = document.createElement("b"); bEl.textContent = cell.solfa; var iEl = document.createElement("i"); iEl.textContent = cell.lyric;
          span.appendChild(bEl); span.appendChild(iEl); td.appendChild(span);
          var beat = (r * 4 + b) * bpb + c * cellBeats;
          hymnCells.push({ el: bEl, beat: beat });
        });
        tr.appendChild(td);
      });
      table.appendChild(tr); hymn.appendChild(table);
    });
  }

  /** The progression as a list, when chords were heard; the row over the solfa is renderSolfa's. */
  function renderChords(result) {
    if (!N.has(result.chords)) { hide($("chords-card")); return; }
    N.renderList($("chord-list"), result.chords, result.tempo);
    result.chordsSource === "heard" ? show($("chords-heard")) : hide($("chords-heard"));
    show($("chords-card"));
  }


  $("lyrics").addEventListener("input", function () {
    if (!current || !current.result) return;
    current.lyrics = $("lyrics").value;
    renderSolfa(current.result);
  });
  $("lyrics").addEventListener("change", function () {
    if (!current || !current.savedId) return;
    request("/api/library/" + current.savedId + "/lyrics", { method: "PUT", body: { lyrics: $("lyrics").value } })
      .catch(function (err) { alertIn($("app-alert"), "danger", "The lyrics were not saved: " + (err.message || err)); });
  });

  // ── Rehearsal player ─────────────────────────────────────────────────────
  function rehearsalVoices(result) {
    // The tune is the soprano: the parts' own soprano when written (a man's tune sits an octave up
    // there, over the alto, tenor and bass written for it), the melody otherwise.
    var voices = [{ name: "soprano", notes: C.partReference(result.parts, result.notes), gain: 1 }];
    if (result.parts && !freeTakeParts()) { // the parts it has: Pro, or the free harmony (the free take's are read, not heard)
      C.VOICES.forEach(function (v) { if (v !== "soprano" && result.parts[v] && result.parts[v].notes) voices.push({ name: v, notes: result.parts[v].notes, gain: 0.8 }); });
    }
    return voices;
  }
  /** Whether the player was playing at its last tick: a play is counted once, when it starts. */
  var wasPlaying = false;
  function setupRehearsal(result) {
    if (!player) {
      player = C.createPlayer();
      $("play").addEventListener("click", function () { if (playLocked()) { pitchLocked(); return; } player.toggle(); });
      $("rehearse-play").addEventListener("click", function () { if (playLocked()) { pitchLocked(); return; } player.toggle(); });
      $("restart").addEventListener("click", function () { if (playLocked()) { pitchLocked(); return; } player.stop(); player.play(); });
      $("rate").addEventListener("change", function () { player.setRate(parseFloat($("rate").value)); });
      ["loop-on", "loop-from", "loop-to"].forEach(function (id) { $(id).addEventListener("change", applyLoop); });
      player.onTick(function (t) {
        if (t.playing && !wasPlaying) {
          track("Played sheet");
          // A backing held back for Data saver or a slow connection (loadBacking) is asked for on the first Play.
          if (current && current.backing && current.backing.waiting) loadBacking(current.result, true);
          if (current && current.grooveAudio && current.grooveAudio.waiting) loadGroove(current.result, true);
          if (groovePlays()) track("Groove: played");
        }
        wasPlaying = !!t.playing;
        [$("play"), $("rehearse-play")].forEach(function (b) { label(b, t.playing ? "pause" : playLocked() ? "lock" : "play", t.playing ? "Pause" : "Play"); });
        var now = -1;
        for (var i = 0; i < hymnCells.length; i++) if (hymnCells[i].beat <= t.beat + 1e-6) now = i;
        hymnCells.forEach(function (c, i) { c.el.className = t.playing && i === now ? "now" : ""; });
        practiceTick(t);
        rollTick(t);
      });
    }
    var voices = rehearsalVoices(result);
    instVoices = voices.map(function (v) { return v.name; });
    var heard = instrumentsHeard();
    voices.forEach(function (v) { v.instrument = heard[v.name]; });
    // The beats placed in the song's recording, so its backing and the notes keep one clock (assets/backing-clock.js).
    player.load({ voices: voices, tempoBpm: result.tempo, timeSignature: result.timeSignature, beatOriginSec: result.beatOriginSec, beatTimesSec: result.beatTimesSec });
    loadBacking(result);
    loadGroove(result);
    if (roll) { endAlong(); roll.set({ voices: voices, timeSignature: result.timeSignature, key: result.key }); }
    var bars = C.barCount(result.notes || [], result.timeSignature);
    $("loop-from").max = bars; $("loop-to").max = bars; $("loop-to").value = Math.min(4, bars); $("loop-from").value = 1; $("loop-on").checked = false;
    var box = $("voices"), hear = $("part-mix-voices");
    box.querySelectorAll("button").forEach(function (b) { b.remove(); });
    hear.innerHTML = "";
    mix = P.mixFor(voices.map(function (v) { return v.name; }));
    if (voices.length > 1) {
      show(box); show($("part-mix"));
      voices.forEach(function (v) {
        var name = v.name.charAt(0).toUpperCase() + v.name.slice(1);
        var b = document.createElement("button"); b.type = "button"; b.className = "btn btn-ghost btn-sm on"; b.textContent = name.charAt(0);
        b.setAttribute("data-voice", v.name); b.setAttribute("aria-label", name);
        b.addEventListener("click", function () { mix = P.toggle(mix, v.name); applyMix(); });
        box.appendChild(b);
        // The same voice on the four-parts view: on/off, and Solo to hear it alone.
        var item = document.createElement("span"); item.className = "mix-voice"; item.setAttribute("data-voice", v.name);
        var on = document.createElement("button"); on.type = "button"; on.className = "mix-on"; on.setAttribute("aria-label", name);
        on.innerHTML = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-volume"/></svg><span></span>';
        on.querySelector("span").textContent = name;
        on.addEventListener("click", function () { mix = P.toggle(mix, v.name); applyMix(); });
        var solo = document.createElement("button"); solo.type = "button"; solo.className = "mix-solo"; solo.textContent = "Solo";
        solo.setAttribute("aria-label", "Hear only " + v.name);
        solo.addEventListener("click", function () { mix = P.solo(mix, v.name); applyMix(); track("Parts mix: solo"); });
        item.appendChild(on); item.appendChild(solo);
        hear.appendChild(item);
      });
      applyMix();
    } else { hide(box); hide($("part-mix")); }
    renderInstruments();
  }

  // ── Instruments: which instrument sounds each part (assets/instruments.js) ──
  // The piano is everyone's; saxophone, trumpet, violin, cello and guitar are Pro's. A member's choice is kept in this
  // browser and played while the account is Pro (the piano stands in otherwise, the choice kept). One state, drawn twice:
  // in Rehearse and on the four-parts view.
  var IN = window.NfInstruments, INSTRUMENTS_KEY = "nf.web.instruments", instVoices = [];
  var instChoice = (function () { try { return IN ? IN.read(JSON.parse(lsGet(INSTRUMENTS_KEY) || "null")) : null; } catch (e) { return IN ? IN.read(null) : null; } })();
  function instrumentsHeard() {
    var out = {};
    var eff = IN ? IN.effective(instChoice, isPro()) : null;
    instVoices.forEach(function (n) { out[n] = eff && eff[n] ? eff[n] : "piano"; });
    return out;
  }
  function applyInstruments() {
    if (!player) return;
    var heard = instrumentsHeard();
    instVoices.forEach(function (n) { player.setVoiceInstrument(n, heard[n]); });
  }
  function instrumentsLocked() {
    closeTool(); closeFull();
    track("Tapped locked instrument");
    openUpgrade("locked", "Saxophone, trumpet, violin, cello and guitar are Pro: hear your parts as an orchestra, strings, horns or a band.");
  }
  function pickInstruments(next, what) {
    instChoice = next;
    lsSet(INSTRUMENTS_KEY, JSON.stringify(instChoice));
    applyInstruments(); renderInstruments();
    track("Instruments: " + what);
  }
  function renderInstruments() {
    var boxes = [$("rh-instruments"), $("parts-instruments")];
    if (!IN || guest || !instVoices.length) { boxes.forEach(function (b) { if (b) hide(b); }); return; }
    var pro = isPro(), heard = instrumentsHeard(), preset = IN.presetOf(heard, instVoices);
    boxes.forEach(function (box) {
      if (!box) return;
      box.innerHTML = "";
      var head = document.createElement("label"); head.textContent = "Instruments"; box.appendChild(head);
      var row = document.createElement("div"); row.className = "inst-presets";
      IN.PRESETS.forEach(function (p) {
        var b = document.createElement("button"); b.type = "button"; b.className = "inst-preset";
        var locked = IN.presetIsPro(p.id) && !pro;
        b.setAttribute("aria-pressed", String(preset === p.id));
        b.textContent = p.label;
        if (locked) { b.insertAdjacentHTML("beforeend", '<svg class="ic" role="img" aria-label="Pro"><use href="/assets/icons.svg#i-lock"/></svg>'); }
        b.addEventListener("click", function () { if (locked) { instrumentsLocked(); return; } pickInstruments(IN.applyPreset(instChoice, p.id), p.id); });
        row.appendChild(b);
      });
      box.appendChild(row);
      var parts = document.createElement("div"); parts.className = "inst-parts";
      instVoices.forEach(function (n) {
        var item = document.createElement("label"); item.className = "inst-part";
        var name = instVoices.length === 1 ? "Tune" : n.charAt(0).toUpperCase() + n.slice(1);
        item.appendChild(document.createTextNode(name));
        var sel = document.createElement("select"); sel.setAttribute("aria-label", name + " plays on");
        IN.INSTRUMENTS.forEach(function (inst) {
          var o = document.createElement("option"); o.value = inst.id;
          o.textContent = inst.label + (IN.isLocked(inst.id, pro) ? " · Pro" : "");
          sel.appendChild(o);
        });
        sel.value = heard[n];
        sel.addEventListener("change", function () {
          if (IN.isLocked(sel.value, pro)) { sel.value = heard[n]; instrumentsLocked(); return; }
          pickInstruments(IN.setPart(instChoice, n, sel.value), "part");
        });
        item.appendChild(sel);
        parts.appendChild(item);
      });
      box.appendChild(parts);
      if (!pro) {
        var note = document.createElement("p"); note.className = "inst-note";
        note.textContent = "The piano is free. Saxophone, trumpet, violin, cello and guitar come with Pro.";
        box.appendChild(note);
      }
      show(box);
    });
  }
  /**
   * Which voices play (assets/parts.js): one state, drawn twice — the Hear row on the four-parts view
   * and the Voices group in Rehearse — so a voice muted in one is muted in the other.
   */
  var mix = {};
  function applyMix() {
    var alone = P.soloed(mix);
    Object.keys(mix).forEach(function (name) { player.setVoiceOn(name, !!mix[name]); });
    $("voices").querySelectorAll("button[data-voice]").forEach(function (b) {
      var on = !!mix[b.getAttribute("data-voice")];
      b.classList.toggle("on", on); b.setAttribute("aria-pressed", String(on));
      b.title = (on ? "Mute " : "Hear ") + b.getAttribute("data-voice");
    });
    $("part-mix-voices").querySelectorAll(".mix-voice").forEach(function (item) {
      var name = item.getAttribute("data-voice"), on = !!mix[name];
      var t = item.querySelector(".mix-on"), s = item.querySelector(".mix-solo");
      item.classList.toggle("is-off", !on);
      t.querySelector("use").setAttribute("href", on ? "/assets/icons.svg#i-volume" : "/assets/icons.svg#i-x");
      t.setAttribute("aria-pressed", String(on)); t.title = on ? "Playing: press to mute " + name : "Muted: press to hear " + name;
      s.classList.toggle("on", alone === name); s.setAttribute("aria-pressed", String(alone === name));
    });
  }
  function applyLoop() {
    if (!player) return;
    if ($("loop-on").checked) player.setLoopBars(parseInt($("loop-from").value, 10) || 1, parseInt($("loop-to").value, 10) || 1);
    else player.setLoopBars(null, null);
  }

  // ── The song's backing (boards o-backing O4a/O4b) ────────────────────────
  // A sheet whose song was separated from its band plays that band quietly under the solfa, in time (choir.js's player
  // on assets/backing-clock.js). One control, drawn twice — the strip just above Play and its twin in Slow & loop — with
  // the app's switch and a Solfa · Backing balance, both remembered per browser. The audio comes apart from the sheet,
  // once, as the sheet opens: the fresh job's while the API holds it, else the saved sheet's (only an upload keeps it; a
  // song from a link never does). A transposed sheet's backing sits out, with a way back to the song's key.
  var BACKING_KEY = "nf.web.backing";
  var BALANCE_DEFAULT = Math.round(((window.NfBackingClock && window.NfBackingClock.DEFAULT_BALANCE) || 0.15) * 100);
  var backingPref = null;
  function backingPrefs() {
    if (backingPref) return backingPref;
    var p = null;
    try { p = JSON.parse(localStorage.getItem(BACKING_KEY) || "null"); } catch (e) { p = null; }
    var balance = p && typeof p.balance === "number" && p.balance >= 0 && p.balance <= 100 ? Math.round(p.balance) : BALANCE_DEFAULT;
    // band: which plays on a sheet with both its song's backing and a practice groove ("backing" or "groove").
    backingPref = { on: !(p && p.on === false), balance: balance, band: p && p.band === "groove" ? "groove" : "backing" };
    return backingPref;
  }
  function setBackingPrefs(change) {
    backingPref = Object.assign({}, backingPrefs(), change);
    try { localStorage.setItem(BACKING_KEY, JSON.stringify(backingPref)); } catch (e) { /* private mode: kept for this visit */ }
  }
  /** The sheet says it has a backing (inline, or to fetch), and it has not turned out to be gone. */
  function backingHeld(result) {
    return !!result && !!(result.backingAudioBase64 || result.hasBacking === true) && !(current.backing && current.backing.gone);
  }
  /** Where the sheet's backing is asked for: the job's while it is fresh (then the copy filed from it), or the saved sheet's. */
  function backingPaths() {
    if (!current || current.preview || guest) return [];
    function saved(id) { return "/api/library/" + encodeURIComponent(id) + "/backing"; }
    if (current.kind === "library") return current.savedId ? [saved(current.savedId)] : [];
    if (!current.jobId) return [];
    var paths = ["/api/transcriptions/jobs/" + encodeURIComponent(current.jobId) + "/backing"];
    if (current.filedId) paths.push(saved(current.filedId));
    return paths;
  }
  /** Data saver is on, or the connection reads as 2G or 3G (where the browser says; elsewhere, never). */
  function savingData() {
    var c = navigator.connection || navigator.mozConnection || navigator.webkitConnection;
    return !!c && (c.saveData === true || /^(slow-2g|2g|3g)$/.test(String(c.effectiveType || "")));
  }
  /**
   * Hands the player the sheet's backing: inline from a preview or an older API, else fetched once, bytes only.
   * On Data saver or a slow connection that megabyte is not fetched for a sheet that is only read: it waits for the
   * first Play (`played`, from the player's tick) and joins in when it lands.
   */
  function loadBacking(result, played) {
    var b = current.backing || (current.backing = { bytes: null, loading: false, gone: false, waiting: false });
    if (!backingHeld(result)) { player.setBacking(null); return; }
    if (!b.bytes && result.backingAudioBase64) b.bytes = base64ToBytes(result.backingAudioBase64).buffer;
    if (b.bytes) { player.setBacking(b.bytes); return; }
    player.setBacking(null);
    if (b.loading) return;
    var paths = backingPaths(), owner = current, at = epoch;
    if (!paths.length) { b.gone = true; return; }
    b.waiting = !played && savingData();
    if (b.waiting) return;
    b.loading = true;
    fetchBacking(paths).then(function (bytes) {
      b.loading = false; b.bytes = bytes;
      if (at !== epoch || current !== owner) return;
      if (backingHeld(current.result)) player.setBacking(bytes);
      renderBacking();
    }, function () {
      // Gone (BACKING_NOT_FOUND) or out of reach: the sheet plays as it always did, with no control for a band it lacks.
      b.loading = false; b.gone = true;
      if (at === epoch && current === owner) { renderBacking(); renderTranspose(); }
    });
  }
  /** The backing's bytes from the first of `paths` that has them: a 404 moves on to the next. */
  function fetchBacking(paths, i) {
    i = i || 0;
    return requestBytes(paths[i]).catch(function (err) {
      if (err.status === 404 && i + 1 < paths.length) return fetchBacking(paths, i + 1);
      throw err;
    });
  }
  /**
   * The backing as a file to keep (Download's "Backing track (MP3)"): only one the sheet itself keeps, from the owner's
   * own upload. Never a link's, which plays while the page is open and is not ours to hand out, nor a visitor's preview.
   */
  function backingDownloadable() {
    var r = current && current.result;
    // A written song's band is never a file unless GET /api/music says allowDownload (unread or unanswered: not).
    return !!r && backingHeld(r) && backingPaths().length > 0 && !current.fromLink && !(r.source || current.source)
      && window.NfWriteSong.filesOpen({ writtenSong: current.writtenSong === true, allowDownload: musicDownloads() });
  }
  function renderBackingDownload() { (backingDownloadable() ? show : hide)($("dl-backing")); }
  /** "none", "unkept" (a link's: said in one line), "on" (the strip), or "out" (transposed: greyed, with the way back). */
  function backingState() {
    var r = current && current.result;
    if (!r) return "none";
    if (!backingHeld(r)) return current.fromLink || ((r.source || current.source) && current.backing && current.backing.gone) ? "unkept" : "none";
    return (current.transposedBy || 0) !== 0 ? "out" : "on";
  }
  function drawBackingControl(box, out, on, balance, backKey) {
    box.classList.toggle("is-out", out);
    var sw = box.querySelector(".bk-on");
    sw.setAttribute("aria-checked", String(on)); sw.disabled = out;
    (on ? show : hide)(box.querySelector(".bk-bal"));
    var range = box.querySelector(".bk-balance");
    if (document.activeElement !== range) range.value = String(balance);
    // The louder end in ink: at the middle both play at full.
    box.querySelector(".bk-end-solfa").classList.toggle("on", balance <= 50);
    box.querySelector(".bk-end-backing").classList.toggle("on", balance >= 50);
    var back = box.querySelector(".bk-back");
    (out ? show : hide)(box.querySelector(".bk-why")); (out ? show : hide)(back);
    back.disabled = transposing;
    box.querySelector(".bk-back-label").textContent = "Back to " + backKey;
    var hint = box.querySelector(".bk-hint");
    if (hint) (out ? hide : show)(hint);
  }
  function renderBacking() {
    renderBackingDownload();
    if (!current || !current.result || !player) return;
    var state = backingState(), p = backingPrefs(), wrap = $("bk-wrap"), twin = $("backing-group"), line = $("bk-line");
    // A practice groove is a band too: alone it takes the backing's control; beside one, Band: Backing · Groove · Off.
    var hasGroove = grooveHeld(current.result), hasBand = state === "on" || state === "out";
    if (state === "none" && !hasGroove) { hide(wrap); hide(twin); player.setBackingOn(false); player.setGrooveOn(false); return; }
    show(wrap);
    if (state === "unkept" && !hasGroove) {
      hide($("bk-strip")); hide(twin);
      $("bk-line-text").textContent = "Songs from a link don’t keep their backing.";
      show($("bk-line-icon")); line.classList.add("is-alone"); show(line);
      player.setBackingOn(false); player.setGrooveOn(false);
      return;
    }
    var both = hasGroove && hasBand;
    var band = both ? p.band : hasGroove ? "groove" : "backing";
    var out = band === "backing" && state === "out", on = !out && p.on;
    var backKey = C.shiftKeyName(current.result.key, -(current.transposedBy || 0));
    var name = both ? "Band" : band === "groove" ? "Practice groove" : "Song backing";
    [$("bk-strip"), twin].forEach(function (box) {
      drawBackingControl(box, out, on, p.balance, backKey);
      box.classList.toggle("has-band", both);
      var seg = box.querySelector(".bk-band");
      (both ? show : hide)(seg);
      seg.querySelectorAll("button").forEach(function (b) { b.setAttribute("aria-pressed", String(b.getAttribute("data-band") === (p.on ? band : "off"))); });
      box.querySelector(".bk-name-text").textContent = name;
      box.querySelector(".bk-end-backing").textContent = band === "groove" ? "Groove" : "Backing";
      show(box);
    });
    // A song from a link: its backing plays while the page is open and is never kept.
    if (band === "backing" && (current.result.source || current.source)) {
      $("bk-line-text").textContent = "Plays while this page is open. Songs from a link don’t keep their backing.";
      hide($("bk-line-icon")); line.classList.remove("is-alone"); show(line);
    } else hide(line);
    player.setBalance(p.balance / 100);
    player.setBackingOn(on && band === "backing");
    player.setGrooveOn(on && band === "groove");
  }
  document.querySelectorAll(".bk-band button").forEach(function (b) {
    b.addEventListener("click", function () {
      if (!current) return;
      var band = b.getAttribute("data-band");
      setBackingPrefs(band === "off" ? { on: false } : { on: true, band: band });
      renderBacking();
      track("Song backing", band);
    });
  });
  // ── A practice groove (Write a song's grooves; the tool below, choir.js plays it on assets/groove.js) ──
  // A drum loop of whole bars made for a saved sheet at its tempo, kept with it and looped under it with bar 1 on the
  // sheet's bar 1. Fetched apart, once (Data saver or a slow connection: on the first Play), and never offered as a file.
  function grooveHeld(result) {
    return !!result && !!result.groove && !!resultSheetId() && !(current.grooveAudio && current.grooveAudio.gone);
  }
  function loadGroove(result, played) {
    if (!player) return;
    var g = current.grooveAudio || (current.grooveAudio = { bytes: null, loading: false, gone: false, waiting: false });
    if (!grooveHeld(result)) { player.setGroove(null); return; }
    var shape = { bars: result.groove.bars, bpm: result.groove.bpm };
    if (g.bytes) { player.setGroove(g.bytes, shape); return; }
    player.setGroove(null);
    if (g.loading) return;
    g.waiting = !played && savingData();
    if (g.waiting) return;
    g.loading = true;
    var owner = current, at = epoch;
    requestBytes("/api/library/" + encodeURIComponent(resultSheetId()) + "/groove").then(function (bytes) {
      g.loading = false; g.bytes = bytes;
      if (at !== epoch || current !== owner || current.grooveAudio !== g) return;
      player.setGroove(bytes, shape);
      renderBacking();
    }, function () {
      g.loading = false; g.gone = true; // gone or out of reach: the sheet plays as before
      if (at === epoch && current === owner) renderBacking();
    });
  }
  /** The groove is what the band plays now (on, and picked over a backing). */
  function groovePlays() {
    if (!current || !current.result || !grooveHeld(current.result)) return false;
    var p = backingPrefs(), state = backingState();
    return p.on && (!(state === "on" || state === "out") || p.band === "groove");
  }
  /** The Practice groove tile: a signed-in owner's saved sheet (a fresh job's once filed), never an example or preview. */
  function grooveAvailable() {
    return !!current && !guest && !current.preview && current.kind !== "example" && !!resultSheetId();
  }
  function grooveLockedNow() { return !!music.home && window.NfWriteSong.grooveLocked(music.home); }
  /** A groove being made, followed while this page is open: { sheetId, id, error }. */
  var grooveRun = null, groovePick = { feel: "", feelText: "" };
  function renderGroove() {
    var body = $("groove-body"), at = epoch, owner = current;
    if (!body || !current) return;
    if (!music.home) { body.innerHTML = ""; var wait = document.createElement("p"); wait.className = "gv-line"; wait.textContent = "Loading…"; body.appendChild(wait); }
    else drawGroove(music.home);
    musicHome(true).then(function (h) {
      if (at !== epoch || current !== owner || openToolId !== "groove-section") return;
      syncActions();
      drawGroove(h);
    }, function (err) {
      if (at !== epoch || current !== owner || openToolId !== "groove-section" || music.home) return;
      body.innerHTML = "";
      var p = document.createElement("p"); p.className = "gv-line"; p.textContent = (err && err.message) || "Practice grooves didn't load. Try again.";
      body.appendChild(p);
    });
  }
  function drawGroove(h) {
    var W = window.NfWriteSong, body = $("groove-body"), r = current.result, sheetId = resultSheetId();
    body.innerHTML = "";
    function para(text, cls) { var p = document.createElement("p"); p.className = cls || "gv-line"; p.textContent = text; body.appendChild(p); return p; }
    function actions() { var d = document.createElement("div"); d.className = "gv-actions"; body.appendChild(d); return d; }
    function btn(cls, text, go) { var b = document.createElement("button"); b.type = "button"; b.className = cls; b.textContent = text; b.addEventListener("click", go); return b; }
    // Switched off: what it is, and nothing to ask for (Review Focus 5).
    if (!h.enabled) { para("Coming soon: a drum loop made for this sheet in its own tempo and bars, to rehearse over.", "card-lead"); return; }
    if (W.grooveLocked(h)) {
      para("Practice grooves are part of Pro.", "card-lead");
      actions().appendChild(btn("btn btn-primary", "See Pro", function () { track("Groove: locked"); closeTool(); openUpgrade("locked", "Practice grooves are part of Pro."); }));
      return;
    }
    if (!W.grooveFits(r.timeSignature)) { para("Grooves are made for sheets in 4/4 or 3/4. This sheet is in " + (r.timeSignature || "another time") + "."); return; }
    if (grooveRun && grooveRun.sheetId === sheetId && !grooveRun.error) {
      para("Making your groove… It takes a minute or two. You can keep reading the sheet; it joins in when it's ready.");
      return;
    }
    if (grooveRun && grooveRun.sheetId === sheetId && grooveRun.error) para(grooveRun.error, "field-error");
    if (r.groove) {
      var feelName = ((h.grooveFeels || []).filter(function (f) { return f.id === r.groove.feel; })[0] || {}).name;
      var both = backingState() === "on" || backingState() === "out";
      para("This sheet has " + (feelName ? (/^[aeiou]/i.test(feelName) ? "an " : "a ") + feelName + " groove" : "a groove") + "." +
        (both ? " Pick Groove beside Band, then press Play to hear it under the sheet." : " Press Play to hear it under the sheet."));
    }
    var feels = (h.grooveFeels || []).concat([{ id: W.CUSTOM, name: "Something else" }]);
    if (!groovePick.feel || !feels.some(function (f) { return f.id === groovePick.feel; })) groovePick.feel = feels[0].id;
    var chips = document.createElement("div"); chips.className = "gv-feels"; chips.setAttribute("role", "group"); chips.setAttribute("aria-label", "Feel");
    var text = document.createElement("input"); text.type = "text"; text.className = "gv-text"; text.maxLength = W.LIMITS.FEEL_TEXT_MAX;
    text.placeholder = "Afrobeat with shakers"; text.setAttribute("aria-label", "Describe the feel"); text.value = groovePick.feelText;
    text.addEventListener("input", function () { groovePick.feelText = text.value; });
    feels.forEach(function (f) {
      var b = btn("gv-feel", f.name, function () {
        groovePick.feel = f.id;
        chips.querySelectorAll("button").forEach(function (x) { x.setAttribute("aria-pressed", String(x === b)); });
        (f.id === W.CUSTOM ? show : hide)(text);
        if (f.id === W.CUSTOM) text.focus();
      });
      b.setAttribute("aria-pressed", String(groovePick.feel === f.id));
      chips.appendChild(b);
    });
    body.appendChild(chips);
    (groovePick.feel === W.CUSTOM ? show : hide)(text);
    body.appendChild(text);
    var err = para("", "field-error hidden"); err.setAttribute("role", "alert");
    para(W.grooveLine(h));
    var make = btn("btn btn-primary", r.groove ? "Make a new groove" : "Make a groove", function () {
      var check = W.validateFeel(groovePick);
      if (!check.ok) { err.textContent = check.errors.feelText || check.errors.feel; show(err); return; }
      hide(err);
      var go = function () { askGroove(make, err); };
      if (r.groove) confirmDialog("Make a new groove?", "The new one takes this one's place and counts as one of your grooves.", "Make it", go, true);
      else go();
    });
    actions().appendChild(make);
  }
  function askGroove(make, err) {
    var sheetId = resultSheetId(), owner = current, at = epoch;
    if (!sheetId || make.disabled) return;
    make.disabled = true; make.textContent = "Sending…";
    var body = { feel: groovePick.feel, feelText: groovePick.feel === window.NfWriteSong.CUSTOM ? groovePick.feelText.trim() : null };
    request("/api/library/" + encodeURIComponent(sheetId) + "/groove", { method: "POST", body: body }).then(function (res) {
      if (at !== epoch) return;
      grooveRun = { sheetId: sheetId, id: res.id, error: null };
      musicHome(true).catch(function () { /* the line is read again next time */ });
      followGroove(grooveRun, owner);
      if (current === owner && openToolId === "groove-section") drawGroove(music.home);
    }, function (e) {
      if (at !== epoch) return;
      make.disabled = false; make.textContent = owner.result.groove ? "Make a new groove" : "Make a groove";
      err.textContent = (e && e.message) || "That didn't send. Check your connection and try again."; show(err);
    });
  }
  /** Read the groove every 4 s until it is ready (the sheet read again for it, and it plays) or failed. */
  function followGroove(run, owner) {
    var at = epoch;
    setTimeout(function () {
      if (at !== epoch || grooveRun !== run) return;
      request("/api/music/grooves/" + encodeURIComponent(run.id)).then(function (g) {
        if (at !== epoch || grooveRun !== run) return;
        if (g.stage === "failed") {
          run.error = window.NfWriteSong.grooveFailureWords(g.error);
          if (current && resultSheetId() === run.sheetId && openToolId === "groove-section") drawGroove(music.home);
          return;
        }
        if (g.stage !== "ready") { followGroove(run, owner); return; }
        return request("/api/library/" + encodeURIComponent(run.sheetId)).then(function (t) {
          if (at !== epoch || grooveRun !== run) return;
          grooveRun = null;
          track("Groove: made", t.groove ? t.groove.feel : "");
          if (!current || resultSheetId() !== run.sheetId) return;
          current.result.groove = t.groove || null;
          current.grooveAudio = null;
          setBackingPrefs({ on: true, band: "groove" });
          loadGroove(current.result);
          renderBacking();
          if (openToolId === "groove-section") drawGroove(music.home);
          showToast("Your practice groove is ready. Press Play to hear it.");
        });
      }).catch(function () { if (at === epoch && grooveRun === run) followGroove(run, owner); });
    }, 4000);
  }

  document.querySelectorAll(".bk-on").forEach(function (sw) {
    sw.addEventListener("click", function () {
      if (sw.disabled || !current) return;
      var on = sw.getAttribute("aria-checked") !== "true";
      setBackingPrefs({ on: on });
      renderBacking();
      track("Song backing", on ? "on" : "off");
    });
  });
  document.querySelectorAll(".bk-balance").forEach(function (range) {
    range.addEventListener("input", function () {
      setBackingPrefs({ balance: Math.min(100, Math.max(0, Math.round(Number(range.value) || 0))) });
      renderBacking();
    });
  });
  // "Back to Eb major": today's transpose, by as much as the sheet was moved, and the band on again at its balance.
  document.querySelectorAll(".bk-back").forEach(function (btn) {
    btn.addEventListener("click", function () { if (current && current.transposedBy) transposeBy(-current.transposedBy, true); });
  });

  // ── Sing it: a take, marked note by note ─────────────────────────────────
  var sing = { voice: "soprano", recorder: null, stream: null, ctx: null, timer: null, stopAt: null, startedAt: 0, leadIn: 0, notes: [] };
  function singNotes() {
    var r = current.result;
    if (sing.voice !== "soprano" && isPro() && r.parts && r.parts[sing.voice]) return r.parts[sing.voice].notes || [];
    return r.notes || [];
  }
  function setupSing(result) {
    var box = $("sing-voices");
    box.querySelectorAll("button").forEach(function (b) { b.remove(); });
    var voices = ["soprano"].concat(isPro() && result.parts ? C.VOICES.filter(function (v) { return v !== "soprano" && result.parts[v]; }) : []);
    sing.voice = "soprano";
    voices.forEach(function (v) {
      var b = document.createElement("button"); b.type = "button"; b.className = "btn btn-ghost btn-sm" + (v === sing.voice ? " on" : "");
      b.textContent = v === "soprano" ? "Tune" : v[0].toUpperCase() + v.slice(1);
      b.addEventListener("click", function () { sing.voice = v; box.querySelectorAll("button").forEach(function (x) { x.classList.toggle("on", x === b); }); });
      box.appendChild(b);
    });
    hide($("sing-result")); hide($("sing-live")); $("sing-status").textContent = "";
  }
  /**
   * The starting note, then clicks to beat one (PR.leadInPlan: five seconds at most), on the audio context's clock
   * (at `rate`, 1 = the sheet's tempo). Returns the lead-in length.
   */
  function playLeadIn(ctx, notes, tempo, ts, rate) {
    var plan = PR.leadInPlan(tempo, ts, rate), beat = plan.beatSec, t0 = ctx.currentTime + 0.05;
    var first = notes.slice().sort(function (a, b) { return a.startBeat - b.startBeat; })[0];
    // The starting note on the same piano the rehearsal player uses, held for its beats. The
    // piano is normally loaded by now (the player fetches it when the sheet is shown); if it
    // is not, the note starts when it arrives and still ends where the clicks go on alone.
    var out = C.createPianoOutput(ctx), holdEnd = t0 + plan.holdBeats * beat;
    C.loadPiano(ctx).then(function () {
      var at = Math.max(t0, ctx.currentTime);
      if (holdEnd - at > 0.05) C.pianoNote(ctx, out, first ? first.pitchMidi : 60, holdEnd - at, at, 0.9);
    }, function () { /* no piano: the clicks still count the singer in */ });
    for (var i = 0; i < plan.beats; i++) {
      var at = t0 + i * beat, click = ctx.createOscillator(), cg = ctx.createGain();
      click.frequency.value = (plan.beats - i) % plan.beatsPerBar === 0 ? 1500 : 1000; cg.gain.setValueAtTime(0.4, at); cg.gain.exponentialRampToValueAtTime(0.0001, at + 0.05);
      click.connect(cg); cg.connect(ctx.destination); click.start(at); click.stop(at + 0.06);
    }
    return plan.seconds;
  }
  $("sing-start").addEventListener("click", function () {
    if (!current || !current.result) return;
    if (!isPro() && !learnMyPartTaste()) { pitchPro(); return; } // the marking is Pro's, except the week's free session
    if (!navigator.mediaDevices || !window.MediaRecorder) { $("sing-status").textContent = "This browser cannot record audio."; return; }
    var r = current.result, notes = singNotes();
    if (!notes.length) return;
    hide($("sing-result"));
    var at = epoch;
    navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: false, noiseSuppression: false, autoGainControl: false } }).then(function (stream) {
      if (at !== epoch) { stream.getTracks().forEach(function (t) { t.stop(); }); return; } // signed out meanwhile
      sing.stream = stream; sing.notes = notes;
      sing.ctx = new (window.AudioContext || window.webkitAudioContext)();
      var mime = MediaRecorder.isTypeSupported("audio/webm;codecs=opus") ? "audio/webm;codecs=opus" : (MediaRecorder.isTypeSupported("audio/mp4") ? "audio/mp4" : "");
      var chunks = [];
      sing.recorder = new MediaRecorder(stream, mime ? { mimeType: mime } : undefined);
      sing.recorder.addEventListener("dataavailable", function (e) { if (e.data && e.data.size) chunks.push(e.data); });
      sing.recorder.addEventListener("stop", function () {
        stream.getTracks().forEach(function (t) { t.stop(); });
        if (at !== epoch) return; // a take cancelled by signing out is not sent
        var type = sing.recorder.mimeType || mime || "audio/webm";
        var blob = new Blob(chunks, { type: type });
        gradeTake(blob, type.indexOf("mp4") >= 0 ? "take.mp4" : "take.webm", notes, r.tempo, sing.leadIn);
      });
      sing.recorder.start();
      sing.startedAt = Date.now();
      sing.leadIn = playLeadIn(sing.ctx, notes, r.tempo, r.timeSignature);
      var beat = 60 / Math.max(30, r.tempo), end = notes.reduce(function (m, n) { return Math.max(m, n.startBeat + n.durBeats); }, 0) * beat;
      hide($("sing-start")); show($("sing-stop")); show($("sing-live"));
      sing.timer = setInterval(function () {
        var t = (Date.now() - sing.startedAt) / 1000, live = $("sing-live");
        if (t < sing.leadIn) { live.innerHTML = ""; live.textContent = (notes[0].solfa || "") + (notes[0].octaveMark || ""); var s = document.createElement("small"); s.textContent = "starting note… sing in " + Math.max(0, Math.ceil(sing.leadIn - t)); live.appendChild(s); return; }
        var b = (t - sing.leadIn) / beat, due = null;
        for (var i = 0; i < notes.length; i++) if (b >= notes[i].startBeat && b < notes[i].startBeat + notes[i].durBeats) due = notes[i];
        live.textContent = due ? (due.solfa || "") + (due.octaveMark || "") : "·"; var s2 = document.createElement("small"); s2.textContent = "sing!"; live.appendChild(s2);
      }, 100);
      sing.stopAt = setTimeout(stopSinging, (sing.leadIn + end + 1.0) * 1000);
      $("sing-status").textContent = "Recording…";
    }).catch(function (err) { $("sing-status").textContent = window.NfRecorder ? window.NfRecorder.micProblem(err) : "The microphone didn't open. Check that this site may use it, then try again."; });
  });
  function stopSinging() {
    if (sing.timer) clearInterval(sing.timer); if (sing.stopAt) clearTimeout(sing.stopAt);
    sing.timer = null; sing.stopAt = null;
    hide($("sing-live")); hide($("sing-stop")); show($("sing-start"));
    if (sing.recorder && sing.recorder.state !== "inactive") { $("sing-status").textContent = "Marking your take…"; sing.recorder.stop(); }
    if (sing.ctx) { sing.ctx.close().catch(function () {}); sing.ctx = null; }
  }
  /** Signing out mid-take: the microphone is released and nothing is marked (resetWork bumps epoch first). */
  function cancelSinging() {
    stopSinging();
    $("sing-status").textContent = "";
    hide($("sing-result"));
  }
  $("sing-stop").addEventListener("click", stopSinging);
  /**
   * One note's mark, readable without colour (board l-ux-high 05b): ✓ in tune, ~ close, off the note struck through in
   * grey, not sung dashed with –, as the practice modes draw them (app.css .mark); the cents under it unless Playful, and
   * the whole of it said in words ("d: in tune, 6 cents sharp"). Also handed to the Practice view.
   */
  var MARK_WORDS = { hit: ["in tune", "spot on"], near: ["close", "close"], wrong: ["off the note", "try again"], missed: ["not sung", "not heard"] };
  function markSpan(syllable, status, cents, playful) {
    var mk = document.createElement("span"), b = document.createElement("b");
    mk.className = "mark " + status; b.textContent = syllable; mk.appendChild(b);
    var said = syllable + ": " + (MARK_WORDS[status] || MARK_WORDS.missed)[playful ? 1 : 0];
    if (!playful) {
      var c = status === "missed" || cents == null ? null : Math.round(cents), small = document.createElement("small");
      small.textContent = status === "missed" ? "—" : c == null ? "" : (c > 0 ? "+" : "") + c;
      mk.appendChild(small);
      if (c) said += ", " + Math.abs(c) + (Math.abs(c) === 1 ? " cent " : " cents ") + (c > 0 ? "sharp" : "flat");
    }
    mk.setAttribute("role", "img"); mk.setAttribute("aria-label", said);
    return mk;
  }
  /**
   * Prizes a Sing it back or Learn my part take collected (the grade's reward), said in one toast as the Practice view
   * says them (practice-lesson.js `prizeToast`, fetched here when Practice was never opened), a moment after the marks.
   */
  function sayTakePrizes(g) {
    var prizes = g && g.reward && g.reward.prizes;
    if (!prizes || prizes.length === 0) return;
    loadAsset("/assets/practice-lesson.js?v=3").then(function () {
      var line = window.NfPracticeLesson && window.NfPracticeLesson.prizeToast(prizes, isPro());
      if (line) setTimeout(function () { showToast(line, { ms: 6000 }); }, 600);
    }, function () {});
  }
  function gradeTake(blob, name, notes, tempo, leadIn) {
    var at = epoch;
    var form = new FormData();
    form.append("audio", blob, name);
    form.append("target", JSON.stringify({ notes: notes.map(function (n) { return { pitchMidi: n.pitchMidi, startBeat: n.startBeat, durBeats: n.durBeats }; }), tempoBpm: tempo, leadInSec: leadIn }));
    // The sheet and part sung, so the server can spend the week's free Learn my part session on the right sheet.
    var sheetId = resultSheetId();
    if (sheetId) form.append("transcriptionId", sheetId);
    form.append("part", (typeof sing !== "undefined" && sing.voice) || "soprano");
    track("Sang along");
    request("/api/transcriptions/grade", { method: "POST", form: form }).then(function (g) {
      if (at !== epoch) return;
      loadAccount(); // a free session spent here shows as spent everywhere at once
      $("sing-status").textContent = "";
      $("sing-score").textContent = g.score; $("sing-score").style.color = g.score >= 80 ? "var(--success-text)" : g.score >= 50 ? "var(--ink)" : "var(--danger-text)";
      $("sing-summary").textContent = g.summary + (g.octaveShift ? " Sung " + (g.octaveShift > 0 ? "an octave up" : "an octave down") + " — that's fine." : "");
      var marks = $("sing-marks"); marks.innerHTML = "";
      (g.notes || []).forEach(function (m) {
        var n = notes[m.index]; if (!n) return;
        marks.appendChild(markSpan((n.solfa || "") + (n.octaveMark || ""), m.status, m.cents, false));
      });
      show($("sing-result"));
      sayTakePrizes(g);
    }).catch(function (err) { if (at === epoch) $("sing-status").textContent = "Could not mark the take: " + (err.message || err); });
  }

  // ── Learn my part (assets/practice.js) ───────────────────────────────────
  // One view over the rehearsal player: my part loud and the others soft, a few bars looped and
  // slowed down, then sung back and marked. Practising is free wherever the parts show; the marking
  // is Pro, as Sing it is. Leaving the view puts the player back the way Rehearse and Hear had it.
  var PR = window.NfPractice;
  var PRACTICE_PART_KEY = "nf.web.practice.part";
  var practice = { open: false, part: "soprano", balance: "balance", speed: 1, range: { from: 1, to: 1 }, pending: null, bars: 0, marks: null, nowBar: 0 };
  var prTake = { recorder: null, stream: null, ctx: null, timer: null, stopAt: null, cancelled: false };
  function rememberedPart() { try { return localStorage.getItem(PRACTICE_PART_KEY); } catch (e) { return null; } }
  function practiceNames() { return PR.partsOf(current && current.result ? current.result.parts : null); }
  /** The part's notes, labelled as the parts view labels them: from the soprano's doh (C.partReference). */
  function practiceNotes(name) {
    var r = current.result, ref = C.partReference(r.parts, r.notes || []);
    var notes = name === "soprano" ? ref : (r.parts && r.parts[name] && r.parts[name].notes) || [];
    return C.label(notes, r.key, ref);
  }
  function voiceName(v) { return v === "soprano" ? "Soprano (the tune)" : v.charAt(0).toUpperCase() + v.slice(1); }
  function setupPractice(result) {
    var box = $("practice");
    cancelPracticeTake();
    if (!P.hasParts(result)) { hide(box); syncActions(); return; }
    show(box);
    var names = practiceNames();
    practice.part = PR.choosePart(names, rememberedPart());
    practice.bars = player ? player.barCount() : C.barCount(result.notes || [], result.timeSignature);
    practice.range = PR.defaultRange(practice.bars); practice.pending = null; practice.marks = null;
    var seg = $("pr-parts"); seg.innerHTML = "";
    names.forEach(function (v) {
      var b = document.createElement("button"); b.type = "button"; b.setAttribute("data-part", v);
      b.textContent = v.charAt(0).toUpperCase(); b.setAttribute("aria-label", voiceName(v)); b.title = voiceName(v);
      b.addEventListener("click", function () {
        if (prTake.recorder || practice.part === v) return;
        practice.part = v; practice.marks = null; hide($("pr-result"));
        try { localStorage.setItem(PRACTICE_PART_KEY, v); } catch (e) { /* private mode: chosen for this visit */ }
        track("Practice part", v);
        renderPractice(); applyPracticeMix();
      });
      seg.appendChild(b);
    });
    hide($("pr-result")); hide($("pr-live")); $("pr-status").textContent = "";
    isPro() || learnMyPartTaste() ? hide($("pr-sing-lock")) : show($("pr-sing-lock")); // marking a take is Pro, as Sing it is, except the week's free session
    renderPractice();
    syncActions();
  }
  function renderPractice() {
    if (!current || !current.result) return;
    var freeNote = $("pr-free-note");
    if (freeNote) {
      if (learnMyPartTaste()) { freeNote.textContent = "Your free Learn my part session this week: your part loud, the rest soft, looped, half speed. Sing it back and it is marked."; show(freeNote); }
      else hide(freeNote);
    }
    $("pr-parts").querySelectorAll("button").forEach(function (b) { b.setAttribute("aria-pressed", String(b.getAttribute("data-part") === practice.part)); });
    $("pr-balance").querySelectorAll("button").forEach(function (b) { b.setAttribute("aria-pressed", String(b.getAttribute("data-balance") === practice.balance)); });
    $("pr-speed").querySelectorAll("button").forEach(function (b) { b.setAttribute("aria-pressed", String(parseFloat(b.getAttribute("data-speed")) === practice.speed)); });
    var rg = practice.range;
    $("pr-range").textContent = (rg.from === rg.to ? "Bar " + rg.from : "Bars " + rg.from + "–" + rg.to) + " of " + practice.bars;
    $("pr-whole").disabled = rg.from === 1 && rg.to === practice.bars;
    $("pr-hint").textContent = practice.pending != null ? "Now tap the last bar to loop." : "Tap a bar, then another, to loop the bars between them.";
    var strip = $("pr-bars"); strip.innerHTML = "";
    PR.bars(practiceNotes(practice.part), current.result.timeSignature, practice.bars).forEach(function (bar) {
      var b = document.createElement("button"); b.type = "button"; b.className = "pr-bar";
      var inside = bar.bar >= rg.from && bar.bar <= rg.to;
      if (inside) b.classList.add("in");
      if (bar.bar === practice.pending) b.classList.add("pending");
      if (bar.bar === practice.nowBar) b.classList.add("now");
      b.setAttribute("data-bar", bar.bar); b.setAttribute("aria-pressed", String(inside));
      var num = document.createElement("small"); num.textContent = bar.bar; b.appendChild(num);
      var line = document.createElement("span"); line.className = "pr-notes";
      if (!bar.notes.length) line.textContent = "–";
      bar.notes.forEach(function (x) {
        var el = document.createElement("i"); el.textContent = (x.note.solfa || "") + (x.note.octaveMark || "");
        var m = practice.marks && practice.marks[x.i];
        if (m) { el.className = "mk-" + m.status; el.title = m.status === "missed" ? "not sung" : m.status + (m.cents == null ? "" : " (" + (m.cents > 0 ? "+" : "") + Math.round(m.cents) + " cents)"); }
        line.appendChild(el);
      });
      b.appendChild(line);
      b.setAttribute("aria-label", "Bar " + bar.bar + (bar.notes.length ? ": " + bar.notes.map(function (x) { return (x.note.solfa || "") + (x.note.octaveMark || ""); }).join(" ") : ", rest"));
      b.addEventListener("click", function () {
        if (prTake.recorder) return;
        var next = PR.tapBar(practice.pending, bar.bar);
        practice.range = next.range; practice.pending = next.pending; practice.marks = null; hide($("pr-result"));
        if (practice.open) player.setLoopBars(practice.range.from, practice.range.to);
        if (next.pending == null) track("Practice loop set");
        renderPractice();
      });
      strip.appendChild(b);
    });
  }
  /** Every voice sounding, at the practice levels: my part at 1, the others by the balance. */
  function applyPracticeMix() {
    if (!player || !practice.open) return;
    var lv = PR.levels(practiceNames(), practice.part, practice.balance);
    Object.keys(lv).forEach(function (n) { player.setVoiceOn(n, true); player.setVoiceLevel(n, lv[n]); });
  }
  function enterPractice() {
    if (!player || !current || !current.result) return;
    practice.open = true;
    applyPracticeMix();
    player.setRate(practice.speed);
    player.setLoopBars(practice.range.from, practice.range.to);
    track("Practice started", practice.part);
  }
  function leavePractice() {
    cancelPracticeTake();
    if (!practice.open) return;
    practice.open = false; practice.nowBar = 0;
    if (!player) return;
    player.pause();
    practiceNames().forEach(function (n) { player.setVoiceLevel(n, 1); });
    applyMix();
    player.setRate(parseFloat($("rate").value) || 1);
    applyLoop();
  }
  /** The player's tick, while the view is open: its Play button and the bar sounding. */
  function practiceTick(t) {
    if (!practice.open) return;
    label($("pr-play"), t.playing ? "pause" : "play", t.playing ? "Pause" : "Play");
    var bar = t.playing ? Math.floor(t.beat / C.beatsPerBar(current.result.timeSignature) + 1e-6) + 1 : 0;
    if (bar === practice.nowBar) return;
    practice.nowBar = bar;
    $("pr-bars").querySelectorAll(".pr-bar").forEach(function (b) { b.classList.toggle("now", +b.getAttribute("data-bar") === bar); });
  }
  $("pr-balance").querySelectorAll("button").forEach(function (b) {
    b.addEventListener("click", function () {
      practice.balance = b.getAttribute("data-balance");
      track("Practice balance", practice.balance);
      renderPractice(); applyPracticeMix();
    });
  });
  $("pr-speed").querySelectorAll("button").forEach(function (b) {
    b.addEventListener("click", function () {
      if (prTake.recorder) return;
      practice.speed = parseFloat(b.getAttribute("data-speed")) || 1;
      if (practice.open) player.setRate(practice.speed);
      track("Practice speed", String(practice.speed));
      renderPractice();
    });
  });
  $("pr-whole").addEventListener("click", function () {
    if (prTake.recorder) return;
    practice.range = { from: 1, to: practice.bars }; practice.pending = null; practice.marks = null; hide($("pr-result"));
    if (practice.open) player.setLoopBars(1, practice.bars);
    renderPractice();
  });
  $("pr-play").addEventListener("click", function () { if (playLocked() && !learnMyPartTaste()) { pitchLocked(); return; } if (player && !prTake.recorder) player.toggle(); });

  /**
   * Sing it back: the starting note and a bar of clicks, then the singer alone while the bars go by.
   * The others drop out for the take on purpose: grade.py follows one pitch (pyin), and a piano coming
   * back into the microphone is a second one it would follow; it lines the take up by the count-in.
   */
  $("pr-sing").addEventListener("click", function () {
    if (!current || !current.result || prTake.recorder) return;
    if (!isPro() && !learnMyPartTaste()) { track("Practice sing (locked)"); pitchPro(); return; }
    if (!navigator.mediaDevices || !window.MediaRecorder) { $("pr-status").textContent = "This browser cannot record audio."; return; }
    var r = current.result, speed = practice.speed, rg = practice.range;
    var slice = PR.sliceBars(practiceNotes(practice.part), rg.from, rg.to, r.timeSignature);
    if (!slice.notes.length) { $("pr-status").textContent = "There is nothing to sing in these bars. Choose bars with notes in your part."; return; }
    if (PR.tooLong(slice, r.tempo, speed, PR.leadInPlan(r.tempo, r.timeSignature, speed).seconds)) { $("pr-status").textContent = "That is more than two minutes to sing. Loop fewer bars, or a faster speed, and try again."; return; }
    if (player) player.pause();
    hide($("pr-result"));
    practice.marks = null; renderPractice();
    var at = epoch;
    prTake.cancelled = false;
    $("pr-status").textContent = "";
    navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: false, noiseSuppression: false, autoGainControl: false } }).then(function (stream) {
      if (at !== epoch || prTake.cancelled) { stream.getTracks().forEach(function (t) { t.stop(); }); return; }
      prTake.stream = stream;
      prTake.ctx = new (window.AudioContext || window.webkitAudioContext)();
      var mime = MediaRecorder.isTypeSupported("audio/webm;codecs=opus") ? "audio/webm;codecs=opus" : (MediaRecorder.isTypeSupported("audio/mp4") ? "audio/mp4" : "");
      var chunks = [], rec = new MediaRecorder(stream, mime ? { mimeType: mime } : undefined), leadIn = 0;
      prTake.recorder = rec;
      rec.addEventListener("dataavailable", function (e) { if (e.data && e.data.size) chunks.push(e.data); });
      rec.addEventListener("stop", function () {
        stream.getTracks().forEach(function (t) { t.stop(); });
        if (at !== epoch || prTake.cancelled) return; // cancelled: nothing is sent
        var type = rec.mimeType || mime || "audio/webm";
        gradePractice(new Blob(chunks, { type: type }), type.indexOf("mp4") >= 0 ? "take.mp4" : "take.webm", slice, PR.gradeTarget(slice, r.tempo, speed, leadIn));
      });
      rec.start();
      var startedAt = Date.now();
      leadIn = playLeadIn(prTake.ctx, slice.notes, r.tempo, r.timeSignature, speed);
      var beat = 60 / Math.max(30, r.tempo) / speed;
      hide($("pr-sing")); show($("pr-stop")); show($("pr-live"));
      $("pr-status").textContent = "Recording…";
      track("Practice take started", practice.part);
      prTake.timer = setInterval(function () {
        var t = (Date.now() - startedAt) / 1000, live = $("pr-live"), first = slice.notes[0], small = document.createElement("small");
        if (t < leadIn) {
          live.textContent = (first.solfa || "") + (first.octaveMark || "");
          small.textContent = "starting note… sing in " + Math.max(0, Math.ceil(leadIn - t));
        } else {
          var b = (t - leadIn) / beat, due = null; // in the sheet's beats: `beat` is one at this speed
          slice.notes.forEach(function (n) { if (b >= n.startBeat && b < n.startBeat + n.durBeats) due = n; });
          live.textContent = due ? (due.solfa || "") + (due.octaveMark || "") : "·";
          small.textContent = "sing!";
        }
        live.appendChild(small);
      }, 100);
      prTake.stopAt = setTimeout(stopPracticeTake, (leadIn + PR.sliceSeconds(slice, r.tempo, speed) + PR.TAIL_SEC) * 1000);
    }).catch(function (err) {
      // Said by cause, with the way to allow it, as Sing it and the recorder say it (assets/recorder.js).
      if (at === epoch && !prTake.cancelled) $("pr-status").textContent = window.NfRecorder ? window.NfRecorder.micProblem(err) : "Allow the microphone for this site to record a take, then try again.";
    });
  });
  /** Ends the take; it is marked unless it was cancelled. */
  function stopPracticeTake() {
    if (prTake.timer) clearInterval(prTake.timer);
    if (prTake.stopAt) clearTimeout(prTake.stopAt);
    prTake.timer = null; prTake.stopAt = null;
    hide($("pr-live")); hide($("pr-stop")); show($("pr-sing"));
    var rec = prTake.recorder; prTake.recorder = null;
    if (rec && rec.state !== "inactive") { if (!prTake.cancelled) $("pr-status").textContent = "Marking your take…"; rec.stop(); }
    else if (prTake.stream) prTake.stream.getTracks().forEach(function (t) { t.stop(); });
    prTake.stream = null;
    if (prTake.ctx) { prTake.ctx.close().catch(function () {}); prTake.ctx = null; }
  }
  /** Closing the view or signing out mid-take: the microphone is released and nothing is sent. */
  function cancelPracticeTake() {
    prTake.cancelled = true;
    stopPracticeTake();
    $("pr-status").textContent = "";
  }
  $("pr-stop").addEventListener("click", stopPracticeTake);
  $("pr-again").addEventListener("click", function () { hide($("pr-result")); $("pr-sing").click(); });
  function gradePractice(blob, name, slice, target) {
    var at = epoch, part = practice.part, range = practice.range;
    var form = new FormData();
    form.append("audio", blob, name);
    form.append("target", JSON.stringify(target));
    // The sheet and part sung, so the server can spend the week's free Learn my part session on the right sheet.
    var sheetId = resultSheetId();
    if (sheetId) form.append("transcriptionId", sheetId);
    form.append("part", part);
    request("/api/transcriptions/grade", { method: "POST", form: form }).then(function (g) {
      if (at !== epoch) return;
      loadAccount(); // a free session spent here shows as spent everywhere at once
      $("pr-status").textContent = "";
      track("Practice take marked", String(g.score));
      // Marks belong to the part and bars they were sung against; a change meanwhile drops them (the prizes still told).
      if (practice.part !== part || practice.range !== range) { sayTakePrizes(g); return; }
      practice.marks = PR.marksByNote(g, slice);
      $("pr-score").textContent = g.score;
      $("pr-score").style.color = g.score >= 80 ? "var(--success-text)" : g.score >= 50 ? "var(--ink)" : "var(--danger-text)";
      $("pr-summary").textContent = g.summary + (g.octaveShift ? " Sung " + (g.octaveShift > 0 ? "an octave up" : "an octave down") + " — that's fine." : "");
      renderPractice();
      show($("pr-result"));
      sayTakePrizes(g);
    }).catch(function (err) { if (at === epoch) $("pr-status").textContent = "Could not mark the take: " + (err.message || "please try again."); });
  }

  // ── Transpose for my choir ───────────────────────────────────────────────
  function renderTranspose() {
    var r = current.result, n = current.semitones || 0;
    $("tr-value").textContent = n > 0 ? "+" + n : String(n);
    $("tr-key").textContent = n === 0 ? r.key : r.key + " → " + C.shiftKeyName(r.key, n);
    // While a shift is on its way the button stays as it is, and so do the arrows.
    $("tr-apply").disabled = n === 0 || transposing;
    $("tr-down").disabled = $("tr-up").disabled = transposing;
    $("tr-apply").textContent = transposing ? "Transposing…" : n === 0 ? "Choose a shift" : "Transpose to " + C.shiftKeyName(r.key, n);
    var table = $("ranges"); table.innerHTML = "";
    C.rangeReport(r.notes || [], isPro() ? r.parts : null, n).forEach(function (row) {
      var tr = document.createElement("tr");
      var a = document.createElement("td"); a.textContent = row.voice;
      var b = document.createElement("td"); b.textContent = C.pitchName(row.low) + " – " + C.pitchName(row.high);
      var c = document.createElement("td");
      c.className = row.status === "ok" ? "ok" : row.overBy > 2 ? "bad" : "warn";
      c.textContent = row.status === "ok" ? "comfortable" : row.status === "wide" ? "too wide" : row.overBy + (row.overBy === 1 ? " semitone" : " semitones") + " too " + row.status;
      tr.appendChild(a); tr.appendChild(b); tr.appendChild(c); table.appendChild(tr);
    });
    // On a sheet with backing, said before applying: the band cannot move with the notes (board o-backing O3). Not when
    // the shift chosen takes the sheet back to the song's own key, nor once it already sits out (the strip says so).
    var moved = current.transposedBy || 0, state = backingState();
    var warn = (state === "on" || state === "out") && (n === 0 ? moved === 0 : moved + n !== 0);
    (warn ? show : hide)($("tr-backing-note"));
    renderBacking();
  }
  $("tr-down").addEventListener("click", function () { if (!current || transposing) return; current.semitones = Math.max(-12, (current.semitones || 0) - 1); renderTranspose(); });
  $("tr-up").addEventListener("click", function () { if (!current || transposing) return; current.semitones = Math.min(12, (current.semitones || 0) + 1); renderTranspose(); });
  $("tr-apply").addEventListener("click", function () { if (current) transposeBy(current.semitones || 0, false); });
  /**
   * Moves the sheet by `n` semitones: the saved sheet on the server, a fresh one through the stateless call. `toSong` is
   * the backing strip's "Back to <key>": the band comes on again with the sheet, at the balance it had.
   */
  function transposeBy(n, toSong) {
    if (!current || !current.result || !n || transposing) return;
    var r = current.result, owner = current, at = epoch;
    transposing = true;
    renderTranspose();
    var req = current.savedId
      ? request("/api/library/" + current.savedId + "/transpose", { method: "POST", body: { semitones: n } })
      : request("/api/transcriptions/transpose", { method: "POST", body: { key: r.key, semitones: n, notes: r.notes, musicXml: r.musicXml, parts: r.parts || null, partsMusicXml: r.partsMusicXml || null, chords: r.chords || null } });
    track(toSong ? "Transposed back to the song's key" : "Transposed");
    req.then(function (moved) {
      if (at !== epoch) return; // signed out meanwhile
      transposing = false;
      if (current !== owner) { if (current && current.result) renderTranspose(); return; } // another sheet opened meanwhile
      current.semitones = 0;
      // How far the sheet now sits from the key it was heard in: the saved sheet's own count when the API sends it,
      // else counted here (a fresh sheet moved and not yet saved counts too).
      current.transposedBy = current.savedId && moved && typeof moved.transposedBy === "number" ? moved.transposedBy : (current.transposedBy || 0) + n;
      if (toSong) setBackingPrefs({ on: true });
      var next = Object.assign({}, r, {
        key: moved.key, notes: moved.notes || [], musicXml: moved.musicXml || "",
        parts: moved.parts || null, partsMusicXml: moved.partsMusicXml || "", chords: moved.chords || null,
        solfaLines: C.renderLines(moved.notes || [], C.keyHeader(moved.key), r.timeSignature)
      });
      current.result = next;
      $("sheet-parts").innerHTML = "";
      showResult(next);
    }).catch(function (err) {
      if (at !== epoch) return;
      transposing = false;
      if (current && current.result) renderTranspose();
      alertIn($("app-alert"), "danger", "Could not transpose: " + (err.message || err));
    });
  }

  // ── Move the bar line (assets/bar-line.js): free for everyone, as the key, tempo and meter are. No note changes: every
  // note, part note and chord moves by the same beats (or the bar holds more or fewer of them), and the solfa, the staff
  // and the PDF are barred again from those notes. A saved or filed sheet keeps it (PUT /api/library/{id}/bar-line, which
  // moves the stored beat clock the same way); a fresh result carries it to Save, as its other edits do.
  var barMoving = false;
  function renderBarLine() {
    var B = window.NfBarLine;
    if (!B || !current || !current.result) return;
    var r = current.result, ts = r.timeSignature || "4/4";
    $("bl-now").textContent = ts + " · " + B.describe(r.notes || [], ts);
    $("barline-section").querySelectorAll("[data-later]").forEach(function (b) { b.disabled = barMoving; });
    var meters = $("bl-meters"), list = B.METERS.indexOf(ts) < 0 ? B.METERS.concat([ts]) : B.METERS;
    meters.innerHTML = "";
    list.forEach(function (m) {
      var b = document.createElement("button");
      b.type = "button"; b.textContent = m; b.disabled = barMoving;
      b.setAttribute("aria-pressed", m === ts ? "true" : "false");
      b.addEventListener("click", function () { if (m !== ts) moveBarLine(0, m); });
      meters.appendChild(b);
    });
  }
  $("barline-section").querySelectorAll("[data-later]").forEach(function (b) {
    b.addEventListener("click", function () { moveBarLine(Number(b.getAttribute("data-later")), null); });
  });
  /** The bar line `later` beats later (negative: earlier), or the sheet in `meter`: shown at once, then kept. */
  function moveBarLine(later, meter) {
    var B = window.NfBarLine, X = window.NfMusicXml;
    if (!B || !X || !current || !current.result || barMoving || songCut()) return;
    var r = current.result, owner = current, at = epoch;
    var out = B.apply({ notes: r.notes || [], timeSignature: r.timeSignature, tempo: r.tempo, parts: r.parts, chords: r.chords,
      beatOriginSec: r.beatOriginSec, beatTimesSec: r.beatTimesSec }, later, meter);
    if (!out.changed) { renderBarLine(); return; }
    var same = (r.notes || []).map(function (n, i) { return i; }), withParts = P.hasParts(r);
    var musicXml = X.build(out.notes, r.key, out.timeSignature, r.tempo, staffWords(current.lyrics, out.notes, r.notes || [], r.musicXml, same)) || r.musicXml;
    var partsXml = withParts ? X.buildParts(out.parts, r.key, out.timeSignature, r.tempo) || "" : r.partsMusicXml;
    track("Moved bar line", meter ? "to " + out.timeSignature : (later > 0 ? "later " : "earlier ") + B.beats(Math.abs(later)));
    // A doh or hymnbook answer after this would bring back the notes as heard, the bar line with them; an earlier
    // fix's Undo the same. They are not offered again on this sheet.
    current.dohAnswered = true; current.hymnAnswered = true; current.fixUndo = [];
    current.result = Object.assign({}, r, {
      notes: out.notes, timeSignature: out.timeSignature, parts: out.parts, chords: out.chords,
      beatOriginSec: out.beatOriginSec, beatTimesSec: out.beatTimesSec, musicXml: musicXml, partsMusicXml: partsXml,
      solfaLines: C.renderLines(out.notes, C.keyHeader(r.key), out.timeSignature)
    });
    $("sheet-parts").innerHTML = "";
    showResult(current.result);
    var id = resultSheetId();
    if (!id) return; // an example: on this page only
    barMoving = true; renderBarLine();
    request("/api/library/" + id + "/bar-line", { method: "PUT", body: {
      timeSignature: out.timeSignature, moveBeats: out.move, musicXml: musicXml, partsMusicXml: withParts ? partsXml || null : null
    } }).then(function () {
      if (at !== epoch) return;
      barMoving = false; libraryCache = null;
      if (current === owner) renderBarLine();
    }).catch(function (err) {
      if (at !== epoch) return;
      barMoving = false;
      if (current !== owner) return;
      // A saved sheet goes back to where it was; a fresh result keeps the move on the page, and Save keeps it.
      if (current.savedId === id) { current.result = r; $("sheet-parts").innerHTML = ""; showResult(r); }
      else renderBarLine();
      alertIn($("app-alert"), "danger", "Could not move the bar line: " + (err.message || err));
    });
  }

  // ── The weak-result card (assets/weak-result.js): a sheet that did not come out clearly says what in the recording held
  // it back and how to fix it: Pro's Fix a note and Trim for a free account, a member's own tools, tips for a cleaner one.
  // Signed-in accounts only (never a visitor's preview, a choir's shared sheet or a hymnbook version), once the plan is known.
  var weakNow = null;

  /** The weak-result card is not shown: the sheet comes first (owner's call, 7 Dec 2026). */
  function renderWeak() { weakNow = null; hide($("r-weak")); }
  $("weak-pro").addEventListener("click", function () {
    track("Weak result: Pro tapped", weakNow ? weakNow.cause : null);
    openUpgrade("locked", "Fix every wrong note and trim the recording to the clean part with Pro.");
  });
  $("weak-trim-btn").addEventListener("click", function () {
    track("Weak result: Trim", weakNow ? weakNow.cause : null);
    if (window.NfTrim) window.NfTrim.open(current);
  });
  $("weak-fix").addEventListener("click", function () { track("Weak result: Fix a note", weakNow ? weakNow.cause : null); openTool("fix-section", $("weak-fix")); });
  $("weak-tips-btn").addEventListener("click", function () {
    var list = $("weak-tips"), open = list.classList.contains("hidden");
    open ? show(list) : hide(list);
    $("weak-tips-btn").setAttribute("aria-expanded", open ? "true" : "false");
    if (open) track("Weak result: tips", weakNow ? weakNow.cause : null);
  });

  // ── Fix a note, said in words (assets/sheet-edit.js; the staff written again by assets/musicxml.js) ──
  var fixing = false;
  /**
   * The words under a staff written here from `notes`: the sheet's own lyrics (the Lyrics box, as the owner left
   * them) laid one syllable a note as the solfa grid lays them; with none, the old staff's words kept with their
   * notes (`from`: each new note's index in `before`), as before.
   */
  function staffWords(lyrics, notes, before, oldXml, from) {
    var X = window.NfMusicXml;
    var own = X.lyricWords(notes, lyrics);
    if (own) return own;
    var words = X.wordsFor(before, oldXml);
    return words && from.map(function (k) { return words[k]; });
  }
  /**
   * Makes the change typed and shows the sheet with it: the notes, their solfa, and a staff written from those
   * notes. A saved sheet keeps it (its notes and that staff, PUT /api/library/{id}/notes); a fresh one carries it to
   * Save. Each change can be undone, newest first.
   */
  /** A correction as a request (from the typed words or a tap), made, kept and remembered. */
  function applyFixRequest(req) {
    if (!current || !current.result || fixing) return;
    if (!isPro()) { openTool("fix-section"); return; } // the lock: fixing notes is Pro's
    var r = current.result, before = r.notes || [];
    var out = window.NfSheetEdit.apply(before, r.key, r.timeSignature, req);
    if (out.error) { $("fix-said").textContent = out.error; track("Fix a note: not followed"); return; }
    var X = window.NfMusicXml;
    var next = Object.assign({}, r, {
      notes: out.notes,
      musicXml: X.build(out.notes, r.key, r.timeSignature, r.tempo, staffWords(current.lyrics, out.notes, before, r.musicXml, out.from)) || r.musicXml,
      solfaLines: C.renderLines(out.notes, C.keyHeader(r.key), r.timeSignature)
    });
    // Remembered for this hymn, so the same fix is made for free next time (assets/note-fixes.js).
    if (r.hymn && r.hymn.slug && window.NfNoteFixes) window.NfNoteFixes.changed(before, out.notes).forEach(function (c) { window.NfNoteFixes.remember(r.hymn.slug, c); });
    var beforeResult = r;
    keepFix(next, out.said, function () {
      (current.fixUndo = current.fixUndo || []).push({ result: beforeResult, said: out.said });
      $("fix-text").value = "";
    });
    track("Fixed a note");
    firstRunStep("corrected a note");
  }
  // ── Review the unsure notes ──────────────────────────────────────────────
  // After a transcription, the flagged notes one at a time, each played on the piano (assets/review-unsure.js):
  // listen, say it sounds right, or fix it there and then. The memory is per sheet, so a note fixed between
  // steps drops out and is never offered again, and a note already passed is not offered again.
  var reviewState = null, reviewFor = null, reviewCtx = null;
  function playReviewNote(note, tempo) {
    if (!note) return;
    try {
      reviewCtx = reviewCtx || new (window.AudioContext || window.webkitAudioContext)();
      if (reviewCtx.state === "suspended") reviewCtx.resume().catch(function () {});
      var out = C.createPianoOutput(reviewCtx), beat = 60 / (tempo || 100);
      var dur = Math.max(0.4, (note.durBeats || 1) * beat);
      C.loadPiano(reviewCtx).then(function () {
        C.pianoNote(reviewCtx, out, note.pitchMidi, dur, reviewCtx.currentTime + 0.05, 0.9);
      }, function () { /* no piano: the Play button stays */ });
    } catch (e) { /* this browser cannot play audio */ }
  }
  /** Nor the "check the notes we are least sure about" steps (owner's call, 7 Dec 2026). */
  function renderReview() { hide($("r-review")); }
  $("review-play").addEventListener("click", function () {
    if (!current || !current.result || !reviewState || reviewState.current < 0) return;
    playReviewNote(current.result.notes[reviewState.current], current.result.tempo);
    track("Review unsure: replayed");
  });
  $("review-ok").addEventListener("click", function () {
    if (!current || !current.result || !reviewState || reviewState.current < 0) return;
    window.NfReviewUnsure.pass(reviewState, current.result.notes[reviewState.current]);
    track("Review unsure: sounds right");
    renderReview(current.result);
  });
  $("review-fix").addEventListener("click", function () {
    if (!current || !current.result || !reviewState || reviewState.current < 0) return;
    track("Review unsure: fix");
    selectFixNote(reviewState.current);
    if (isPro()) openTool("fix-section");
  });
  $("review-skip").addEventListener("click", function () {
    if (!current || !current.result || !reviewState) return;
    window.NfReviewUnsure.flagged(current.result.notes || []).forEach(function (i) { window.NfReviewUnsure.pass(reviewState, current.result.notes[i]); });
    track("Review unsure: skipped");
    hide($("r-review"));
  });

  function fixNote(text) {
    if (!current || !current.result || fixing) return;
    if (!isPro()) { openTool("fix-section"); return; } // the lock: fixing notes is Pro's
    var parsed = window.NfSheetEdit.read(text);
    if (!parsed.ok) { $("fix-said").textContent = parsed.error; track("Fix a note: not followed"); return; }
    applyFixRequest(parsed);
  }
  function keepFix(next, said, done) {
    var owner = current, at = epoch;
    fixing = true; $("fix-apply").disabled = true; $("fix-undo").disabled = true;
    var kept = current.savedId
      ? request("/api/library/" + current.savedId + "/notes", { method: "PUT", body: { notes: next.notes, musicXml: next.musicXml } })
      : Promise.resolve();
    kept.then(function () {
      if (at !== epoch || current !== owner) return;
      done();
      // A sheet corrected by hand is not asked which doh or which hymn it is: either answer would undo the correction.
      current.dohAnswered = true; current.hymnAnswered = true;
      current.result = next;
      showResult(next);
      $("fix-said").textContent = said;
    }).catch(function (err) {
      if (at !== epoch) return;
      $("fix-said").textContent = "Could not keep that change: " + (err.message || err);
    }).finally(function () { fixing = false; $("fix-apply").disabled = false; $("fix-undo").disabled = false; });
  }
  function renderFixUndo() {
    var any = !!(current && current.fixUndo && current.fixUndo.length);
    (any ? show : hide)($("fix-undo"));
    if (!any) $("fix-said").textContent = "";
  }
  // ── One tap to fix a note ─────────────────────────────────────────────────
  // The sheet's notes as buttons, then the twelve syllables: tap the note, tap the syllable it should be.
  // A note the engine is least sure about (confidence below the badge's cut, assets/note-fixes.js) is marked,
  // and the guide above the row says to check those first.
  var fixPicked = -1; // index into current.result.notes, or -1 when none is picked
  function fixPlace(i) {
    var notes = (current && current.result && current.result.notes) || [];
    var order = notes.map(function (_, k) { return k; }).sort(function (a, b) { return notes[a].startBeat - notes[b].startBeat; });
    return order.indexOf(i) + 1;
  }
  function selectFixNote(i) {
    if (!current || !current.result) return;
    if (!isPro()) { openTool("fix-section"); return; } // the lock: fixing notes is Pro's
    fixPicked = i;
    renderFixPicker();
    var n = (current.result.notes || [])[i];
    if (n) $("fix-said").textContent = "Note " + (i + 1) + " (" + (n.solfa || "") + (n.octaveMark || "") + "): tap the syllable it should be.";
  }
  function renderFixPicker() {
    var box = $("fix-notes"), pick = $("fix-pick"), guide = $("fix-guide");
    if (!box || !pick || !guide) return;
    var notes = (current && current.result && current.result.notes) || [];
    box.innerHTML = ""; pick.innerHTML = "";
    var anyUnsure = false;
    notes.forEach(function (n, i) {
      var unsure = !!(window.NfNoteFixes && window.NfNoteFixes.isUnsure(n));
      if (unsure) anyUnsure = true;
      var b = document.createElement("button");
      b.type = "button";
      b.className = "fix-note" + (unsure ? " unsure" : "") + (i === fixPicked ? " picked" : "");
      b.textContent = (n.solfa || "") + (n.octaveMark || "");
      b.setAttribute("aria-label", "Note " + (i + 1) + ": " + (n.solfa || "") + (n.octaveMark || "") + (unsure ? ", least sure" : ""));
      b.addEventListener("click", function () { selectFixNote(i); });
      box.appendChild(b);
    });
    guide.hidden = !anyUnsure;
    if (fixPicked < 0 || fixPicked >= notes.length) { fixPicked = -1; hide(pick); return; }
    show(pick);
    (window.NfNoteFixes ? window.NfNoteFixes.SYLLABLES : []).forEach(function (syl) {
      var b = document.createElement("button");
      b.type = "button"; b.className = "fix-syl"; b.textContent = syl;
      b.setAttribute("aria-label", "Change the selected note to " + syl);
      b.addEventListener("click", function () {
        applyFixRequest({ target: { place: fixPlace(fixPicked) }, change: { to: { syl: syl, marks: null } } });
      });
      pick.appendChild(b);
    });
  }
  $("fix-form").addEventListener("submit", function (e) { e.preventDefault(); fixNote($("fix-text").value); });
  $("fix-undo").addEventListener("click", function () {
    if (!current || !current.fixUndo || !current.fixUndo.length || fixing) return;
    if (!isPro()) { openTool("fix-section"); return; }
    var last = current.fixUndo[current.fixUndo.length - 1];
    keepFix(last.result, "Undone: " + last.said.charAt(0).toLowerCase() + last.said.slice(1), function () { current.fixUndo.pop(); });
    track("Undid a note fix");
  });

  // ── One screen at a time: focus mode, the framed sheet, the tools in pop-ups ──
  /** Restarts the one-off entrance on an element that is shown again (CSS .rise, reduced-motion aware). */
  function rise(el) { el.classList.remove("rise"); void el.offsetWidth; el.classList.add("rise"); }
  // While a job runs or a sheet is showing, the greeting and the studio fold away: the work is the page.
  function syncFocus() {
    var on = !$("progress").classList.contains("hidden") || !$("result").classList.contains("hidden") || !$("hidden-ready").classList.contains("hidden");
    document.body.classList.toggle("is-focus", on);
  }
  new MutationObserver(syncFocus).observe($("progress"), { attributes: true, attributeFilter: ["class"] });
  new MutationObserver(syncFocus).observe($("result"), { attributes: true, attributeFilter: ["class"] });
  new MutationObserver(syncFocus).observe($("hidden-ready"), { attributes: true, attributeFilter: ["class"] });
  /** Back to the studio for another one. The sheet is kept in the library (or is the guest's preview). */
  function newTranscription() {
    if (follow) return; // a job still running keeps its card
    if (current && current.kind === "example") track("Sample hymn: transcribe own");
    resultReturnView = null; rememberJob(null);
    closeTool(); closeFull();
    hide($("result")); hide($("progress"));
    window.scrollTo({ top: 0, behavior: glide() });
    track("New transcription");
  }
  $("r-new").addEventListener("click", newTranscription);
  document.querySelectorAll(".nav-new").forEach(function (b) {
    b.addEventListener("click", function () { if (!$("result").classList.contains("hidden")) newTranscription(); });
  });

  // The sheet full screen: a long song reads top to bottom without the page around it.
  function openFull() {
    $("sheet-stage").classList.add("is-full"); document.body.classList.add("sheet-full");
    $("r-expand").setAttribute("aria-pressed", "true"); $("r-collapse").focus();
    track("Sheet full screen");
  }
  function closeFull() {
    if (!$("sheet-stage").classList.contains("is-full")) return;
    $("sheet-stage").classList.remove("is-full"); document.body.classList.remove("sheet-full");
    $("r-expand").setAttribute("aria-pressed", "false"); $("r-expand").focus();
  }
  $("r-expand").addEventListener("click", function () { $("sheet-stage").classList.contains("is-full") ? closeFull() : openFull(); });
  $("r-collapse").addEventListener("click", closeFull);

  // The tools, one at a time. A tool's panel is moved into the pop-up and back again, so everything
  // already wired to it (ids, handlers, state) keeps working unchanged.
  var TOOL_LOCKS = {
    harmony: ["Alto, tenor and bass, with Pro", "Pro writes all four parts under your tune the way a hymn arranger would, ready for your choir to rehearse."],
    sing: ["Sing it, with Pro", "Sing your part into the microphone and see every note come back marked: in tune, close, or off."],
    "kit-section": ["The rehearsal kit is Pro", "All four parts, a practice track for every voice to send on WhatsApp, the lead sheet and the parts PDF, and one link where each singer learns their part."],
    "trim-section": ["Trim the recording to the clean part with Pro", "Pick where the good part starts and ends, and just that part is transcribed again. No coughs, no count-in, no need to sing it twice."],
    // Every way of fixing notes by hand is Pro's, a visitor's preview included (the API refuses PRO_REQUIRED_FIX_NOTES).
    "groove-section": ["Practice grooves are Pro", "A drum loop made for your sheet, in its own tempo and bars, played under it while you rehearse."],
    "fix-section": ["Fixing notes is Pro", "Correct any wrong note, by tapping it or in words, and trim the recording to its clean part with Pro."]
  };
  var openToolId = null, toolReturn = null;
  function openTool(id, opener) {
    var panel = $(id); if (!panel) return;
    closeTool();
    openToolId = id; toolReturn = opener || null;
    $("tool-body").appendChild(panel);
    // The one free four-part harmony opens the real tool, not the locked preview.
    var locked = !!TOOL_LOCKS[id] && (!guest || id === "fix-section") && !isPro() && !(id === "harmony" && (freeHarmonyLeft() || songUnlocked() || freeTakeParts())) && !(id === "sing" && learnMyPartTaste()) &&
      !(id === "kit-section" && songUnlocked()) && !(id === "trim-section" && songTrimOpen());
    // A practice groove: locked only once the music API says so (one free try, then Pro; switched off it says so inside).
    if (id === "groove-section") locked = grooveLockedNow();
    $("tool-modal").querySelector(".tool-card").classList.toggle("is-locked", locked);
    if (locked) { $("tool-lock-title").textContent = TOOL_LOCKS[id][0]; $("tool-lock-text").textContent = TOOL_LOCKS[id][1]; show($("tool-lock")); }
    else hide($("tool-lock"));
    var h = panel.querySelector("h2");
    $("tool-modal").setAttribute("aria-label", h ? h.textContent.replace(/\s*Pro\s*$/, "").trim() : "Tool");
    show($("tool-modal"));
    if (id === "practice") enterPractice();
    if (id === "kit-section" && !locked) openKit();
    if (id === "trim-section" && !locked) openTrim();
    if (id === "groove-section") locked ? track("Groove: locked") : renderGroove();
    var first = locked ? $("tool-unlock") : panel.querySelector("button:not([disabled]), input, select, textarea");
    (first || $("tool-close")).focus();
    track("Tool: " + id + (locked ? " (locked)" : ""));
  }
  function closeTool() {
    if (!openToolId) return;
    if (openToolId === "practice") leavePractice();
    if (openToolId === "kit-section" && window.NfRehearsalKit) window.NfRehearsalKit.leave();
    if (openToolId === "trim-section" && window.NfTrimView) window.NfTrimView.leave();
    var panel = $(openToolId);
    if (panel) $("tool-dock").appendChild(panel);
    openToolId = null;
    hide($("tool-modal"));
    if (toolReturn && toolReturn.focus) toolReturn.focus();
    toolReturn = null;
  }
  document.querySelectorAll(".result-actions .act[data-tool]").forEach(function (b) {
    b.addEventListener("click", function () {
      var id = b.getAttribute("data-tool");
      // "Four parts" on a sheet that has them goes to the parts; the pop-up is only for writing them.
      if (id === "harmony" && current && P.action(current.result) === "show") { revealParts(); return; }
      // The parts, the kit and Trim come with the song: on a cut sheet, Unlock this song.
      // The free take's four parts are the exception: written under its free part, to read.
      if (songCut() && ((id === "harmony" && !freeTakeParts()) || id === "kit-section" || id === "trim-section" || id === "practice" || id === "sing")) { startUnlock(); return; }
      if ((id === "practice" || id === "rehearse") && playLocked() && !learnMyPartTaste()) {
        // The week's free session is spent on this sheet: say when it comes back, not just that it is Pro's.
        if (!isPro() && current && current.proFeatures === false && sub && !sub.freeLearnMyPartAvailable) {
          closeTool(); closeFull(); track("Tapped locked practice");
          openUpgrade("locked", "Your free Learn my part session this week is used. It comes back " + (window.NfFreeWeek ? window.NfFreeWeek.free(sub).back : "Friday 17:00 UTC") + ", or go Pro to practise every sheet.");
        } else pitchLocked();
        return;
      }
      openTool(id, b);
    });
  });
  $("tool-close").addEventListener("click", closeTool);
  $("tool-modal").addEventListener("click", function (e) { if (e.target === $("tool-modal")) closeTool(); });
  $("tool-unlock").addEventListener("click", function () {
    var fixing = openToolId === "fix-section";
    closeTool();
    if (fixing) { track("Fix a note: Pro tapped"); pitchPro(); return; } // a visitor is asked to sign up first
    openUpgrade();
  });
  $("r-play-locked-go").addEventListener("click", pitchLocked);
  document.addEventListener("keydown", function (e) {
    if (e.key !== "Escape") return;
    if (openToolId) { closeTool(); return; }
    closeFull();
  });

  /**
   * The browser's Back (assets/back.js): the result, a tool, the full-screen sheet and the plans dialog each close
   * with it instead of leaving /app. Watched rather than wired into every opener, so none can forget it; a layer
   * closed on screen is marked done and its history entry is stepped over by the next Back.
   */
  var resultReturnView = null;
  function backLayer(el, isOpen, close) {
    if (!window.NfBack) return;
    var layer = null;
    new MutationObserver(function () {
      if (isOpen() && !layer) {
        layer = NfBack.push(function () { layer = null; close(); });
      } else if (!isOpen() && layer) {
        NfBack.done(layer); layer = null;
      }
    }).observe(el, { attributes: true, attributeFilter: ["class"] });
  }
  backLayer($("result"), function () { return !$("result").classList.contains("hidden"); }, function () {
    var back = resultReturnView; resultReturnView = null;
    newTranscription();
    if (back && back !== "transcribe") setView(back); // opened from the Library: back to it
  });
  backLayer($("tool-modal"), function () { return !!openToolId; }, closeTool);
  backLayer($("sheet-stage"), function () { return $("sheet-stage").classList.contains("is-full"); }, closeFull);
  backLayer($("upgrade-panel"), function () { return !$("upgrade-panel").classList.contains("hidden"); }, function () { hide($("upgrade-panel")); });
  // An upload or a take still in the air is lost with the page: the browser asks first.
  window.addEventListener("beforeunload", function (e) {
    if (uploadsInFlight > 0 || document.body.classList.contains("is-recording")) { e.preventDefault(); e.returnValue = ""; }
  });
  /**
   * A tool shows in the row only when its panel applies to this sheet (the result logic hides the rest).
   * "Four parts" always applies: it writes the parts, or shows the ones the sheet has.
   */
  function syncActions() {
    document.querySelectorAll(".result-actions .act[data-tool]").forEach(function (b) {
      var id = b.getAttribute("data-tool"), panel = $(id);
      var showsParts = id === "harmony" && !!current && P.action(current.result) === "show";
      b.hidden = !showsParts && (!panel || panel.classList.contains("hidden"));
      // Named by what it does: it writes the parts, or opens the ones the sheet has.
      if (id === "harmony") b.querySelector("span").textContent = showsParts ? "See parts" : "Add parts";
      // Learn my part and Slow & loop play the sheet: locked with it (playLocked), except the week's free session.
      if (id === "practice" || id === "rehearse") {
        var locked = playLocked() && !learnMyPartTaste();
        b.classList.toggle("act-pro", locked);
        var lock = b.querySelector(".act-lock");
        if (lock) lock.classList.toggle("hidden", !locked);
      }
      // The rehearsal kit and Trim are Pro's; the kit a song unlocked with a credit too, and Trim while its one is unused.
      if (id === "kit-section") b.classList.toggle("act-pro", !songUnlocked());
      if (id === "trim-section") b.classList.toggle("act-pro", !songTrimOpen());
      if (id === "groove-section") {
        var gLocked = grooveLockedNow();
        b.classList.toggle("act-pro", gLocked);
        b.querySelector(".act-lock").classList.toggle("hidden", !gLocked);
      }
      // Mark my singing is Pro's, except the week's free session on the weekly free sheet.
      if (id === "sing") {
        var locked = !isPro() && !learnMyPartTaste();
        b.classList.toggle("act-pro", locked);
        var lock = b.querySelector(".act-lock");
        if (lock) lock.classList.toggle("hidden", !locked);
      }
    });
    label($("play"), playLocked() ? "lock" : "play", "Play");
    $("play").setAttribute("aria-label", playLocked() ? "Play (Pro)" : "Play");
    playLocked() && !songCut() ? show($("r-play-locked")) : hide($("r-play-locked"));
  }
  /** A Pro-only action, from anywhere: close the pop-up and open the plans (a guest is asked to sign up first). */
  function pitchPro() {
    closeTool(); closeFull();
    if (guest) { openAuth("register"); return; }
    openUpgrade();
  }

  // ── Pro, under the sheet: one row, in this song's own words (board m-ux-medium W2e) ────
  // It used to be a card taller than the sheet, with a second blue button; Play is now the result's one filled button,
  // and a free preview of a longer song still says how much is locked.
  function renderUnlock(result) {
    var dur = result.songDurationSec || 0, heard = 60;
    var cut = !!result.truncated && dur > heard;
    if (cut) {
      // The row below says what is locked, so the long notice above the sheet becomes one chip.
      hide($("r-truncated"));
      var chip = document.createElement("span"); chip.className = "chip chip-preview";
      chip.textContent = "Preview · 1:00 of " + formatSec(dur);
      $("r-chips").appendChild(chip);
      $("r-unlock-title").textContent = "The rest of this song with Pro";
      $("r-unlock-lead").textContent = formatSec(dur - heard) + " more of it, with alto, tenor and bass and no watermark";
    } else {
      $("r-unlock-title").textContent = "More with Pro";
      $("r-unlock-lead").textContent = "Alto, tenor and bass, Sing it, downloads with no watermark";
    }
  }
  $("r-upgrade").addEventListener("click", function () { track("Pro row"); openUpgrade(); });

  // ── Unlock this song (pay per song): one bar under a cut sheet's last note ──────────────────────────────────────
  // The free part says how much more there is; a locked take shows the bar alone, with its title and length. A song
  // credit unlocks it at once; with none, the one song (and the five-song pack beside it) are bought for it, the
  // checkout naming the job so the payment unlocks it. Pro is the quieter way beside it.
  var unlockShownFor = null;
  function unlockJob() { return current ? current.jobId || current.unlockJobId || null : null; }
  function renderSongBar() {
    var A = window.NfSongAccess, bar = $("r-unlock"), cut = songCut();
    $("result").classList.toggle("is-song-locked", cut && songState() === "locked");
    if (!cut || !A) { hide(bar); return; }
    var a = current.access, total = (a.freeSeconds || 0) + (a.hiddenSeconds || 0);
    var locked = songState() === "locked";
    $("unlock-head").textContent = locked
      ? ($("r-title").textContent || "Your recording") + (total >= 1 ? " · " + A.clock(total) : "")
      : "That's the first " + A.clock(a.freeSeconds) + (total >= 1 ? " of " + A.clock(total) : "");
    $("unlock-line").textContent = A.unlockLine(a);
    var credits = songCredits();
    $("unlock-note").textContent = credits > 0 ? "Uses 1 of your " + credits + " song" + (credits === 1 ? "" : "s") + " to unlock." : "";
    $("unlock-note").classList.remove("is-error");
    $("unlock-go").disabled = !unlockJob();
    show(bar);
    var key = unlockJob() || (current && current.savedId) || "";
    if (unlockShownFor !== key) { unlockShownFor = key; track("Unlock: shown", songState()); }
  }
  /** The tap: a credit when there is one, else the one song and the pack, bought for this job. */
  function startUnlock() {
    closeTool(); closeFull();
    var jobId = unlockJob();
    track("Unlock: tap", songCredits() > 0 ? "credit" : "buy");
    if (!jobId) { openUpgrade(); return; } // a sheet with no job behind it: Pro is the way
    if (songCredits() > 0) { spendCredit(jobId); return; }
    openUnlockPlans(jobId);
  }
  function spendCredit(jobId) {
    var btn = $("unlock-go"), was = btn.innerHTML, note = $("unlock-note");
    btn.disabled = true; btn.textContent = "Unlocking…";
    request("/api/transcriptions/jobs/" + encodeURIComponent(jobId) + "/unlock", { method: "POST" }).then(function (job) {
      track("Unlock: credit");
      sfx.play("saved");
      showToast("Unlocked: the whole song.");
      showUnlocked(jobId, job);
      refreshUsage();
    }, function (err) {
      // The credits were spent meanwhile (another tab, the phone): buy it instead.
      if (err && err.code === "BILLING_NO_SONG_CREDITS") { refreshUsage(); openUnlockPlans(jobId); return; }
      note.textContent = (err && err.message) || "That didn't go through. Check your connection and try again.";
      note.classList.add("is-error");
    }).then(function () { btn.disabled = false; btn.innerHTML = was; });
  }
  /**
   * The song unlocked: its sheet again, whole. `job` is the unlock's own answer when there is one; otherwise it is read.
   * A sheet opened from the Library is opened again from it.
   */
  function showUnlocked(jobId, job) {
    libraryCache = null;
    if (current && !current.jobId && current.unlockJobId === jobId && current.savedId) { openSaved(current.savedId); return; }
    if (!current || current.jobId !== jobId) { openJob(jobId); return; }
    var got = job && job.result ? Promise.resolve(job) : request("/api/transcriptions/jobs/" + encodeURIComponent(jobId) + "?backing=false");
    got.then(function (j) {
      if (!current || current.jobId !== jobId || !j || !j.result) return;
      current.result = j.result; current.proFeatures = j.proFeatures; current.access = j.access || null;
      showResult(j.result);
    }).catch(function () { /* the next open reads it whole */ });
  }
  /** The plans for this one song: the song chosen, the five-song pack beside it; the checkout carries the job. */
  function openUnlockPlans(jobId) {
    track("Opened plans", "unlock");
    track("Plans viewed", "app");
    $("upgrade-title-text").textContent = "Unlock this song";
    hide($("upgrade-reason"));
    var line = current && window.NfSongAccess ? window.NfSongAccess.unlockLine(current.access) : null;
    $("upgrade-lead").textContent = line ? line + ", yours for good." : "The whole song, its playback and the parts, yours for good.";
    show($("upgrade-lead"));
    $("upgrade-panel").classList.add("is-unlock");
    show($("upgrade-free")); hide($("upgrade-pro"));
    loadPlans($("upgrade-panel"), $("plans-standalone"), { single: true, unlockJobId: jobId });
  }
  $("unlock-go").addEventListener("click", startUnlock);
  $("unlock-pro").addEventListener("click", function () { track("Unlock: Pro instead"); openUpgrade(); });

  // ── How did it come out? Asked under every fresh transcription ──────────
  // One tap; "close" or "off" then asks what was off. The answer goes to the API as a "transcription"
  // verdict with the job id, so the engine's misses can be found again. Answered jobs are remembered on
  // this browser and not asked twice.
  var VERDICT_KEY = "nf.web.verdicts";
  function verdictsGiven() { try { return JSON.parse(localStorage.getItem(VERDICT_KEY) || "{}") || {}; } catch (e) { return {}; } }
  function rememberVerdict(jobId, verdict) {
    var all = verdictsGiven(); all[jobId] = verdict;
    var ids = Object.keys(all); if (ids.length > 200) delete all[ids[0]];
    try { localStorage.setItem(VERDICT_KEY, JSON.stringify(all)); } catch (e) { /* private mode */ }
  }
  /** The first week's practice card (first-week.js): what brings a new singer back is singing in that week. */
  function firstWeekDoneRaw() { try { return localStorage.getItem(window.NfFirstWeek.KEY); } catch (e) { return null; } }
  function renderFirstWeek() {
    var box = $("r-first-week"), fw = window.NfFirstWeek;
    var on = !!fw && fw.offer({
      userId: me && me.id, guest: guest, freshJob: !!(current && current.jobId && current.kind !== "library"),
      createdAt: me && (me.createdAtUtc || me.createdAt), doneRaw: firstWeekDoneRaw(),
    });
    if (!on) { hide(box); return; }
    $("first-week-title").textContent = fw.WORDS.title;
    $("first-week-body").textContent = fw.WORDS.body;
    $("first-week-go").textContent = fw.WORDS.action;
    if (box.classList.contains("hidden")) track("First week card: shown");
    show(box);
  }
  function firstWeekDone() {
    if (!window.NfFirstWeek || !me || !me.id) return;
    try { localStorage.setItem(window.NfFirstWeek.KEY, window.NfFirstWeek.done(window.NfFirstWeek.read(firstWeekDoneRaw()), me.id)); } catch (e) { /* private mode: hidden for this page */ }
    hide($("r-first-week"));
  }
  $("first-week-go").addEventListener("click", function () { track("First week card: practise"); firstWeekDone(); goView("practice"); });
  $("first-week-x").addEventListener("click", function () { track("First week card: hid"); firstWeekDone(); });

  var verdictPick = null, issuePick = null;
  function renderVerdict() {
    var box = $("r-verdict");
    // Only a fresh job of a signed-in account: a guest cannot send it, and a saved sheet was judged already.
    if (guest || !current || !current.jobId || current.kind === "library") { hide(box); return; }
    if (songCut() && songState() === "locked") { hide(box); return; } // nothing to judge until it is unlocked
    verdictPick = null; issuePick = null;
    $("verdict-more").hidden = true; $("verdict-note").value = ""; hide($("verdict-testimonial"));
    hide($("verdict-thanks"));
    box.querySelectorAll(".verdict, .issue").forEach(function (b) { b.setAttribute("aria-pressed", "false"); b.disabled = false; });
    var given = verdictsGiven()[current.jobId];
    if (given) {
      box.querySelector('.verdict[data-verdict="' + given + '"]').setAttribute("aria-pressed", "true");
      thankVerdict(given);
    }
    show(box);
  }
  function thankVerdict(v) {
    $("verdict-more").hidden = true;
    $("verdict-thanks").textContent = String(v) === "5"
      ? "Thank you — glad it came out right."
      : "Thank you. We use every one of these to make the next transcription better.";
    show($("verdict-thanks"));
    if (String(v) === "5") askTestimonial();
  }
  function sendVerdict() {
    if (!current || !current.jobId || !verdictPick) return;
    var jobId = current.jobId, v = verdictPick, issue = issuePick, note = $("verdict-note").value.trim();
    $("verdict-send").disabled = true;
    request("/api/feedback", { method: "POST", body: {
      kind: "transcription", rating: Number(v), category: v === "5" ? null : issue, message: note || null,
      jobId: jobId, client: "web", screen: "Result"
    } }).then(function () {
      rememberVerdict(jobId, v);
      track("Transcription verdict", (v === "5" ? "spot on" : v === "3" ? "close" : "off") + (issue ? " · " + issue : ""));
      if (current && current.jobId === jobId) thankVerdict(v);
    }).catch(function () {
      alertIn($("app-alert"), "danger", "Couldn't send that just now. Please try again in a moment.");
    }).finally(function () { $("verdict-send").disabled = false; });
  }
  document.querySelectorAll("#r-verdict .verdict").forEach(function (b) {
    b.addEventListener("click", function () {
      verdictPick = b.getAttribute("data-verdict");
      document.querySelectorAll("#r-verdict .verdict").forEach(function (o) { o.setAttribute("aria-pressed", String(o === b)); });
      hide($("verdict-thanks"));
      if (verdictPick === "5") { sendVerdict(); return; }
      $("verdict-more").hidden = false;
    });
  });
  document.querySelectorAll("#r-verdict .issue").forEach(function (b) {
    b.addEventListener("click", function () {
      issuePick = b.getAttribute("aria-pressed") === "true" ? null : b.getAttribute("data-issue");
      document.querySelectorAll("#r-verdict .issue").forEach(function (o) { o.setAttribute("aria-pressed", String(o.getAttribute("data-issue") === issuePick)); });
    });
  });
  $("verdict-send").addEventListener("click", sendVerdict);

  // ── May we quote you? After a "Spot on", one line for the wall ──────────
  // A "Spot on" is a yes; the quote is the testimonial, sent as a feedback message only when the person says so.
  // Asked once per job on this browser, never again once answered either way.
  var TESTIMONIAL_KEY = "nf.web.testimonials";
  function testimonialsGiven() { try { return JSON.parse(localStorage.getItem(TESTIMONIAL_KEY) || "{}") || {}; } catch (e) { return {}; } }
  function rememberTestimonial(jobId) {
    var all = testimonialsGiven(); all[jobId] = 1;
    var ids = Object.keys(all); if (ids.length > 200) delete all[ids[0]];
    try { localStorage.setItem(TESTIMONIAL_KEY, JSON.stringify(all)); } catch (e) { /* private mode */ }
  }
  function askTestimonial() {
    if (!current || !current.jobId || testimonialsGiven()[current.jobId]) return;
    $("verdict-quote").value = "";
    show($("verdict-testimonial"));
  }
  function sendTestimonial() {
    if (!current || !current.jobId) return;
    var jobId = current.jobId, quote = $("verdict-quote").value.trim();
    $("verdict-quote-yes").disabled = true;
    request("/api/feedback", { method: "POST", body: {
      kind: "feedback", category: "other",
      message: quote ? "Testimonial (may quote): " + quote : "Testimonial (may quote): spot on, no words added.",
      jobId: jobId, client: "web", screen: "Result"
    } }).then(function () {
      rememberTestimonial(jobId);
      track("Testimonial offered", "yes");
      if (current && current.jobId === jobId) { hide($("verdict-testimonial")); $("verdict-thanks").textContent = "Thank you. We may quote you."; show($("verdict-thanks")); }
    }).catch(function () {
      alertIn($("app-alert"), "danger", "Couldn't send that just now. Please try again in a moment.");
    }).finally(function () { $("verdict-quote-yes").disabled = false; });
  }
  $("verdict-quote-yes").addEventListener("click", sendTestimonial);
  $("verdict-quote-no").addEventListener("click", function () {
    if (current && current.jobId) rememberTestimonial(current.jobId);
    hide($("verdict-testimonial"));
  });

  // ── Save & share ─────────────────────────────────────────────────────────
  function renderSave() {
    if (current.savedId) { hide($("save-form")); show($("saved")); $("saved-title").textContent = current.title || ""; renderShare(); }
    else {
      show($("save-form")); hide($("saved"));
      var src = current.result.source || current.source;
      if (!$("save-title").value) $("save-title").value = current.filedTitle || (src ? (src.title + (src.artist ? " — " + src.artist : "")) : "My transcription");
      // Already filed (see readJob): Save replaces that copy with this one, edits and all.
      label($("save"), "save", current.filedId ? "Save changes" : "Save to my library");
    }
  }
  function renderShare() {
    if (current.shareToken) {
      $("share-url").value = "https://notefusion.studio/app/sheet/?s=" + encodeURIComponent(current.shareToken);
      show($("share-row")); show($("share-stop")); $("share").textContent = "Share a link";
    } else { hide($("share-row")); hide($("share-stop")); }
  }
  /**
   * Saves the sheet on screen. `auto` is the preview someone just signed up to keep: it is saved for
   * them, with a note saying so, rather than waiting for a Save press that most never made (one in
   * fifty-two previews was ever saved).
   */
  function saveCurrent(auto) {
    if (!current || !current.result || current.savedId || current.kind === "example") return;
    var r = current.result, btn = $("save"), was = btn.innerHTML;
    btn.disabled = true; btn.textContent = "Saving…";
    request("/api/library", { method: "POST", body: {
      title: $("save-title").value.trim() || "My transcription", key: r.key, tempoBpm: r.tempo, timeSignature: r.timeSignature,
      musicXml: r.musicXml, notes: r.notes, overallConfidence: r.overallConfidence, sourceJobId: current.jobId,
      lyrics: (current.lyrics || "").trim(), parts: r.parts || null, partsMusicXml: r.partsMusicXml || null,
      chords: r.chords || null, hymnSlug: r.hymn ? r.hymn.slug : null,
      // A result transposed here before saving says how far, so the kept backing sits out under the moved notes.
      transposedBy: current.transposedBy || 0
    } }).then(function (saved) {
      sfx.play("saved");
      track("Saved sheet", auto ? "preview kept at sign-up" : null);
      firstRunStep("saved a sheet");
      if (auto) alertIn($("app-alert"), "success", "Your preview is saved to your library.");
      current.savedId = saved.id; current.title = saved.title; current.shareToken = saved.shareToken || null;
      // An artist typed for the PDF goes with the copy just saved.
      if (saved.artist) current.artist = saved.artist; else if (current.artist) putArtist(saved.id, current.artist);
      libraryCache = null;
      hide($("r-doh")); hide($("r-hymnbook")); // asked before saving; an Undo cannot reach the saved copy
      renderSave();
      var dismissed = false; try { dismissed = localStorage.getItem("nf.web.appBanner") === "no"; } catch (e) { /* ignore */ }
      if (!dismissed && !appleMobile()) show($("app-banner"));
    }).catch(function (err) { btn.innerHTML = was; alertIn($("app-alert"), "danger", "Could not save: " + (err.message || err)); })
      .finally(function () { btn.disabled = false; });
  }
  $("save").addEventListener("click", function () { saveCurrent(false); });
  /** The preview job a new account was created to keep; saved as soon as its result is on screen. */
  var keepPreviewJob = null;
  function keepClaimedPreview() {
    if (!keepPreviewJob || guest || !current || current.jobId !== keepPreviewJob || !current.result) return;
    keepPreviewJob = null;
    saveCurrent(true);
  }
  $("app-banner-dismiss").addEventListener("click", function () { hide($("app-banner")); try { localStorage.setItem("nf.web.appBanner", "no"); } catch (e) { /* ignore */ } });
  $("share").addEventListener("click", function () {
    if (!current || !current.savedId) return;
    var btn = $("share"); btn.disabled = true;
    request("/api/library/" + current.savedId + "/share", { method: "POST" })
      .then(function (link) { current.shareToken = link.token; renderShare(); $("share-url").select(); track("Shared sheet"); })
      .catch(function (err) { alertIn($("app-alert"), "danger", "Could not share: " + (err.message || err)); })
      .finally(function () { btn.disabled = false; });
  });
  $("share-copy").addEventListener("click", function () {
    var url = $("share-url").value;
    (navigator.clipboard ? navigator.clipboard.writeText(url) : Promise.reject()).then(function () { $("share-copy").textContent = "Copied"; setTimeout(function () { $("share-copy").textContent = "Copy"; }, 1500); }, function () { $("share-url").select(); });
  });
  $("share-stop").addEventListener("click", function () {
    if (!current || !current.savedId) return;
    confirmDialog("Stop sharing this sheet?", "Everyone with the link loses it, and sharing again makes a new link.", "Stop sharing", function () {
      if (!current || !current.savedId) return;
      request("/api/library/" + current.savedId + "/share", { method: "DELETE" })
        .then(function () { current.shareToken = null; renderShare(); })
        .catch(function (err) { alertIn($("app-alert"), "danger", "Could not stop sharing: " + (err.message || err)); });
    });
  });

  document.querySelectorAll(".result-tabs .tab[data-view]").forEach(function (tab) {
    tab.addEventListener("click", function () {
      document.querySelectorAll(".result-tabs .tab").forEach(function (t) { t.setAttribute("aria-selected", String(t === tab)); });
      var view = tab.dataset.view;
      view === "staff" ? show($("r-staff")) : hide($("r-staff"));
      view === "solfa" ? show($("r-solfa")) : hide($("r-solfa"));
      view === "parts" ? show($("r-parts")) : hide($("r-parts"));
      view === "roll" ? show($("r-roll")) : hide($("r-roll"));
      if (view === "roll") openRoll();
      if (view === "parts" && current && current.result && current.result.parts && !$("sheet-parts").childElementCount) {
        engraveInto($("sheet-parts"), current.result.partsMusicXml, true);
      }
    });
  });

  // ── The Piano view (assets/piano-roll.js): the notes falling onto the keys, in time with the player ──
  var ROLL_ASSET = "/assets/piano-roll.js?v=2";
  var roll = null, rollFrame = 0;
  function rollShown() { return !$("r-roll").classList.contains("hidden"); }
  function openRoll() {
    var at = epoch;
    loadAsset(ROLL_ASSET).then(function () {
      if (at !== epoch || !current || !current.result || !rollShown()) return;
      if (!roll) {
        // A tapped key sounds through the player's piano; a tap on the falling notes plays or pauses.
        roll = window.NfPianoRoll.create($("roll-canvas"), $("roll-scroll"), {
          key: function (midi) { if (player) player.tap(midi); if (along) alongKey(midi); else track("Played a piano key"); },
          roll: function () { if (playLocked()) { pitchLocked(); return; } if (player && !along) player.toggle(); }
        });
        if (window.ResizeObserver) new ResizeObserver(function () { if (rollShown()) roll.resize(); }).observe($("roll-scroll"));
        if (window.IntersectionObserver) {
          new IntersectionObserver(function (seen) { document.body.classList.toggle("nf-at-keys", seen[seen.length - 1].isIntersecting); }).observe($("roll-scroll"));
        }
      }
      endAlong();
      roll.set({ voices: rehearsalVoices(current.result), timeSignature: current.result.timeSignature, key: current.result.key });
      syncRollSpeed();
      rollTick({ beat: player ? player.beat() : 0, playing: !!(player && player.isPlaying()) });
      track("Opened the piano view");
    }, function () {
      if (at === epoch) alertIn($("app-alert"), "danger", "The piano view didn't load. Check your connection and try again.");
    });
  }
  /** Each tick of the player: the button's word, and while playing a frame per screen refresh (the tick is 60 ms). */
  function rollTick(t) {
    label($("roll-play"), t.playing ? "pause" : "play", t.playing ? "Pause" : "Play");
    if (!roll || !rollShown() || along) return;
    if (!t.playing) { roll.draw(t.beat, false); return; }
    if (!rollFrame) rollFrame = requestAnimationFrame(rollStep);
  }
  function rollStep() {
    rollFrame = 0;
    if (!roll || !rollShown() || !player) return;
    roll.draw(player.beat(), true);
    if (player.isPlaying()) rollFrame = requestAnimationFrame(rollStep);
  }
  function syncRollSpeed() {
    var rate = $("rate").value;
    document.querySelectorAll(".roll-speed [data-rate]").forEach(function (b) { b.setAttribute("aria-pressed", String(b.dataset.rate === rate)); });
  }
  $("roll-play").addEventListener("click", function () { if (playLocked()) { pitchLocked(); return; } if (player) player.toggle(); });
  document.querySelectorAll(".roll-speed [data-rate]").forEach(function (b) {
    b.addEventListener("click", function () {
      // The same speed as Slow & loop's: one player, one setting.
      $("rate").value = b.dataset.rate;
      $("rate").dispatchEvent(new Event("change"));
      track("Piano view speed " + b.dataset.rate);
    });
  });
  $("rate").addEventListener("change", syncRollSpeed);

  // ── Play along: the roll waits on each note of the tune until its key is pressed ──
  // On the screen, or on a keyboard plugged in by USB or Bluetooth (Web MIDI: Chrome, Edge, Firefox and Android's Chrome;
  // not Safari, where the screen's keys still play along). Between notes the roll moves at the sheet's tempo and the
  // speed chosen, and stops at the next one.
  var along = null, alongBeat = 0, alongTo = null, alongFrame = 0, alongAt = 0, alongMiss = false;
  var plugged = { asked: false, access: null, names: [], refused: false };
  function alongNote() { return along && along.target(); }
  function startAlong() {
    if (!roll || !current || !current.result) return;
    if (player) player.pause();
    along = window.NfPianoRoll.along(rehearsalVoices(current.result)[0].notes);
    var first = along.target();
    alongBeat = first ? first.startBeat : 0; alongTo = null; alongMiss = false;
    roll.draw(alongBeat, false);
    roll.waitOn(first ? first.pitchMidi : null);
    $("roll-along").setAttribute("aria-pressed", "true");
    hide($("roll-play")); show($("roll-again")); show($("roll-along-say"));
    listenForKeyboards();
    sayAlong();
    keysInSight();
    // The end's moments (assets/moments.js), fetched while the tune is played.
    MOMENT_ASSETS.forEach(function (url) { loadAsset(url).catch(function () { /* no moments, no matter */ }); });
    track("Started playing along");
  }
  /** The keys are what is played: the page moves just far enough to show them above a phone's tab bar. */
  function keysInSight() {
    var box = $("roll-scroll").getBoundingClientRect(), bar = document.querySelector(".tabbar");
    var floor = window.innerHeight - (bar ? bar.getBoundingClientRect().height : 0) - 8; // fixed, so no offsetParent: hidden reads 0 tall
    if (box.bottom > floor) window.scrollBy({ top: box.bottom - floor, behavior: glide() });
  }
  function endAlong() {
    if (!along) return;
    along = null; alongTo = null;
    if (alongFrame) { cancelAnimationFrame(alongFrame); alongFrame = 0; }
    if (roll) roll.waitOn(null);
    $("roll-along").setAttribute("aria-pressed", "false");
    show($("roll-play")); hide($("roll-again")); hide($("roll-along-say"));
  }
  /** A key pressed, on the screen or the keyboard: the note waiting moves on when it is the right one. */
  function alongKey(key) {
    if (!along) return;
    // Played before the roll has landed on it: a pianist who knows the tune is not kept waiting for the fall.
    if (alongTo !== null) {
      alongBeat = alongTo; alongTo = null;
      if (alongFrame) { cancelAnimationFrame(alongFrame); alongFrame = 0; }
      roll.draw(alongBeat, false);
    }
    var r = along.press(key);
    if (r.kind === "wrong") { alongMiss = true; roll.light(key, true); sayAlong(); return; }
    if (r.kind !== "right") return;
    alongMiss = false;
    if (r.done) { roll.waitOn(null); sayAlong(); alongEnded(); track("Played along to the end"); return; }
    // On to the next note, at the tempo and speed: the roll falls until it lands, then waits there.
    roll.waitOn(null);
    alongTo = along.target().startBeat; alongAt = performance.now();
    sayAlong();
    alongFrame = requestAnimationFrame(alongStep);
  }
  function alongStep(now) {
    alongFrame = 0;
    if (!along || alongTo === null) return;
    var perSec = (Math.max(30, current.result.tempo || 100) / 60) * (parseFloat($("rate").value) || 1);
    alongBeat = Math.min(alongTo, alongBeat + Math.max(0, now - alongAt) / 1000 * perSec); alongAt = now;
    if (alongBeat >= alongTo - 1e-6) {
      alongTo = null;
      roll.draw(alongBeat, false);
      roll.waitOn(along.target().pitchMidi);
      return;
    }
    if (rollShown()) roll.draw(alongBeat, false);
    alongFrame = requestAnimationFrame(alongStep);
  }
  /** The end of the tune: its stars, and a perfect run's combo (assets/practice-moments.js), over the keys. */
  function alongEnded() {
    if (!window.NfMoments || !window.NfPracticeMoments) return;
    window.NfPracticeMoments.alongMoments(along.score()).forEach(function (m) { window.NfMoments.play({ piece: m.piece, values: m.values }); });
  }
  function noteName(n) { return n.solfa ? n.solfa + (n.octaveMark || "") : C.pitchName(n.pitchMidi); }
  function sayAlong() {
    if (!along) return;
    var score = along.score(), n = along.target();
    if (along.done()) {
      $("roll-now").textContent = "Done: " + score.firstTime + " of " + score.total + " notes right first time." +
        (score.firstTime === score.total ? " Every one!" : " Start over to try again.");
    } else {
      $("roll-now").textContent = (alongMiss ? "Not that one. Play " : "Play ") + noteName(n) + " · note " + (score.played + 1) + " of " + score.total;
    }
    var kbd = !navigator.requestMIDIAccess ? "This browser can't hear a keyboard plugged in (Chrome and Edge can). Tap the keys on the screen."
      : plugged.refused ? "The browser wasn't allowed to hear a keyboard. Tap the keys on the screen."
      : plugged.names.length ? "Keyboard: " + plugged.names.join(", ")
      : "Tap the keys on the screen, or plug in a keyboard by USB.";
    $("roll-kbd").textContent = kbd;
  }
  /** Asks once, when playing along starts, to hear keyboards plugged in; follows them as they come and go. */
  function listenForKeyboards() {
    if (plugged.asked || !navigator.requestMIDIAccess) return;
    plugged.asked = true;
    navigator.requestMIDIAccess().then(function (access) {
      plugged.access = access;
      access.onstatechange = hookKeyboards;
      hookKeyboards();
    }, function () { plugged.refused = true; sayAlong(); });
  }
  function hookKeyboards() {
    var names = [];
    plugged.access.inputs.forEach(function (input) {
      input.onmidimessage = onKeyboard;
      if (input.state === "connected" && names.indexOf(input.name) < 0) names.push(input.name);
    });
    if (names.length && !plugged.names.length) track("Plugged in a keyboard");
    plugged.names = names;
    sayAlong();
  }
  /** A key pressed on a keyboard plugged in (note on, velocity above 0): heard here, lit on the screen, and played along. */
  function onKeyboard(e) {
    var d = e.data;
    if (!d || d.length < 3 || (d[0] & 0xf0) !== 0x90 || d[2] === 0 || !roll || !rollShown()) return;
    if (player) player.tap(d[1]);
    roll.light(d[1], false);
    if (along) alongKey(d[1]);
  }
  $("roll-along").addEventListener("click", function () { if (playLocked()) { pitchLocked(); return; } along ? endAlong() : startAlong(); });
  $("roll-again").addEventListener("click", function () { endAlong(); startAlong(); });

  /**
   * The parts, on the sheet. The "Write the four parts" panel is in the tool pop-up when this runs from
   * there: the pop-up closes first, or hiding the panel left an empty card over the parts it had just
   * written, and the "Four parts" action kept opening that empty card.
   */
  function revealParts() {
    closeTool(); closeFull();
    show($("tab-parts")); hide($("harmony"));
    syncActions();
    document.querySelector('.result-tabs [data-view="parts"]').click();
    $("result").scrollIntoView({ behavior: glide(), block: "start" });
  }
  /**
   * Four-part harmony, only when asked: the transcription is the one voice we heard, and alto,
   * tenor and bass are an arrangement written under it on request. A saved sheet keeps them.
   */
  /** The harmony card's label and note: "free once" for a free account that still has it. */
  function renderHarmonyOffer() {
    // A song unlocked with a credit has its four parts with it (pay per song): the free one is not spent on it.
    var unlocked = songUnlocked(), take = freeTakeParts(), free = freeHarmonyLeft() && !unlocked && !take;
    $("harmony-add").innerHTML = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-plus"/></svg>' + (free ? "Write the four parts (1 free)" : "Write the four parts");
    $("harmony-free-note").classList.toggle("hidden", !free);
    // The "Four parts" action shows no lock while the free one is left, or on an unlocked song.
    document.body.classList.toggle("has-free-harmony", free || unlocked || take);
  }
  $("harmony-add").addEventListener("click", function () {
    var unlocked = songUnlocked(), take = freeTakeParts(), free = freeHarmonyLeft() && !unlocked && !take;
    track("Asked for harmony", take ? "free take" : free ? "free try" : unlocked ? "unlocked song" : null);
    if (guest) { openAuth("register"); return; }
    if (!isPro() && !free && !unlocked && !take) { openUpgrade(); return; }
    if (!current || !current.result) return;
    var r = current.result;
    if (P.hasParts(r)) { revealParts(); return; }
    var btn = $("harmony-add"), html = btn.innerHTML;
    btn.disabled = true; btn.textContent = "Writing alto, tenor and bass…";
    hide($("harmony-alert"));
    harmoniseCurrent()
      .then(function (wrote) {
        // Said in the panel: it is in the pop-up, which covers the page's own alert.
        if (wrote === false) { alertIn($("harmony-alert"), "info", "The tune needs a few notes before parts can be written under it."); return; }
        if (wrote) revealParts();
      })
      .catch(function (err) { alertIn($("harmony-alert"), "danger", "The parts could not be written: " + (err.message || err)); })
      .finally(function () { btn.disabled = false; btn.innerHTML = html; renderHarmonyOffer(); });
  });
  /**
   * Writes alto, tenor and bass under the open sheet's tune and keeps them with its saved copy. Answers true when they
   * were written, false when the tune is too short for parts, null when another sheet was opened meanwhile. The
   * "Four parts" pop-up and the rehearsal kit both write them here.
   */
  function harmoniseCurrent() {
    var r = current.result, owner = current, unlocked = songUnlocked(), take = freeTakeParts();
    var body = { key: r.key, tempoBpm: Math.round(r.tempo || 0), timeSignature: r.timeSignature, notes: r.notes || [] };
    // An unlocked song names its job: the server writes the parts from that song's own notes and spends no free one.
    // So does the month's free take: the parts are written under the free part the server holds, to read.
    if ((unlocked || take) && unlockJob()) body.jobId = unlockJob();
    return request("/api/transcriptions/harmonise", { method: "POST", body: body })
      .then(function (written) {
        if (current !== owner || current.result !== r) return null; // another sheet opened meanwhile
        if (!written || !P.hasParts(written)) return false;
        r.parts = written.parts; r.partsMusicXml = written.partsMusicXml || "";
        // The free one is spent now (never on an unlocked song): the next sheet's button goes to the plans.
        if (!isPro() && sub && !body.jobId) { sub.freeHarmonyAvailable = false; track("Used free harmony"); }
        showParts(r); setupRehearsal(r); setupSing(r); setupPractice(r);
        show($("tab-parts")); syncActions();
        sfx.play("saved");
        // A cut sheet keeps no parts (the server refuses them): the free take's are written again when it is opened.
        if (current.savedId && !take) {
          request("/api/library/" + current.savedId + "/parts", { method: "PUT", body: { parts: r.parts, partsMusicXml: r.partsMusicXml } })
            .catch(function (err) { alertIn($("app-alert"), "danger", "The parts were written but could not be kept with the saved sheet: " + (err.message || err)); });
        }
        return true;
      });
  }

  // ── The rehearsal kit (assets/rehearsal-kit.js): parts, a track for every voice, the parts PDF, one choir link ──
  var KIT_ASSETS = ["/assets/rehearsal-kit.css?v=2", "/assets/carol-tracks.js?v=1", "/assets/part-audio.js?v=1", "/assets/kit-rules.js?v=2", "/assets/choir-pack.js?v=1", "/assets/lead-sheet.js?v=2", "/assets/rehearsal-kit.js?v=2"];
  function openKit() {
    if (guest) { closeTool(); openAuth("register"); return; }
    if (!current || !current.result) return;
    var root = $("kit-root"), owner = current;
    var go = function () {
      if (current !== owner || openToolId !== "kit-section") return;
      var src = current.result.source || current.source;
      window.NfRehearsalKit.open(root, {
        result: current.result,
        title: current.title || (src && src.title) || "Untitled",
        savedId: current.savedId,
        choir: C,
        lyrics: current.lyrics || "",
        track: track,
        writeParts: function () { return harmoniseCurrent().then(function (w) { return !!w; }); },
        partsPdf: renderPartsPdf,
        partsPdfFile: partsPdfFile,
        leadSheetPdf: renderLeadSheetPdf,
        leadSheetPdfFile: leadSheetPdfFile,
        sheetPdfFile: function (result) { return renderPdfFile(result, !isPro()); },
        choirLink: choirLink
      });
    };
    if (window.NfRehearsalKit) { go(); return; }
    root.innerHTML = "";
    var wait = document.createElement("p"); wait.className = "small muted"; wait.textContent = "Opening the kit…"; root.appendChild(wait);
    Promise.all(KIT_ASSETS.map(loadAsset)).then(go, function () {
      wait.textContent = "The kit didn't load. Check your connection and try again.";
    });
  }
  // ── Trim (Pro): the clean part of a recording, transcribed again (assets/trim.js, trim-window.js) ──
  // The server keeps no audio once a job is done, so the part is cut from the copy this tab sent: each upload's and
  // take's file, in memory, by its job id (the newest few, gone with the tab). "Transcribe this part" sends it again
  // with startSeconds/endSeconds under its own Idempotency-Key, and the new job is followed as any job is. A link has
  // its section picker instead, and a page nothing to trim. window.NfTrim.open() is the way in for any card that offers it.
  var TRIM_ASSETS = ["/assets/trim.css?v=1", "/assets/trim-window.js?v=1", "/assets/trim.js?v=1"];
  var TRIM_KEPT = 4, trimTakes = {}, trimOrder = [];
  function keepForTrim(jobId, take) {
    if (!jobId || !take || !take.blob) return;
    // What it was sent as (mode, separate, meter…), all but the audio, so the part goes the same way.
    var fields = take.fields || [];
    if (take.form && take.form.forEach) take.form.forEach(function (v, k) { if (k !== "audio") fields.push([k, v]); });
    trimTakes[jobId] = { blob: take.blob, name: take.name, fromMic: !!take.fromMic, song: !!take.song, fields: fields, at: Date.now() };
    trimOrder = trimOrder.filter(function (id) { return id !== jobId; }).concat([jobId]);
    while (trimOrder.length > TRIM_KEPT) delete trimTakes[trimOrder.shift()];
  }
  function trimTakeFor(job) {
    var id = job && job.jobId, take = id ? trimTakes[id] : null;
    return take && Date.now() - take.at < 24 * 60 * 60 * 1000 ? take : null;
  }
  /** Trim is offered on an upload's or a mic take's sheet: never a guest's preview, a link's, a page's or a choir's. */
  function trimmable() {
    if (guest || !current || current.preview || current.kind === "choir") return false;
    var from = current.kind === "library" ? "upload" : current.from;
    return !!window.NfTrimWindow
      ? window.NfTrimWindow.availability({ from: from, fromLink: current.fromLink, source: current.source || (current.result && current.result.source), page: current.page }) === "ok"
      : from === "upload" && !current.fromLink && !current.source && !current.page;
  }
  function openTrim() {
    if (guest) { closeTool(); openAuth("register"); return; }
    if (!current || !current.result) return;
    var root = $("trim-root"), owner = current;
    var go = function () {
      if (current !== owner || openToolId !== "trim-section") return;
      var take = trimTakeFor(current), jobId = current.jobId;
      window.NfTrimView.mount(root, {
        take: take,
        track: track,
        send: function (win) { return submitTrim(jobId, take, win); },
        again: function (which) {
          closeTool(); newTranscription();
          setView("transcribe"); selectSource(which === "upload" ? "upload" : "record", true);
          track("Trim: again (" + which + ")");
        }
      });
    };
    if (window.NfTrimView && window.NfTrimWindow) { go(); return; }
    root.innerHTML = "";
    var wait = document.createElement("p"); wait.className = "small muted"; wait.textContent = "Opening Trim…"; root.appendChild(wait);
    Promise.all(TRIM_ASSETS.map(loadAsset)).then(go, function () {
      wait.textContent = "Trim didn't load. Check your connection and try again.";
    });
  }
  /** The part, sent again as a new job (charged as its kind is); rejects with a sentence for the view to show. */
  function submitTrim(jobId, take, win) {
    var form = new FormData();
    form.append("audio", take.blob, take.name);
    take.fields.forEach(function (f) { form.append(f[0], f[1]); });
    form.append("startSeconds", String(win.start));
    form.append("endSeconds", String(win.end));
    // A song unlocked with a credit is trimmed once, free: the server checks it against this job.
    if (songTrimOpen()) form.append("trimOfJobId", jobId);
    var at = epoch;
    track("Trim: sent");
    return upload("/api/transcriptions", form, { headers: { "Idempotency-Key": window.NfTrimWindow.sendKey(jobId, win) } })
      .then(function (job) {
        if (at !== epoch) return;
        keepForTrim(job.jobId, take); // the whole recording again, so the new sheet can be trimmed too
        startJob(Object.assign({}, job, { stage: job.stage || "queued", fileName: take.fromMic ? null : take.name, separates: take.song }), "upload", "upload", null);
      }, function (err) {
        track("Trim failed", failCode(err));
        if (err.code === "PRO_REQUIRED_TRIM") { pitchPro(); return Promise.reject(""); }
        return Promise.reject(err.status ? err.message : "Couldn't send it. Check your connection and try again.");
      });
  }
  window.NfTrim = {
    /** Opens Trim on the sheet showing (the weak-result card's way in); the Pro lock for a free account. */
    open: function (job) { if (!job || !current || job === current || job.jobId === current.jobId) openTool("trim-section"); },
    /** Whether the sheet showing can be trimmed at all (an upload or a take, not a link, page or preview). */
    available: function () { return trimmable(); }
  };

  /** The open sheet's share link, made now if it has none: the choir opens it on "Learn your part". */
  function choirLink() {
    if (!current || !current.savedId) return Promise.reject(new Error("save the sheet first"));
    var owner = current;
    var token = current.shareToken ? Promise.resolve(current.shareToken)
      : request("/api/library/" + current.savedId + "/share", { method: "POST" }).then(function (link) {
        if (current === owner) { current.shareToken = link.token; renderShare(); }
        track("Shared sheet", "rehearsal kit");
        return link.token;
      });
    return token.then(function (t) { return window.NfKitRules.choirUrl(t); });
  }
  /** The parts PDF: the four voices stacked bar by bar (kit-rules.js), under the sheet's title. */
  function renderPartsPdf(lines, subtitle, fonts) {
    if (fonts === undefined || !window.jspdf) {
      return Promise.all([pdfFonts(), ensureJsPdf()]).then(function (a) { return renderPartsPdf(lines, subtitle, a[0]); });
    }
    buildPartsPdfDoc(lines, subtitle, fonts).save(baseName() + "-parts.pdf");
  }

  /** The parts PDF as a file, for the choir pack (assets/choir-pack.js): the same sheet, shared, not saved. */
  function partsPdfFile(lines, subtitle, fonts) {
    if (fonts === undefined || !window.jspdf) {
      return Promise.all([pdfFonts(), ensureJsPdf()]).then(function (a) { return partsPdfFile(lines, subtitle, a[0]); });
    }
    var doc = buildPartsPdfDoc(lines, subtitle, fonts);
    return Promise.resolve(new File([doc.output("blob")], baseName() + "-parts.pdf", { type: "application/pdf" }));
  }

  function buildPartsPdfDoc(lines, subtitle, fonts) {
    var src = current.result.source || current.source;
    var doc = new window.jspdf.jsPDF({ unit: "mm", format: "a4", orientation: "portrait" });
    var F = pdfType(doc, fonts);
    var title = F.t(current.title || (src && src.title) || "Untitled");
    var W = 210, H = 297, margin = 14, y;
    function head() {
      doc.setFont(F.sans, "bold"); doc.setFontSize(16); doc.setTextColor(15, 23, 42);
      doc.text(title, margin, margin + 6);
      doc.setFont(F.sans, "normal"); doc.setFontSize(10); doc.setTextColor(93, 109, 130);
      doc.text(F.t("Soprano, alto, tenor and bass in Tonic Solfa · " + subtitle), margin, margin + 12);
      doc.setFont(F.mono, "normal"); doc.setFontSize(9.5); doc.setTextColor(15, 23, 42);
      y = margin + 24;
    }
    head();
    // A system (its four lines and the gap after) is never split across pages.
    var system = [];
    function flush() {
      if (!system.length) return;
      if (y + system.length * 4.6 > H - margin - 8) { doc.addPage(); head(); }
      system.forEach(function (line) { doc.text(F.t(line), margin, y); y += 4.6; });
      y += 3; system = [];
    }
    lines.forEach(function (line) { if (line) system.push(line); else flush(); });
    flush();
    var pages = doc.getNumberOfPages();
    for (var p = 1; p <= pages; p++) {
      doc.setPage(p); doc.setFont(F.sans, "normal"); doc.setFontSize(8); doc.setTextColor(148, 163, 184);
      doc.text(F.t("Rehearsal kit from NoteFusion · notefusion.studio"), margin, H - margin + 4);
      doc.text(p + " / " + pages, W - margin, H - margin + 4, { align: "right" });
    }
    return doc;
  }

  /** The lead sheet PDF: chords over the solfa, the words under it, a line a syllable (assets/lead-sheet.js), under the sheet's title. */
  function renderLeadSheetPdf(lines, subtitle, fonts) {
    if (fonts === undefined || !window.jspdf) {
      return Promise.all([pdfFonts(), ensureJsPdf()]).then(function (a) { return renderLeadSheetPdf(lines, subtitle, a[0]); });
    }
    buildLeadSheetPdfDoc(lines, subtitle, fonts).save(baseName() + "-lead-sheet.pdf");
  }

  /** The lead sheet PDF as a file, for the lead sheet share: the same sheet, shared, not saved. */
  function leadSheetPdfFile(lines, subtitle, fonts) {
    if (fonts === undefined || !window.jspdf) {
      return Promise.all([pdfFonts(), ensureJsPdf()]).then(function (a) { return leadSheetPdfFile(lines, subtitle, a[0]); });
    }
    var doc = buildLeadSheetPdfDoc(lines, subtitle, fonts);
    return Promise.resolve(new File([doc.output("blob")], baseName() + "-lead-sheet.pdf", { type: "application/pdf" }));
  }

  function buildLeadSheetPdfDoc(lines, subtitle, fonts) {
    var src = current.result.source || current.source;
    var doc = new window.jspdf.jsPDF({ unit: "mm", format: "a4", orientation: "portrait" });
    var F = pdfType(doc, fonts);
    var title = F.t(current.title || (src && src.title) || "Untitled");
    var W = 210, H = 297, margin = 14, y;
    function head() {
      doc.setFont(F.sans, "bold"); doc.setFontSize(16); doc.setTextColor(15, 23, 42);
      doc.text(title, margin, margin + 6);
      doc.setFont(F.sans, "normal"); doc.setFontSize(10); doc.setTextColor(93, 109, 130);
      doc.text(F.t("Lead sheet in Tonic Solfa · " + subtitle), margin, margin + 12);
      doc.setFont(F.mono, "normal"); doc.setFontSize(9.5); doc.setTextColor(15, 23, 42);
      y = margin + 24;
    }
    head();
    // A system (its rows and the gap after) is never split across pages.
    var system = [];
    function flush() {
      if (!system.length) return;
      if (y + system.length * 4.6 > H - margin - 8) { doc.addPage(); head(); }
      system.forEach(function (line) { doc.text(F.t(line), margin, y); y += 4.6; });
      y += 3; system = [];
    }
    lines.forEach(function (line) { if (line) system.push(line); else flush(); });
    flush();
    var pages = doc.getNumberOfPages();
    for (var p = 1; p <= pages; p++) {
      doc.setPage(p); doc.setFont(F.sans, "normal"); doc.setFontSize(8); doc.setTextColor(148, 163, 184);
      doc.text(F.t("Lead sheet from NoteFusion · notefusion.studio"), margin, H - margin + 4);
      doc.text(p + " / " + pages, W - margin, H - margin + 4, { align: "right" });
    }
    return doc;
  }

  /**
   * A carol's printed sheet (the carol pack, assets/carols-view.js): headed as a published arrangement (pdf-credit.js:
   * the title centred, "Arranged by / NoteFusion Editions" top left), the carol's credit under it, then the voices in
   * Tonic Solfa a system at a time with the words under the soprano (kit-rules.js sheetSystems), then every verse.
   * o: { title, credit, subtitle, systems, verses, file }.
   */
  function carolSheetPdf(o, fonts) {
    if (fonts === undefined || !window.jspdf) {
      return Promise.all([pdfFonts(), ensureJsPdf()]).then(function (a) { return carolSheetPdf(o, a[0]); });
    }
    var doc = new window.jspdf.jsPDF({ unit: "mm", format: "a4", orientation: "portrait" });
    var F = pdfType(doc, fonts), T = F.t;
    var W = 210, H = 297, margin = 14, bottom = H - margin - 8, y;
    var arranger = (window.NfPdfCredit && window.NfPdfCredit.ARRANGER) || ["Arranged by", "NoteFusion Editions"];
    function head(first) {
      doc.setFont(F.sans, "normal"); doc.setFontSize(9); doc.setTextColor(93, 109, 130);
      doc.text(T(arranger[0]), margin, margin + 3);
      doc.setFontSize(10); doc.setTextColor(15, 23, 42);
      doc.text(T(arranger[1]), margin, margin + 7.5);
      doc.setFont(F.sans, "bold"); doc.setFontSize(first ? 20 : 14); doc.setTextColor(15, 23, 42);
      var lines = doc.splitTextToSize(T(o.title), W - 2 * margin - 60).slice(0, 2);
      y = margin + (first ? 18 : 14);
      doc.text(lines, W / 2, y, { align: "center" });
      y += (lines.length - 1) * (first ? 8 : 6);
      doc.setFont(F.sans, "normal"); doc.setFontSize(9.5); doc.setTextColor(93, 109, 130);
      if (first && o.credit) {
        doc.splitTextToSize(T(o.credit), W - 2 * margin).slice(0, 2).forEach(function (l) { y += 5; doc.text(l, W / 2, y, { align: "center" }); });
      }
      y += 5.5; doc.text(T(o.subtitle), W / 2, y, { align: "center" });
      y += first ? 10 : 8;
    }
    head(true);
    // A system (its rows and the gap after) is never split across pages.
    var ROW = 4;
    o.systems.forEach(function (system) {
      var need = system.rows.length * ROW + 4;
      if (y + need > bottom) { doc.addPage(); head(false); }
      system.rows.forEach(function (row) {
        if (row.label) {
          doc.setFont(F.sans, "bold"); doc.setFontSize(8.5); doc.setTextColor(93, 109, 130);
          doc.text(row.label, margin, y);
          doc.setFont(F.mono, "normal"); doc.setFontSize(8); doc.setTextColor(15, 23, 42);
        } else {
          // The words row: the same mono face, so each word stays under its note; set apart in blue.
          doc.setFont(F.mono, "normal"); doc.setFontSize(8); doc.setTextColor(37, 99, 235);
        }
        doc.text(T(row.text), margin + 6, y);
        y += ROW;
      });
      y += 4;
    });
    // Every verse, numbered, after the music.
    if (o.verses && o.verses.length) {
      var verseHeight = function (v) { return v.length * 4.6 + 4; };
      if (y + 10 + verseHeight(o.verses[0]) > bottom) { doc.addPage(); head(false); }
      doc.setFont(F.sans, "bold"); doc.setFontSize(11); doc.setTextColor(15, 23, 42);
      y += 2; doc.text(T("Words"), margin, y); y += 6;
      o.verses.forEach(function (lines, i) {
        if (y + verseHeight(lines) > bottom) { doc.addPage(); head(false); }
        doc.setFont(F.sans, "bold"); doc.setFontSize(9.5); doc.setTextColor(93, 109, 130);
        doc.text(String(i + 1), margin, y);
        doc.setFont(F.sans, "normal"); doc.setFontSize(10); doc.setTextColor(15, 23, 42);
        lines.forEach(function (line) { doc.text(T(line), margin + 6, y); y += 4.6; });
        y += 4;
      });
    }
    var pages = doc.getNumberOfPages();
    for (var p = 1; p <= pages; p++) {
      doc.setPage(p); doc.setFont(F.sans, "normal"); doc.setFontSize(8); doc.setTextColor(148, 163, 184);
      doc.text(T("Arranged by NoteFusion Editions · notefusion.studio"), margin, H - margin + 4);
      doc.text(p + " / " + pages, W - margin, H - margin + 4, { align: "right" });
    }
    doc.save(o.file || "carol.pdf");
  }

  /** Four-part harmony: the four solfa blocks and the SATB score, Pro only. */
  function showParts(result) {
    var parts = result.parts;
    $("sheet-parts").innerHTML = "";
    if (!parts) {
      show($("r-parts-locked")); hide($("r-parts-body")); hide($("dl-parts"));
      return;
    }
    // A free account sees the parts it wrote; the SATB MusicXML download stays Pro (gated below).
    hide($("r-parts-locked")); show($("r-parts-body")); show($("dl-parts"));
    $("r-parts-read-only").classList.toggle("hidden", !freeTakeParts());
    var holder = $("r-parts-solfa");
    holder.innerHTML = "";
    ["soprano", "alto", "tenor", "bass"].forEach(function (name) {
      var part = parts[name];
      if (!part) return;
      var block = document.createElement("div"); block.className = "part";
      var h = document.createElement("h3"); h.textContent = name; block.appendChild(h);
      var pre = document.createElement("div"); pre.className = "solfa";
      var lines = part.solfaLines && part.solfaLines.length > 1 ? part.solfaLines : C.renderLines(C.label(part.notes || [], result.key, C.partReference(parts, result.notes)), "", result.timeSignature);
      lines.slice(1).forEach(function (line) { var d = document.createElement("div"); d.textContent = line; pre.appendChild(d); });
      block.appendChild(pre);
      holder.appendChild(block);
    });
  }

  /** OpenSheetMusicDisplay 2.1.2, the same bundle the app's engraver inlines. One pinned URL with its
   *  SRI hash (the CSP allows no other script CDN); a changed file is refused rather than run. */
  var OSMD_URL = "https://cdn.jsdelivr.net/npm/opensheetmusicdisplay@2.1.2/build/opensheetmusicdisplay.min.js";
  var OSMD_SRI = "sha384-12lItsNRZQLTAONzjzkiAB2oOKC7L9JPNqWBHro/ug0hLJZTmGxbr0V2JRt8KwC2";
  var osmdLoading = null;
  function ensureOsmd() {
    if (window.opensheetmusicdisplay) return Promise.resolve();
    if (osmdLoading) return osmdLoading;
    osmdLoading = new Promise(function (resolve, reject) {
      var tag = document.createElement("script");
      tag.src = OSMD_URL; tag.async = true;
      tag.integrity = OSMD_SRI; tag.crossOrigin = "anonymous";
      tag.onload = resolve; tag.onerror = function () { tag.remove(); reject(new Error("failed " + OSMD_URL)); };
      document.head.appendChild(tag);
    }).catch(function (err) { osmdLoading = null; throw err; });
    return osmdLoading;
  }
  /** The engraver is ~320 KB: never on the sign-in screen (most first visits, on a phone). Once the app itself
   *  is open it loads while the phone is idle, so a sheet opened later is drawn at once. */
  var osmdWarmed = false;
  function warmEngraver() {
    if (osmdWarmed) return;
    osmdWarmed = true;
    var go = function () { ensureOsmd().catch(function () { /* reported where the sheet is drawn */ }); };
    if (window.requestIdleCallback) window.requestIdleCallback(go, { timeout: 4000 }); else setTimeout(go, 1500);
  }

  /** jsPDF 4.2.1 (~110 KB) only when a PDF is asked for: one pinned URL with its SRI hash (the CSP allows it). */
  var JSPDF_URL = "https://cdnjs.cloudflare.com/ajax/libs/jspdf/4.2.1/jspdf.umd.min.js";
  var JSPDF_SRI = "sha384-qovJwSBbRDPP5cEjCp8S0UP66wrvnjaa60XMOGzTNanrThcrGfXfnZkvgY8N1KT3";
  var jspdfLoading = null;
  function ensureJsPdf() {
    if (window.jspdf) return Promise.resolve();
    if (jspdfLoading) return jspdfLoading;
    jspdfLoading = new Promise(function (resolve, reject) {
      var tag = document.createElement("script");
      tag.src = JSPDF_URL; tag.async = true;
      tag.integrity = JSPDF_SRI; tag.crossOrigin = "anonymous";
      tag.onload = resolve; tag.onerror = function () { tag.remove(); reject(new Error("the PDF library did not load; check your connection and try again")); };
      document.head.appendChild(tag);
    }).catch(function (err) { jspdfLoading = null; throw err; });
    return jspdfLoading;
  }

  /** The PDFs' Noto fonts (pdf-fonts.js, loaded only when a PDF is made), so Yoruba (ẹ ọ ṣ, tone marks, ń) and ₦ print
   *  as written: { sans, mono } once in hand, or null, and the PDF keeps jsPDF's own fonts. Never rejects. */
  var PDF_FONTS_URL = "/assets/pdf-fonts.js?v=1";
  function pdfFonts() {
    return loadAsset(PDF_FONTS_URL).then(function () { return window.NfPdfFonts.ready(); }).catch(function () { return null; });
  }
  /** The families a document draws in and `t`, which readies a string for them (NFC, and the fonts' marked letters). */
  function pdfType(doc, fonts) {
    var ok = !!(fonts && window.NfPdfFonts && window.NfPdfFonts.apply(doc));
    return {
      sans: ok ? fonts.sans : "helvetica", mono: ok ? fonts.mono : "courier",
      t: function (s) {
        if (ok) return window.NfPdfFonts.prepare(s);
        s = String(s == null ? "" : s);
        return s.normalize ? s.normalize("NFC") : s;
      }
    };
  }

  var engraving = 0; // the latest sheet being drawn: an older one finishing late leaves the skeleton to it
  function engrave(xml) {
    // The engraver takes a moment on a long sheet (and longer the first time, while it
    // loads): the shape of a staff shows until the staff is drawn (or cannot be), not an empty box.
    // The staff is drawn out of sight rather than hidden outright, so the engraver still measures the frame's width.
    var skel = $("sheet-skel"), sheet = $("sheet"), at = ++engraving;
    show(skel); sheet.classList.add("is-drawing");
    osmd = engraveInto(sheet, xml, false, function () {
      if (at !== engraving) return;
      hide(skel); sheet.classList.remove("is-drawing");
    });
  }

  /**
   * Engrave ``xml`` into ``container``; part names only make sense with more than one part. Once drawn, the staff is
   * one picture to a screen reader, named for what it shows (the Tonic Solfa tab has the notes as text). `done` runs
   * once it is drawn or has failed. A failure is one plain sentence on the page; what the engraver said is the console's.
   */
  var NOT_DRAWN = "The staff could not be drawn. The Tonic Solfa tab has the same notes.";
  function engraveInto(container, xml, partNames, done) {
    done = done || function () {};
    container.innerHTML = "";
    container.removeAttribute("role"); container.removeAttribute("aria-label");
    if (!xml) { container.textContent = "Nothing to engrave."; done(); return null; }
    function failed(err) {
      try { if (err) console.warn("[notefusion] staff", err); } catch (e) { /* ignore */ }
      container.textContent = NOT_DRAWN; done();
    }
    if (!window.opensheetmusicdisplay) {
      container.textContent = "Drawing the staff…";
      ensureOsmd().then(function () { engraveInto(container, xml, partNames, done); }, function () {
        container.textContent = "The staff couldn't load. The Tonic Solfa tab still works; check your connection and reload for the staff."; done();
      });
      return null;
    }
    try {
      var display = new opensheetmusicdisplay.OpenSheetMusicDisplay(container, {
        backend: "svg", autoResize: true, drawTitle: false, drawSubtitle: false, drawComposer: false, drawLyricist: false, drawPartNames: !!partNames, drawMeasureNumbers: true,
        autoBeam: true, autoBeamOptions: { beam_rests: false, maintain_stem_directions: false }
      });
      display.load(xml).then(function () { display.render(); nameStaff(container, partNames); done(); }).catch(failed);
      return display;
    } catch (err) { failed(err); return null; }
  }
  function nameStaff(container, parts) {
    var r = current && current.result, title = $("r-title").textContent || "this sheet";
    container.setAttribute("role", "img");
    container.setAttribute("aria-label", (parts ? "The parts of " : "Staff notation of ") + title + (r && r.key ? ", in " + r.key : "") +
      (r && r.timeSignature ? ", " + r.timeSignature + " time" : "") + ". The Tonic Solfa tab has the same notes as text.");
  }

  // ── Downloads ────────────────────────────────────────────────────────────
  function gated(fn) {
    return function () {
      if (!current || !current.result) return;
      if (guest) { openAuth("register"); return; }
      if (!isPro() && !songUnlocked()) { pitchPro(); return; }
      fn(current.result);
    };
  }
  function baseName() {
    var src = current && (current.result.source || current.source);
    return safeName(src ? (src.title + (src.artist ? "-" + src.artist : "")) : "notefusion-transcription");
  }

  $("dl-xml").addEventListener("click", gated(function (r) {
    track("Downloaded MusicXML");
    download(baseName() + ".musicxml", new Blob([r.musicXml], { type: "application/vnd.recordare.musicxml+xml" }));
  }));
  $("dl-midi").addEventListener("click", gated(function (r) {
    if (!r.midiBase64) { alertIn($("app-alert"), "info", "No MIDI was produced for this transcription."); return; }
    var bytes = Uint8Array.from(atob(r.midiBase64), function (c) { return c.charCodeAt(0); });
    track("Downloaded MIDI");
    download(baseName() + ".mid", new Blob([bytes], { type: "audio/midi" }));
  }));
  $("dl-solfa").addEventListener("click", function () {
    if (!current || !current.result) return;
    var r = current.result, words = current.lyrics && current.lyrics.trim();
    // With chords, each row carries them over the tune (and the words); without, the plain lines and the words after.
    var text = N.has(r.chords)
      ? ((r.solfaLines || [])[0] || "") + "\n\n" + N.textRows(N.grid(r.notes || [], current.lyrics, r.chords, r.timeSignature), !!words).join("\n")
      : (r.solfaLines || []).join("\n") + (words ? "\n\n" + words : "");
    text += "\n\n" + $("r-credit").textContent + "\n";
    track("Downloaded solfa");
    download(baseName() + "-solfa.txt", new Blob([text], { type: "text/plain" }));
  });
  $("dl-parts").addEventListener("click", gated(function (r) {
    if (!r.partsMusicXml) return;
    track("Downloaded SATB parts");
    download(baseName() + "-satb.musicxml", new Blob([r.partsMusicXml], { type: "application/vnd.recordare.musicxml+xml" }));
  }));
  // The song's backing, the band with the voice taken out, as an MP3 to sing or record over: Pro's. A free account's
  // tap is counted apart, so the console can say how many wanted it.
  $("dl-backing").addEventListener("click", function () {
    if (!current || !current.result || !backingDownloadable()) return;
    if (guest) { openAuth("register"); return; }
    if (!isPro() && !songUnlocked()) { track("Tapped locked backing download"); pitchPro(); return; }
    var name = safeName($("r-title").textContent) + "-backing.mp3";
    function save(bytes) {
      track("Downloaded backing");
      download(name, new Blob([bytes], { type: "audio/mpeg" }));
    }
    // Already here for the player; else (Data saver, or the sheet has not been played) fetched now.
    if (current.backing && current.backing.bytes) { save(current.backing.bytes); return; }
    var btn = $("dl-backing"), was = btn.innerHTML;
    btn.disabled = true; btn.textContent = "Getting the backing…";
    fetchBacking(backingPaths()).then(save, function (err) {
      alertIn($("app-alert"), "danger", err && err.status === 404
        ? "This sheet’s backing is no longer kept."
        : "Could not get the backing track. Check your connection and try again.");
    }).then(function () { btn.disabled = false; btn.innerHTML = was; });
  });
  // The PDF is free with a NoteFusion mark; Pro removes it. It was the most-clicked locked button
  // (eleven people, two of them ten times each), so a dead end became the sheet they came for.
  $("dl-pdf").addEventListener("click", function () {
    if (!current || !current.result) return;
    if (guest) { openAuth("register"); return; }
    // Pay per song: a cut sheet's PDF comes with the song; a rough one's with Pro.
    if (pdfLocked()) { track("Tapped locked PDF"); if (songCut()) startUnlock(); else pitchPro(); return; }
    askArtist(makePdf);
  });
  function makePdf() {
    if (!current || !current.result) return;
    // The button says what it is doing (the engraver and the PDF library may load first, seconds on 3G), then reads as before.
    var btn = $("dl-pdf"), was = btn.innerHTML;
    btn.disabled = true; btn.textContent = "Making the PDF…";
    track("Downloaded PDF", isPro() ? null : "free, watermarked");
    renderPdf(current.result, !isPro()).catch(function (err) { track("PDF failed", (err && err.name) || "error"); alertIn($("app-alert"), "danger", "Could not build the PDF: " + (err.message || err)); })
      .finally(function () { btn.disabled = false; btn.innerHTML = was; });
  }

  // ── A song's PDF credit (pdf-credit.js): the title centred, "Arranged by / NoteFusion Editions" top left and
  // "By / <artist>" top right, as a published arrangement prints them. With no artist known, a song's PDF asks once a
  // sheet ("Who is this song by?"); a hummed or recorded tune never asks. ──
  var pdfArtistAsked = {}; // sheet (or job) id → the name typed, or "" for Skip: not asked again this session
  var artistThen = null;
  /** What the PDF knows of the open sheet: the song's facts, its artist and the title to print. */
  function pdfFacts(result) {
    var P = window.NfPdfCredit;
    var r = Object.assign({}, result, { source: result.source || current.source || null });
    var sheet = { artist: current.artist || null, fromLink: current.fromLink === true, hasBacking: result.hasBacking === true };
    var artist = P.artistFor({ result: r, sheet: sheet });
    var savedTitle = current.title || current.filedTitle || "";
    return { result: r, artist: artist, song: P.isSong({ result: r, sheet: sheet }), savedTitle: savedTitle,
      title: P.titleFor({ title: savedTitle, result: r, artist: artist }) };
  }
  function pdfAskKey() { return resultSheetId() || current.jobId || null; }
  /** Keeps the artist on the sheet (PUT /api/library/{id}/artist); a failure never holds the PDF up. */
  function putArtist(id, name) {
    request("/api/library/" + encodeURIComponent(id) + "/artist", { method: "PUT", body: { artist: name } })
      .then(function () { libraryCache = null; }, function () { /* the PDF has it; the sheet asks again another time */ });
  }
  function noteArtist() {
    var name = $("artist-input").value.trim();
    $("artist-dialog-note").textContent = "Shown on the PDF as \u201cBy " + (name || "\u2026") + "\u201d";
  }
  function askArtist(then) {
    var f = pdfFacts(current.result), key = pdfAskKey();
    if (!f.song || f.artist || current.artistAsked || (key && pdfArtistAsked[key] !== undefined)) { then(); return; }
    $("artist-input").value = window.NfPdfCredit.artistGuess({ title: f.savedTitle, result: f.result });
    noteArtist();
    artistThen = then;
    openDialog("artist-dialog", "artist-input", function () { artistThen = null; });
    $("artist-input").select();
  }
  /** Add to PDF (a name) or Skip (""): either way the PDF follows, and this sheet is not asked again this session. */
  function answerArtist(name) {
    var then = artistThen, key = pdfAskKey(), id = resultSheetId();
    name = (name || "").trim();
    current.artistAsked = true;
    if (key) pdfArtistAsked[key] = name;
    if (name) { current.artist = name; if (id) putArtist(id, name); }
    track("PDF artist", name ? "added" : "skipped");
    closeDialog();
    if (then) then();
  }
  $("artist-input").addEventListener("input", noteArtist);
  $("artist-form").addEventListener("submit", function (e) { e.preventDefault(); answerArtist($("artist-input").value); });
  $("artist-skip").addEventListener("click", function () { answerArtist(""); });

  /**
   * The sheet as A4 pages. OSMD paginates onto canvases in a hidden stage; each becomes a
   * page image under a header (title, artist, key, tempo) and above a credit line, which is
   * how the song is acknowledged on paper.
   */
  /** A free sheet's mark: across each page, faint enough to read through, plus a line at the foot. */
  function watermarkPdf(doc, W, H, F) {
    var pages = doc.getNumberOfPages();
    for (var p = 1; p <= pages; p++) {
      doc.setPage(p);
      if (doc.GState) doc.setGState(new doc.GState({ opacity: 0.1 }));
      doc.setFont(F.sans, "bold"); doc.setFontSize(46); doc.setTextColor(37, 99, 235);
      doc.text("NoteFusion", W / 2, H / 2, { align: "center", angle: 35 });
      if (doc.GState) doc.setGState(new doc.GState({ opacity: 1 }));
      doc.setFont(F.sans, "normal"); doc.setFontSize(8); doc.setTextColor(37, 99, 235);
      doc.text(F.t("Made with NoteFusion free · notefusion.studio · Pro removes this mark"), W / 2, H - 4, { align: "center" });
    }
  }
  /** The sheet as A4 pages, saved: the staff score engraved, then the solfa on its own page. */
  function renderPdf(result, watermark, fonts) {
    return buildSheetPdf(result, watermark, fonts).then(function (doc) { doc.save(sheetPdfName(result)); });
  }

  /** The staff score as a file, for the lead sheet share: the same sheet, shared, not saved. */
  function renderPdfFile(result, watermark, fonts) {
    return buildSheetPdf(result, watermark, fonts).then(function (doc) {
      return new File([doc.output("blob")], sheetPdfName(result), { type: "application/pdf" });
    });
  }

  /** The staff score's file name, as the PDF download names it. */
  function sheetPdfName(result) {
    var f = pdfFacts(result);
    var title = window.NfPdfCredit.header({ title: f.title, artist: f.artist, song: f.song }).title;
    return (f.artist && title !== "Untitled" ? safeName(title + "-" + f.artist) : baseName()) + ".pdf";
  }

  /** The sheet as A4 pages: the staff score engraved, then the solfa on its own page. Answers the document. */
  function buildSheetPdf(result, watermark, fonts) {
    if (fonts === undefined || !window.opensheetmusicdisplay || !window.jspdf) {
      return Promise.all([pdfFonts(), ensureOsmd(), ensureJsPdf()]).then(function (a) { return buildSheetPdf(result, watermark, a[0]); });
    }
    var stage = $("pdf-stage");
    stage.innerHTML = "";
    // A song's heading is a published arrangement's (pdf-credit.js): its artist is "By …", so no longer in the subtitle.
    var f = pdfFacts(result);
    var head = window.NfPdfCredit.header({ title: f.title, artist: f.artist, song: f.song });
    var title = head.title;
    var subtitle = result.key + " · " + result.tempo + " BPM · " + result.timeSignature;
    var engraver = new opensheetmusicdisplay.OpenSheetMusicDisplay(stage, {
      backend: "canvas", autoResize: false, pageFormat: "A4_P", drawTitle: false, drawSubtitle: false, drawComposer: false, drawLyricist: false, drawPartNames: false,
      drawMeasureNumbers: true, autoBeam: true, pageBackgroundColor: "#FFFFFF"
    });
    return engraver.load(result.musicXml).then(function () {
      engraver.setPageFormat("A4_P");
      engraver.render();
      var canvases = Array.prototype.slice.call(stage.querySelectorAll("canvas"));
      if (!canvases.length) throw new Error("nothing was engraved");
      var jsPDF = window.jspdf.jsPDF;
      var doc = new jsPDF({ unit: "mm", format: "a4", orientation: "portrait" });
      var F = pdfType(doc, fonts), T = F.t;
      var W = 210, H = 297, margin = 12, footer = 12;
      /** A small two-line credit in a top corner: a grey label over its value (cut to one line). */
      function credit(lines, x, align) {
        doc.setFont(F.sans, "normal"); doc.setFontSize(9); doc.setTextColor(93, 109, 130);
        doc.text(T(lines[0]), x, margin + 3, { align: align });
        doc.setFontSize(10); doc.setTextColor(15, 23, 42);
        var value = doc.splitTextToSize(T(lines[1]), 70);
        doc.text(value[0] + (value.length > 1 ? "\u2026" : ""), x, margin + 7.5, { align: align });
      }
      /** The heading on every page, `line` under the title; returns where the page's content starts. */
      function drawHead(line) {
        if (!head.left && !head.right) {
          doc.setFont(F.sans, "bold"); doc.setFontSize(16); doc.setTextColor(15, 23, 42);
          doc.text(T(title), margin, margin + 6);
          doc.setFont(F.sans, "normal"); doc.setFontSize(10); doc.setTextColor(93, 109, 130);
          doc.text(T(line), margin, margin + 12);
          return margin + 22;
        }
        if (head.left) credit(head.left, margin, "left");
        if (head.right) credit(head.right, W - margin, "right");
        doc.setFont(F.sans, "bold"); doc.setFontSize(18); doc.setTextColor(15, 23, 42);
        var titleLines = doc.splitTextToSize(T(title), W - 2 * margin).slice(0, 2), y = margin + 17;
        doc.text(titleLines, W / 2, y, { align: "center" });
        y += (titleLines.length - 1) * 7.3;
        doc.setFont(F.sans, "normal"); doc.setFontSize(10); doc.setTextColor(93, 109, 130);
        doc.text(T(line), W / 2, y + 6.5, { align: "center" });
        return y + 14.5;
      }
      canvases.forEach(function (canvas, i) {
        if (i > 0) doc.addPage();
        var top = drawHead(subtitle);
        var avail = H - top - footer - margin;
        var scale = Math.min((W - 2 * margin) / canvas.width, avail / canvas.height);
        var w = canvas.width * scale, h = canvas.height * scale;
        doc.addImage(canvas.toDataURL("image/jpeg", 0.92), "JPEG", margin, top, w, h);
        doc.setFont(F.sans, "normal"); doc.setFontSize(8); doc.setTextColor(148, 163, 184);
        doc.text(T($("r-credit").textContent + "  ·  notefusion.studio"), margin, H - margin + 2, { maxWidth: W - 2 * margin });
        doc.text(String(i + 1) + " / " + canvases.length, W - margin, H - margin + 2, { align: "right" });
      });
      // The solfa on its own page: the hymn-book layout when there are words.
      doc.addPage();
      var y = drawHead("Tonic Solfa · " + subtitle) + 2;
      doc.setFont(F.mono, "normal"); doc.setFontSize(10); doc.setTextColor(15, 23, 42);
      var lines = result.solfaLines && result.solfaLines.length > 1 ? result.solfaLines : C.renderLines(result.notes || [], C.keyHeader(result.key), result.timeSignature);
      var words = current.lyrics && current.lyrics.trim();
      // The words readied for the font first, so a marked letter is one column wide when the rows are padded.
      var lyrics = words ? T(current.lyrics) : current.lyrics;
      doc.text(T(lines[0] || ""), margin, y); y += 7;
      if (N.has(result.chords)) {
        // Chords, their solfa, the tune (and the words), row by row.
        N.textRows(N.grid(result.notes || [], lyrics, result.chords, result.timeSignature), !!words).forEach(function (line) {
          if (y > H - margin - 10) { doc.addPage(); y = margin + 8; }
          doc.text(T(line), margin, y); y += 4.5;
        });
      } else if (words) {
        C.hymnRows(result.notes || [], lyrics, result.timeSignature).forEach(function (bars) {
          var top = "", bottom = "";
          bars.forEach(function (bar) {
            top += "| "; bottom += "  ";
            bar.forEach(function (cell) {
              var w = Math.max(cell.solfa.length, cell.lyric.length, 2) + 1;
              top += cell.solfa + new Array(w - cell.solfa.length + 1).join(" ");
              bottom += cell.lyric + new Array(w - cell.lyric.length + 1).join(" ");
            });
          });
          top += "|";
          if (y > H - margin - 14) { doc.addPage(); y = margin + 8; }
          doc.text(T(top), margin, y); doc.setTextColor(93, 109, 130); doc.text(T(bottom), margin, y + 4); doc.setTextColor(15, 23, 42);
          y += 11;
        });
      } else {
        lines.slice(1).forEach(function (line) {
          if (y > H - margin - 10) { doc.addPage(); y = margin + 8; }
          doc.text(T(line), margin, y); y += 6;
        });
      }
      if (watermark) watermarkPdf(doc, W, H, F);
      stage.innerHTML = "";
      return doc;
    });
  }

  // ── The seasonal offer (board p-halloween-offer) ─────────────────────────
  // GET /api/offers/current says what runs for this account: each plan's offer price, and the moment it ends (midnight
  // at the end of its last day, in the account's own time zone). While one runs, or a link names one that has ended,
  // assets/offer.js and offer.css load (never otherwise) and the page shows Home's strip to a free account, the offer's
  // line and prices in the plans, and checks out at the offer's price (offerKey). The countdown is the browser's clock
  // against that end; at zero, and whenever the tab comes back, the API is asked again.
  var OFFER_ASSETS = ["/assets/offer.css?v=2", "/assets/offer.js?v=2"];
  var offerNow = null;     // the offer running for this account; null when none (or not known yet)
  var offerEnded = null;   // { key, label } of one that has ended: an old link's, or one that ran out on this page
  var offerRefused = {};   // keys the checkout refused as ended (BILLING_OFFER_ENDED): not shown again on this page
  var offerHidden = {};    // keys whose strip was closed here, should the browser keep no storage
  var offerLinkKey = null; // ?offer=<key> (the email's button) until it has opened the plans
  var offerRead = null;    // the last ask; never rejects, settles once its answer is on the page
  var offerReadAt = 0;
  var offerWatching = false;
  var lastPlans = null;    // the plans on screen { panel, grid, opts, chosenId }: drawn again when the offer changes

  // The email's button (/app?offer=<key>&m=<token>): its click is counted once per tab, signed in or not; the address
  // keeps both through sign-in, and boot() opens the plans.
  (function offerLink() {
    var q = new URLSearchParams(location.search), key = q.get("offer"), m = q.get("m");
    if (key && /^[a-z0-9][a-z0-9-]{0,63}$/i.test(key)) offerLinkKey = key;
    if (!m || !/^[A-Za-z0-9_-]{16,200}$/.test(m)) return;
    var counted = null;
    try { counted = sessionStorage.getItem("nf.offerClick"); } catch (e) { counted = null; }
    if (counted === m) return;
    try { sessionStorage.setItem("nf.offerClick", m); } catch (e) { /* private mode: a reload may count it again */ }
    request("/api/offers/click", { method: "POST", anonymous: true, body: { token: m } }).catch(function () { /* a lost click is only a missing count */ });
  })();

  function offerLive() { return !!(offerNow && window.NfOffer && window.NfOffer.isLive(offerNow, Date.now())); }
  /** A plan's price under the running offer, in minor units; null when no offer covers it. */
  function offerFor(plan) { return offerLive() ? window.NfOffer.offerPrice(plan, offerNow) : null; }
  function offerDismissed(key) {
    if (offerHidden[key]) return true;
    try { return localStorage.getItem(window.NfOffer.dismissKey(key)) === "1"; } catch (e) { return false; }
  }
  function offerSig() {
    return offerLive() ? offerNow.key + "|" + offerNow.endsAtUtc + "|" + JSON.stringify(offerNow.plans) : "none|" + (offerEnded ? offerEnded.key : "");
  }

  /**
   * Asks what runs for this account (`key`: an offer to ask after by name, for the line that says it has ended). The
   * files load only when the answer has something to show; a failure keeps what the page showed.
   */
  function readOffer(key) {
    if (!tokens()) return Promise.resolve();
    var at = epoch, ask = key || offerLinkKey;
    offerReadAt = Date.now();
    offerRead = request("/api/offers/current" + (ask ? "?key=" + encodeURIComponent(ask) : ""))
      .then(function (r) {
        if (at !== epoch) return;
        var o = r && r.offer, ended = r && r.ended && r.ended.key ? { key: r.ended.key, label: r.ended.label } : null;
        var live = o && o.key && !offerRefused[o.key] && Date.parse(o.endsAtUtc) > Date.now() && Array.isArray(o.plans) && o.plans.length ? o : null;
        if (!live && !ended && !offerNow) return;
        return Promise.all(OFFER_ASSETS.map(loadAsset)).then(function () {
          if (at !== epoch) return;
          if (!offerWatching) { offerWatching = true; window.NfOffer.watch(offerRanOut); }
          // One that was running and is not any more has ended, whatever the reason (its day is over, it was switched off).
          var gone = !live && offerNow ? { key: offerNow.key, label: offerNow.label } : null;
          setOffer(live, ended || gone);
        });
      })
      .catch(function () { /* offline or refused: the page keeps what it showed; the next look asks again */ });
    return offerRead;
  }
  /** The ask in flight, waited on for at most 4 s (the plans open at their usual prices rather than not at all). */
  function offerSettled() {
    return offerRead ? Promise.race([offerRead, new Promise(function (r) { setTimeout(r, 4000); })]) : Promise.resolve();
  }

  /** The offer changes: the page's dress, Home's strip, and the plans when they are on screen follow it. */
  function setOffer(offer, ended) {
    var before = offerSig();
    offerNow = offer;
    if (ended) offerEnded = ended;
    if (offerLive()) window.NfOffer.dress(offerNow);
    // Gone: the strip fades in the template's colours first, so the dress comes off after it.
    else if (window.NfOffer) setTimeout(function () { if (!offerLive()) window.NfOffer.dress(null); }, 220);
    renderOfferBanner();
    renderProNudges(); // the Pro card steps aside while an offer's strip shows
    if (offerSig() !== before) redrawPlans(); else syncOfferLine();
    if (window.NfOffer) window.NfOffer.tick();
  }
  /** The countdown reached zero: the strip fades out (200 ms), the prices go back, and the API is asked again. */
  function offerRanOut(end) {
    if (!offerNow || window.NfOffer.endsAt(offerNow) !== end) return;
    var was = offerNow;
    setOffer(null, { key: was.key, label: was.label });
    setTimeout(function () { readOffer(was.key); }, 2000);
  }
  /** The checkout refused the offer's price (its end passed for this account): the usual prices, and the line that says so. */
  function offerWasRefused(o) {
    if (!o) { readOffer(); return; }
    offerRefused[o.key] = true;
    setOffer(offerNow && offerNow.key === o.key ? null : offerNow, { key: o.key, label: o.label });
    readOffer(o.key);
  }
  /** Signed out: nothing of the offer stays (an email's link in the address waits for the next sign-in). */
  function forgetOffer() {
    offerNow = null; offerEnded = null; offerRefused = {}; offerRead = null; lastPlans = null;
    ["offer-bar", "offer-line", "offer-ended-line"].forEach(function (id) { var x = $(id); if (x) x.remove(); });
    if (window.NfOffer) window.NfOffer.dress(null);
  }
  // Back to the tab: a day may have turned, or the offer been switched off, while it was away.
  document.addEventListener("visibilitychange", function () {
    if (document.visibilityState === "visible" && me && !guest && Date.now() - offerReadAt > 15000) readOffer();
  });

  /**
   * Home's strip (P2): free accounts only, while the offer runs, until it is closed on this browser. "See the offer"
   * opens the plans as the email's button does; the close hides the strip for this offer, and the plans keep its prices.
   */
  function renderOfferBanner() {
    var bar = $("offer-bar");
    var want = offerLive() && !guest && !!tokens() && !!sub && !isPro() && !offerDismissed(offerNow.key);
    if (!want) { if (bar) dropOfferBanner(bar); return; }
    var sig = offerNow.key + "|" + offerNow.endsAtUtc + "|" + offerNow.percentOff;
    if (bar && bar.getAttribute("data-sig") === sig && !bar.classList.contains("is-leaving")) return;
    if (bar) bar.remove();
    bar = window.NfOffer.banner(offerNow);
    bar.id = "offer-bar";
    bar.setAttribute("data-sig", sig);
    var key = offerNow.key;
    bar.querySelector(".offer-go").addEventListener("click", function () { track("Offer: see the offer", key); openUpgrade("offer"); });
    bar.querySelector(".offer-x").addEventListener("click", function () {
      offerHidden[key] = true;
      try { localStorage.setItem(window.NfOffer.dismissKey(key), "1"); } catch (e) { /* private mode: hidden for this page */ }
      track("Offer: hid the strip", key);
      var hadFocus = bar.contains(document.activeElement);
      bar.remove();
      // The close is gone from under the keyboard: the page's heading takes the focus rather than the document.
      if (hadFocus) { $("greeting").setAttribute("tabindex", "-1"); $("greeting").focus({ preventScroll: true }); }
    });
    var view = $("view-transcribe");
    view.insertBefore(bar, view.firstChild);
    window.NfOffer.tick();
  }
  // ── Pro, in sight for a free account (board t-pro-nudge; mobile lib/proNudge, components/GoProPill and ProCard) ─────
  // Go Pro in the header and the sidebar, and one slim card above the studio that × puts away for three days in this
  // browser. Nothing blocks or covers anything; Pro members, guests and an account not yet read see none of it.
  var PRO_CARD_KEY = "nf.web.proCard.hiddenUntil", PRO_CARD_SNOOZE_MS = 3 * 24 * 60 * 60 * 1000;
  var proPrice = null, proPriceAsked = false, proMonthly = null;
  function proFree() { return !guest && !!tokens() && !!sub && !isPro(); }
  function proCardHiddenUntil() { try { return Number(localStorage.getItem(PRO_CARD_KEY)) || 0; } catch (e) { return 0; } }
  function renderProNudges() {
    musicPerks();
    if (instVoices && instVoices.length) { applyInstruments(); renderInstruments(); }
    var free = proFree();
    ["topbar-go-pro", "head-go-pro", "side-go-pro"].forEach(function (id) { free ? show($(id)) : hide($(id)); });
    // One offer on Home at a time: a seasonal offer's strip, while it shows, has the card's place.
    free && !$("offer-bar") && proCardHiddenUntil() <= Date.now() ? show($("pro-card")) : hide($("pro-card"));
    if (free && !proPriceAsked) loadProPrice();
  }
  /** The region's monthly Pro plan, read once: the card and the sidebar say "₦7,500 a month". */
  function loadProPrice() {
    proPriceAsked = true;
    request("/api/billing/plans").then(function (list) {
      plansCache = plansCache || list;
      var m = (list || []).filter(function (p) { return p.interval === "monthly" || p.interval === 0; })[0];
      if (!m) return;
      proMonthly = m; proPrice = money(m) + " a month";
      $("pro-card-price").textContent = proPrice;
      $("side-go-pro-text").textContent = "Go Pro · " + proPrice;
    }, function () { proPriceAsked = false; });
  }
  function goPro(where) { track("Go Pro", where); openUpgrade("nudge", null, proMonthly ? proMonthly.id : undefined); }
  $("topbar-go-pro").addEventListener("click", function () { goPro("header"); });
  $("head-go-pro").addEventListener("click", function () { goPro("header"); });
  $("side-go-pro").addEventListener("click", function () { goPro("sidebar"); });
  $("pro-card-go").addEventListener("click", function () { goPro("home card"); });
  $("pro-card-x").addEventListener("click", function () {
    try { localStorage.setItem(PRO_CARD_KEY, String(Date.now() + PRO_CARD_SNOOZE_MS)); } catch (e) { /* private mode: hidden for this page */ }
    track("Pro card: hid");
    var hadFocus = $("pro-card").contains(document.activeElement);
    hide($("pro-card"));
    if (hadFocus) { $("greeting").setAttribute("tabindex", "-1"); $("greeting").focus({ preventScroll: true }); }
  });

  function dropOfferBanner(bar) {
    if (bar.classList.contains("is-leaving")) return;
    if (glide() === "auto") { bar.remove(); return; }
    bar.classList.add("is-leaving");
    setTimeout(function () { bar.remove(); }, 200);
  }

  /**
   * The plans' first line, under their title: the offer's line while it runs (P3), else, once one has ended, "The
   * Halloween offer has ended." (P5). Only while the dialog shows plans: a member's membership alone has neither.
   */
  function syncOfferLine() {
    var head = document.querySelector("#upgrade-panel .pay-head"), line = $("offer-line"), note = $("offer-ended-line");
    var plansShown = !$("upgrade-panel").classList.contains("hidden") &&
      (!$("upgrade-free").classList.contains("hidden") || !$("plans-extend").classList.contains("hidden"));
    var live = plansShown && offerLive(), ended = plansShown && !offerLive() && !!offerEnded && !!window.NfOffer;
    var sig = live ? offerNow.key + "|" + offerNow.endsAtUtc : "";
    if (line && (!live || line.getAttribute("data-sig") !== sig)) { line.remove(); line = null; }
    if (live && !line) {
      line = window.NfOffer.plansLine(offerNow);
      line.id = "offer-line"; line.setAttribute("data-sig", sig);
      head.parentNode.insertBefore(line, head.nextSibling);
      window.NfOffer.tick();
    }
    if (note && (!ended || note.getAttribute("data-key") !== offerEnded.key)) { note.remove(); note = null; }
    if (ended && !note) {
      note = window.NfOffer.endedNote(offerEnded);
      note.id = "offer-ended-line"; note.setAttribute("data-key", offerEnded.key);
      head.parentNode.insertBefore(note, head.nextSibling);
    }
  }
  /** The plans on screen, drawn again at the prices that now apply, the plan chosen kept. */
  function redrawPlans() {
    var lp = lastPlans;
    if (!lp || $("upgrade-panel").classList.contains("hidden") || lp.grid.offsetParent === null) { syncOfferLine(); return; }
    var opts = {};
    for (var k in lp.opts) opts[k] = lp.opts[k];
    opts.want = lp.chosenId; opts.fromOffer = false;
    loadPlans(lp.panel, lp.grid, opts);
  }

  // ── Upgrade ──────────────────────────────────────────────────────────────
  var plansCache = null;
  var choirPlansCache = null;
  var singlePlansCache = null;
  /** A choir plan (a director's, seating singers): listed apart, at /api/billing/plans/choir. */
  function isChoirPlan(plan) { return !!(plan && plan.choirSeats); }
  /** The account directs a choir, running or lapsed: buying a choir plan adds time to it. */
  function leadsChoir() { return !!((sub && sub.choirRole === "director") || (choir && choir.role === "director")); }
  function isYearly(plan) { return plan.interval === "yearly" || plan.interval === 1; }
  function isLifetimePlan(plan) { return plan.interval === "lifetime" || plan.interval === 2; }
  /**
   * The one-song purchase: one more transcription, no membership (BillingInterval.Single). Listed apart, at
   * /api/billing/plans/single: an older copy of this page labels every plan in the main list "Monthly".
   */
  function isSinglePlan(plan) { return plan.interval === "single"; }
  /** Pay per song's pack: five songs to unlock in one payment (PlanDto.songs; listed only while the switch is on). */
  function isSongPack(plan) { return isSinglePlan(plan) && (plan.songs || 1) > 1; }
  function isOneSong(plan) { return isSinglePlan(plan) && !isSongPack(plan); }
  /** 100 Notes credits (GET /api/billing/plans/notes, Pro members only): bought from the Notes view, never in the plans. */
  function isNotesPlan(plan) { return plan.interval === "notesPack"; }
  /** The Christmas carol pack (GET /api/billing/plans/carols, an account without every carol): bought from Carols alone. */
  function isCarolPlan(plan) { return plan.interval === "carolPack"; }
  /**
   * The plan picker: one tile per plan, the yearly one chosen to start with, and a single button that
   * says what will be charged. One payment covers one period, so the copy never promises a renewal.
   * opts.single offers the one-song purchase too (the plans dialog for a free account; never the result page, whose
   * offer is what Pro unlocks on that sheet): Pro Monthly leads and the song is listed once asked for (pro-first.js).
   */
  function loadPlans(panel, grid, opts) {
    opts = opts || {};
    show(panel);
    lastPlans = { panel: panel, grid: grid, opts: opts, chosenId: null };
    if (!plansCache) { grid.innerHTML = ""; for (var i = 0; i < 2; i++) { var sk = document.createElement("div"); sk.className = "skel skel-plan"; grid.appendChild(sk); } }
    var p = plansCache ? Promise.resolve(plansCache) : request("/api/billing/plans").then(function (list) { plansCache = list; return list; });
    // The choir plans are listed apart by the API; a failure there leaves the Pro plans on sale.
    var pc = !opts.choir ? Promise.resolve([])
      : choirPlansCache ? Promise.resolve(choirPlansCache)
      : request("/api/billing/plans/choir").then(function (list) { choirPlansCache = list || []; return choirPlansCache; }, function () { return []; });
    // The one-song purchase, for a free account only; a failure there leaves Pro on sale.
    var ps = !(opts.single && !isPro()) ? Promise.resolve([])
      : singlePlansCache ? Promise.resolve(singlePlansCache)
      : request("/api/billing/plans/single?packs=true").then(function (list) { singlePlansCache = list || []; return singlePlansCache; }, function () { return []; });
    // The offer's answer, when one is on its way, so the plans open at the prices that apply (offerSettled).
    Promise.all([p, pc, ps, offerSettled()]).then(function (all) {
      if (lastPlans && lastPlans.grid !== grid) return; // other plans were opened meanwhile
      var plans = all[0], choirPlans = (all[1] || []).slice().sort(function (a, b) { return a.amountMinor - b.amountMinor; });
      grid.innerHTML = "";
      grid.classList.add("plan-picker");
      // An API from before the split still lists it in the main list; either way it is shown as one song.
      var single = opts.single && !isPro() ? ((all[2] || []).find(isOneSong) || plans.find(isOneSong) || null) : null;
      // Pay per song: five songs at once, listed beside the one song (only while the server's switch is on).
      var pack = opts.single && !isPro() ? ((all[2] || []).find(isSongPack) || null) : null;
      plans = plans.filter(function (x) { return !isSinglePlan(x); });
      // Unlock this song: the one song chosen and the pack beside it, nothing else (Pro is the bar's own "or get Pro").
      if (opts.unlockJobId) plans = [];
      if (!plans.length && !single && !choirPlans.length) {
        grid.textContent = "No plan is available for your region yet. Email ";
        var mail = document.createElement("a"); mail.href = "mailto:hello@notefusion.studio"; mail.textContent = "hello@notefusion.studio";
        grid.appendChild(mail); grid.appendChild(document.createTextNode(" and we'll help you pay."));
        return;
      }
      var monthly = plans.find(function (x) { return !isYearly(x) && !isLifetimePlan(x); });
      // Pro first (assets/pro-first.js): where the one-song purchase is on sale, Pro Monthly leads, its value set against
      // the song's own price, and the song waits under "Just this one song?" until asked for. Naira opens on the monthly
      // plan too: ₦60,000 as the first price anyone sees reads as a wall, while ₦7,500 a month is a decision. Elsewhere,
      // with no song on sale, the yearly saving leads, as before.
      var pf = single && window.NfProFirst
        ? window.NfProFirst.proFirst(plans.concat([single]), { monthlyAmountMinor: monthly ? offerFor(monthly) || 0 : 0 })
        : null;
      if (pf && !pf.applies) pf = null;
      if (opts.unlockJobId) pf = null;
      if (pf) monthly = pf.monthly;
      var monthlyFirst = !!monthly && (!!pf || String(monthly.currency).toUpperCase() === "NGN");
      var ordered = plans.slice().sort(function (a, b) {
        var ya = isYearly(a) ? 1 : 0, yb = isYearly(b) ? 1 : 0;
        return monthlyFirst ? ya - yb : yb - ya;
      });
      // The song is listed only once asked for ("Just this one song?"), quietly, under Pro; or alone when Pro is not on
      // sale (or this page could not load pro-first.js).
      var singleShown = !!single && (!pf || String(opts.want || "") === String(single.id) || opts.want === single.code);
      if (single && singleShown) ordered.push(single);
      if (pack && singleShown) ordered.push(pack);
      var firstOwn = ordered.filter(function (x) { return x !== single && x !== pack; })[0];
      var chosen = pf ? pf.monthly : single && !plans.length ? single : (firstOwn || ordered[0]);
      if (pf) track("Pro first: shown");
      // From the offer (its email's button, Home's strip) Pro Monthly is the one chosen, at its offer price.
      if (opts.fromOffer && monthly && offerFor(monthly)) chosen = monthly;
      // The choir plans fold into one row under the rest, "For choir directors ›", which swaps the list to them with a
      // Back (board m-ux-medium W3e; the phone's Upgrade does the same): one director pays and the whole choir is Pro.
      var choirMonthly = choirPlans.find(function (x) { return !isYearly(x); });
      var ownChoice = chosen;
      // A director renewing their choir starts on the choir plans; anyone else on what they would buy for themselves.
      var showingChoir = !!choirPlans.length && (opts.choirFirst || leadsChoir() || !ordered.length);
      if (showingChoir) chosen = choirPlans[0];
      // "Add another month" (Account) starts on the month it says, a director's choir plans aside.
      if (opts.monthly && monthly) { chosen = ownChoice = monthly; showingChoir = false; }
      // A plan picked on the pricing page is the one chosen here too, while its checkout opens and if it cannot.
      var wanted = opts.want ? ordered.concat(choirPlans).filter(function (x) { return String(x.id) === String(opts.want) || x.code === opts.want; })[0] : null;
      if (wanted) { chosen = wanted; showingChoir = isChoirPlan(wanted); if (!showingChoir) ownChoice = wanted; }
      var options = document.createElement("div"); options.className = "plan-options"; options.setAttribute("role", "radiogroup"); options.setAttribute("aria-label", "Choose a plan");
      var cta = document.createElement("button"); cta.type = "button"; cta.className = "btn btn-primary btn-pay";
      function label(plan) { return isChoirPlan(plan) ? (isYearly(plan) ? "Choir · Yearly" : "Choir · Monthly") : isSongPack(plan) ? plan.songs + " songs" : isSinglePlan(plan) ? "Just this song" : isLifetimePlan(plan) ? "Lifetime" : isYearly(plan) ? "Yearly" : "Monthly"; }
      function per(plan) { return isSinglePlan(plan) || isLifetimePlan(plan) ? "once" : isYearly(plan) ? "a year" : "a month"; }
      // Pay with OPay (naira one-offs, Bachs): under the usual button where the API lists it for the chosen plan.
      var opayBtn = document.createElement("button"); opayBtn.type = "button"; opayBtn.className = "btn btn-ghost btn-pay"; opayBtn.hidden = true;
      var opayFine = document.createElement("p"); opayFine.className = "pay-fine"; opayFine.hidden = true;
      var fine = document.createElement("p"); fine.className = "pay-fine";
      // A checkout that will not open says so here, above the button, not in the page behind the dialog.
      var payError = document.createElement("p"); payError.className = "pay-error"; payError.setAttribute("role", "alert"); payError.hidden = true;
      // Renewing automatically (Bachs subscriptions): where the API says a plan can renew (standard dollar Pro and choir,
      // on a card), the checkout is a subscription, said plainly on the button and under it, with an email before every
      // charge (RenewalNotices on the server). Never at an offer's price (Bachs gives recurring products no discount) nor
      // for Pro that already renews: those stay one payment for one period.
      function renewable(plan) {
        return !!plan.autoRenew && !offerFor(plan) && !(webRenews() && !isChoirPlan(plan));
      }
      function renderCta() {
        if (lastPlans && lastPlans.grid === grid) lastPlans.chosenId = chosen.id;
        cta.innerHTML = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-lock"/></svg>';
        // What the money buys, as one period ("Pay ₦7,500 for 1 month of Pro"): "₦7,500 a month" read as a renewal.
        // Under an offer, its price ("Pay $6.99 for 1 month of Pro").
        var span = isLifetimePlan(chosen) ? "" : "1 " + (isYearly(chosen) ? "year" : "month");
        var offered = offerFor(chosen), cost = offered ? money({ amountMinor: offered, currency: chosen.currency }) : money(chosen);
        var renewing = renewable(chosen), every = isYearly(chosen) ? "year" : "month";
        cta.appendChild(document.createTextNode(renewing
          ? "Subscribe — " + money(chosen) + " a " + every
          : isSongPack(chosen)
          ? "Buy " + chosen.songs + " songs — " + money(chosen)
          : isSinglePlan(chosen)
          ? "Buy this song — " + money(chosen)
          : isChoirPlan(chosen)
            ? (leadsChoir() ? "Add choir time — " : "Start your choir — ") + money(chosen) + " for " + span
            : "Pay " + cost + (span ? " for " + span + " of Pro" : " for Pro for life")));
        fine.innerHTML = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-lock"/></svg>';
        // Adding time: the date it would run to, so a member sees what the payment buys before paying.
        var until = extendedEnd(chosen);
        fine.appendChild(document.createTextNode(renewing
          ? (chosen.currency === "NGN"
              // Naira renews on the card it was paid with (Paystack); a transfer or USSD payment cannot be charged again.
              ? "Secure checkout. Paid by card, it renews automatically: " + money(chosen) + " now and every " + every + " until you stop it in Account. Paid by bank transfer or USSD, it is one payment for one " + every + ". "
              : "Secure checkout. Renews automatically: your card is charged " + money(chosen) + " now and every " + every + " until you stop it in Account. ")
            + "We email you " + (isYearly(chosen) ? "7" : "3") + " days before each renewal, and stopping keeps the time you've paid for."
          : isSongPack(chosen)
          ? "Secure checkout. One payment, " + chosen.songs + " songs to unlock whenever you like" + (opts.unlockJobId ? ", this one first" : "") + ". They never expire."
          : isSinglePlan(chosen) && (opts.unlockJobId || payPerSong())
          ? "Secure checkout. One payment, " + (opts.unlockJobId ? "this song" : "one song to unlock") + " for good. It never expires."
          : isSinglePlan(chosen)
          ? "Secure checkout. One payment, one transcription that never expires."
          : until
            ? "Secure checkout. It starts when your current time ends: " + (isChoirPlan(chosen) ? "your choir's Pro" : "Pro") + " until " + longDate(until) + ". Nothing renews without you."
          : offered
            ? window.NfOffer.payFine(chosen.interval)
          : isChoirPlan(chosen)
            ? "Secure checkout. One payment covers the whole choir for the period; nothing renews without you. You'll get an invite link for your singers."
            : "Secure checkout. One payment covers the whole period; nothing renews without you."));
        var opay = !!(window.NfOpay && window.NfOpay.offered(chosen, offerFor(chosen)));
        opayBtn.hidden = !opay;
        opayBtn.textContent = "Pay with OPay";
        // A naira plan that would renew on a card is one period through OPay: said only where the dialog speaks of renewing.
        opayFine.hidden = !(opay && renewing);
        opayFine.textContent = "With OPay: one payment, no auto-renew.";
        payError.hidden = true;
      }
      var seats = (choirPlans[0] && choirPlans[0].choirSeats) || 25;
      /** The list as it stands: the plans for oneself and the choir row, or the choir plans with a way back. */
      function renderOptions() {
        options.innerHTML = "";
        if (showingChoir) {
          if (ordered.length) {
            var back = document.createElement("button"); back.type = "button"; back.className = "btn-link plan-back";
            back.innerHTML = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-back"/></svg>All plans';
            back.addEventListener("click", function () { showingChoir = false; chosen = ownChoice; renderOptions(); renderCta(); options.querySelector(".choir-row").focus(); });
            options.appendChild(back);
          }
          var head = document.createElement("p"); head.className = "plan-group muted small"; head.setAttribute("role", "presentation");
          head.textContent = "For choir directors — Pro for you and up to " + seats + " singers, one shared library";
          options.appendChild(head);
          choirPlans.forEach(addOption);
          return;
        }
        ordered.forEach(addOption);
        // "Just this one song?": the song, asked for, joins the list under Pro (and is chosen), in a quieter style.
        if (pf && !singleShown && !opts.unlockJobId) {
          var reveal = document.createElement("button"); reveal.type = "button"; reveal.className = "btn-link plan-single-reveal";
          reveal.textContent = pf.revealLabel;
          reveal.addEventListener("click", function () {
            track("Pro first: single revealed");
            singleShown = true; ordered.push(single); if (pack) ordered.push(pack); chosen = ownChoice = single;
            renderOptions(); renderCta();
            var on = options.querySelector(".plan-opt.on"); if (on) on.focus();
          });
          options.appendChild(reveal);
        }
        if (!choirPlans.length) return;
        var row = document.createElement("button"); row.type = "button"; row.className = "choir-row";
        var from = choirMonthly || choirPlans[0];
        row.innerHTML = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-choir"/></svg><span><b>For choir directors</b><small></small></span><svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-chev"/></svg>';
        row.querySelector("small").textContent = "Pro for you and up to " + seats + " singers · from " + money(from) + " " + per(from);
        row.addEventListener("click", function () {
          track("Plans: choir directors");
          showingChoir = true; chosen = choirPlans[0]; renderOptions(); renderCta();
          var first = options.querySelector(".plan-back") || options.querySelector(".plan-opt.on");
          if (first) first.focus();
        });
        options.appendChild(row);
      }
      function addOption(plan) {
        var opt = document.createElement("button"); opt.type = "button"; opt.setAttribute("role", "radio");
        opt.className = "plan-opt" + (pf && plan === pf.monthly ? " plan-opt--lead" : pf && isSinglePlan(plan) ? " plan-opt--quiet" : "");
        var top = document.createElement("span"); top.className = "plan-opt-top";
        var name = document.createElement("span"); name.className = "plan-opt-name"; name.textContent = label(plan);
        top.appendChild(name);
        var base = isChoirPlan(plan) ? choirMonthly : monthly;
        var saving = isYearly(plan) && base ? Math.round(100 - (plan.amountMinor / (base.amountMinor * 12)) * 100) : 0;
        // Under an offer the plan's tag is the offer's ("Halloween · 30% off", in the season's wash) in place of the
        // saving, and its old price is struck before the new one (P3).
        var offered = offerFor(plan);
        if (offered) { var otag = document.createElement("span"); otag.className = "plan-opt-tag offer-tag"; otag.textContent = window.NfOffer.tagText(offerNow); top.appendChild(otag); }
        else if (saving > 0) { var tag = document.createElement("span"); tag.className = "plan-opt-tag"; tag.textContent = "Save " + saving + "%"; top.appendChild(tag); }
        var price = document.createElement("span"); price.className = "plan-opt-price";
        if (offered) {
          var was = document.createElement("s"); was.innerHTML = '<span class="sr-only">Was </span>'; was.appendChild(document.createTextNode(money(plan)));
          var nowSr = document.createElement("span"); nowSr.className = "sr-only"; nowSr.textContent = ", now ";
          price.appendChild(was); price.appendChild(nowSr);
          price.appendChild(document.createTextNode(money({ amountMinor: offered, currency: plan.currency })));
        } else price.textContent = money(plan);
        var small = document.createElement("small"); small.textContent = isSinglePlan(plan) ? " once" : " / " + (isLifetimePlan(plan) ? "once" : isYearly(plan) ? "year" : "month"); price.appendChild(small);
        if (isSinglePlan(plan)) { var noSub = document.createElement("span"); noSub.className = "plan-opt-tag"; noSub.textContent = "No subscription"; top.appendChild(noSub); }
        else if (pf && plan === pf.monthly && !offered) { var rec = document.createElement("span"); rec.className = "plan-opt-tag"; rec.textContent = "Recommended"; top.appendChild(rec); }
        var note = document.createElement("span"); note.className = "plan-opt-note";
        note.textContent = isSongPack(plan)
          ? (opts.unlockJobId ? "This song, and " + (plan.songs - 1) + " more to unlock whenever you like" : plan.songs + " songs to unlock whenever you like")
          : isSinglePlan(plan) && (opts.unlockJobId || payPerSong())
          ? (opts.unlockJobId ? "The whole sheet, its playback and the parts" : "Unlock one song: the whole sheet, its playback and the parts")
          : isSinglePlan(plan)
          ? "One more transcription, any recording or song link."
          : isChoirPlan(plan)
            ? "Pro for you and up to " + (plan.choirSeats || 25) + " singers, 60 songs a month shared, one library" + (isYearly(plan) ? ", paid once a year" : "")
          : isYearly(plan)
            ? money({ amountMinor: Math.round((offered || plan.amountMinor) / 12), currency: plan.currency }) + " a month, paid once a year"
            : isLifetimePlan(plan) ? "Pay once, Pro for good"
            : pf && plan === pf.monthly ? pf.valueLine : "Pay month by month";
        var dot = document.createElement("span"); dot.className = "plan-opt-dot"; dot.setAttribute("aria-hidden", "true");
        opt.appendChild(dot); opt.appendChild(top); opt.appendChild(price); opt.appendChild(note);
        function select() {
          chosen = plan;
          options.querySelectorAll(".plan-opt").forEach(function (o) { var on = o === opt; o.classList.toggle("on", on); o.setAttribute("aria-checked", String(on)); o.tabIndex = on ? 0 : -1; });
          renderCta();
        }
        opt.addEventListener("click", select);
        options.appendChild(opt);
        if (plan === chosen) { opt.classList.add("on"); opt.setAttribute("aria-checked", "true"); } else opt.setAttribute("aria-checked", "false");
        opt.tabIndex = plan === chosen ? 0 : -1;
      }
      // A radio group as the keyboard expects one: Tab reaches the chosen plan, the arrows move the choice (and Home, End).
      options.addEventListener("keydown", function (e) {
        var radios = Array.prototype.slice.call(options.querySelectorAll(".plan-opt")), at = radios.indexOf(document.activeElement);
        if (at < 0) return;
        var next = e.key === "ArrowDown" || e.key === "ArrowRight" ? (at + 1) % radios.length
          : e.key === "ArrowUp" || e.key === "ArrowLeft" ? (at - 1 + radios.length) % radios.length
          : e.key === "Home" ? 0 : e.key === "End" ? radios.length - 1 : -1;
        if (next < 0) return;
        e.preventDefault();
        radios[next].focus(); radios[next].click();
      });
      renderOptions();
      renderCta();
      cta.addEventListener("click", function () {
        if (pf && !isChoirPlan(chosen)) track(isSinglePlan(chosen) ? "Pro first: single bought" : "Pro first: pro");
        if (opts.unlockJobId) track("Unlock: checkout", chosen.code || String(chosen.id));
        checkout(chosen, cta, { other: opayBtn, autoRenew: renewable(chosen), unlockJobId: opts.unlockJobId && isSinglePlan(chosen) ? opts.unlockJobId : null });
      });
      opayBtn.addEventListener("click", function () {
        if (opts.unlockJobId) track("Unlock: checkout", chosen.code || String(chosen.id));
        checkout(chosen, opayBtn, { other: cta, payWith: "opay", unlockJobId: opts.unlockJobId && isSinglePlan(chosen) ? opts.unlockJobId : null });
      });
      // The price and the button stay at the bottom of the dialog while the plans scroll above them
      // (board l-ux-high/03b): on a phone Pay sat about a screen below the fold.
      var foot = document.createElement("div"); foot.className = "pay-foot";
      // Who to ask and the terms, beside Pay (board m-ux-medium W3f).
      var help = document.createElement("p"); help.className = "pay-help";
      help.innerHTML = 'Help &amp; refunds: <span><a href="mailto:hello@notefusion.studio">hello@notefusion.studio</a> · <a href="/terms" target="_blank" rel="noopener">Terms</a></span>';
      foot.appendChild(payError); foot.appendChild(cta); foot.appendChild(opayBtn); foot.appendChild(opayFine); foot.appendChild(fine); foot.appendChild(help);
      grid.appendChild(options); grid.appendChild(foot);
      syncOfferLine();
    }).catch(function () {
      // A way to ask again where the plans should be, not only the words.
      grid.textContent = "Plans could not be loaded right now. ";
      var again = document.createElement("button");
      again.type = "button"; again.className = "btn btn-ghost btn-sm"; again.textContent = "Try again";
      again.addEventListener("click", function () { loadPlans(panel, grid, opts); });
      grid.appendChild(again);
    });
  }

  /**
   * When a period bought now would end, for a member adding time (Pro of their own, or a director's choir): it runs on
   * from the current end, a calendar month or year (the API's BillingPeriod: a 31st lands on a shorter month's last day).
   * Null when nothing is being extended.
   */
  function extendedEnd(plan) {
    if (isSinglePlan(plan) || isLifetimePlan(plan) || !sub) return null;
    var end = isChoirPlan(plan) ? (leadsChoir() ? sub.choirPeriodEndUtc : null) : (isPro() && !proViaChoir() && !sub.isLifetime ? sub.currentPeriodEndUtc : null);
    var from = end ? new Date(Math.max(Date.now(), Date.parse(end))) : null;
    if (!from || isNaN(from)) return null;
    var y = from.getUTCFullYear() + (isYearly(plan) ? 1 : 0), m = from.getUTCMonth() + (isYearly(plan) ? 0 : 1);
    var lastDay = new Date(Date.UTC(y, m + 1, 0)).getUTCDate();
    return new Date(Date.UTC(y, m, Math.min(from.getUTCDate(), lastDay), from.getUTCHours(), from.getUTCMinutes()));
  }
  function money(plan) {
    var amount = plan.amountMinor / 100;
    // narrowSymbol: "₦7,500", not "NGN 7,500", whatever the browser's own locale is.
    try { return new Intl.NumberFormat(undefined, { style: "currency", currency: plan.currency, currencyDisplay: "narrowSymbol", maximumFractionDigits: amount % 1 ? 2 : 0 }).format(amount); }
    catch (e) { return plan.currency + " " + amount.toFixed(2); }
  }

  /**
   * The checkout opens in this tab; client "web" has the provider's return page bring the browser back
   * to /app?paid=1 rather than to the app's deep link. What the membership was before leaving is kept,
   * so the return can tell a payment that landed from Pro that was already there.
   */
  /** Only the providers' hosted checkouts are followed: https on Paystack, Bachs or Flutterwave, nothing else. */
  function trustedCheckout(url) {
    try {
      var u = new URL(url);
      return u.protocol === "https:" && /(^|\.)(paystack\.com|paystack\.co|bachs\.io|flutterwave\.com)$/i.test(u.hostname);
    } catch (e) { return false; }
  }
  /**
   * opts (a Notes pack's): notesBought, the credits bought before this one (the return compares); say(text), where a
   * checkout that does not open is told, and with no button on screen its "Opening secure checkout…" too (the app's alert
   * is the studio's, out of sight in Notes).
   */
  function checkout(plan, btn, opts) {
    opts = opts || {};
    btn.disabled = true;
    // The plans dialog's other pay button waits too: one checkout at a time, whichever button opened it.
    if (opts.other) opts.other.disabled = true;
    var label = btn.innerHTML;
    // Started with no button on screen (the pricing page's plan, "What stopped you?"'s Try again), the wait is said in
    // the plans dialog's reason line when it is open, else in the page's alert.
    var note = null;
    if (btn.isConnected) btn.textContent = "Opening secure checkout…";
    else if (!$("upgrade-panel").classList.contains("hidden")) { note = $("upgrade-reason"); $("upgrade-reason-text").textContent = "Opening secure checkout…"; show(note); }
    else if (opts.say) opts.say("Opening secure checkout…");
    else { note = $("app-alert"); alertIn(note, "info", "Opening secure checkout…"); }
    track("Checkout started", plan.id);
    // At an offer's price the checkout names the offer; the API prices it again for this account and refuses it once
    // the offer has ended for them (BILLING_OFFER_ENDED).
    var body = { planId: plan.id, client: "web" }, offerAsked = offerFor(plan) ? offerNow : null;
    if (offerAsked) body.offerKey = offerAsked.key;
    else if (opts.autoRenew) body.autoRenew = true;
    if (opts.payWith === "opay" && window.NfOpay) body = window.NfOpay.body(body);
    // Unlock this song: the payment unlocks this job as it lands (the server checks it is this account's, locked).
    if (opts.unlockJobId) body.unlockJobId = opts.unlockJobId;
    request("/api/billing/checkout", { method: "POST", body: body })
      .then(function (session) {
        if (!session || !trustedCheckout(session.checkoutUrl)) throw new ApiError(502, { code: "BILLING_CHECKOUT_URL" });
        var provider = "";
        try { provider = new URL(session.checkoutUrl).hostname; } catch (e) { /* ignore */ }
        openedHere = true;
        saveCheckout({
          // What "What stopped you?" needs if this comes back unpaid: the checkout's id, and the plan "Try again" reopens.
          reference: session.reference,
          plan: { id: plan.id, code: plan.code, name: plan.name, amountMinor: plan.amountMinor, currency: plan.currency, interval: plan.interval, choirSeats: plan.choirSeats || null },
          planId: plan.id, startedAt: Date.now(), wasActive: isPro(), periodEnd: (sub && sub.currentPeriodEndUtc) || null,
          lifetime: !!(sub && sub.isLifetime), planCode: (sub && sub.planCode) || null, userId: (me && me.id) || null,
          // A one-song purchase lands as one more bought transcription, not as Pro; and the song link that
          // was refused is put back in the box on the way back, so the person carries on where they were.
          single: isSinglePlan(plan), bought: (sub && sub.boughtTranscriptionsTotal) || 0,
          link: isSinglePlan(plan) ? ($("link-url").value || "").trim() : "",
          // A choir plan lands as the choir's own period moving on, whatever the account's own Pro does.
          choir: isChoirPlan(plan), choirPeriodEnd: (sub && sub.choirPeriodEndUtc) || null,
          // A Notes pack lands as Notes' count of credits bought moving on (its home's credits.boughtTotal), not on the plan.
          notes: isNotesPlan(plan), notesBought: opts.notesBought || 0,
          // The carol pack lands as the carols' access turning "owned" (GET /api/carols), not on the plan either.
          carols: isCarolPlan(plan),
          // Bought from Unlock this song: the return reads that job until it is whole, then opens it.
          unlockJobId: opts.unlockJobId || null
        });
        return trackNow("Checkout opened", provider).then(function () { location.assign(session.checkoutUrl); });
      })
      .catch(function (err) {
        btn.innerHTML = label; // the page stays, so the button reads as it did (on success the page is leaving)
        if (note) hide(note);
        // An earlier checkout turned out to be paid: nothing to buy, so this is the welcome, not an error.
        if (err instanceof ApiError && err.code === "BILLING_PAYMENT_ALREADY_RECEIVED") {
          var before = { wasActive: isPro(), periodEnd: (sub && sub.currentPeriodEndUtc) || null, single: isSinglePlan(plan), choir: isChoirPlan(plan), notes: isNotesPlan(plan), carols: isCarolPlan(plan) };
          return request("/api/billing/my-subscription").then(function (s) { paymentDone(s, before); })
            .catch(function () { alertIn($("app-alert"), "success", err.message); });
        }
        track("Checkout failed", (err instanceof ApiError ? err.code + " (HTTP " + err.status + ")" : (err && err.message) || "Network error") + " · app");
        // The offer ended before the checkout opened: the plans at their usual prices, with the line that says so (P5).
        if (err instanceof ApiError && err.code === "BILLING_OFFER_ENDED") {
          offerWasRefused(offerAsked);
          if ($("upgrade-panel").classList.contains("hidden")) alertIn($("app-alert"), "info", err.message);
          return;
        }
        var text =(err instanceof ApiError && err.message) || "We couldn't open the payment page just now. Please try again in a minute.";
        var box = !$("upgrade-panel").classList.contains("hidden") && document.querySelector("#upgrade-panel .plans:not(.hidden) .pay-error");
        if (opts.say) opts.say(text);
        else if (box) { box.textContent = text; box.hidden = false; }
        else alertIn($("app-alert"), "danger", text);
      })
      .finally(function () { btn.disabled = false; if (opts.other) opts.other.disabled = false; });
  }

  // ── Back from checkout: Pro unlocks the moment the payment lands ────────
  // The provider's webhook and the browser's return race each other, so the page asks the API to confirm at once,
  // then after 3, 6, 12 and 20 s, then every 30 s for ten minutes; failures are silent retries. Never while the tab
  // is hidden: coming back to it asks at once (below).
  var CHECKOUT_KEY = "nf.checkout";
  var CHECKOUT_TTL = 2 * 60 * 60 * 1000;
  var PAY_STEPS_MS = [3000, 6000, 12000, 20000], PAY_EVERY_MS = 30000, PAY_SLOW_AFTER = 60 * 1000, PAY_WATCH_FOR = 10 * 60 * 1000;
  var payWatch = null;    // { snap, started, checks, timer, busy, slow, quiet, mayAsk } while a payment is being confirmed
  var openedHere = false; // this page sent the browser to a checkout (a provider that opened elsewhere leaves it)
  var welcomeReturn = null;
  function readCheckout() {
    try {
      var snap = JSON.parse(localStorage.getItem(CHECKOUT_KEY) || "null");
      // Another account's checkout (a session that ended without Sign out leaves it behind) is not this one's.
      if (snap && snap.userId && me && me.id && snap.userId !== me.id) return null;
      return snap && Date.now() - snap.startedAt < CHECKOUT_TTL ? snap : null;
    } catch (e) { return null; }
  }
  function saveCheckout(snap) { try { localStorage.setItem(CHECKOUT_KEY, JSON.stringify(snap)); } catch (e) { /* private mode */ } }
  function clearCheckout() { try { localStorage.removeItem(CHECKOUT_KEY); } catch (e) { /* ignore */ } }
  function dropParam(name) {
    try {
      var url = new URL(location.href);
      if (!url.searchParams.has(name)) return;
      url.searchParams.delete(name);
      history.replaceState(history.state, "", url.pathname + url.search + url.hash);
    } catch (e) { /* the address keeps it; nothing depends on that */ }
  }
  /**
   * Active, and for someone who was already on Pro, something bought since the snapshot: more time, life, or a new plan.
   * `notes`: Notes' home read with the confirmation, for a Notes pack.
   */
  function paymentLanded(s, snap, notes) {
    // 100 Notes credits bought: Notes' count of credits bought moves on; the plan does not change.
    if (snap && snap.notes) return !!(notes && notes.credits) && (notes.credits.boughtTotal || 0) > (snap.notesBought || 0);
    // The carol pack: the carols' access turns "owned" (`notes` holds GET /api/carols' answer for it).
    if (snap && snap.carols) return !!notes && (notes.access === "owned" || notes.access === "pro");
    // One song bought: the account's bought count moves on; Pro does not change.
    // From Unlock this song, the job itself turning whole says so too (`notes` holds the job read for it).
    if (s && snap && snap.single) return (s.boughtTranscriptionsTotal || 0) > (snap.bought || 0) ||
      (!!snap.unlockJobId && !!notes && !!notes.access && notes.access.state === "whole");
    // A choir plan: the choir's period end moves on (a director may hold Pro of their own beside it).
    if (s && snap && snap.choir) {
      var choirEnd = s.choirPeriodEndUtc ? Date.parse(s.choirPeriodEndUtc) : 0, choirBefore = snap.choirPeriodEnd ? Date.parse(snap.choirPeriodEnd) : 0;
      return choirEnd > choirBefore;
    }
    if (!s || !s.isActive) return false;
    if (!snap || !snap.wasActive) return true;
    var end = s.currentPeriodEndUtc ? Date.parse(s.currentPeriodEndUtc) : 0, before = snap.periodEnd ? Date.parse(snap.periodEnd) : 0;
    return end > before || (s.isLifetime && !snap.lifetime) || (s.planCode || null) !== (snap.planCode || null);
  }
  function showPayToast(slow) {
    var toast = $("pay-toast");
    toast.classList.toggle("is-slow", slow);
    $("pay-toast-title").textContent = slow ? "Your payment is still being confirmed." : "Confirming your payment…";
    var single = !!(payWatch && payWatch.snap && payWatch.snap.single), notes = !!(payWatch && payWatch.snap && payWatch.snap.notes);
    var carols = !!(payWatch && payWatch.snap && payWatch.snap.carols);
    $("pay-toast-sub").textContent = slow
      ? (carols ? "Every carol opens automatically the moment it lands — you can keep working."
        : notes ? "Your Notes credits are added automatically the moment it lands — you can keep working."
        : single ? "Your song unlocks automatically the moment it lands — you can keep working." : "Pro unlocks automatically the moment it lands — you can keep working.")
      : "This usually takes a few seconds.";
    show(toast);
  }
  /**
   * quiet: no "Confirming…" note, because nothing says a payment was made (Back from the provider, a later visit).
   * mayAsk: the browser has just come back from the payment page (the provider's return, Back), so a first check that
   * finds nothing paid reports the return and may ask "What stopped you?"; a later visit only watches.
   */
  function watchPayment(quiet, mayAsk) {
    dropParam("paid");
    if (payWatch) {
      if (!quiet && payWatch.quiet) { payWatch.quiet = false; showPayToast(payWatch.slow); }
      if (mayAsk) payWatch.mayAsk = true;
      checkPayment(); return;
    }
    payWatch = { snap: readCheckout(), started: Date.now(), checks: 0, timer: null, busy: false, slow: false, quiet: !!quiet, mayAsk: !!mayAsk };
    // Back from the payment page, by the provider's return or Back: its own step, before anything is confirmed.
    if (!quiet || mayAsk) track("Checkout returned", (quiet ? "back" : "provider return") + (payWatch.snap && payWatch.snap.planId ? " · " + payWatch.snap.planId : ""));
    if (!quiet) showPayToast(false);
    // The carol pack was bought from Carols: back there, where every carol will open.
    if ((!quiet || mayAsk) && payWatch.snap && payWatch.snap.carols && viewNow === "transcribe") setView("carols");
    // A Notes pack was bought from Notes: back there (the provider returns to /app), where its credits will show.
    if ((!quiet || mayAsk) && payWatch.snap && payWatch.snap.notes) {
      (assistantCheck || checkAssistant()).then(function (on) { if (on && viewNow === "transcribe") setView("assistant"); });
    }
    checkPayment();
  }
  function stopPaymentWatch() {
    if (payWatch) clearTimeout(payWatch.timer);
    payWatch = null;
    hide($("pay-toast"));
  }
  function checkPayment() {
    var w = payWatch;
    if (!w || w.busy) return;
    w.busy = true; clearTimeout(w.timer); w.checks++;
    request("/api/billing/confirm", { method: "POST" })
      .catch(function (err) { if (err.status === 401) stopPaymentWatch(); return null; })
      .then(function (s) {
        // A Notes pack is not on the plan: Notes' own home counts the credits bought (credits.boughtTotal). The carol pack
        // is not either: GET /api/carols says whether this account has every carol.
        if (!s || !w.snap || !(w.snap.notes || w.snap.carols || w.snap.unlockJobId) || payWatch !== w) return [s, null];
        return request(w.snap.unlockJobId ? "/api/transcriptions/jobs/" + encodeURIComponent(w.snap.unlockJobId) + "?backing=false"
          : w.snap.carols ? "/api/carols" : "/api/assistant").then(function (h) { return [s, h]; }, function () { return [s, null]; });
      })
      .then(function (got) {
        var s = got[0];
        w.busy = false;
        if (payWatch !== w) return;
        if (paymentLanded(s, w.snap, got[1])) { paymentDone(s, w.snap); return; }
        // The quick check answered and nothing is paid: report the return, and ask if the API says so.
        if (s && w.mayAsk && !w.askedWhy) { w.askedWhy = true; askWhy(w); }
        var age = Date.now() - w.started;
        if (age >= PAY_SLOW_AFTER && !w.slow) { w.slow = true; if (!w.quiet) showPayToast(true); }
        if (age < PAY_WATCH_FOR) w.timer = setTimeout(payTick, PAY_STEPS_MS[w.checks - 1] || PAY_EVERY_MS);
        else if (!w.reported) {
          // Watched for the full ten minutes and nothing landed: the dashboard's "never confirmed" step.
          w.reported = true;
          track("Payment not confirmed", w.quiet ? "came back without paying (abandoned?)" : "provider sent the browser back, no payment after 10 min");
          // The checking stops here, so the note stops promising it and says what to do if money left the account.
          if (!w.quiet) {
            $("pay-toast-title").textContent = "We haven't seen this payment yet.";
            $("pay-toast-sub").textContent = "If you were charged, email hello@notefusion.studio with your receipt and we'll sort it out. Nothing is charged twice.";
          }
        }
      });
  }
  /** The next check, unless the tab is hidden: then the next look at it asks (the visibilitychange handler below). */
  function payTick() { if (document.visibilityState !== "hidden") checkPayment(); }
  // ── "What stopped you?" (board g-checkout): a checkout that came back unpaid, asked once ──
  var WHY_RULES = "/assets/checkout-exit.js?v=2";
  var WHY_SHEET = ["/assets/checkout-why.css?v=2", "/assets/checkout-why.js?v=2"];
  function lsGet(key) { try { return localStorage.getItem(key); } catch (e) { return null; } }
  function lsSet(key, value) { try { localStorage.setItem(key, value); } catch (e) { /* private mode */ } }
  /**
   * Reports the return (how long the page was open) and, when the API says so, opens the sheet: the API looks at the
   * provider again first, so it only asks when the page shows nothing paid and no transfer under way. Once per
   * checkout; a failure anywhere asks nothing.
   */
  function askWhy(w) {
    var snap = w.snap;
    if (!snap || !snap.reference) return;
    var exitPath = "/api/billing/checkouts/" + encodeURIComponent(snap.reference) + "/exit";
    loadAsset(WHY_RULES).then(function () {
      var X = window.NfCheckoutExit;
      var asked = X.parseAsked(lsGet(X.ASKED_KEY));
      if (!X.shouldReportReturn({ returned: false, check: "unpaid", reference: snap.reference, asked: asked })) return null;
      var seconds = X.secondsOpen(snap.startedAt, Date.now());
      return Promise.all([
        request(exitPath, { method: "POST", body: { secondsOpen: seconds } }),
        isPro() ? Promise.resolve([]) : request("/api/billing/plans/single?packs=true").catch(function () { return []; }),
        Promise.all(WHY_SHEET.map(loadAsset))
      ]).then(function (got) {
        lsSet(X.ASKED_KEY, JSON.stringify(X.rememberAsked(asked, snap.reference)));
        var reply = got[0], song = (got[1] || []).filter(isOneSong)[0];
        // Landed or stopped meanwhile, or the API says not to ask.
        if (!reply || !reply.ask || payWatch !== w) return;
        // The API has just read the page and nothing is paid or on its way: nothing is being confirmed.
        if (!w.quiet) { w.quiet = true; hide($("pay-toast")); }
        window.NfCheckoutWhy.open({
          currency: reply.currency,
          price: X.formatPrice(reply.amountMinor, reply.currency),
          songPrice: song ? X.formatPrice(song.amountMinor, song.currency) : null,
          // A pack is not Pro either: "It's here when you want it." (and no song offered to a Pro member).
          buyingSong: !!snap.single || !!snap.notes,
          keptMinutes: reply.keptMinutes,
          onAnswer: function (reason, note) {
            var body = { secondsOpen: seconds, reason: reason };
            if (note) body.note = note;
            request(exitPath, { method: "POST", body: body }).catch(function () { /* a lost answer is only a missing row */ });
          },
          // The same plan: the API hands back the same checkout while it is kept.
          // A pack's is said in a toast: it was bought from Notes, where the studio's alert is out of sight.
          onTryAgain: function () {
            if (!snap.plan) { openUpgrade(); return; }
            checkout(snap.plan, document.createElement("button"), snap.notes ? { notesBought: snap.notesBought, say: function (t) { showToast(t); } } : null);
          },
          onSong: function () { if (song) checkout(song, document.createElement("button")); }
        });
      });
    }).catch(function () { /* offline or refused: nothing recorded, so nothing to ask */ });
  }
  /** How this page was reached: a Back that reloaded it rather than restoring it from the cache counts as coming back. */
  function cameBack() {
    try { var nav = performance.getEntriesByType("navigation")[0]; return !!nav && nav.type === "back_forward"; } catch (e) { return false; }
  }

  /** The payment landed: the account shows Pro everywhere it shows the plan, then the welcome. */
  function paymentDone(s, snap) {
    if (snap && snap.carols) { carolsBought(s, snap); return; }
    if (snap && snap.notes) { notesBought(s, snap); return; }
    if (snap && snap.single) { snap.unlockJobId ? unlockBought(s, snap) : songBought(s, snap); return; }
    if (snap && snap.choir) { choirBought(s, snap); return; }
    stopPaymentWatch(); clearCheckout();
    sub = s;
    track(snap && snap.wasActive ? "Added Pro time" : "Went Pro");
    track("Payment confirmed", snap && snap.planId ? String(snap.planId) : null);
    renderWho();
    if (!$("view-account").classList.contains("hidden")) renderAccount();
    hide($("upgrade-panel")); hide($("r-upgrade")); hide($("r-watermark"));
    if (current && current.result) showResult(current.result);
    openProWelcome(snap);
  }
  /**
   * One song paid for: the counts move on everywhere they show, the link that was refused goes back in the
   * box, and the same pop-up says so in a sentence — nothing about Pro, which was not bought.
   */
  function unlockBought(s, snap) {
    stopPaymentWatch(); clearCheckout();
    sub = s;
    track("Unlock: paid");
    track("Payment confirmed", snap && snap.planId ? String(snap.planId) : null);
    renderWho();
    if (!$("view-account").classList.contains("hidden")) renderAccount();
    hide($("upgrade-panel")); hide($("app-alert"));
    showToast("Your song is unlocked: the whole sheet, its playback and the parts.");
    sfx.play("saved");
    showUnlocked(snap.unlockJobId);
  }
  function songBought(s, snap) {
    stopPaymentWatch(); clearCheckout();
    sub = s;
    track("Bought one song");
    track("Payment confirmed", snap && snap.planId ? String(snap.planId) : null);
    renderWho();
    if (!$("view-account").classList.contains("hidden")) renderAccount();
    hide($("upgrade-panel")); hide($("app-alert"));
    var relink = !!(snap && snap.link && !$("link-url").value.trim());
    if (relink) {
      setView("transcribe"); selectSource("link");
      $("link-url").value = snap.link; lookupLink(true);
    }
    $("pro-welcome-title").textContent = "Your song is paid for";
    $("pro-welcome-plan").textContent = relink
      ? "Your link is back in the box. Press Transcribe to write out the whole song."
      : s && s.payPerSong ? "One more song to unlock: open any of your sheets and press Unlock this song."
      : "One more transcription is ready: record, upload, or paste a song link.";
    // The recording that was refused for want of it goes on with the button, not sung again.
    if (!relink) readKeptTake().then(function (k) {
      if (!k) return;
      welcomeResend = k;
      $("pro-welcome-plan").textContent = "Your recording is kept. Press Transcribe it to send it now.";
    });
    hide($("pro-welcome-perks"));
    $("pro-welcome-go").textContent = "Transcribe it";
    welcomeDress(true);
    welcomeReturn = document.activeElement;
    show($("pro-welcome"));
    $("pro-welcome-go").focus();
    sfx.play("saved");
  }
  /** 100 Notes credits paid for: Notes reads its credits again (the line counts them as bought) and a note says so. */
  function notesBought(s, snap) {
    stopPaymentWatch(); clearCheckout();
    sub = s;
    track("Bought Notes credits");
    track("Payment confirmed", snap && snap.planId ? String(snap.planId) : null);
    renderWho();
    if (viewNow === "assistant") {
      if (window.NfAssistantView) window.NfAssistantView.refresh();
      showToast("100 Notes credits added");
    } else showToast("100 Notes credits added", assistantOn ? { action: "Open Notes", onAction: function () { goView("assistant"); } } : null);
  }
  /** The carol pack paid for: every carol opens where the person is, and a toast says so. */
  function carolsBought(s, snap) {
    stopPaymentWatch(); clearCheckout();
    if (s) sub = s;
    track("Bought the carol pack");
    track("Payment confirmed", snap && snap.planId ? String(snap.planId) : null);
    renderWho();
    if (viewNow === "carols" && window.NfCarolsView) { window.NfCarolsView.refresh(); showToast("Every carol is yours. Merry Christmas!"); }
    else showToast("Every carol is yours. Merry Christmas!", { action: "Open the carols", onAction: function () { goView("carols"); } });
  }
  /** A choir plan paid for: on to My choir, where the invite link for the singers is. */
  function choirBought(s, snap) {
    stopPaymentWatch(); clearCheckout();
    sub = s; choir = null;
    track(snap && snap.choirPeriodEnd ? "Added choir time" : "Started a choir");
    track("Payment confirmed", snap && snap.planId ? String(snap.planId) : null);
    renderWho();
    hide($("upgrade-panel"));
    setView("account");
    if (current && current.result) showResult(current.result);
    show($("pro-welcome-perks")); $("pro-welcome-go").textContent = "Invite your singers"; welcomeDress(false);
    $("pro-welcome-title").textContent = snap && snap.choirPeriodEnd ? "More choir time added" : "Your choir is ready";
    var when = s.choirPeriodEndUtc ? new Date(s.choirPeriodEndUtc).toLocaleDateString(undefined, { year: "numeric", month: "long", day: "numeric" }) : "";
    $("pro-welcome-plan").textContent = "Copy the invite link under My choir and send it to your singers." + (when ? " Pro for the whole choir until " + when + "." : "");
    welcomeReturn = $("choir-invite-copy");
    show($("pro-welcome"));
    $("pro-welcome-go").focus();
    sfx.play("saved");
  }
  function openProWelcome(snap) {
    show($("pro-welcome-perks")); $("pro-welcome-go").textContent = "Start using Pro"; welcomeDress(false);
    $("pro-welcome-title").textContent = snap && snap.wasActive ? "More Pro time added" : "Welcome to NoteFusion Pro";
    var when = sub.currentPeriodEndUtc ? new Date(sub.currentPeriodEndUtc).toLocaleDateString(undefined, { year: "numeric", month: "long", day: "numeric" }) : "";
    $("pro-welcome-plan").textContent = planLabel() + (sub.isLifetime ? " · Pro for life" : when ? " · Pro until " + when : "");
    welcomeReturn = document.activeElement;
    show($("pro-welcome"));
    $("pro-welcome-go").focus();
    sfx.play("saved");
  }
  /**
   * The pop-up's dress: Pro's gold crown, glow and button for Pro and the choir; one song bought is not Pro, so a plain
   * card with a neutral tick and the ordinary blue button (board n-ux-low V2f).
   */
  function welcomeDress(single) {
    $("pro-welcome").classList.toggle("is-single", single);
    $("pro-welcome").querySelector(".pro-welcome-mark use").setAttribute("href", "/assets/icons.svg#i-" + (single ? "check" : "crown"));
    $("pro-welcome-go").className = "btn btn-pill " + (single ? "btn-primary" : "btn-pro");
  }
  function closeProWelcome() {
    hide($("pro-welcome"));
    if (welcomeReturn && welcomeReturn.focus && welcomeReturn !== document.body) welcomeReturn.focus();
    welcomeReturn = null;
  }
  var welcomeResend = null;
  $("pro-welcome-go").addEventListener("click", function () {
    var k = welcomeResend; welcomeResend = null;
    closeProWelcome();
    if (k) sendKept(k);
  });
  $("pro-welcome").addEventListener("click", function (e) { if (e.target === $("pro-welcome")) closeProWelcome(); });
  document.addEventListener("keydown", function (e) {
    if ($("pro-welcome").classList.contains("hidden")) return;
    if (e.key === "Escape") closeProWelcome();
    else if (e.key === "Tab") { e.preventDefault(); $("pro-welcome-go").focus(); } // its one control keeps the focus
  });
  $("pay-toast-close").addEventListener("click", function () { hide($("pay-toast")); });
  // Coming back to the tab is the likeliest moment for the payment to have landed. A checkout this page opened that
  // left it open (a provider in another tab or app) is back when the page is seen again.
  document.addEventListener("visibilitychange", function () {
    if (document.visibilityState !== "visible") return;
    if (payWatch) checkPayment();
    else if (openedHere && me && readCheckout()) watchPayment(true, true);
  });
  // Back from the provider's page out of the browser's cache: boot does not run again, so look here.
  window.addEventListener("pageshow", function (e) { if (e.persisted && me && readCheckout()) watchPayment(true, true); });

  boot();
  // The first paint was the page's own HTML (assets/app-boot.js); the screen boot() just set is the same one, so
  // app.css can stop drawing it from the boot classes. A form sent before this file arrived goes now.
  document.documentElement.classList.remove("nf-boot");
  var sentEarly = window.NfBoot && window.NfBoot.takeSubmit();
  if (sentEarly && sentEarly.requestSubmit) sentEarly.requestSubmit();
})();
