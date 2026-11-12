/* How a Notes answer reads on the web (/app?view=assistant, assets/assistant-view.js).
 *
 * Pure, so it is tested (tests/assistant-answer.test.mjs):
 *   segments()       an answer's text cut into words and bar chips: a chip only for a bar the answer lists and the
 *                    sheet has (bars as the staff numbers them, the pickup bar 0). The text stays text: nothing in it
 *                    is ever read as markup or a link.
 *   sheetBars()      a sheet's last bar and whether it opens with a pickup, counted as Fix a note counts them.
 *   creditsLine()    the header's credits: Pro's month, or a free account's one-time ten; backOn() when Pro's comes back,
 *                    in the reader's own time; usedUp() what the box gives way to when Pro's month is spent.
 *   packToOffer(), packLabel()  "Get 100 more · $4.99": the Notes pack a Pro member may buy, and the button's words.
 *   proposalPreview() a change Notes offered, made on the sheet in the browser before it is applied: its phrases in
 *                    order through Fix a note (assets/sheet-edit.js); the first it cannot follow makes the whole
 *                    proposal one that does not apply; asChange() words each step as the change it would make.
 *   pictureCredit()  "Photo: {author} · {licence}" under a picture.
 *   source(), https() a source as a small link and a picture's addresses: web addresses only, never a script.
 *   waiting(), stageLine(), failedLine()  a turn in progress, and a turn that ended without an answer.
 *   restriction()    what the message box gives way to while Notes is switched off or paused on the account.
 *   dayDone()        today is used up: the day's credits, or the day's messages.
 *   pageRefused()    a message with a page refused by the transcription allowance (a BILLING_* code): a Notes sentence,
 *                    never the server's offer to buy.
 *   unreported()     changes applied here whose `applied` report was lost (the thread still says offered): sent again.
 *
 * Plain script, no build step. Reads window.NfSheetEdit. Exposes window.NfAssistantAnswer.
 */
(function () {
  "use strict";

  var MONTHS = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

  // "bar 3", "Bars 5", then the rest of a list or a range: ", 4", " and 6", "–7", " to 9".
  var BAR = /\b(bars?)(\s+)(\d+)|\b(pickup)\b/gi;
  var MORE = /^(\s*(?:,\s*(?:and\s+|or\s+)?|and\s+|or\s+|to\s+|through\s+|&\s*|[–—-]\s*))(\d+)/i;

  /**
   * `text` as [{text}] and [{bar, text}] pieces in order, the pieces' text joined being `text` itself. A bar becomes a
   * chip only when the answer lists it in `barNumbers` and the sheet has it: 1 to `sheetBarCount`, or 0 (the pickup)
   * when `hasPickup`. With no sheet known (`sheetBarCount` 0) nothing is a chip.
   */
  function segments(text, barNumbers, sheetBarCount, hasPickup) {
    text = text == null ? "" : String(text);
    var listed = {};
    (barNumbers || []).forEach(function (b) { if (typeof b === "number" && isFinite(b)) listed[b] = true; });
    var last = Math.max(0, Number(sheetBarCount) || 0);
    function has(n) { return listed[n] === true && ((n >= 1 && n <= last) || (n === 0 && !!hasPickup && last > 0)); }

    var out = [], at = 0;
    function words(end) {
      if (end <= at) return;
      var piece = text.slice(at, end), prev = out[out.length - 1];
      if (prev && prev.bar === undefined) prev.text += piece; else out.push({ text: piece });
      at = end;
    }
    function chip(start, end, n) { words(start); out.push({ bar: n, text: text.slice(start, end) }); at = end; }

    BAR.lastIndex = 0;
    var m;
    while ((m = BAR.exec(text))) {
      var end = m.index + m[0].length;
      if (m[4]) { if (has(0)) chip(m.index, end, 0); continue; }
      var n = Number(m[3]);
      if (has(n)) chip(m.index, end, n);
      var more;
      while ((more = MORE.exec(text.slice(end)))) {
        var from = end + more[1].length, to = end + more[0].length, k = Number(more[2]);
        if (has(k)) chip(from, to, k);
        end = to;
      }
      BAR.lastIndex = end;
    }
    words(text.length);
    return out;
  }

  /**
   * {last, pickup}: the number of a sheet's last bar and whether bar 0 (a pickup) opens it; {0, false} with no notes, or with
   * a cached sheet-edit.js from before it counted bars.
   */
  function sheetBars(notes, timeSignature) {
    var E = window.NfSheetEdit;
    if (!E || typeof E.beatsPerBar !== "function" || typeof E.barCounter !== "function" || !notes || !notes.length) {
      return { last: 0, pickup: false };
    }
    var perBar = E.beatsPerBar(timeSignature), barOf = E.barCounter(notes, perBar), last = 0, pickup = false;
    notes.forEach(function (n) {
      var b = barOf(n);
      if (b > last) last = b;
      if (b === 0) pickup = true;
    });
    return { last: last, pickup: pickup };
  }

  /** An API time as a Date in UTC: one written without its zone (as .NET writes some) is UTC all the same. */
  function utc(value) {
    if (!value) return null;
    var s = String(value), d = new Date(/(Z|[+-]\d\d:?\d\d)$/i.test(s) ? s : s + "Z");
    return isNaN(d.getTime()) ? null : d;
  }

  /**
   * "12 of 100 credits left this month · back on 1 Dec" for Pro, "3 of your 10 free credits left" for a free account,
   * with " · 100 bought" when bought credits are left (they are spent after the allowance and never expire).
   */
  function creditsLine(credits) {
    if (!credits) return "";
    var bought = Math.max(0, credits.boughtLeft | 0);
    var left = Math.max(0, (credits.remaining | 0) - bought), allowance = Math.max(0, credits.allowance | 0);
    var line = credits.pro
      ? left + " of " + allowance + " credits left this month"
      : left + " of your " + allowance + " free credits left";
    var back = backOn(credits);
    if (back) line += " · back on " + back;
    if (bought) line += " · " + bought + " bought";
    return line;
  }

  /**
   * When Pro's month of credits comes back, as "1 Dec", in the reader's own time: the month turns at midnight UTC, the
   * evening before west of London ("30 Nov" in New York). Null for a free account.
   */
  function backOn(credits) {
    var d = credits && credits.pro ? utc(credits.resetsAtUtc) : null;
    return d ? d.getDate() + " " + MONTHS[d.getMonth()] : null;
  }

  /** What the message box gives way to when a Pro member has spent the month's credits (and has none bought left). */
  function usedUp(credits) {
    var back = backOn(credits);
    return "You've used this month's credits. " + (back ? "They come back on " + back + "." : "They come back at the start of next month.");
  }

  /**
   * The Notes pack to offer from `plans` (GET /api/billing/plans/notes, the region's pack, listed to Pro accounts only), or
   * null: only to a Pro member, and not while Notes is switched off or paused on the account or today's limit is reached
   * (dayDone: nothing more can be asked today, so nothing is sold; the box says so).
   */
  function packToOffer(home, plans, now) {
    var credits = home && home.credits;
    if (!credits || !credits.pro || restriction(home.restriction, now) || dayDone(home)) return null;
    for (var i = 0; plans && i < plans.length; i++) if (plans[i] && plans[i].interval === "notesPack") return plans[i];
    return null;
  }

  /** The pack's button: "Get 100 more · $4.99", the price as the plans sheet prints it (app.js money()). */
  function packLabel(price) { return "Get 100 more" + (price ? " · " + price : ""); }

  /**
   * The proposal's `edits` (Fix a note phrases) made in order on `notes` (labelled, as a sheet carries them):
   * {ok: true, notes, said[], from} — `said` what each phrase did, `from[i]` the index in `notes` of the note now at i —
   * or {ok: false, failed, error} at the first phrase that cannot be followed on the sheet as it now is. `notes` is
   * never changed.
   */
  function proposalPreview(notes, keyText, timeSignature, edits) {
    var E = window.NfSheetEdit;
    if (!E || !edits || !edits.length) return { ok: false, failed: 0, error: "There's nothing to change." };
    var now = notes || [], from = now.map(function (_, i) { return i; }), said = [];
    for (var i = 0; i < edits.length; i++) {
      var out = E.edit(now, keyText, timeSignature, String(edits[i] == null ? "" : edits[i]));
      if (!out || out.error) return { ok: false, failed: i, error: (out && out.error) || "That change can't be made." };
      var before = from;
      from = out.from.map(function (k) { return before[k]; });
      now = out.notes;
      said.push(out.said);
    }
    return { ok: true, notes: now, said: said, from: from };
  }

  var DOING = { Changed: "Change", Deleted: "Delete", Moved: "Move" };
  /** What Fix a note said it did ("Changed note 5 …"), as the change a card offers before it is applied ("Change note 5 …"). */
  function asChange(said) {
    return String(said == null ? "" : said).replace(/^(Changed|Deleted|Moved)\b/, function (w) { return DOING[w]; });
  }

  /** The line under a picture: "Photo: {author} · {licence}", either left out when it is not known. */
  function pictureCredit(picture) {
    var p = picture || {};
    var parts = [p.author, p.licence].map(function (s) { return String(s == null ? "" : s).replace(/\s+/g, " ").trim(); })
      .filter(function (s) { return s; });
    return "Photo: " + (parts.length ? parts.join(" · ") : "Wikimedia Commons");
  }

  /** `url` when it is an https address (a picture's image and its page), else null. */
  function https(url) {
    try { var u = new URL(String(url)); return u.protocol === "https:" ? u.href : null; } catch (e) { return null; }
  }

  /**
   * A source as a small link, {href, label}: "Wikipedia · Amazing Grace", "NoteFusion · amazing grace",
   * "hymnary.org · how great thou art". Null for anything that is not a web address.
   */
  function source(url) {
    var u;
    try { u = new URL(String(url)); } catch (e) { return null; }
    if (u.protocol !== "https:" && u.protocol !== "http:") return null;
    var host = u.hostname.replace(/^www\./, ""), last = u.pathname.split("/").filter(Boolean).pop() || "", page;
    try { page = decodeURIComponent(last); } catch (e) { page = last; }
    page = page.replace(/_/g, " ");
    if (/(^|\.)wikipedia\.org$/.test(host)) host = "Wikipedia";
    else if (/(^|\.)notefusion\.studio$/.test(host)) { host = "NoteFusion"; page = page.replace(/-/g, " "); }
    return { href: u.href, label: page ? host + " · " + page : host };
  }

  /** A turn not yet answered or failed. */
  function waiting(turn) { return !!turn && (turn.status === "queued" || turn.status === "running"); }

  /** What a turn in progress is doing: its stage (the server's words), else where it stands. */
  function stageLine(turn) {
    if (turn && turn.stage) return String(turn.stage);
    return turn && turn.status === "queued" ? "Waiting to start…" : "Thinking it over…";
  }

  var FAILED = {
    ASSISTANT_STALLED: "That answer didn't finish. Nothing was charged; please ask again.",
    ASSISTANT_TOO_LONG: "That needed more steps than Notes takes for one answer. Nothing was charged; try asking in smaller parts.",
    ASSISTANT_NOT_READ: "That page couldn't be read into a sheet. Nothing was charged; try a sharper photo.",
    ASSISTANT_STILL_READING: "That page is still being read. Nothing was charged; the sheet will be in your Library when it's ready.",
    // Never "ask again": a declined request counts toward a pause, and a blocked or paused account cannot send.
    AI_DECLINED: "Notes can't help with that request. Nothing was charged.",
    ASSISTANT_BLOCKED: "This message wasn't sent: Notes is switched off on your account. Nothing was charged.",
    ASSISTANT_PAUSED: "This message wasn't sent: Notes is paused on your account for now. Nothing was charged."
  };
  /** Why a turn ended without an answer, and that it cost nothing (a failed turn never does). */
  function failedLine(turn) {
    var code = turn && turn.errorCode;
    return (code && FAILED[code]) || "Notes couldn't answer that. Nothing was charged; please ask again.";
  }

  // The API's own sentences (AssistantErrors.Blocked and .Paused), word for word.
  var BLOCKED = "Notes is switched off on your account. If you think that's a mistake, chat with us.";
  var PAUSED = "Notes is paused on your account for now. If you think that's a mistake, chat with us.";
  var DAYS = ["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"];

  /** "6pm", "6:30pm", "12am" in the reader's own time, as freeweek.js writes it. */
  function clock(d) {
    var h = d.getHours(), m = d.getMinutes();
    return (h % 12 || 12) + (m ? ":" + String(m).padStart(2, "0") : "") + (h < 12 ? "am" : "pm");
  }

  /**
   * While Notes is switched off or paused on the account (the home's `restriction`, else null): {text, when, until} —
   * the API's own sentence, and for a pause when it lifts in the reader's own time ("You can ask Notes again at 6:30pm
   * today.", "… at 9am tomorrow.", "… on Friday at 9am.") and that moment as a Date; `when` and `until` null when it is
   * not known or already past. A block wins over a pause, as the send decides. Null when Notes is neither.
   */
  function restriction(r, now) {
    if (!r || (!r.blocked && !r.paused)) return null;
    if (r.blocked) return { text: BLOCKED, when: null, until: null };
    var until = utc(r.pausedUntilUtc), at = now || new Date();
    if (!until || until.getTime() <= at.getTime()) return { text: PAUSED, when: null, until: null };
    var day = function (d) { return new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime(); };
    var days = Math.round((day(until) - day(at)) / 864e5);
    var lifts = days === 0 ? "at " + clock(until) + " today"
      : days === 1 ? "at " + clock(until) + " tomorrow"
      : "on " + DAYS[until.getDay()] + " at " + clock(until);
    return { text: PAUSED, when: "You can ask Notes again " + lifts + ".", until: until };
  }

  /**
   * Today is used up, so the box says so instead of sending: the day's credits (`credits.dailyLeft`) or the day's messages
   * (the home's `messagesLeftToday`, null or absent while there is no cap) are gone.
   */
  function dayDone(home) {
    var credits = home && home.credits;
    return (!!credits && credits.dailyLeft <= 0) || (!!home && home.messagesLeftToday === 0);
  }

  var PAGE_REFUSED = "Reading a page uses one of your transcriptions, and none is left this week.";
  /**
   * A message with a page refused with `code`: a page is also transcribed, on the transcription's own allowance, so a
   * BILLING_* refusal (the week's free one spent) is said in Notes' words, never as the server's offer to buy a song.
   * Null for any other code: the API's own sentence stands.
   */
  function pageRefused(code) {
    return /^BILLING_/.test(String(code || "")) ? PAGE_REFUSED : null;
  }

  /**
   * The proposals in `turns` this view applied (`decided[id]` "applied") whose report never reached the API: the thread
   * still says "offered". Their `applied` is sent again on the read that finds them, so a later visit never offers Apply
   * on a sheet already changed.
   */
  function unreported(turns, decided) {
    var out = [];
    (turns || []).forEach(function (t) {
      ((t && t.answer && t.answer.proposals) || []).forEach(function (p) {
        if (p && p.status === "offered" && decided && decided[p.id] === "applied") out.push(p.id);
      });
    });
    return out;
  }

  window.NfAssistantAnswer = {
    segments: segments, sheetBars: sheetBars, creditsLine: creditsLine, backOn: backOn, usedUp: usedUp, packToOffer: packToOffer,
    packLabel: packLabel, proposalPreview: proposalPreview, asChange: asChange,
    pictureCredit: pictureCredit, source: source, https: https, waiting: waiting, stageLine: stageLine, failedLine: failedLine,
    restriction: restriction, dayDone: dayDone, pageRefused: pageRefused, unreported: unreported
  };
})();
