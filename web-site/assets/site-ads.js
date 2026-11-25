/*
 * Adsterra on the website's reading pages (board u-site-ads), in place of Google AdSense. tools/blog/lib/layout.mjs loads
 * this only on pages built with ads, and says which on <body data-ads>:
 *
 *   full    hymn and blog pages: the banner and native slots the page holds, and the Social Bar.
 *   native  the free tool pages: their native slot (under the converter) and nothing else.
 *
 * Never on the home page, the comparisons, the guides or the web app (/app), which carry no data-ads. Nothing loads until
 * the visitor has answered the cookie notice (assets/consent.js), Accept or Reject alike, and none of it for a Pro member signed in on this browser (their
 * plan as the web app last kept it, nf.web.account). The banners and the native ad run inside frames from
 * ads.notefusion.studio (web-ads/), so their code never runs on this site; the Social Bar runs on the page itself, as
 * Adsterra's Social Bar must, 15 to 20 seconds after the page has loaded.
 */
(function () {
  "use strict";
  var mode = document.body.getAttribute("data-ads");
  if (mode !== "full" && mode !== "native") return;
  var FRAMES = "https://ads.notefusion.studio/";
  var SOCIAL_BAR = "https://bauval.org/14/22c65f881477a775c4dbdcb3d70721f2";
  var WIDE = 768; // the 728 × 90 banner from here up, the 320 × 50 below
  var started = false;

  function proMember() {
    try {
      var kept = JSON.parse(localStorage.getItem("nf.web.account") || "null");
      return !!(kept && kept.sub && kept.sub.isActive);
    } catch (e) { return false; }
  }
  function track(name) { try { if (window.nfTrack) window.nfTrack(name); } catch (e) { /* never in the way */ } }

  /** "Advertisement" over the ad, and the way out of ads: Pro, in the web app's plans. */
  function label() {
    var row = document.createElement("div");
    row.className = "ad-slot-label";
    var what = document.createElement("span");
    what.textContent = "Advertisement";
    var off = document.createElement("a");
    off.href = "/app?upgrade=1&utm_source=ad-slot";
    off.textContent = "Remove ads with Pro";
    off.addEventListener("click", function () { track("Ads: remove ads with Pro"); });
    row.appendChild(what); row.appendChild(off);
    return row;
  }

  function frame(page, width, height, title) {
    var f = document.createElement("iframe");
    f.src = FRAMES + page;
    f.title = title;
    f.width = String(width); f.height = String(height);
    f.loading = "lazy";
    f.setAttribute("scrolling", "no");
    f.setAttribute("referrerpolicy", "strict-origin-when-cross-origin");
    // Its own origin already keeps it off this site's storage; the sandbox also keeps it from moving this tab.
    f.setAttribute("sandbox", "allow-scripts allow-same-origin allow-popups allow-popups-to-escape-sandbox");
    return f;
  }

  function fill(slot) {
    var kind = slot.getAttribute("data-ad");
    if (kind === "banner" && mode !== "full") return;
    var wide = window.innerWidth >= WIDE;
    var f = kind === "native"
      ? frame("n.html", "100%", 300, "Advertisement")
      : wide ? frame("w.html", 728, 90, "Advertisement") : frame("b.html", 320, 50, "Advertisement");
    slot.appendChild(label());
    slot.appendChild(f);
    slot.hidden = false;
  }

  /** The native frame says how tall its ad came out (web-ads/public/n.html), so it is never cut or left gaping. */
  window.addEventListener("message", function (e) {
    if (e.origin !== FRAMES.replace(/\/$/, "") || !e.data || e.data.nfAdHeight == null) return;
    var h = Math.max(0, Math.min(900, Number(e.data.nfAdHeight) || 0));
    document.querySelectorAll('.ad-slot[data-ad="native"] iframe').forEach(function (f) {
      if (f.contentWindow === e.source) f.height = String(h);
    });
  });

  function socialBar() {
    var s = document.createElement("script");
    s.src = SOCIAL_BAR;
    s.async = true;
    s.setAttribute("data-cfasync", "false");
    document.body.appendChild(s);
  }

  function start() {
    if (started || proMember()) return;
    started = true;
    document.querySelectorAll(".ad-slot[data-ad]").forEach(fill);
    if (mode === "full") setTimeout(socialBar, 15000 + Math.floor(Math.random() * 5000));
  }

  var consent = window.NfConsent;
  if (!consent) return; // no consent script, no ads
  // Either answer shows the ads (the owner's choice, 25 Nov 2026); Reject turns off only our own analytics.
  function answered() { return consent.state() !== "unset"; }
  if (answered()) start();
  consent.onChange(function () { if (answered()) start(); });
})();
