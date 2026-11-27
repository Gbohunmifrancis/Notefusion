/* Pro first (the owner's call, 26 Nov 2026): wherever the one-song purchase is offered, Pro Monthly leads with its
 * value framed against the single song from the region's own prices, and the single is shown only once the person asks
 * for it ("Just this one song?" / "Not now"). Plain functions over the plans as the API lists them; the phone's copy is
 * mobile/src/lib/proFirst.ts, with the same cases in web-site/tests/pro-first.test.mjs and lib/proFirst.test.ts.
 * Exposes window.NfProFirst and module.exports.
 */
(function (root) {
  "use strict";

  /** "$4.99", "₦7,500": as the phone's lib/price formatPrice writes a price (grouped by hand, cents on dollars). */
  function formatPrice(amountMinor, currency) {
    var whole = Math.trunc(amountMinor / 100);
    var minor = Math.abs(amountMinor % 100);
    var grouped = String(whole).replace(/\B(?=(\d{3})+(?!\d))/g, ",");
    var major = minor === 0 && currency !== "USD" ? grouped : grouped + "." + (minor < 10 ? "0" : "") + minor;
    var symbol = currency === "USD" ? "$" : currency === "NGN" ? "₦" : null;
    return symbol ? symbol + major : currency + " " + major;
  }

  function isPro(p) { return !!p && !p.choirSeats && (p.interval === "monthly" || p.interval === "yearly"); }

  /**
   * How many single songs Pro's month costs, as words: to the nearest half ("2½", "5"), "about" unless it is that
   * exactly. Null below one song, where the comparison says nothing.
   */
  function timesWords(ratio) {
    var half = Math.round(ratio * 2) / 2;
    if (!(half >= 1)) return null;
    var whole = Math.floor(half);
    var words = String(whole) + (half > whole ? "½" : "");
    return (Math.abs(ratio - half) < 0.001 ? "" : "about ") + words + (half === 1 ? " single song" : " single songs");
  }

  /**
   * Pro's month against the single song: "20 songs a month for the price of about 2½ single songs". A plain line when
   * the songs Pro gives are not known, the two are in different currencies, or the comparison is weak (Pro's month
   * dearer than half its songs bought one at a time).
   */
  function valueLine(monthly, single, monthlyAmountMinor) {
    var songs = monthly && monthly.songsPerMonth > 0 ? monthly.songsPerMonth : 0;
    var plain = songs ? "Unlimited hummed tunes and " + songs + " whole songs a month" : "Unlimited hummed tunes, whole songs and every download";
    if (!songs || !single || !(single.amountMinor > 0) || single.currency !== monthly.currency) return plain;
    var amount = monthlyAmountMinor > 0 ? monthlyAmountMinor : monthly.amountMinor;
    var ratio = amount / single.amountMinor, half = Math.round(ratio * 2) / 2, times = timesWords(ratio);
    if (!times || songs < 2 * half) return plain;
    return songs + " songs a month for the price of " + times;
  }

  /**
   * What to show where the one-song purchase is offered. plans: the region's Pro plans and its one-song purchase, in any
   * order (choir plans are left out); opts.revealed: the person asked for the single; opts.monthlyAmountMinor: Pro
   * Monthly's price under a running offer. Pro is in the single's currency (an account whose country is unknown is
   * offered naira and dollars side by side). `applies` only when both a single and Pro Monthly are on sale.
   */
  function proFirst(plans, opts) {
    opts = opts || {};
    var list = (plans || []).filter(Boolean);
    var single = list.filter(function (p) { return p.interval === "single"; })[0] || null;
    var pro = list.filter(isPro);
    var currency = single ? single.currency : pro[0] ? pro[0].currency : null;
    var same = pro.filter(function (p) { return p.currency === currency; });
    var monthly = same.filter(function (p) { return p.interval === "monthly"; })[0] || null;
    var yearly = same.filter(function (p) { return p.interval === "yearly"; })[0] || null;
    var applies = !!(single && monthly);
    var save = null;
    if (monthly && yearly) {
      save = Math.round(100 - (yearly.amountMinor / (monthly.amountMinor * 12)) * 100);
      if (!(save > 0)) save = null;
    }
    var value = monthly ? valueLine(monthly, single, opts.monthlyAmountMinor) : null;
    return {
      applies: applies,
      monthly: monthly,
      yearly: yearly,
      single: single,
      headline: "NoteFusion Pro",
      priceLine: monthly ? formatPrice(opts.monthlyAmountMinor > 0 ? opts.monthlyAmountMinor : monthly.amountMinor, monthly.currency) + " a month" : null,
      valueLine: value,
      yearlySave: save,
      showSingle: applies && !!opts.revealed,
      revealLabel: "Just this one song?",
      singleLine: single ? "Just this song · " + formatPrice(single.amountMinor, single.currency) : null,
      revealTitle: "Just this one song?",
      revealMessage: value ? "Pay once for the song you need now, no subscription. With Pro: " + value.charAt(0).toLowerCase() + value.slice(1) + "." : "Pay once for the song you need now, no subscription."
    };
  }

  var api = { proFirst: proFirst, valueLine: valueLine, timesWords: timesWords, formatPrice: formatPrice };
  if (typeof module === "object" && module.exports) module.exports = api;
  root.NfProFirst = api;
})(typeof window !== "undefined" ? window : this);
