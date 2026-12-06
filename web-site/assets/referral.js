/* Referral codes: a singer's own code, and the code a link brought.
 *
 * A singer who invites a choir member gets a free week of Pro when that member signs up and
 * transcribes; a director who brings a whole choir gets a free month of the Choir plan. The code
 * is eight letters and digits, the same no-look-alike alphabet the server mints with
 * (ReferralRewards). The mobile app keeps its own copy in src/lib/referralCode.ts.
 */
(function () {
  "use strict";

  var LENGTH = 8;
  /** A referral code outlives the session it arrived in for a month, like the phone's pending store. */
  var TTL_MS = 30 * 24 * 60 * 60 * 1000;
  var KEY = "nf.web.ref";

  /** The code as typed, cleaned up, or null when it cannot be one. */
  function normalise(input) {
    if (!input) return null;
    var code = String(input).replace(/[^a-z0-9]/gi, "").toUpperCase();
    return code.length === LENGTH ? code : null;
  }

  /** The invite link for a code: the website, where a singer without the app lands. */
  function inviteUrl(code) {
    return "https://notefusion.studio/app?ref=" + code;
  }

  /**
   * The referral code inside a link, or null when the link is not a referral invite. Only the
   * invite shapes match, so `?join=` (a choir invite) is never touched. A regex, not `new URL()`:
   * the same helper runs in the vm tests with no browser.
   */
  function fromUrl(url) {
    if (!url) return null;
    var web = /^https:\/\/(?:www\.)?notefusion\.studio\/app(?:\/invite\/([^/?#]+)|\/?\?(?:[^#]*&)?ref=([^&#]+))/i.exec(url);
    if (web) return normalise(decodeURIComponent(web[1] || web[2]));
    return null;
  }

  /** A pasted message, link or bare code, whichever it is. */
  function fromText(text) {
    if (!text) return null;
    var link = /(https:\/\/(?:www\.)?notefusion\.studio\/\S+)/i.exec(text);
    if (link) return fromUrl(link[1]);
    return normalise(text);
  }

  /**
   * The message a singer shares, WhatsApp-friendly: what NoteFusion does, the link, and the code
   * itself for a singer who would rather type it than tap. No claim about accuracy or free
   * transcriptions beyond the free week the programme itself pays.
   */
  function shareMessage(name, code) {
    var first = String(name || "").trim().split(/\s+/)[0] || "A singer";
    return first + " invited you to NoteFusion — hum or sing a tune and get the Tonic Solfa and the sheet music.\n" +
      inviteUrl(code) + "\nReferral code: " + code;
  }

  /** The remembered code: { code, savedAt }, or null when none was kept or it has run out. */
  function readStored(raw, now) {
    if (!raw) return null;
    try {
      var parsed = JSON.parse(raw);
      var code = normalise(parsed && parsed.code);
      if (!code || typeof parsed.savedAt !== "number" || now - parsed.savedAt > TTL_MS) return null;
      return { code: code, savedAt: parsed.savedAt };
    } catch (e) {
      return null;
    }
  }

  function store(storage, code, now) {
    try {
      storage.setItem(KEY, JSON.stringify({ code: code, savedAt: now }));
    } catch (e) { /* private mode: the link still works for this visit */ }
  }

  function clearStored(storage) {
    try { storage.removeItem(KEY); } catch (e) { /* nothing to forget */ }
  }

  window.NfReferral = {
    LENGTH: LENGTH, KEY: KEY, TTL_MS: TTL_MS,
    normalise: normalise, inviteUrl: inviteUrl, fromUrl: fromUrl, fromText: fromText,
    shareMessage: shareMessage, readStored: readStored, store: store, clearStored: clearStored,
  };
})();
