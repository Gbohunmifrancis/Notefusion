/* Cookie consent, on every page (site, tools, blog, hymns and the web app), shown to everyone on their first visit.
 *
 * What it governs:
 *  - our own analytics (assets/track.js): its visitor id, its event queue and anything it sends wait for Accept, and
 *    Reject stops them (track.js reads window.NfConsent);
 *  - Google's ads on the blog and hymn pages (Auto ads): their requests are paused until a choice is made, then resumed
 *    as personalised (Accept) or non-personalised (Reject). This script runs in the page's <head>, before Google's.
 * What it does not: the storage the site needs to work (signing in, the device id the free preview is counted by,
 * preferences such as sound or theme), which needs no consent.
 *
 * The choice is kept in localStorage (nf.consent) and can be changed from any "Cookie settings" link
 * ([data-consent-open], or a link to #cookie-settings). Exposes window.NfConsent.
 */
(function () {
  "use strict";
  var KEY = "nf.consent", VERSION = 1;
  var listeners = [], box = null;

  function read() {
    try {
      var c = JSON.parse(localStorage.getItem(KEY) || "null");
      return c && c.v === VERSION && (c.choice === "accepted" || c.choice === "rejected") ? c : null;
    } catch (e) { return null; }
  }
  var current = read();
  function state() { return current ? current.choice : "unset"; }

  // ── Google's ads: held until the visitor chooses (they run only on the blog and hymn pages) ──
  var ads = window.adsbygoogle = window.adsbygoogle || [];
  if (!current) ads.pauseAdRequests = 1;
  else if (current.choice === "rejected") ads.requestNonPersonalizedAds = 1;

  function choose(choice) {
    var first = !current;
    current = { v: VERSION, choice: choice, at: new Date().toISOString() };
    try { localStorage.setItem(KEY, JSON.stringify(current)); } catch (e) { /* kept for this page only */ }
    // Ads already on the page stay as they were; the next page asks Google afresh.
    if (first) {
      if (choice === "rejected") ads.requestNonPersonalizedAds = 1;
      ads.pauseAdRequests = 0;
    }
    close();
    listeners.slice().forEach(function (fn) { try { fn(choice); } catch (e) { /* one listener never stops another */ } });
  }

  // ── The banner ─────────────────────────────────────────────────────────────
  var CSS = [
    ".nf-consent{position:fixed;left:16px;right:16px;bottom:calc(16px + env(safe-area-inset-bottom,0px));z-index:2147483000;",
    "max-width:560px;margin:0 auto;padding:16px;border-radius:14px;border:1px solid #dbe1ea;background:#fff;color:#0f172a;",
    "box-shadow:0 10px 30px rgba(15,23,42,.18);font:15px/1.5 system-ui,-apple-system,'Segoe UI',Roboto,sans-serif}",
    ".nf-consent h2{margin:0 0 4px;font:700 16px/1.3 inherit;letter-spacing:0}",
    ".nf-consent p{margin:0;color:#334155}",
    ".nf-consent a{color:#1d4ed8;text-decoration:underline}",
    ".nf-consent-actions{display:grid;grid-template-columns:1fr 1fr;gap:10px;margin-top:12px}",
    ".nf-consent-actions button{min-height:44px;padding:0 14px;border-radius:10px;border:1px solid #1d4ed8;background:#1d4ed8;",
    "color:#fff;font:inherit;font-weight:600;cursor:pointer}",
    ".nf-consent-actions button:focus-visible{outline:3px solid #93c5fd;outline-offset:2px}",
    "@media (prefers-color-scheme:dark){html:not([data-theme=light]) .nf-consent{background:#111827;border-color:#334155;color:#f1f5f9}",
    "html:not([data-theme=light]) .nf-consent p{color:#cbd5e1}html:not([data-theme=light]) .nf-consent a{color:#93c5fd}}",
    "html[data-theme=dark] .nf-consent{background:#111827;border-color:#334155;color:#f1f5f9}",
    "html[data-theme=dark] .nf-consent p{color:#cbd5e1}html[data-theme=dark] .nf-consent a{color:#93c5fd}",
    "@media print{.nf-consent{display:none}}"
  ].join("");

  function open() {
    if (box || !document.body) return;
    if (!document.getElementById("nf-consent-css")) {
      var style = document.createElement("style");
      style.id = "nf-consent-css"; style.textContent = CSS;
      document.head.appendChild(style);
    }
    box = document.createElement("section");
    box.className = "nf-consent";
    box.setAttribute("role", "dialog");
    box.setAttribute("aria-labelledby", "nf-consent-title");
    box.setAttribute("aria-describedby", "nf-consent-text");
    box.innerHTML =
      '<h2 id="nf-consent-title">Cookies and your privacy</h2>' +
      '<p id="nf-consent-text">We would like to measure visits with our own analytics and, on blog and hymn pages, let Google ' +
      'personalise its ads. Accept, or reject and use NoteFusion just the same. Signing in and the site’s own settings ' +
      'are always kept. <a href="/privacy#cookies">Privacy policy</a></p>' +
      '<div class="nf-consent-actions">' +
      '<button type="button" data-consent="rejected">Reject</button>' +
      '<button type="button" data-consent="accepted">Accept</button>' +
      "</div>";
    box.addEventListener("click", function (e) {
      var b = e.target.closest ? e.target.closest("[data-consent]") : null;
      if (b) choose(b.getAttribute("data-consent"));
    });
    document.body.appendChild(box);
  }
  function close() {
    if (box) { box.remove(); box = null; }
  }

  // "Cookie settings" links anywhere on the page reopen the choice.
  document.addEventListener("click", function (e) {
    var link = e.target.closest ? e.target.closest("[data-consent-open],a[href$='#cookie-settings']") : null;
    if (!link) return;
    e.preventDefault();
    open();
  });

  function showIfUnset() { if (!current) open(); }
  if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", showIfUnset);
  else showIfUnset();

  window.NfConsent = {
    /** "unset" until the visitor chooses, then "accepted" or "rejected". */
    state: state,
    /** True only after Accept: what our analytics waits for. */
    analytics: function () { return state() === "accepted"; },
    /** Calls `fn(choice)` each time the visitor chooses. */
    onChange: function (fn) { if (typeof fn === "function") listeners.push(fn); },
    open: open
  };
})();
