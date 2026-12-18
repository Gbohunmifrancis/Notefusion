/* Pay with OPay (Bachs, naira one-offs on the web): the plans dialog's second button. The API says which plans take it
 * (PlanDto.payWithOpay, only in the signed-in plan lists while the switch is on); an offer's price is never paid this
 * way, and an OPay payment is one period, so the body drops autoRenew. Exposes window.NfOpay and module.exports.
 */
(function (root) {
  "use strict";

  /** True only for a plan the API marked payWithOpay, and never at an offer's price. */
  function offered(plan, offer) { return !!plan && plan.payWithOpay === true && !offer; }

  /** The checkout body for an OPay click: the base body with payWith "opay" and no autoRenew. */
  function body(base) {
    var out = {};
    for (var k in base) if (Object.prototype.hasOwnProperty.call(base, k) && k !== "autoRenew") out[k] = base[k];
    out.payWith = "opay";
    return out;
  }

  var api = { offered: offered, body: body };
  root.NfOpay = api;
  if (typeof module !== "undefined" && module.exports) module.exports = api;
})(typeof window !== "undefined" ? window : this);
