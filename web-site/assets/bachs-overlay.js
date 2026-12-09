/* Bachs's overlay checkout (https://docs.bachs.io/guides/checkout/overlay-checkout): a dollar checkout opens in a modal on
 * our own page, Bachs's own checkout in its iframe on checkout.bachs.io, instead of sending the browser away. Only a
 * session's live checkout_url on that origin opens here; any other (Paystack, Flutterwave, Bachs's sandbox) is followed
 * as before. The overlay's events only steer the page: the payment is still confirmed by the API, which hears it from
 * Bachs's webhooks (/api/billing/confirm), never from here. Used by /app (assets/app.js) and the home pricing
 * (assets/pricing.js); tested in tests/bachs-overlay.test.mjs.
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

  window.NfBachsOverlay = { ORIGIN: ORIGIN, SDK: SDK, opensHere: opensHere, open: open };
})();
