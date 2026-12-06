// install-prompt.js — the phone visitor's "get the app" nudge.
//
// Android: the Play Store app (Chrome's own "install this site" offer is held
// back, so the PWA is never suggested there). iPhone and iPad: Add to Home
// Screen, the only way iOS lets a web app send notifications (16.4+), so a
// sheet that finishes with the tab closed still reaches them.
// Plain script, no build step. Exposes window.NfInstallPrompt.
(function () {
  "use strict";

  var KEY = "nf.installPrompt"; // dismissed timestamp, localStorage
  var SHOW_AFTER_MS = 2500;
  var HIDE_FOR_DAYS = 30;
  var PLAY_URL = "https://play.google.com/store/apps/details?id=com.notefusion.com" +
    "&utm_source=notefusion.studio&utm_medium=install-nudge";

  function isIOS(ua, platform, maxTouchPoints) {
    return /iPad|iPhone|iPod/.test(ua || "") ||
      (platform === "MacIntel" && (maxTouchPoints || 0) > 1);
  }

  function isAndroid(ua) {
    return /Android/i.test(ua || "");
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

  // "ios" (Add to Home Screen) | "android" (the Play Store) | null (a computer,
  // the app already open from the home screen, or dismissed).
  // env: { ua, platform, maxTouchPoints, standalone, dismissed }
  function mode(env) {
    if (env.standalone || env.dismissed) return null;
    if (isIOS(env.ua, env.platform, env.maxTouchPoints)) return "ios";
    if (isAndroid(env.ua)) return "android";
    return null;
  }

  window.NfInstallPrompt = {
    isIOS: isIOS, isAndroid: isAndroid, isStandalone: isStandalone, dismissed: dismissed,
    remember: remember, mode: mode, KEY: KEY, PLAY_URL: PLAY_URL,
    SHOW_AFTER_MS: SHOW_AFTER_MS, HIDE_FOR_DAYS: HIDE_FOR_DAYS,
  };

  // ── Browser wiring: nothing below runs under node ────────────────────────
  if (typeof document === "undefined" || typeof window === "undefined") return;

  function track(name) {
    try { if (typeof window.nfTrack === "function") window.nfTrack(name); } catch (e) { /* analytics off */ }
  }

  function hideBar(bar) {
    remember(window.localStorage);
    if (bar && bar.parentNode) bar.parentNode.removeChild(bar);
  }

  function show(m) {
    var bar = document.createElement("div");
    bar.className = "nf-install";
    bar.setAttribute("role", "dialog");
    var title, body, action;
    if (m === "android") {
      bar.setAttribute("aria-label", "Get the NoteFusion app on Google Play");
      title = "Get the NoteFusion app";
      body = "Record, transcribe and practise on your phone, with a notification when each sheet is ready.";
      action = '<a class="nf-install-install" href="' + PLAY_URL + '" target="_blank" rel="noopener">Get it on Google Play</a>';
    } else {
      bar.setAttribute("aria-label", "Add NoteFusion to your Home Screen");
      title = "Add NoteFusion to your Home Screen";
      body = "Tap Share, then Add to Home Screen, to get a notification when your sheet is ready.";
      action = '<button class="nf-install-gotit" type="button">Got it</button>';
    }
    bar.innerHTML =
      '<img src="/assets/doh-icon.svg" alt="" width="44" height="44">' +
      '<div class="nf-install-text"><p class="nf-install-title">' + title + '</p>' +
      '<p class="nf-install-body">' + body + '</p></div>' +
      '<div class="nf-install-actions">' + action +
      '<button class="nf-install-close" type="button" aria-label="Dismiss">\u00d7</button></div>';
    var play = bar.querySelector("a.nf-install-install");
    if (play) play.addEventListener("click", function () { track("Install nudge: Google Play"); hideBar(bar); });
    var gotit = bar.querySelector(".nf-install-gotit");
    if (gotit) gotit.addEventListener("click", function () { track("Install nudge: Home Screen"); hideBar(bar); });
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
    });
    if (m) show(m);
  }

  // Chrome's own "Install app" offer would suggest the PWA on Android; the Play
  // Store app is the one to have there, so its offer is held back and never shown.
  window.addEventListener("beforeinstallprompt", function (e) {
    if (isAndroid(navigator.userAgent)) e.preventDefault();
  });
  setTimeout(maybeShow, SHOW_AFTER_MS);
})();
