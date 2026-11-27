/* Notes on the web (/app?view=assistant): the conversations, the open one's turns, and the message box.
 *
 * Loaded by app.js the first time the view opens (with assistant-answer.js and assistant-view.css), for the accounts
 * the API lets in (GET /api/assistant answers 200). app.js hands in its own request/upload helpers and an event-stream
 * opener, so every call carries the session's token and its refresh, and the sheet on screen when "Ask Notes about
 * this sheet" opened it.
 *
 *   NfAssistantView.open(root, { request, upload, stream, track, sheet, liveSheet, onApplied, onBar, onOff, confirm, openUpgrade,
 *                                buyPack, money })
 *   NfAssistantView.leave()    the view is left: the live stream stops, the conversation is kept for coming back
 *   NfAssistantView.refresh()  the credits read again (a Notes pack landed while the view was open)
 *   NfAssistantView.reset()    signed out: nothing of the account stays
 *
 * Everything an answer says is put on screen as text (textContent), never as markup: links come only from an answer's
 * `sources` and pictures only from its `pictures`, each checked to be a web address (assistant-answer.js). A change
 * Notes offers is made on the sheet as it is at that moment (read again just before, never a copy kept from earlier),
 * through Fix a note (sheet-edit.js), and kept as Fix a note keeps one (PUT /api/library/{id}/notes), before the API is
 * told it was applied. While Notes is switched off or paused on the account (the home's `restriction`, or a send refused
 * ASSISTANT_BLOCKED/ASSISTANT_PAUSED), the message box gives way to the API's sentence, when a pause lifts and "Chat with
 * us"; the conversations are still read and deleted. A Pro member is offered the Notes pack ("Get 100 more · $4.99",
 * GET /api/billing/plans/notes) beside the credits and in the box's place when the month's are spent; `buyPack(plan, btn,
 * boughtTotal, say)` is app.js's own checkout, whose return reads the credits again. Plain script, no build step.
 */
(function () {
  "use strict";

  var A = window.NfAssistantAnswer;

  // Notes' own mark: a speech bubble holding a quaver, drawn as the sprite's icons are (1.75 stroke, round ends).
  var GLYPH = '<svg class="ic nt-glyph" viewBox="0 0 24 24" aria-hidden="true"><path d="M7.9 20A9 9 0 1 0 4 16.1L2 22Z"/>' +
    '<path d="M12.6 14.4V7.4c1.3.3 2.8 1.1 3.2 2.7"/><ellipse cx="10.75" cy="14.6" rx="1.9" ry="1.45" transform="rotate(-22 10.75 14.6)" fill="currentColor" stroke="none"/></svg>';
  var ICON_PLUS = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-plus"/></svg>';
  var ICON_UPLOAD = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-upload"/></svg>';
  var ICON_X = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-x"/></svg>';
  var ICON_TRASH = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-trash"/></svg>';
  var ICON_SWAP = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-swap"/></svg>';
  var ICON_CHECK = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-check"/></svg>';
  var ICON_MUSIC = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-music"/></svg>';
  var ICON_CROWN = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-crown"/></svg>';

  /** A page: the Sheet music tab's kinds and its 25 MB. */
  var PAGE_ACCEPT = "image/jpeg,image/png,image/webp,application/pdf,.jpg,.jpeg,.png,.webp,.pdf";
  var PAGE_NAME = /\.(jpe?g|png|webp|pdf)$/i, PAGE_TYPE = /^(image\/(jpeg|png|webp)|application\/pdf)$/i;
  var MAX_PAGE = 25 * 1024 * 1024;
  var POLL_MS = 10000;
  var FAILED_OPENS = 3;

  var ctx = null, root = null, ui = null, opened = false, gen = 0;
  var home = null, homeError = null;
  var convId = null, draftSheet = null, thread = null, threadError = null;
  var sheets = {}, sheetStamp = 0;   // sheet id → {state: "loading" | "ready" | "failed", sheet, v}
  var decided = {}, applying = {}, cardError = {}, reporting = {};
  var turnEls = {};                  // turn id → {sig, el}: a turn redrawn only when it changed
  var convsSig = null, headSig = null; // the conversations row and the conversation's heading, likewise
  var stream = null, poll = null, reopen = null, failures = 0, reading = null, readAgain = false;
  var page = null, notation = "staff", sending = false, progress = null;
  var lift = null;                   // the read of home when a pause on the account runs out
  var packs = null, packsRead = false, packError = null; // the Notes pack on sale (read once per opening), a checkout's refusal

  // ── Small DOM helpers ────────────────────────────────────────────────────
  function el(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  }
  function button(cls, text) { var b = el("button", cls, text); b.type = "button"; return b; }
  /** A constant icon (never data) and then text. */
  function iconText(node, icon, text) { node.innerHTML = icon; node.appendChild(document.createTextNode(text)); return node; }
  function track(name, detail) { try { if (ctx && ctx.track) ctx.track(name, detail); } catch (e) { /* never in the way */ } }
  function reduced() { return window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches; }
  function message(err, fallback) { return (err && err.message) || fallback || "Something went wrong. Please try again."; }

  // ── The view's frame, built once per root ────────────────────────────────
  function build(r) {
    root = r;
    root.innerHTML = "";
    var wrap = el("div", "nt");

    var head = el("div", "nt-head");
    var credits = el("p", "nt-credits");
    head.appendChild(credits);
    // A Pro member's "Get 100 more · $4.99" beside the credits, and the same in the box's place when the month's are spent.
    // Kept, not drawn afresh, so a checkout opening ("Opening secure checkout…") keeps its words through a redraw.
    var buy = packButton(), buyError = packErrorLine();
    head.appendChild(buy); head.appendChild(buyError);
    var outBuy = packButton(), outBuyError = packErrorLine();

    var convs = el("nav", "nt-convs hidden");
    convs.setAttribute("aria-label", "Your conversations");

    var convHead = el("div", "nt-convhead");
    var thread = el("div", "nt-thread");
    var status = el("p", "sr-only");
    status.setAttribute("role", "status");

    var out = el("div", "nt-out hidden");
    var compose = buildCompose();

    [head, convs, convHead, thread, status, out, compose.form].forEach(function (n) { wrap.appendChild(n); });
    root.appendChild(wrap);
    ui = { credits: credits, buy: buy, buyError: buyError, outBuy: outBuy, outBuyError: outBuyError, convs: convs, convHead: convHead, thread: thread, status: status, out: out, c: compose };
    turnEls = {}; convsSig = null; headSig = null;
  }

  function packButton() {
    var b = button("btn btn-ghost nt-pack hidden", null);
    b.addEventListener("click", function () { buyPack(b); });
    return b;
  }
  function packErrorLine() {
    var p = el("p", "nt-pack-error hidden");
    p.setAttribute("role", "alert");
    return p;
  }

  function buildCompose() {
    var form = el("form", "nt-compose");
    form.noValidate = true;
    var note = el("p", "nt-note hidden");
    var alert = el("p", "nt-alert hidden");
    alert.setAttribute("role", "alert");

    // The page waiting to go, and how it is written.
    var pageRow = el("div", "nt-pagerow hidden");
    var pageName = el("span", "nt-pagename");
    var pageDrop = button("nt-pagedrop", null);
    pageDrop.innerHTML = ICON_X;
    pageDrop.setAttribute("aria-label", "Remove the page");
    pageDrop.addEventListener("click", function () { dropPage(); focusBox(); });
    var pageFile = el("span", "nt-pagefile");
    pageFile.innerHTML = ICON_MUSIC;
    pageFile.appendChild(pageName);
    pageFile.appendChild(pageDrop);
    var fs = el("fieldset", "nt-notation");
    fs.appendChild(el("legend", "nt-notation-label", "Written in"));
    var seg = el("span", "nt-seg");
    [["staff", "Staff"], ["solfa", "Tonic solfa"]].forEach(function (o) {
      var lab = el("label");
      var r = el("input");
      r.type = "radio"; r.name = "nt-notation"; r.value = o[0]; r.checked = o[0] === notation;
      r.addEventListener("change", function () { if (r.checked) notation = r.value; });
      lab.appendChild(r); lab.appendChild(el("span", null, o[1]));
      seg.appendChild(lab);
    });
    fs.appendChild(seg);
    var sendingLine = el("span", "nt-progress hidden");
    pageRow.appendChild(pageFile); pageRow.appendChild(fs); pageRow.appendChild(sendingLine);

    var box = el("div", "nt-box");
    var lab = el("label", "sr-only", "Message to Notes");
    lab.htmlFor = "nt-text";
    var text = el("textarea");
    text.id = "nt-text"; text.rows = 1; text.maxLength = 2000;
    text.placeholder = "Ask Notes about music…";
    text.addEventListener("input", grow);
    text.addEventListener("keydown", function (e) {
      // Enter writes a new line; Ctrl or ⌘ with Enter sends (a message spends credits, so it is never sent by accident).
      if (e.key === "Enter" && (e.ctrlKey || e.metaKey)) { e.preventDefault(); send(); }
    });
    var row = el("div", "nt-box-row");
    var attach = el("label", "btn btn-ghost nt-attach");
    attach.innerHTML = ICON_UPLOAD;
    attach.appendChild(el("span", null, "Add a page"));
    var file = el("input", "nt-file");
    file.type = "file"; file.accept = PAGE_ACCEPT;
    file.addEventListener("change", function () { pickPage(file.files && file.files[0]); file.value = ""; });
    attach.appendChild(file);
    var go = el("button", "btn btn-primary nt-send", "Send");
    go.type = "submit";
    row.appendChild(attach); row.appendChild(go);
    box.appendChild(lab); box.appendChild(text); box.appendChild(row);

    form.appendChild(note); form.appendChild(alert); form.appendChild(pageRow); form.appendChild(box);
    form.addEventListener("submit", function (e) { e.preventDefault(); send(); });
    return { form: form, note: note, alert: alert, pageRow: pageRow, pageName: pageName, progress: sendingLine, text: text, attach: attach, file: file, send: go };
  }

  function grow() {
    var t = ui && ui.c.text;
    if (!t) return;
    t.style.height = "auto";
    t.style.height = Math.min(t.scrollHeight + 2, Math.round(window.innerHeight * 0.4)) + "px";
  }
  function focusBox() {
    // A phone's keyboard is not thrown up on opening; a mouse and keyboard go straight to the box.
    if (ui && window.matchMedia && window.matchMedia("(pointer: fine)").matches) ui.c.text.focus({ preventScroll: true });
  }
  function say(text) { if (!ui) return; ui.c.alert.textContent = text; ui.c.alert.classList.remove("hidden"); }
  function hush() { if (ui) ui.c.alert.classList.add("hidden"); }

  // ── The page picker ──────────────────────────────────────────────────────
  function pickPage(f) {
    if (!f) return;
    if (!PAGE_NAME.test(f.name || "") && !PAGE_TYPE.test(f.type || "")) { say("Send a photo (JPG, PNG or WebP) or a PDF."); return; }
    if (f.size > MAX_PAGE) { say("That file is over 25 MB. Try a smaller photo or the first pages of the PDF."); return; }
    hush();
    page = f;
    renderCompose();
  }
  function dropPage() { page = null; progress = null; renderCompose(); }
  function sizeOf(bytes) { return bytes >= 1048576 ? (bytes / 1048576).toFixed(1) + " MB" : Math.max(1, Math.round(bytes / 1024)) + " KB"; }

  // ── Loading ──────────────────────────────────────────────────────────────
  function loadHome() {
    var g = gen;
    return ctx.request("/api/assistant").then(function (h) {
      if (g !== gen) return;
      home = h || { credits: null, conversations: [] };
      homeError = null;
      if (home.comingSoon) { soon(); return; }
      if (!ui && root) { build(root); renderAll(); }   // it came: the chat in place of "Coming soon"
      if (thread && thread.conversation) mergeConversation(thread.conversation);
      liftAt(A.restriction(home.restriction, new Date()));
      renderHead(); renderConvs(); renderConvHead(); renderCompose();
      readPacks();
    }, function (err) {
      if (g !== gen) return;
      if (err && err.code === "ASSISTANT_OFF") { off(); return; }
      homeError = message(err);
      renderHead();
    });
  }
  /** A pause on the account that runs out while the view is open: the box comes back then, read again from the API. */
  function liftAt(held) {
    if (lift) { clearTimeout(lift); lift = null; }
    if (!held || !held.until || !opened) return;
    var g = gen;
    lift = setTimeout(function () { lift = null; if (g === gen && opened) loadHome(); }, Math.max(0, held.until.getTime() - Date.now()) + 1000);
  }

  /** The Notes pack on sale to a Pro member (GET /api/billing/plans/notes, empty for anyone else): once per opening. */
  function readPacks() {
    if (packsRead || !ctx.buyPack || !home || !home.credits || !home.credits.pro) return;
    packsRead = true;
    var g = gen;
    ctx.request("/api/billing/plans/notes").then(function (list) {
      if (g !== gen) return;
      packs = list || [];
      renderHead(); renderCompose();
    }, function () { if (g === gen) packsRead = false; }); // asked again with the next read of the credits
  }
  /** The pack on offer now (assistant-answer.js packToOffer), or null. */
  function packNow() { return ctx && ctx.buyPack ? A.packToOffer(home, packs, new Date()) : null; }
  /** A pack button drawn for `offer` (hidden without one); its words left alone while its checkout opens (app.js has it). */
  function showPack(b, line, offer, on) {
    b.classList.toggle("hidden", !(offer && on));
    if (offer && !b.disabled) b.textContent = A.packLabel(ctx.money ? ctx.money(offer) : "");
    line.textContent = packError || "";
    line.classList.toggle("hidden", !(offer && on && packError));
  }
  /**
   * "Get 100 more": the pack's checkout, the website's own (app.js checkout), with the credits bought so far so the return
   * can tell when the pack has landed; a checkout that does not open says why under the button.
   */
  function buyPack(b) {
    var offer = packNow();
    if (!offer || b.disabled) return;
    packError = null;
    renderHead(); renderCompose();
    track("Notes: get 100 more");
    ctx.buyPack(offer, b, (home.credits && home.credits.boughtTotal) || 0, function (text) {
      packError = text;
      renderHead(); renderCompose();
    });
  }

  /**
   * Claude is not set up: Notes is on its way. Only "What Notes can do", blurred, under a "Coming soon" pill and one line;
   * no conversations, credits, chips or box. The ways in stay (app.js hides the sheet's "Ask Notes").
   */
  function soon() {
    stopListening();
    liftAt(null);
    if (!root) return;
    root.innerHTML = "";
    var wrap = el("div", "nt-soon");
    var card = el("div", "nt-soon-card");
    card.setAttribute("aria-hidden", "true");
    var list = el("ul", "nt-intro-list");
    ["Check a sheet bar by bar, and suggest a fix you can apply.",
      "Read a photo or PDF of a page of music, and check it with you.",
      "Tell a hymn's story, with pictures and sources."].forEach(function (t) { list.appendChild(el("li", null, t)); });
    var box = el("div", "nt-intro");
    var head = el("div", "nt-intro-head");
    head.innerHTML = GLYPH;
    head.appendChild(el("p", "nt-intro-title", "What Notes can do"));
    box.appendChild(head); box.appendChild(list);
    card.appendChild(box);
    var over = el("div", "nt-soon-over");
    over.appendChild(el("span", "nt-soon-pill", "Coming soon"));
    over.appendChild(el("p", "nt-soon-line", "Notes, our music assistant, is on its way."));
    wrap.appendChild(card); wrap.appendChild(over);
    root.appendChild(wrap);
    ui = null;
  }

  /** Notes was switched off (or this account let out) while the view was open: it says so, and app.js hides the ways in. */
  function off() {
    stopListening();
    if (root) {
      root.innerHTML = "";
      var card = el("div", "card nt-offcard");
      card.appendChild(el("p", null, "Notes isn't available right now."));
      root.appendChild(card);
      ui = null;
    }
    if (ctx && ctx.onOff) ctx.onOff();
  }

  /** The conversation's thread, read again; reads asked for while one is on its way become one more read after it. */
  function readThread() {
    if (!convId) return Promise.resolve();
    if (reading) { readAgain = true; return reading; }
    var id = convId, g = gen;
    reading = ctx.request("/api/assistant/conversations/" + encodeURIComponent(id)).then(function (t) {
      if (g !== gen || id !== convId || !t) return;
      var before = waitingTurns();
      thread = { conversation: t.conversation, turns: t.turns || [] };
      threadError = null;
      mergeConversation(t.conversation);
      renderConvs(); renderConvHead(); renderThread();
      var now = waitingTurns();
      // What was waiting and is now answered is said, and the credits it used are read again.
      var done = before.filter(function (tid) { return now.indexOf(tid) < 0; });
      if (done.length) { announce(done); loadHome(); }
      if (now.length) { if (!stream && !poll && !reopen) listen(); } else stopListening();
      A.unreported(thread.turns, decided).forEach(reportApplied);
    }, function (err) {
      if (g !== gen || id !== convId) return;
      if (err && err.code === "ASSISTANT_OFF") { off(); return; }
      if (err && err.status === 404) { forget(id); startDraft(null); say("That conversation isn't there any more."); return; }
      threadError = message(err, "That conversation didn't load.");
      if (!thread) renderThread();
    }).then(function () {
      reading = null;
      if (readAgain) { readAgain = false; readThread(); }
    });
    return reading;
  }

  function waitingTurns() {
    return thread ? thread.turns.filter(A.waiting).map(function (t) { return t.id; }) : [];
  }
  function announce(ids) {
    if (!ui || !thread) return;
    var t = thread.turns.filter(function (x) { return ids.indexOf(x.id) >= 0; }).pop();
    if (!t) return;
    ui.status.textContent = t.status === "answered" ? "Notes answered." : A.failedLine(t);
    // The answer's start in sight, without pulling the page away from someone reading further up.
    // Only for someone who has the question in sight; the page stays where it is for anyone further up or down.
    var node = turnEls[t.id] && turnEls[t.id].el, reply = node && node.querySelector(".nt-reply");
    if (reply) {
      var asked = node.getBoundingClientRect(), box = reply.getBoundingClientRect();
      if (asked.top < window.innerHeight && asked.bottom > 0 && box.top > window.innerHeight * 0.6) {
        reply.scrollIntoView({ block: "start", behavior: reduced() ? "auto" : "smooth" });
      }
    }
  }

  var SAVE_FIRST = "This sheet has changes on this page that aren't in your Library yet. Save it first, then apply this.";

  /**
   * The sheet as it is now, for a change to be made on: the Library's copy, read afresh, with the notes of the result on
   * screen when that is this sheet not yet saved (a fresh result keeps its own fixes on the page until Save). A result
   * moved to another key or metre on the page only cannot take a change onto the Library's copy: {blocked} says save first.
   */
  function readSheet(id) {
    return ctx.request("/api/library/" + encodeURIComponent(id)).then(function (t) {
      var s = { id: id, title: t.title || "", notes: t.notes || [], key: t.key, timeSignature: t.timeSignature, musicXml: t.musicXml || "", tempo: t.tempoBpm };
      var live = ctx.liveSheet ? ctx.liveSheet(id) : null;
      if (!live) return s;
      if (live.key !== s.key || live.timeSignature !== s.timeSignature) { s.blocked = SAVE_FIRST; return s; }
      s.notes = live.notes || s.notes; s.musicXml = live.musicXml || s.musicXml;
      return s;
    });
  }
  /** A sheet a conversation or a proposal is about, for drawing (chips, a card's preview): read once per opening of the view. */
  function sheetFor(id) {
    if (!id) return null;
    if (sheets[id]) return sheets[id];
    var g = gen;
    sheets[id] = { state: "loading", v: ++sheetStamp };
    readSheet(id).then(function (sheet) {
      if (g !== gen) return;
      keepSheet(sheet);
      renderConvHead(); renderThread();
    }, function (err) {
      if (g !== gen) return;
      sheets[id] = { state: "failed", status: err && err.status, v: ++sheetStamp };
      renderConvHead(); renderThread();
    });
    return sheets[id];
  }
  function keepSheet(s) { sheets[s.id] = { state: "ready", sheet: s, v: ++sheetStamp }; }
  function readySheet(id) { var s = id && sheets[id]; return s && s.state === "ready" ? s.sheet : null; }

  function mergeConversation(c) {
    if (!home || !c) return;
    var list = home.conversations || [], i;
    for (i = 0; i < list.length; i++) if (list[i].id === c.id) break;
    if (i < list.length) list[i] = c; else list.unshift(c);
    home.conversations = list;
  }
  function forget(id) {
    if (home) home.conversations = (home.conversations || []).filter(function (c) { return c.id !== id; });
  }

  // ── Where the view stands ────────────────────────────────────────────────
  function startDraft(sheet) {
    stopListening();
    convId = null; thread = null; threadError = null; turnEls = {};
    draftSheet = sheet && sheet.id ? { id: sheet.id } : null;
    if (sheet && sheet.id && sheet.notes) keepSheet(sheet);
    hush();
    renderConvs(); renderConvHead(); renderThread(); renderCompose();
  }
  function openConversation(id) {
    if (id === convId) return;
    stopListening();
    convId = id; draftSheet = null; thread = null; threadError = null; turnEls = {};
    hush();
    renderConvs(); renderConvHead(); renderThread();
    readThread().then(function () {
      var last = ui && ui.thread.lastElementChild;
      if (last && convId === id) last.scrollIntoView({ block: "end", behavior: "auto" });
    });
    track("Notes: opened a conversation");
  }

  // ── Drawing ──────────────────────────────────────────────────────────────
  function renderAll() { renderHead(); renderConvs(); renderConvHead(); renderThread(); renderCompose(); }

  function renderHead() {
    if (!ui) return;
    ui.credits.textContent = home && home.credits ? A.creditsLine(home.credits) : homeError ? homeError : "";
    ui.credits.classList.toggle("is-error", !!homeError && !home);
    // Out of credits the button is the box's (renderOut), so there is one on screen.
    showPack(ui.buy, ui.buyError, packNow(), !(home && home.credits && home.credits.remaining <= 0));
  }

  function renderConvs() {
    if (!ui) return;
    var list = (home && home.conversations) || [], sig = convId + "|" + JSON.stringify(list);
    if (sig === convsSig) return;
    convsSig = sig;
    ui.convs.innerHTML = "";
    if (!list.length) { ui.convs.classList.add("hidden"); return; }
    ui.convs.classList.remove("hidden");
    // A new conversation first, then the past ones, newest first.
    var fresh = button("nt-conv nt-conv-new", null);
    iconText(fresh, ICON_PLUS, "New");
    fresh.setAttribute("aria-label", "New conversation");
    if (!convId) fresh.setAttribute("aria-current", "true");
    fresh.addEventListener("click", function () { if (convId) { startDraft(null); track("Notes: new conversation"); } focusBox(); });
    ui.convs.appendChild(fresh);
    list.forEach(function (c) {
      var b = button("nt-conv", c.title || "New conversation");
      b.title = c.title || "New conversation";
      if (c.id === convId) b.setAttribute("aria-current", "true");
      b.addEventListener("click", function () { openConversation(c.id); });
      ui.convs.appendChild(b);
    });
    // The open one in sight along its row (the row scrolls sideways; the page never moves for it).
    var on = ui.convs.querySelector('[aria-current="true"]');
    if (on) {
      var lane = ui.convs.getBoundingClientRect(), chip = on.getBoundingClientRect();
      if (chip.left < lane.left || chip.right > lane.right) ui.convs.scrollLeft += chip.left - lane.left - 16;
    }
  }

  function currentConversation() {
    if (!convId) return null;
    if (thread && thread.conversation && thread.conversation.id === convId) return thread.conversation;
    var list = (home && home.conversations) || [];
    for (var i = 0; i < list.length; i++) if (list[i].id === convId) return list[i];
    return null;
  }
  function conversationSheetId() {
    var c = currentConversation();
    return c ? c.sheetId || null : draftSheet ? draftSheet.id : null;
  }

  function renderConvHead() {
    if (!ui) return;
    var box = ui.convHead, c = currentConversation(), id = conversationSheetId();
    var sig = convId + "|" + (c ? c.title : "") + "|" + id + "|" + (id && sheets[id] ? sheets[id].v : "");
    if (sig === headSig) return;
    headSig = sig;
    box.innerHTML = "";
    var text = el("div", "nt-convhead-text");
    text.appendChild(el("h2", "nt-convtitle", c && c.title ? c.title : "New conversation"));
    var sheetId = conversationSheetId();
    if (sheetId) {
      var entry = sheetFor(sheetId), s = entry && entry.state === "ready" ? entry.sheet : null;
      var about = button("nt-about", null);
      iconText(about, ICON_MUSIC, "About " + (s && s.title ? s.title : "a saved sheet"));
      about.setAttribute("aria-label", "Open the sheet this is about" + (s && s.title ? ": " + s.title : ""));
      about.addEventListener("click", function () { if (ctx.onBar) ctx.onBar(sheetId, null); });
      text.appendChild(about);
    }
    box.appendChild(text);
    if (convId) {
      var del = button("btn btn-ghost btn-icon nt-del", null);
      del.innerHTML = ICON_TRASH;
      del.setAttribute("aria-label", "Delete this conversation");
      del.title = "Delete this conversation";
      del.addEventListener("click", askDelete);
      box.appendChild(del);
    }
  }

  function renderCompose() {
    if (!ui) return;
    var c = ui.c, credits = home && home.credits;
    var held = A.restriction(home && home.restriction, new Date());
    var out = !held && !!credits && credits.remaining <= 0;
    renderOut(out ? credits : null, held);
    c.form.classList.toggle("hidden", out || !!held);
    showFollows(!held);
    var dayDone = !out && A.dayDone(home);
    c.note.textContent = dayDone ? "That's as much as Notes answers in one day. Ask again tomorrow." : "";
    c.note.classList.toggle("hidden", !dayDone);
    c.send.disabled = sending || dayDone;
    c.text.disabled = sending;
    c.file.disabled = sending;
    c.attach.classList.toggle("is-disabled", sending);
    c.send.textContent = sending ? "Sending…" : "Send";
    if (page) {
      c.pageRow.classList.remove("hidden");
      c.pageName.textContent = page.name + " · " + sizeOf(page.size);
      c.pageRow.querySelectorAll("input[type=radio]").forEach(function (r) { r.checked = r.value === notation; r.disabled = sending; });
      c.attach.classList.add("hidden");
    } else {
      c.pageRow.classList.add("hidden");
      c.attach.classList.remove("hidden");
    }
    renderProgress();
  }
  function renderProgress() {
    if (!ui) return;
    var p = ui.c.progress, on = sending && page && progress != null;
    p.textContent = on ? (progress >= 1 ? "Page sent, starting…" : "Sending the page… " + Math.round(progress * 100) + "%") : "";
    p.classList.toggle("hidden", !on);
  }

  /**
   * Out of credits, or Notes switched off or paused on the account (`held`, assistant-answer.js restriction()): the box
   * gives way to what comes next. Held, that is the API's sentence, when a pause lifts, and the support chat.
   */
  function renderOut(credits, held) {
    var box = ui.out;
    box.innerHTML = "";
    box.classList.remove("is-upsell");
    box.classList.toggle("hidden", !credits && !held);
    if (held) {
      box.appendChild(el("p", null, held.text));
      if (held.when) box.appendChild(el("p", null, held.when));
      var chat = button("btn btn-ghost", "Chat with us");
      chat.addEventListener("click", function () { track("Notes: chat with us"); openSupport(); });
      box.appendChild(chat);
      return;
    }
    if (!credits) return;
    if (credits.pro) {
      box.appendChild(el("p", null, A.usedUp(credits)));
      box.appendChild(ui.outBuy); box.appendChild(ui.outBuyError);
      showPack(ui.outBuy, ui.outBuyError, packNow(), true);
      return;
    }
    box.classList.add("is-upsell");
    box.appendChild(el("h3", null, "Notes is part of Pro"));
    box.appendChild(el("p", null, "Your free credits were a one-time taste. Pro comes with Notes credits every month."));
    if (ctx.openUpgrade) {
      var b = button("btn btn-pro nt-pro", null);
      iconText(b, ICON_CROWN, "See Pro");
      b.addEventListener("click", function () { track("Notes: see Pro"); ctx.openUpgrade(); });
      box.appendChild(b);
    }
  }

  /**
   * The support chat (support.js), on its messages. Its button steps aside while Notes is open, but is still the way in:
   * pressed for the panel, then the panel's "Send us a message". Without it (support.js not loaded), /app opens the chat.
   */
  function openSupport() {
    var b = document.querySelector(".nf-support-btn");
    if (!b) { location.href = "/app?support=1"; return; }
    if (b.getAttribute("aria-expanded") !== "true") b.click();
    var messages = document.querySelector('.nf-support [data-go="messages"]');
    if (messages) messages.click();
  }

  /** What Notes does, before the first message. */
  function intro() {
    var box = el("div", "nt-intro");
    var head = el("div", "nt-intro-head");
    head.innerHTML = GLYPH;
    head.appendChild(el("p", "nt-intro-title", draftSheet || conversationSheetId() ? "Ask about this sheet" : "What Notes can do"));
    box.appendChild(head);
    var list = el("ul", "nt-intro-list");
    ["Check a sheet bar by bar, and suggest a fix you can apply.",
      "Read a photo or PDF of a page of music, and check it with you.",
      "Tell a hymn's story, with pictures and sources."].forEach(function (t) { list.appendChild(el("li", null, t)); });
    box.appendChild(list);
    var credits = home && home.credits;
    if (credits && !credits.pro) box.appendChild(el("p", "nt-intro-note", "Your " + credits.allowance + " free credits are a one-time taste."));
    if (conversationSheetId()) {
      var asks = el("div", "nt-follows");
      ["Is anything on this sheet likely wrong?", "Which bars are hardest to sing?", "What's the story of this song?"].forEach(function (q) {
        asks.appendChild(followButton(q));
      });
      box.appendChild(asks);
    }
    return box;
  }

  function followButton(q) {
    var b = button("nt-follow", q);
    b.addEventListener("click", function () {
      if (!ui) return;
      ui.c.text.value = q; grow();
      ui.c.text.focus({ preventScroll: true });
      track("Notes: picked a suggested question");
    });
    return b;
  }

  function renderThread() {
    if (!ui) return;
    var box = ui.thread, nodes;
    if (!convId || (thread && !thread.turns.length)) {
      turnEls = {};
      nodes = [intro()];
    } else if (!thread) {
      turnEls = {};
      nodes = [threadError ? el("p", "nt-loading is-error", threadError) : el("p", "nt-loading", "Opening the conversation…")];
      if (threadError) {
        var again = button("btn btn-ghost", "Try again");
        again.addEventListener("click", function () { threadError = null; renderThread(); readThread(); });
        nodes.push(again);
      }
    } else {
      var keep = {};
      nodes = thread.turns.map(function (t) {
        var sig = signature(t), had = turnEls[t.id];
        var node = had && had.sig === sig ? had.el : renderTurn(t);
        keep[t.id] = { sig: sig, el: node };
        // A turn still being answered keeps its one live line, and only its words change, so each new stage is read out.
        var line = A.waiting(t) && node.querySelector(".nt-stage-text");
        if (line && line.textContent !== A.stageLine(t)) line.textContent = A.stageLine(t);
        return node;
      });
      turnEls = keep;
    }
    // Turns that did not change stay where they are (an image keeps its place, a focused button its focus).
    Array.prototype.slice.call(box.childNodes).forEach(function (n) { if (nodes.indexOf(n) < 0) box.removeChild(n); });
    nodes.forEach(function (n, i) { if (box.childNodes[i] !== n) box.insertBefore(n, box.childNodes[i] || null); });
    showFollows(!A.restriction(home && home.restriction, new Date()));
  }

  /** The suggested questions (the intro's and an answer's) only fill the box: while Notes is held and the box is gone, so are they. */
  function showFollows(on) {
    if (ui) ui.thread.querySelectorAll(".nt-follows").forEach(function (n) { n.classList.toggle("hidden", !on); });
  }

  /**
   * What a turn's drawing depends on: the turn, the sheets its chips and proposals read, and the proposals' local state.
   * A turn still being answered is the same drawing from queued to running and through every stage (its line is
   * updated in place, renderThread), so the live line that reads its stage out stays in the page.
   */
  function signature(t) {
    if (A.waiting(t)) {
      var still = {};
      Object.keys(t).forEach(function (k) { if (k !== "status" && k !== "stage") still[k] = t[k]; });
      return "waiting|" + JSON.stringify(still);
    }
    var parts = [JSON.stringify(t)], sheetId = conversationSheetId();
    if (sheetId && sheets[sheetId]) parts.push(sheetId + ":" + sheets[sheetId].v);
    ((t.answer && t.answer.proposals) || []).forEach(function (p) {
      var s = sheets[p.sheetId];
      parts.push(p.id + ":" + (s ? s.v : "-") + ":" + (decided[p.id] || "") + ":" + (applying[p.id] ? 1 : 0) + ":" + (cardError[p.id] || ""));
    });
    return parts.join("|");
  }

  function renderTurn(t) {
    var art = el("article", "nt-turn");
    if (t.text || t.pageJobId) {
      var ask = el("div", "nt-ask");
      if (t.text) ask.appendChild(el("p", null, t.text));
      if (t.pageJobId) ask.appendChild(iconText(el("span", "nt-pagesent"), ICON_MUSIC, "Page sent"));
      art.appendChild(ask);
    }
    var reply = el("div", "nt-reply");
    var who = el("p", "nt-who");
    iconText(who, GLYPH, "Notes");
    reply.appendChild(who);
    if (A.waiting(t)) {
      // A live line: a screen reader hears each stage as it changes ("Reading the page…", "Looking it up…").
      var stage = el("p", "nt-stage");
      stage.setAttribute("role", "status");
      stage.setAttribute("aria-live", "polite");
      var dots = el("span", "nt-dots");
      dots.setAttribute("aria-hidden", "true");
      for (var i = 0; i < 3; i++) dots.appendChild(el("i"));
      stage.appendChild(dots);
      stage.appendChild(el("span", "nt-stage-text", A.stageLine(t)));
      reply.appendChild(stage);
    } else if (t.status !== "answered" || !t.answer) {
      reply.appendChild(el("p", "nt-failed", A.failedLine(t)));
    } else {
      renderAnswer(reply, t.answer);
    }
    art.appendChild(reply);
    return art;
  }

  function renderAnswer(reply, a) {
    var sheetId = conversationSheetId(), s = readySheet(sheetId);
    var bars = s ? A.sheetBars(s.notes, s.timeSignature) : { last: 0, pickup: false };
    var text = el("div", "nt-text");
    String(a.answer || "").split(/\n{2,}/).forEach(function (para) {
      if (!para.trim()) return;
      var p = el("p");
      A.segments(para, a.bars || [], bars.last, bars.pickup).forEach(function (piece) {
        if (piece.bar === undefined) { p.appendChild(document.createTextNode(piece.text)); return; }
        var chip = button("nt-bar", piece.text);
        chip.setAttribute("aria-label", piece.bar === 0 ? "Show the pickup bar on the sheet" : "Show bar " + piece.bar + " on the sheet");
        chip.addEventListener("click", function () { track("Notes: showed a bar"); if (ctx.onBar) ctx.onBar(sheetId, piece.bar); });
        p.appendChild(chip);
      });
      text.appendChild(p);
    });
    reply.appendChild(text);

    var pics = (a.pictures || []).map(picture).filter(Boolean);
    if (pics.length) {
      var gallery = el("div", "nt-pics" + (pics.length === 1 ? " is-one" : ""));
      pics.forEach(function (f) { gallery.appendChild(f); });
      reply.appendChild(gallery);
    }

    (a.proposals || []).forEach(function (p) { reply.appendChild(proposalCard(p)); });

    var links = (a.sources || []).map(A.source).filter(Boolean);
    if (links.length) {
      var src = el("div", "nt-sources");
      src.appendChild(el("p", "nt-sources-label", "Sources"));
      var ul = el("ul");
      links.forEach(function (l) {
        var li = el("li"), link = el("a", null, l.label);
        link.href = l.href; link.target = "_blank"; link.rel = "noopener noreferrer nofollow";
        li.appendChild(link); ul.appendChild(li);
      });
      src.appendChild(ul);
      reply.appendChild(src);
    }

    var follows = (a.followUps || []).filter(function (q) { return q && String(q).trim(); });
    if (follows.length) {
      var row = el("div", "nt-follows");
      follows.forEach(function (q) { row.appendChild(followButton(String(q))); });
      reply.appendChild(row);
    }
  }

  function picture(p) {
    var src = A.https(p && p.thumbUrl);
    if (!src) return null;
    var fig = el("figure", "nt-pic");
    var img = el("img");
    img.src = src; img.loading = "lazy"; img.decoding = "async";
    img.alt = p.author ? "Picture by " + String(p.author).trim() : "A picture from Wikimedia Commons";
    // The picture opens its page on Wikimedia Commons (where its licence is), the whole picture the thing to tap.
    var page = A.https(p.filePage), holder = img;
    if (page) {
      holder = el("a", "nt-pic-link");
      holder.href = page; holder.target = "_blank"; holder.rel = "noopener noreferrer nofollow";
      holder.appendChild(img);
    }
    fig.appendChild(holder);
    fig.appendChild(el("figcaption", "nt-pic-credit", A.pictureCredit(p)));
    return fig;
  }

  // ── A change Notes offers ────────────────────────────────────────────────
  function proposalCard(p) {
    var card = el("section", "nt-fix");
    card.dataset.proposal = p.id;
    card.setAttribute("aria-label", "A change Notes suggests");
    card.appendChild(iconText(el("p", "nt-fix-eyebrow"), ICON_SWAP, "Suggested change"));
    if (p.reason) card.appendChild(el("p", "nt-fix-reason", p.reason));
    var status = decided[p.id] || p.status;
    var edits = (p.edits || []).map(String);

    if (status === "applied" || status === "dismissed") {
      card.classList.add(status === "applied" ? "is-applied" : "is-dismissed");
      card.appendChild(phrases(edits));
      card.appendChild(status === "applied"
        ? iconText(el("p", "nt-fix-state"), ICON_CHECK, "Applied to the sheet.")
        : el("p", "nt-fix-state", "Dismissed."));
      return card;
    }

    var entry = sheetFor(p.sheetId), acts = el("div", "nt-fix-acts"), preview = null;
    if (!entry || entry.state === "loading") {
      card.appendChild(phrases(edits));
      card.appendChild(el("p", "nt-fix-note", "Checking it against the sheet…"));
    } else if (entry.state === "failed" || entry.sheet.blocked) {
      card.classList.add("is-na");
      card.dataset.applicable = "false";
      card.appendChild(phrases(edits));
      card.appendChild(el("p", "nt-fix-note", entry.state === "failed" ? "That sheet couldn't be opened here, so this can't be applied." : entry.sheet.blocked));
    } else {
      var s = entry.sheet;
      preview = A.proposalPreview(s.notes, s.key, s.timeSignature, edits);
      if (!preview.ok) {
        card.classList.add("is-na");
        card.dataset.applicable = "false";
        card.appendChild(phrases(edits));
        card.appendChild(el("p", "nt-fix-note", "This doesn't fit the sheet as it is now, so it can't be applied."));
        // Why, in Fix a note's words (its first sentence; the examples after it are for typing a fix by hand).
        var why = String(preview.error || "").replace(/^([\s\S]*?[.!?])\s[\s\S]*$/, "$1");
        if (why) card.appendChild(el("p", "nt-fix-why", (edits.length > 1 ? "“" + edits[preview.failed] + "”: " : "") + why));
        preview = null;
      } else {
        card.dataset.applicable = "true";
        var list = el("ul", "nt-fix-list");
        preview.said.forEach(function (line) { list.appendChild(el("li", null, A.asChange(line))); });
        card.appendChild(list);
      }
    }

    // Fixing notes is Pro's (the API refuses a free account's change, PRO_REQUIRED_FIX_NOTES): the card says so and
    // offers Pro in Apply's place, rather than an Apply that fails.
    if (preview && home && home.credits && home.credits.pro === false) {
      card.appendChild(el("p", "nt-fix-note", "Applying a change to the notes is part of Pro."));
      if (ctx.openUpgrade) {
        var pro = button("btn btn-primary nt-apply", "See Pro");
        pro.addEventListener("click", function () { track("Notes: fix needs Pro"); ctx.openUpgrade(); });
        acts.appendChild(pro);
      }
      preview = null;
    }
    if (preview) {
      var apply = button("btn btn-primary nt-apply", applying[p.id] ? "Applying…" : "Apply to the sheet");
      apply.disabled = !!applying[p.id];
      apply.addEventListener("click", function () { applyProposal(p); });
      acts.appendChild(apply);
    }
    var dismiss = button("btn btn-ghost nt-dismiss", "Dismiss");
    dismiss.disabled = !!applying[p.id];
    dismiss.addEventListener("click", function () { decide(p, "dismissed"); });
    acts.appendChild(dismiss);
    if (cardError[p.id]) card.appendChild(el("p", "nt-fix-error", cardError[p.id]));
    card.appendChild(acts);
    return card;
  }
  function phrases(edits) {
    var list = el("ul", "nt-fix-phrases");
    edits.forEach(function (e) { list.appendChild(el("li", null, e)); });
    return list;
  }

  /**
   * Apply: the change made on the sheet here (Fix a note, then its staff written again with the words kept under their
   * notes), kept as Fix a note keeps one (PUT /api/library/{id}/notes), and only then the API told it was applied.
   */
  function applyProposal(p) {
    if (!readySheet(p.sheetId) || applying[p.id]) return;
    var g = gen, edits = (p.edits || []).map(String);
    applying[p.id] = true; delete cardError[p.id];
    renderThread();
    // Read again right before saving: the sheet may have changed since the card was drawn (Fix a note, Transpose, the
    // phone), and the change is made on the sheet as it is now, never on an older copy that would undo those edits.
    readSheet(p.sheetId).then(function (s) {
      if (g !== gen) return null;
      keepSheet(s);
      var preview = s.blocked ? null : A.proposalPreview(s.notes, s.key, s.timeSignature, edits);
      if (!preview || !preview.ok) return null; // the card is drawn again from the fresh sheet, as not applying
      var X = window.NfMusicXml, words = X && X.wordsFor(s.notes, s.musicXml);
      var xml = (X && X.build(preview.notes, s.key, s.timeSignature, s.tempo,
        words && preview.from.map(function (k) { return words[k]; }))) || s.musicXml;
      return ctx.request("/api/library/" + encodeURIComponent(p.sheetId) + "/notes", { method: "PUT", body: { notes: preview.notes, musicXml: xml } })
        .then(function () {
          if (g !== gen) return null;
          var next = {};
          Object.keys(s).forEach(function (k) { next[k] = s[k]; });
          next.notes = preview.notes; next.musicXml = xml;
          keepSheet(next);
          decided[p.id] = "applied";
          track("Notes: applied a change", String(preview.said.length));
          if (ctx.onApplied) ctx.onApplied({ id: p.sheetId, notes: preview.notes, musicXml: xml, said: preview.said.join(" ") });
          // The sheet has changed whatever this answers; a lost answer is sent again by the next read of the thread that
          // still says offered (A.unreported), so a later visit never offers Apply on the changed sheet.
          reporting[p.id] = true;
          return ctx.request("/api/assistant/proposals/" + encodeURIComponent(p.id) + "/applied", { method: "POST" })
            .catch(function () { /* the sheet is changed; the card says so */ })
            .then(function () { if (g === gen) delete reporting[p.id]; });
        }, function (err) {
          if (g !== gen) return;
          cardError[p.id] = "Couldn't change the sheet. " + message(err);
        });
    }, function (err) {
      if (g !== gen) return;
      cardError[p.id] = "Couldn't read the sheet just now. " + message(err);
    }).then(function () {
      if (g !== gen) return;
      delete applying[p.id];
      renderThread();
      if (decided[p.id] === "applied") readThread();
    });
  }

  /** A change applied here whose `applied` the API never had: told again, one at a time per change. */
  function reportApplied(id) {
    if (reporting[id]) return;
    reporting[id] = true;
    var g = gen;
    ctx.request("/api/assistant/proposals/" + encodeURIComponent(id) + "/applied", { method: "POST" }).then(function () {}, function () {
      // Still lost: the next read tries again.
    }).then(function () { if (g === gen) delete reporting[id]; });
  }

  function decide(p, how) {
    var g = gen;
    applying[p.id] = true; delete cardError[p.id];
    renderThread();
    ctx.request("/api/assistant/proposals/" + encodeURIComponent(p.id) + "/" + how, { method: "POST" }).then(function () {
      if (g !== gen) return;
      decided[p.id] = how;
      track("Notes: dismissed a change");
    }, function (err) {
      if (g !== gen) return;
      cardError[p.id] = message(err);
    }).then(function () {
      if (g !== gen) return;
      delete applying[p.id];
      renderThread();
    });
  }

  // ── Sending ──────────────────────────────────────────────────────────────
  /** The open conversation, or a new one made for the first message (about the sheet the draft is about). */
  function conversation() {
    if (convId) return Promise.resolve(convId);
    var sheetId = draftSheet ? draftSheet.id : null, g = gen;
    return ctx.request("/api/assistant/conversations", { method: "POST", body: sheetId ? { sheetId: sheetId } : {} }).then(function (c) {
      if (g !== gen) throw new Error("left");
      convId = c.id; draftSheet = null;
      thread = { conversation: c, turns: [] };
      mergeConversation(c);
      renderConvs(); renderConvHead();
      track("Notes: started a conversation", sheetId ? "about a sheet" : null);
      return c.id;
    });
  }

  function send() {
    if (!ui || sending) return;
    var text = ui.c.text.value.trim();
    if (!text && !page) { say("Write a message first, or add a page."); ui.c.text.focus(); return; }
    hush();
    sending = true; progress = page ? 0 : null;
    renderCompose();
    var g = gen, withPage = page, how = notation;
    conversation().then(function (id) {
      var form = new FormData();
      form.append("text", text);
      if (withPage) { form.append("page", withPage, withPage.name); form.append("notation", how); }
      var path = "/api/assistant/conversations/" + encodeURIComponent(id) + "/messages";
      return withPage
        ? ctx.upload(path, form, { onProgress: function (f) { if (g === gen) { progress = f; renderProgress(); } } })
        : ctx.request(path, { method: "POST", form: form });
    }).then(function (turn) {
      if (g !== gen || !turn) return;
      ui.c.text.value = ""; grow();
      page = null;
      if (!thread) thread = { conversation: currentConversation(), turns: [] };
      if (!thread.turns.some(function (x) { return x.id === turn.id; })) thread.turns.push(turn);
      renderThread();
      var node = turnEls[turn.id] && turnEls[turn.id].el;
      if (node) node.scrollIntoView({ block: "end", behavior: reduced() ? "auto" : "smooth" });
      track("Notes: sent a message", withPage ? "with a page" : null);
      listen();
      loadHome();
    }).catch(function (err) {
      if (g !== gen || (err && err.message === "left")) return;
      var code = err && err.code;
      if (home && (code === "ASSISTANT_BLOCKED" || code === "ASSISTANT_PAUSED")) {
        // Switched off or paused since the view last read it: the box gives way to its sentence, and home says until when.
        home.restriction = { blocked: code === "ASSISTANT_BLOCKED", paused: code === "ASSISTANT_PAUSED", pausedUntilUtc: null };
        loadHome();
        return;
      }
      // A page is transcribed on the transcription's allowance: its refusal is said in Notes' words, not as an offer to buy.
      say((withPage && A.pageRefused(code)) || message(err, "That didn't send. Please try again."));
      if (code === "ASSISTANT_NO_CREDITS" || code === "ASSISTANT_DAILY_LIMIT") loadHome();
    }).then(function () {
      if (g !== gen) return;
      sending = false; progress = null;
      renderCompose();
    });
  }

  function askDelete() {
    var id = convId;
    if (!id) return;
    var go = function () {
      var g = gen;
      ctx.request("/api/assistant/conversations/" + encodeURIComponent(id), { method: "DELETE" }).then(function () {
        if (g !== gen) return;
        forget(id);
        track("Notes: deleted a conversation");
        if (convId === id) startDraft(null); else renderConvs();
      }, function (err) {
        if (g !== gen) return;
        say(message(err));
      });
    };
    if (ctx.confirm) ctx.confirm("Delete this conversation?", "What was said in it, and any page sent in it, goes for good. The credits it used stay used.", "Delete", go);
    else go();
  }

  // ── Live: the conversation's event stream while a turn is being answered ──
  /**
   * Opened while a turn waits, as support.js listens: a fetch stream (the token in a header, which EventSource cannot
   * send), the thread read again on `ready` and on every `turn`. A stream that will not open, or ends as it opens, is
   * tried again after a wait; after three in a row the thread is read every 10 s instead, while the tab is in sight.
   */
  function listen() {
    stopStream();
    if (!opened || !convId || !waitingTurns().length) return;
    if (!ctx.stream || !window.ReadableStream || !window.NfSse || !window.TextDecoder) { pollEvery(); return; }
    var ctl = new AbortController(), id = convId, openedAt = Date.now(), parse = window.NfSse.parser();
    stream = ctl;
    function mine() { return stream === ctl && convId === id && opened; }
    ctx.stream("/api/assistant/conversations/" + encodeURIComponent(id) + "/events", ctl.signal).then(function (r) {
      if (!mine()) return;
      if (!r || !r.ok || !r.body) throw new Error("no stream");
      var reader = r.body.getReader(), decoder = new TextDecoder();
      function pump() {
        return reader.read().then(function (chunk) {
          if (!mine()) return;
          if (chunk.done) {
            stream = null;
            // Closed after its ten minutes: open the next at once. Closed as it opened: that is a failed open.
            if (Date.now() - openedAt < 5000) streamFailed(); else { failures = 0; listen(); }
            return;
          }
          parse.feed(decoder.decode(chunk.value, { stream: true })).forEach(function (e) {
            if (e.event === "ready") { failures = 0; readThread(); }
            else if (e.event === "turn") readThread();
          });
          return pump();
        });
      }
      return pump();
    }).catch(function () {
      if (stream !== ctl) return;
      stream = null;
      streamFailed();
    });
  }
  function streamFailed() {
    if (!opened || !convId) return;
    failures++;
    if (failures >= FAILED_OPENS) { pollEvery(); readThread(); return; }
    reopen = setTimeout(function () { reopen = null; listen(); }, window.NfSse ? window.NfSse.reconnectDelay(failures) : 2000);
  }
  /** Only while the page is in sight: a tab left in the background asks nothing, and reads once on coming back. */
  function pollEvery() {
    if (poll) return;
    poll = setInterval(function () { if (!document.hidden && opened) readThread(); }, POLL_MS);
  }
  function stopStream() {
    if (stream) { var s = stream; stream = null; try { s.abort(); } catch (e) { /* gone already */ } }
    if (reopen) { clearTimeout(reopen); reopen = null; }
  }
  /** Every stream let go of, the 10 s read too, and the count of failed opens back to nothing (startDraft and openConversation call it first). */
  function stopListening() {
    stopStream();
    if (poll) { clearInterval(poll); poll = null; }
    failures = 0;
  }
  document.addEventListener("visibilitychange", function () {
    if (!document.hidden && opened && convId && waitingTurns().length) readThread();
  });

  // ── The view's way in and out ────────────────────────────────────────────
  function open(r, context) {
    ctx = context || {};
    opened = true;
    // Claude not set up, as last heard: "Coming soon" at once, never the chat drawn first; the home's answer decides again.
    if (ctx.comingSoon || (home && home.comingSoon)) {
      root = r;
      document.body.classList.add("nf-in-notes");
      soon();
      loadHome();
      return;
    }
    if (root !== r || !ui || !r.firstChild) build(r);
    document.body.classList.add("nf-in-notes");
    // What the sheets held when the view was last open may have changed since (edited on the result, or elsewhere), and
    // the pack on sale with the plan (Pro since, or no longer).
    sheets = {}; packs = null; packsRead = false; packError = null;
    var sheet = ctx.sheet && ctx.sheet.id ? ctx.sheet : null;
    if (sheet) startDraft(sheet);          // "Ask Notes about this sheet": a new conversation about it
    else renderAll();                      // back again: where it was left
    loadHome();
    if (convId) readThread();
    focusBox();
  }
  function leave() {
    opened = false;
    stopListening();
    liftAt(null);
    document.body.classList.remove("nf-in-notes");
  }
  function reset() {
    leave();
    gen++;
    home = null; homeError = null; convId = null; draftSheet = null; thread = null; threadError = null;
    sheets = {}; decided = {}; applying = {}; cardError = {}; reporting = {}; turnEls = {}; packs = null; packsRead = false; packError = null;
    page = null; notation = "staff"; sending = false; progress = null; failures = 0; reading = null; readAgain = false;
    if (root) root.innerHTML = "";
    ui = null;
  }

  /** The credits read again, while the view is open: a Notes pack has landed (app.js says so after a checkout). */
  function refresh() { if (opened && ctx) loadHome(); }

  window.NfAssistantView = { open: open, leave: leave, refresh: refresh, reset: reset };
})();
