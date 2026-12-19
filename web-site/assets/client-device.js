/* The exact device, for the API's sign-in alerts: Chrome's high-entropy client hints, sent as X-Client-Device on /api/auth/ and
   /api/admin/ only. Mirrors web-admin/src/lib/clientDevice.ts. Null where the browser offers none (Firefox, Safari). */
(function () {
  var hints = null;
  var MAX = 300;

  function clean(v) {
    return String(v == null ? "" : v).replace(/[;=]/g, " ").replace(/\s+/g, " ").replace(/[^\x20-\x7E]/g, "").trim();
  }

  function build(h) {
    var list = h.fullVersionList || [];
    var found = null;
    for (var i = 0; i < list.length; i++) {
      var brand = list[i] && list[i].brand ? String(list[i].brand) : "";
      if (!brand || brand === "Chromium" || (brand.indexOf("Not") >= 0 && brand.indexOf("Brand") >= 0)) continue;
      found = list[i];
      break;
    }
    var parts = [];
    function add(k, v) { var c = clean(v); if (c) parts.push(k + "=" + c); }
    if (found) { add("browser", found.brand); add("browserVersion", found.version); }
    add("platform", h.platform);
    add("platformVersion", h.platformVersion);
    add("model", h.model);
    var out = parts.join("; ");
    return out ? out.slice(0, MAX) : null;
  }

  function start(nav) {
    var uad = nav && nav.userAgentData;
    if (!uad || typeof uad.getHighEntropyValues !== "function") return Promise.resolve();
    return uad.getHighEntropyValues(["model", "platformVersion", "fullVersionList"]).then(function (v) {
      v = v || {};
      hints = build({ fullVersionList: v.fullVersionList, platform: uad.platform, platformVersion: v.platformVersion, model: v.model });
    }, function () { /* no hint: the User-Agent alone */ });
  }

  function header() { return hints; }

  window.NfClientDevice = { start: start, header: header };
  try { start(window.navigator); } catch (e) { /* ignore */ }
})();
