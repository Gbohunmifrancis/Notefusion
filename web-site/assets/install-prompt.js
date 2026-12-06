// install-prompt.js — "Add to Home Screen" nudge for the web app.
//
// The PWA itself already exists (manifest, icons, standalone): this is the
// nudge that tells a phone visitor it can live on their home screen.
// Plain script, no build step. Exposes window.NfInstallPrompt.
(function () {
  "use strict";

  var KEY = "nf.installPrompt"; // dismissed timestamp, localStorage
  var SHOW_AFTER_MS = 2500;
  var HIDE_FOR_DAYS = 30;

  function isIOS(ua, platform, maxTouchPoints) {
    return /iPad|iPhone|iPod/.test(ua || "") ||
      (platform === "MacIntel" && (maxTouchPoints || 0) > 1);
  }

  function isStandalone(nav, matchMediaFn) {
    if (nav && nav.standalone) return true;
    try {
      if (matchMediaFn && matchMediaFn("(display-mode: standalone)").matches) return true;
    } catch (e) { /* no matchMedia */ }
    return false;
  }

  function dismissed(storage, nowMs) {
    try {
      var raw = storage && storage.getItem(KEY);
      if (!raw) return false;
      return (nowMs || Date.now()) - Number(raw) < HIDE_FOR_DAYS * 24 * 60 * 60 * 1000;
    } catch (e) { return false; }
  }

  function remember(storage, nowMs) {
    try { storage.setItem(KEY, String(nowMs || Date.now())); } catch (e) { /* private mode */ }
  }

  // "ios" | "android" | null.
  // env: { ua, platform, maxTouchPoints, standalone, dismissed, deferredPrompt }
  function mode(env) {
    if (env.standalone || env.dismissed) return null;
    if (isIOS(env.ua, env.platform, env.maxTouchPoints)) return "ios";
    if (env.deferredPrompt) return "android";
    return null;
  }

  window.NfInstallPrompt = {
    isIOS: isIOS, isStandalone: isStandalone, dismissed: dismissed,
    remember: remember, mode: mode, KEY: KEY,
    SHOW_AFTER_MS: SHOW_AFTER_MS, HIDE_FOR_DAYS: HIDE_FOR_DAYS,
  };

  // ── Browser wiring: nothing below runs under node ────────────────────────
  if (typeof document === "undefined" || typeof window === "undefined") return;

  var deferredPrompt = null;

  function hideBar(bar) {
    remember(window.localStorage);
    if (bar && bar.parentNode) bar.parentNode.removeChild(bar);
  }

  function show(m) {
    var bar = document.createElement("div");
    bar.className = "nf-install";
    bar.setAttribute("role", "dialog");
    bar.setAttribute("aria-label", "Add NoteFusion to your Home Screen");
    var steps = m === "ios"
      ? "Tap Share, then Add to Home Screen."
      : "Install it once, then open it like any app.";
    var action = m === "android"
      ? '<button class="nf-install-install" type="button">Install the app</button>'
      : '<button class="nf-install-gotit" type="button">Got it</button>';
    bar.innerHTML =
      '<img src="/assets/doh-icon.svg" alt="" width="44" height="44">' +
      '<div class="nf-install-text"><p class="nf-install-title">Add NoteFusion to your Home Screen</p>' +
      '<p class="nf-install-body">' + steps + '</p></div>' +
      '<div class="nf-install-actions">' + action +
      '<button class="nf-install-close" type="button" aria-label="Dismiss">\u00d7</button></div>';
    var installBtn = bar.querySelector(".nf-install-install");
    if (installBtn) {
      installBtn.addEventListener("click", function () {
        if (!deferredPrompt) { hideBar(bar); return; }
        var p = deferredPrompt;
        deferredPrompt = null;
        p.prompt();
        p.userChoice.then(function () { hideBar(bar); });
      });
    }
    var gotit = bar.querySelector(".nf-install-gotit");
    if (gotit) gotit.addEventListener("click", function () { hideBar(bar); });
    bar.querySelector(".nf-install-close").addEventListener("click", function () { hideBar(bar); });
    document.body.appendChild(bar);
  }

  function maybeShow() {
    if (document.querySelector(".nf-install")) return;
    var m = mode({
      ua: navigator.userAgent, platform: navigator.platform,
      maxTouchPoints: navigator.maxTouchPoints,
      standalone: isStandalone(navigator, window.matchMedia ? window.matchMedia.bind(window) : null),
      dismissed: dismissed(window.localStorage),
      deferredPrompt: !!deferredPrompt,
    });
    if (m) show(m);
  }

  window.addEventListener("beforeinstallprompt", function (e) {
    e.preventDefault();
    deferredPrompt = e;
    maybeShow();
  });
  setTimeout(maybeShow, SHOW_AFTER_MS);
})();
