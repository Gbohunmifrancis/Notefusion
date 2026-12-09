/* Bachs's overlay checkout (https://docs.bachs.io/guides/checkout/overlay-checkout): a dollar checkout opens in a modal on
 * our own page, Bachs's own checkout in its iframe on checkout.bachs.io, instead of sending the browser away. Only a
 * session's live checkout_url on that origin opens here; any other (Paystack, Flutterwave, Bachs's sandbox) is followed
 * as before. The overlay's events only steer the page: the payment is still confirmed by the API, which hears it from
 * Bachs's webhooks (/api/billing/confirm), never from here. Used by /app (assets/app.js) and the home pricing
 * (assets/pricing.js); tested in tests/bachs-overlay.test.mjs. To open quickly, both pages warm() it while the dollar plans
 * are on screen, and hold its place with waiting() from the tap until the checkout is made.
 */
(function () {
  "use strict";

  /** The live checkout's origin: the SDK comes from it and accepts only checkout URLs on it. */
  var ORIGIN = "https://checkout.bachs.io";
  var SDK = ORIGIN + "/bachs.js";

  /** A session's checkout URL that opens in the overlay: https, exactly the live checkout, a /c/<token> page. */
  function opensHere(url) {
    try {
      var u = new URL(url);
      return u.origin === ORIGIN && /^\/c\/[^/]+\/?$/.test(u.pathname);
    } catch (e) { return false; }
  }

  /**
   * Opens `checkoutUrl` in the overlay once `load(SDK)` has run bachs.js (a promise; the page's own loader).
   * Each of these is called at most once, and at most one of paid, left and failed:
   *   shown()  the modal is up (the page stops saying "Opening secure checkout…");
   *   paid()   Bachs's checkout said it was paid (the page confirms with the API, which waits for the webhook);
   *   left()   the overlay closed without that (the page asks the API, which may ask "What stopped you?");
   *   failed() the SDK did not load or refused the URL before showing anything (the page follows the URL instead).
   * `bachs` stands in for window.Bachs (tests); `track(name, detail)` counts each step.
   */
  function open(checkoutUrl, opts) {
    var done = false, completed = false;
    var track = opts.track || function () {};
    function end(fn, step) {
      if (done) return;
      done = true;
      track("Checkout overlay", step);
      if (fn) fn();
    }
    function onEvent(event) {
      var type = event && event.type;
      if (type === "checkout.completed") { completed = true; end(opts.paid, "paid"); }
      else if (type === "checkout.failed") track("Checkout overlay", "payment failed");
      else if (type === "checkout.expired") track("Checkout overlay", "expired");
      else if (type === "checkout.closed") end(completed ? null : opts.left, completed ? "paid" : "closed · " + ((event.data && event.data.reason) || "closed"));
    }
    return Promise.resolve()
      .then(function () { return opts.bachs || opts.load(SDK).then(function () { return window.Bachs; }); })
      .then(function (Bachs) {
        if (!Bachs || !Bachs.Checkout || typeof Bachs.Checkout.open !== "function") throw new Error("bachs.js did not load");
        if (!Bachs.__nfReady) { Bachs.Initialize({ baseUrl: ORIGIN }); Bachs.__nfReady = true; }
        return Bachs.Checkout.open({ checkoutUrl: checkoutUrl, onEvent: onEvent });
      })
      .then(function () { if (!done && opts.shown) opts.shown(); },
        function () { end(opts.failed, "fell back to the page"); });
  }

  /**
   * Gets the overlay ready before it is asked for (the plans on screen, or a dollar checkout being made): a connection
   * to Bachs's checkout opened and bachs.js loaded through `load(SDK)`, once a page. Measured on a phone-sized page,
   * Bachs's part (its script, then its page in the frame) took 1.6 s cold and 0.8 s warmed. Not on Data saver, where
   * the 6 KB waits for the checkout itself. Resolves true once bachs.js is in, false when it could not be loaded.
   */
  var warmed = null;
  function warm(load) {
    if (warmed) return warmed;
    var c = window.navigator && window.navigator.connection;
    if (c && c.saveData === true) return Promise.resolve(false);
    try {
      var link = document.createElement("link");
      link.rel = "preconnect";
      link.href = ORIGIN;
      document.head.appendChild(link);
    } catch (e) { /* the script below opens it all the same */ }
    warmed = Promise.resolve().then(function () { return load(SDK); })
      .then(function () { return true; }, function () { warmed = null; return false; });
    return warmed;
  }

  var WAIT_CSS =
    // Bachs's own overlay as bachs.js draws it (backdrop, white card at its first 620 px, spinner, ×) at its z-index,
    // so it covers what Bachs's covers (the cookie notice too) and theirs, added after it, fades in over it unseen.
    "#nf-bachs-wait{position:fixed;inset:0;z-index:2147483000;display:flex;align-items:center;justify-content:center;" +
    "padding:16px;box-sizing:border-box;background:rgba(15,17,26,.55);backdrop-filter:saturate(120%) blur(2px);" +
    "-webkit-backdrop-filter:saturate(120%) blur(2px);overscroll-behavior:contain;transition:opacity .18s ease}" +
    "#nf-bachs-wait.nf-leaving{opacity:0;pointer-events:none}" +
    "#nf-bachs-wait .nf-bachs-card{position:relative;width:100%;max-width:1040px;height:min(620px,calc(100vh - 48px));" +
    "background:#fff;border-radius:16px;overflow:hidden;box-shadow:0 24px 60px rgba(0,0,0,.28);display:flex;" +
    "align-items:center;justify-content:center}" +
    "#nf-bachs-wait .nf-bachs-spin{width:34px;height:34px;border-radius:50%;border:3px solid #e6e7ec;" +
    "border-top-color:#4b5cf0;animation:nf-bachs-spin .8s linear infinite}" +
    "@keyframes nf-bachs-spin{to{transform:rotate(360deg)}}" +
    // The × as Bachs draws it (32 px), with a 44 px place to tap.
    "#nf-bachs-wait .nf-bachs-close{position:absolute;top:10px;right:10px;z-index:2;width:32px;height:32px;border:0;" +
    "border-radius:50%;cursor:pointer;background:rgba(20,20,25,.55);color:#fff;font-size:18px;line-height:32px;" +
    "text-align:center;padding:0;font-family:inherit}" +
    "#nf-bachs-wait .nf-bachs-close::before{content:'';position:absolute;inset:-6px}" +
    "#nf-bachs-wait .nf-bachs-close:hover{background:rgba(20,20,25,.8)}";

  /**
   * The overlay's place held from the tap, while the API makes the checkout (about 0.8 s), drawn as Bachs's own frame
   * looks while its page loads. `onCancel` runs once if the person closes it (× or Escape) before it is handed over.
   * Returns close(fade): fade = true when Bachs's overlay is coming up over it (it fades out as theirs fades in);
   * false takes it away at once (an error to show, the page leaving). Either does nothing the second time.
   */
  function waiting(onCancel) {
    var gone = false;
    if (!document.getElementById("nf-bachs-wait-css")) {
      var style = document.createElement("style");
      style.id = "nf-bachs-wait-css";
      style.textContent = WAIT_CSS;
      document.head.appendChild(style);
    }
    var sheet = document.createElement("div");
    sheet.id = "nf-bachs-wait";
    sheet.setAttribute("role", "dialog");
    sheet.setAttribute("aria-modal", "true");
    sheet.setAttribute("aria-label", "Opening secure checkout");
    var card = document.createElement("div");
    card.className = "nf-bachs-card";
    card.setAttribute("aria-busy", "true");
    var spin = document.createElement("div");
    spin.className = "nf-bachs-spin";
    var x = document.createElement("button");
    x.type = "button";
    x.className = "nf-bachs-close";
    x.setAttribute("aria-label", "Close");
    x.textContent = "×";
    card.appendChild(spin);
    card.appendChild(x);
    sheet.appendChild(card);
    document.body.appendChild(sheet);
    try { x.focus(); } catch (e) { /* ignore */ }

    function close(fade) {
      if (gone) return;
      gone = true;
      document.removeEventListener("keydown", onKey);
      if (!fade) { sheet.remove(); return; }
      sheet.classList.add("nf-leaving");
      setTimeout(function () { sheet.remove(); }, 200);
    }
    function cancel() {
      if (gone) return;
      close(false);
      if (onCancel) onCancel();
    }
    function onKey(e) { if (e.key === "Escape") cancel(); }
    x.addEventListener("click", cancel);
    document.addEventListener("keydown", onKey);
    return close;
  }

  window.NfBachsOverlay = { ORIGIN: ORIGIN, SDK: SDK, opensHere: opensHere, open: open, warm: warm, waiting: waiting };
})();
