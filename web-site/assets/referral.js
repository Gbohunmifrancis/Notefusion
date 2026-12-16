/* Referral codes: a singer's own code, and the code a link brought.
 *
 * A singer earns a free week of Pro for every 10 invited people who sign up and use NoteFusion as real
 * users for a week (the server counts them, ReferralChecks); a director whose choir holds 5 of them gets a
 * free month of the Choir plan. The code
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
   * transcriptions.
   */
  function shareMessage(name, code) {
    var first = String(name || "").trim().split(/\s+/)[0] || "A singer";
    return first + " invited you to NoteFusion — hum or sing a tune and get the Tonic Solfa and the sheet music.\n" +
      inviteUrl(code) + "\nReferral code: " + code;
  }

  function plural(n, one, many) { return n + " " + (n === 1 ? one : many); }

  /**
   * What the invites have earned, as sentences, from GET /api/referrals/me: who joined and counted, how many more make
   * the next free week, the weeks earned, the choir's month. Mirrored by mobile lib/referralCode.ts referralStatusLines.
   */
  function statusLines(s) {
    var perWeek = s.peoplePerWeek || 10;
    var counted = s.countedCount || 0;
    var waiting = s.waitingCount || 0;
    var weeks = s.rewardedCount || 0;
    if (s.paused) return ["Your invite rewards are paused. Chat with us if you think that's a mistake."];
    var lines = [];
    if (!s.invitedCount) {
      lines.push("No one has joined with your code yet. Every " + perWeek + " people who join and use NoteFusion earn you a free week of Pro.");
    } else {
      lines.push(plural(s.invitedCount, "person", "people") + " joined, " + counted + " counted. " +
        plural(perWeek - (counted % perWeek), "more person", "more people") + " for your next free week of Pro.");
      if (waiting > 0) lines.push(plural(waiting, "person is", "people are") + " still in their first week: people count once they've used NoteFusion for a week.");
      if (weeks > 0) lines.push(plural(weeks, "free week", "free weeks") + " earned.");
    }
    lines.push(s.choirRewardGrantedAtUtc
      ? "Your choir earned a free month."
      : (s.choirReferredMembers || 0) + " of " + s.choirRewardThreshold + " invited singers in your choir for a free month.");
    return lines;
  }

  var MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
  var STATE_LABELS = { counted: "Counted", waiting: "Waiting", wontCount: "Won't count" };

  /**
   * The invites one by one, from GET /api/referrals/me's `invites` (newest first, first names only): each as
   * { name, joined: "Joined 14 Dec" in this device's time, state, label, reason }. The reason is the server's own
   * sentence (ReferralChecks.ForOwner), shown as it comes. Mirrored by mobile lib/referralCode.ts inviteRows.
   */
  function inviteRows(s) {
    return ((s && s.invites) || []).map(function (i) {
      var d = new Date(i.joinedAtUtc);
      return {
        name: i.firstName || "Someone",
        joined: isNaN(d.getTime()) ? "" : "Joined " + d.getDate() + " " + MONTHS[d.getMonth()],
        state: i.state,
        label: STATE_LABELS[i.state] || "Waiting",
        reason: i.reason || "",
      };
    });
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
    shareMessage: shareMessage, statusLines: statusLines, inviteRows: inviteRows, readStored: readStored, store: store, clearStored: clearStored,
  };
})();
