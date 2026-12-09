/* Support chat: Intercom's Messenger (app fvbeyeg4) on every page of the website and the web app, in place of our own
 * chat. A visitor chats anonymously. A signed-in person (the web app's token in nf.web.tokens and the account it last
 * read in nf.web.account, the same browser storage on the site's pages and /app) is told to Intercom by their account:
 * user_id, name, email and created_at (seconds), and, once the Messenger secret is set on the API, a signed token
 * (GET /api/support/intercom, intercom_user_jwt) so nobody can open the chat as someone else.
 *
 * Intercom's script (widget.intercom.io) is fetched after the page has loaded, so it never holds up the page. Its own
 * launcher is never shown: ours (.nf-chat) can be dragged up and down either edge and is kept where it was let go
 * (nf.web.chatSpot), and its × hides it on this browser (nf.web.chatHidden) until Account › Chat button brings it back
 * (owner's call, 7 Dec 2026: Intercom's sat on the tab bar's Hymns). It stays above the web app's tab bar and the blog's
 * mini player, and steps aside for the piano keys and a quick game on a phone, while a dialog is open and while the
 * Messenger is open.
 * /app?support=1 (an answer's notification, Notes' "Chat with us") opens the Messenger, button or not.
 * window.NfIntercom: identify() after a sign-in, signedOut() after a sign-out, open(), buttonShown()/setButton(on),
 * and the pure settingsFor(), live(), snapSpot() and spotAt() for the tests (web-site/tests/support.test.mjs).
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

  var BUTTON = 56, EDGE = 12, TOP_ROOM = 72;

  /**
   * Where a button let go at (x, y), its top-left corner, comes to rest: against the nearer edge, its height kept as a
   * share of the room between the top bar and the bars at the foot (`lift`), so it lands in the same place on a resize.
   */
  function snapSpot(x, y, vw, vh, lift) {
    var lowest = Math.max(TOP_ROOM, vh - lift - BUTTON), room = Math.max(1, lowest - TOP_ROOM);
    var top = Math.min(Math.max(y, TOP_ROOM), lowest);
    return { side: x + BUTTON / 2 < vw / 2 ? "left" : "right", y: Math.round(((top - TOP_ROOM) / room) * 1000) / 1000 };
  }

  /** The button's top-left corner for a kept spot (none: the right edge, just above the bars at the foot). */
  function spotAt(spot, vw, vh, lift) {
    var lowest = Math.max(TOP_ROOM, vh - lift - BUTTON), room = lowest - TOP_ROOM;
    var share = spot && typeof spot.y === "number" && isFinite(spot.y) ? Math.min(Math.max(spot.y, 0), 1) : 1;
    var left = spot && spot.side === "left" ? EDGE : vw - BUTTON - EDGE;
    return { left: Math.max(0, left), top: Math.round(TOP_ROOM + share * room) };
  }

  var api = { settingsFor: settingsFor, live: live, snapSpot: snapSpot, spotAt: spotAt };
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
  var launcher = { lift: 20, stepAside: false };
  var SPOT_KEY = "nf.web.chatSpot", HIDDEN_KEY = "nf.web.chatHidden";
  var messengerOpen = false, unread = 0, btn = null;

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
        settings.hide_default_launcher = true;
        if (bootedAs !== undefined) window.Intercom("shutdown");
        window.intercomSettings = settings;
        window.Intercom("boot", settings);
        window.Intercom("onShow", function () { messengerOpen = true; draw(); });
        window.Intercom("onHide", function () { messengerOpen = false; draw(); });
        window.Intercom("onUnreadCountChange", function (n) { unread = Number(n) || 0; draw(); });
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

  // ── Our launcher ─────────────────────────────────────────────────────────────────────────────────────────────────
  function keep(key, value) { try { if (value == null) localStorage.removeItem(key); else localStorage.setItem(key, value); } catch (e) { /* this page only */ } }
  function hiddenByOwner() { try { return localStorage.getItem(HIDDEN_KEY) === "1"; } catch (e) { return false; } }

  var CSS =
    ".nf-chat{position:fixed;z-index:2147482000;width:" + BUTTON + "px;height:" + BUTTON + "px;touch-action:none;-webkit-tap-highlight-color:transparent}" +
    ".nf-chat[hidden]{display:none}" +
    ".nf-chat-open{width:100%;height:100%;border:0;border-radius:50%;background:#1d4ed8;color:#fff;display:grid;place-items:center;cursor:grab;" +
    "box-shadow:0 6px 18px rgba(29,78,216,.35),0 2px 4px rgba(15,23,42,.2);padding:0;touch-action:none}" +
    ".nf-chat.is-dragging .nf-chat-open{cursor:grabbing;transform:scale(1.06)}" +
    ".nf-chat-open svg{width:26px;height:26px}" +
    ".nf-chat-hide{position:absolute;top:-10px;right:-10px;width:32px;height:32px;padding:6px;border:0;background:none;cursor:pointer}" +
    ".nf-chat[data-side=left] .nf-chat-hide{right:auto;left:-10px}" +
    ".nf-chat-hide span{display:grid;place-items:center;width:20px;height:20px;border-radius:50%;background:#334155;color:#fff;font:700 13px/1 system-ui,sans-serif;box-shadow:0 1px 3px rgba(0,0,0,.3)}" +
    ".nf-chat-dot{position:absolute;bottom:2px;right:2px;width:14px;height:14px;border-radius:50%;background:#ef4444;border:2px solid #fff}" +
    ".nf-chat-dot[hidden]{display:none}" +
    ".nf-chat-note{position:fixed;left:16px;right:16px;bottom:calc(24px + env(safe-area-inset-bottom,0px));z-index:2147482001;max-width:420px;margin:0 auto;" +
    "padding:12px 14px;border-radius:12px;background:#0f172a;color:#fff;font:500 14px/1.4 system-ui,sans-serif;box-shadow:0 8px 24px rgba(0,0,0,.3)}" +
    "@media (prefers-reduced-motion:no-preference){.nf-chat{transition:left .2s ease-out,top .2s ease-out}.nf-chat.is-dragging{transition:none}}";

  function makeButton() {
    var style = document.createElement("style"); style.textContent = CSS; document.head.appendChild(style);
    var wrap = document.createElement("div"); wrap.className = "nf-chat"; wrap.hidden = true;
    wrap.innerHTML =
      '<button class="nf-chat-open" type="button" aria-label="Chat with us (drag to move)">' +
      '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M7.9 20A9 9 0 1 0 4 16.1L2 22Z"/></svg></button>' +
      '<button class="nf-chat-hide" type="button" aria-label="Hide the chat button"><span aria-hidden="true">\u00d7</span></button>' +
      '<span class="nf-chat-dot" hidden></span>';
    document.body.appendChild(wrap);
    var open = wrap.querySelector(".nf-chat-open"), drag = null;
    open.addEventListener("pointerdown", function (e) {
      if (e.button) return;
      var r = wrap.getBoundingClientRect();
      drag = { id: e.pointerId, dx: e.clientX - r.left, dy: e.clientY - r.top, x0: e.clientX, y0: e.clientY, moved: false };
      try { open.setPointerCapture(e.pointerId); } catch (err) { /* fine without */ }
    });
    open.addEventListener("pointermove", function (e) {
      if (!drag || e.pointerId !== drag.id) return;
      if (!drag.moved && Math.abs(e.clientX - drag.x0) + Math.abs(e.clientY - drag.y0) < 8) return;
      drag.moved = true; wrap.classList.add("is-dragging");
      wrap.style.left = Math.min(Math.max(e.clientX - drag.dx, 0), window.innerWidth - BUTTON) + "px";
      wrap.style.top = Math.min(Math.max(e.clientY - drag.dy, 0), window.innerHeight - BUTTON) + "px";
    });
    function end(e) {
      if (!drag || e.pointerId !== drag.id) return;
      var was = drag; drag = null; wrap.classList.remove("is-dragging");
      if (!was.moved) { if (e.type === "pointerup") window.Intercom("show"); return; }
      keep(SPOT_KEY, JSON.stringify(snapSpot(e.clientX - was.dx, e.clientY - was.dy, window.innerWidth, window.innerHeight, launcher.lift)));
      draw();
    }
    open.addEventListener("pointerup", end);
    open.addEventListener("pointercancel", end);
    // A keyboard press arrives as a click with no pointer down first.
    open.addEventListener("click", function (e) { if (e.detail === 0) window.Intercom("show"); });
    wrap.querySelector(".nf-chat-hide").addEventListener("click", function () {
      api.setButton(false);
      var note = document.createElement("div"); note.className = "nf-chat-note"; note.setAttribute("role", "status");
      note.textContent = /^\/app(\/|$)/.test(location.pathname)
        ? "Chat button hidden. Bring it back in Account, under Chat button."
        : "Chat button hidden. Bring it back from your account in the web app.";
      document.body.appendChild(note);
      setTimeout(function () { if (note.parentNode) note.parentNode.removeChild(note); }, 5000);
    });
    return wrap;
  }

  /** Shows the button where it was left, or hides it (hidden by its owner, stepping aside, the Messenger open). */
  function draw() {
    if (!btn) return;
    var off = hiddenByOwner() || launcher.stepAside || messengerOpen || bootedAs === undefined;
    btn.hidden = off;
    if (off || btn.classList.contains("is-dragging")) return;
    var spot = null; try { spot = JSON.parse(localStorage.getItem(SPOT_KEY) || "null"); } catch (e) { /* the default */ }
    var at = spotAt(spot, window.innerWidth, window.innerHeight, launcher.lift);
    btn.style.left = at.left + "px"; btn.style.top = at.top + "px";
    btn.setAttribute("data-side", spot && spot.side === "left" ? "left" : "right");
    btn.querySelector(".nf-chat-dot").hidden = !unread;
  }

  /**
   * Above the web app's tab bar and the blog's mini player, and above the Write a song card (news-card.js) where it reaches
   * the button's corner; out of the way of the keys and a game on a phone.
   */
  function place() {
    var lift = 20;
    var bars = document.querySelectorAll(".tabbar, .mini-player, .result-play, .nf-news");
    for (var i = 0; i < bars.length; i++) {
      var r = bars[i].getBoundingClientRect(), pos = getComputedStyle(bars[i]).position;
      var low = bars[i].classList.contains("nf-news") ? r.right > window.innerWidth - BUTTON - 2 * EDGE : r.bottom >= window.innerHeight - 2;
      if (r.height > 0 && (pos === "fixed" || pos === "sticky") && low) lift = Math.max(lift, window.innerHeight - r.top + 12);
    }
    var b = document.body;
    var stepAside = (window.innerWidth <= 640 && !!b && (b.classList.contains("nf-at-keys") || b.classList.contains("nf-in-game")))
      || !!document.querySelector(".modal:not(.hidden), .onb:not(.hidden)"); // never over a dialog's own buttons
    launcher.lift = lift;
    launcher.stepAside = stepAside;
    draw();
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
  /** Whether the Messenger is open now (news-card.js waits for it to close). */
  api.isOpen = function () { return messengerOpen; };
  /** Whether the chat button shows on this browser (Account › Chat button). */
  api.buttonShown = function () { return !hiddenByOwner(); };
  api.setButton = function (on) { keep(HIDDEN_KEY, on ? null : "1"); draw(); };

  function start() {
    btn = makeButton();
    place();
    window.addEventListener("resize", placeSoon);
    window.addEventListener("scroll", placeSoon, { passive: true });
    new MutationObserver(placeSoon).observe(document.documentElement, { attributes: true, subtree: true, attributeFilter: ["class", "hidden"] });
    boot().then(function () {
      draw();
      if (/[?&]support=1(&|$)/.test(location.search)) window.Intercom("show");
    });
    load();
  }
  if (document.readyState === "complete") start(); else window.addEventListener("load", start);
})();
