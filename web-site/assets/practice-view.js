/* Practice on the web: the daily habit, as the phone's Practice screen has it (mobile/src/screens/PracticeScreen.tsx).
 *
 * One hero, three-drill lessons and the prize track (docs/superpowers/specs/2026-12-18-practice-rewards-and-flow-design.md;
 * the words and rules in practice-lesson.js, a port of the phone's lib/practiceLesson.ts): the stats line, then the hero
 * (today's one thing in words, "1 drill keeps your 6-day streak"; where the drill sits; the drill as a hymn-book line with
 * the unit's rungs small under it; one big button, "Start lesson ▶" or "Another lesson"), then the reward track ("Next
 * prize", 7 · 14 · 30 · 60 days), then the season's path, the day's quests, the choir's league, the arcade and the modes,
 * each a folded row that opens in place. A lesson is three drills of the path in a row: Start lesson plays the drill's
 * tune, the count-in, then listens; once the marks show, the result bar rises from the bottom (the score or stars, the
 * XP, a heart lost, "Drill 2 of 3", Continue), and Continue sings the next drill at once. After the third (or when a free
 * singer's hearts run out, or the day's marked takes) the summary takes the hero's place: the XP, how it went, the
 * streak, the track filling, each prize the lesson earned unwrapped (a free song's Use it now opens Record). When the
 * next drill cannot be read, the bar says so with Retry, which reads it again; a drill already read is kept. Every
 * number is the server's (GET /api/practice/progress), read off the takes it has marked; the browser never reports a
 * score. No ads on the web.
 *
 * Two tracks, chosen by style (never by age) on the first visit and changeable any time (practice-track.js):
 * Playful — stars and a friendly word instead of the number, a practice buddy, stickers, a confetti burst; and
 * Focused — the exact score and cents, the take's overall tuning, "Replay my take", and less fuss. The server picks
 * each track's drills (ids are opaque, e.g. "…~gentle"); XP, levels, streaks and badges are the same on both.
 *
 * The hub wears the phone's quiet look (shapes and words in practice-look.js, a port of the phone's lib/practiceLook.ts):
 * "Practice" with the track as a raised "Playful ▾" button; one stats line (the 3D flame and days, heart, jewel and XP,
 * ribbon and grade, numbers in JetBrains Mono) that opens "Your progress" (the stat cards, the week and the badges, a
 * page of its own in the view's place). One blue for actions, mint for progress and done; the colour is the 3D
 * objects' (/assets/practice-objects/, never in the nav). Each mode opens its own screen in the view's place
 * (assets/practice-mode-view.js, with the live pitch meter assets/pitch-track.js and practice-modes.css, loaded the
 * first time a mode is opened through `loadAsset`), and each quick game too (board s-practice-fun/s3; Which note?,
 * Staff to solfa, Name that hymn, Which scale?, tapped not sung: assets/practice-game-view.js and practice-games.css,
 * loaded on the first open; practice-games.js comes with the view).
 *
 * The hearts (the progress's and every marked take's `hearts`; practice-progress.js reads them): the count beside the
 * streak ("∞" on Pro), "Hearts start on …" over Your progress in the account's first week, a quiet "−1 ♥︎ · 3 left" with
 * the marks of a take that cost one, and at none the out-of-hearts card in the hero's button's place and a marked mode's
 * start: "Unlimited with Pro" (the plans) and the next heart's clock. No ad on the web. The microphone never opens for a
 * marked take at none; the modes and the season's path are lent the same hearts (`hearts` in their context).
 *
 * While a season is on for the singer (the progress carries `season`): one folded row under the track opening the season's
 * path (assets/practice-carols.js and .css, loaded on its first open), and Doh in the season's costume — at Christmas
 * the pine "Carols for Christmas" card and the cap (board d-christmas/03), at Halloween the pumpkin "The Midnight path"
 * card, the witch hat and Boo beside Doh (board j-halloween/03). Off, none of it is drawn or downloaded.
 *
 * Loaded by app.js the first time the view is opened (never on the app's first load), with practice-progress.js,
 * practice-track.js, practice-modes.js, practice-look.js and practice-lesson.js (the arithmetic and wording) and
 * practice-view.css.
 * app.js hands over its API client, analytics, the rehearsal piano (assets/choir.js) and its asset loader:
 *
 *   NfPracticeView.open(rootEl, { request, track, choir, onProgress, loadAsset, show, upgrade, record })   — show it
 *                                                                        (fresh numbers; show: "season" opens on the season's
 *                                                                        path; upgrade() opens the plans; record() the app's
 *                                                                        Record view, for a prize's "Use it now")
 *   NfPracticeView.leave()                                               — another view: stop sound and mic
 *   NfPracticeView.reset()                                               — signed out: forget everything
 */
(function () {
  "use strict";

  var TOAST_MS = 3200;
  /** The count-in waits this long at most for the piano's first load before counting in on clicks alone. */
  var PIANO_WAIT_MS = 8000;
  /**
   * The Practice art (Doh the doh bird, level emblems, badge stickers, the flame, stars, confetti, the track scenes,
   * the empty states): one small SVG file each in /assets/practice-art/, drawn by design/practice-art/build.mjs.
   * Fetched as <img> only when this view draws them, so none of it is in the app's first load. The rewards (level
   * emblems, badges, the flame, the freeze, the stars) are their 3D stills instead: one WebP each in
   * /assets/practice-art-3d/, rendered from design/rive/practice by design/rive/stills.py and framed like the 2D art.
   */
  var ART_DIR = "/assets/practice-art/", ART_V = "?v=1";
  var STILL_DIR = "/assets/practice-art-3d/", STILL_V = "?v=1";
  var STILL = /^(level-\d|badge-|flame-|freeze$|stars-\d)/;
  var LEVELS = 8;
  /** Playful's Doh beside the hero's heading. */
  var DOH_SIZE = 64;

  var ctx = null, root = null;
  // gen moves on when the view is reset (signed out), so a reply still on its way renders nothing.
  var s = {
    gen: 0, progress: null, drill: null, next: null, loading: false, loadError: null, offline: false, phase: "idle", grade: null, error: null,
    picking: false, savingTrack: null, trackError: null, takeUrl: null, mode: null,
    hearts: null, heartBeat: null,
    // The lesson (three drills in a row, practice-lesson.js): what it has marked, its summary in the hero's place, and
    // whether one was shown (the hero then says "Lesson done"). nextFailed: the drill after a take could not be read.
    lesson: null, summary: null, lessonDone: false, nextFailed: false, nextPending: false, nextAsk: 0, advancing: false,
    gradeSeq: 0, bar: null, summaryDrawn: false, folds: {}
  };
  var take = null;   // the take being recorded: { stream, recorder, audio, timer, stopAt, t0, lead, cancelled }
  var replayAudio = null; // Focused's "Replay my take"
  var toastEl = null, toastTimer = null;

  function PP() { return window.NfPracticeProgress; }
  function PT() { return window.NfPracticeTrack; }
  function currentTrack() { return (s.progress && s.progress.track) || null; }
  function showPicker() { return !!s.progress && (currentTrack() == null || s.picking); }
  function reducedMotion() { try { return window.matchMedia("(prefers-reduced-motion: reduce)").matches; } catch (e) { return false; } }

  // ── Small DOM helpers ───────────────────────────────────────────────────
  function el(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  }
  function icon(href, extra) {
    var svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
    svg.setAttribute("class", "ic" + (extra ? " " + extra : "")); svg.setAttribute("aria-hidden", "true");
    var use = document.createElementNS("http://www.w3.org/2000/svg", "use");
    use.setAttribute("href", href); svg.appendChild(use);
    return svg;
  }
  /** One picture of the Practice art, decorative (the words beside it say what it shows). */
  function art(name, width, height, cls) {
    var img = document.createElement("img");
    img.src = STILL.test(name) ? STILL_DIR + name + ".webp" + STILL_V : ART_DIR + name + ".svg" + ART_V;
    img.alt = ""; img.decoding = "async"; img.draggable = false;
    img.width = width; img.height = height || width;
    img.className = "pv-art" + (cls ? " " + cls : "");
    return img;
  }
  /**
   * Doh in the season's costume while a season is on (in Practice only: boards d-christmas/03, j-halloween/03) — the
   * Christmas cap, the Halloween witch hat — else the picture as it is. The costume (practice-art/season-cap.svg,
   * season-hat.svg) is laid over him on his 200 × 200 box, tipped back so the crest shows.
   */
  function seasonName() {
    if (s.progress && s.progress.season) return PP().seasonOf(s.progress.season.season);
    return (window.NfSeason && window.NfSeason.season) || null;
  }
  function dohArt(name, width, cls) {
    var pic = art(name, width, width, cls), S = window.NfSeason, season = seasonName();
    if (!season || name.indexOf("doh-") !== 0 || name === "doh-avatar" || !S || !S.costumeOf) return pic;
    var costume = S.costumeOf(season);
    var box = el("span", "pv-capped" + (cls ? " " + cls : ""));
    box.style.width = width + "px"; box.style.height = width + "px";
    pic.className = "pv-art";
    box.appendChild(pic);
    var NS = "http://www.w3.org/2000/svg", svg = document.createElementNS(NS, "svg"), g = document.createElementNS(NS, "g"), img = document.createElementNS(NS, "image");
    svg.setAttribute("viewBox", "0 0 200 200"); svg.setAttribute("aria-hidden", "true"); svg.setAttribute("class", "pv-cap");
    g.setAttribute("transform", S.costumeOnDoh(costume, name));
    img.setAttribute("href", S.COSTUME_ART[costume]);
    img.setAttribute("x", "-100"); img.setAttribute("y", "-125"); img.setAttribute("width", "200"); img.setAttribute("height", "150");
    g.appendChild(img); svg.appendChild(g); box.appendChild(svg);
    return box;
  }
  function button(cls, href, text, onClick) {
    var b = el("button", "btn " + cls); b.type = "button";
    if (href) b.appendChild(icon(href));
    b.appendChild(document.createTextNode(text));
    b.addEventListener("click", onClick);
    return b;
  }
  function bar(fraction, label) {
    var track = el("div", "pv-bar"), fill = el("i");
    track.setAttribute("role", "progressbar");
    track.setAttribute("aria-valuemin", "0"); track.setAttribute("aria-valuemax", "100");
    track.setAttribute("aria-valuenow", String(Math.round(fraction * 100)));
    if (label) track.setAttribute("aria-label", label);
    fill.style.width = Math.round(fraction * 100) + "%";
    track.appendChild(fill);
    return track;
  }
  function track(name, detail) { try { if (ctx && ctx.track) ctx.track(name, detail); } catch (e) { /* never in the way */ } }
  /** A Pro member (app.js's word): a song prize is kept for later, with no Use it now. */
  function isPro() { return !!(ctx && ctx.isPro && ctx.isPro()); }

  // ── Loading ─────────────────────────────────────────────────────────────
  function load() {
    var gen = s.gen;
    s.loading = true;
    if (!s.progress) render();
    // The choir's league beside them: none (404 or a lapsed plan) is simply no card.
    var league = ctx.request("/api/choirs/mine/league").catch(function () { return null; });
    return Promise.all([ctx.request("/api/practice/progress"), ctx.request("/api/practice/drills/next"), league]).then(function (pair) {
      if (gen !== s.gen) return;
      s.progress = pair[0]; s.drill = pair[1]; s.league = pair[2]; s.next = null; s.loadError = null; s.offline = false;
      // A lesson's prizes not yet unwrapped (its summary never drawn) are said now, rather than lost with the lesson.
      var unseen = s.lesson && !(s.summary && s.summaryDrawn) ? s.lesson.prizes : null;
      // A fresh read is a fresh start: no lesson half-way, no marks of a drill no longer on screen.
      s.lesson = null; s.summary = null; s.grade = null; s.heartBeat = null; s.error = null; s.nextFailed = false; s.nextPending = false; s.nextAsk++;
      s.refused = false;
      if (unseen && unseen.length) sayPrizes(unseen, 0);
      keepHearts(s.progress && s.progress.hearts);
      if (ctx.onProgress) ctx.onProgress(s.progress);
    }, function (err) {
      if (gen !== s.gen) return;
      s.loadError = (err && err.message) || "We couldn't load your practice. Please try again.";
      s.offline = !!err && err.status === 0;
    }).then(function () {
      if (gen !== s.gen) return;
      s.loading = false;
      if (s.phase === "idle") render();
    });
  }

  /** After a marked take: the fresh numbers (streak, XP, badges, today's allowance) in the cards and the home chip. */
  function refreshProgress() {
    var gen = s.gen;
    var before = s.progress && s.progress.quests;
    return ctx.request("/api/practice/progress").then(function (p) {
      if (gen !== s.gen || !p) return;
      s.progress = p;
      keepHearts(p.hearts);
      // The take that did the day's last quest opens its chest: said once, with a burst.
      if (window.NfPracticeArcade && window.NfPracticeArcade.chestJustOpened(before, p.quests)) {
        toast("Chest opened! +" + p.quests.chestXp + " XP", null);
        s.chestJump = !reducedMotion();
        burst();
        track("practice_quest_chest", "");
      }
      if (s.drill) s.drill.allowance = p.drills;
      if (ctx.onProgress) ctx.onProgress(p);
      if (s.mode === "progress") renderProgress();
      else if (s.phase === "idle") render();
    }, function () { /* the cards keep what they showed; the next open corrects them */ });
  }

  // ── Hearts (practice-progress.js reads them; the server decides, this only keeps the microphone shut at none) ──
  /** Keeps the server's latest word on the hearts; none (an older server, a failed read) leaves the last one standing. */
  function keepHearts(h) { if (h && typeof h === "object") s.hearts = h; }
  /** Out of hearts: a marked take would be refused, so the out-of-hearts card stands in its start's place. */
  function heartsOut() { return !PP().canTakeMarked(s.hearts, new Date()); }
  var heartsRead = null;
  /** The hearts read again (GET /api/practice/progress): the progress, or null when the read failed. One at a time. */
  function refreshHearts() {
    if (heartsRead) return heartsRead;
    var gen = s.gen;
    heartsRead = ctx.request("/api/practice/progress").then(function (p) {
      if (gen !== s.gen || !p) return null;
      keepHearts(p.hearts);
      return p;
    }, function () { return null; }).then(function (p) { heartsRead = null; return p; });
    return heartsRead;
  }
  /**
   * Whether a marked take may open the microphone now. At none it may not: the hearts are read again and `redraw`
   * draws the view as they now stand (the out-of-hearts card, or the start once a heart is back).
   */
  function marksMayStart(redraw) {
    if (!heartsOut()) return true;
    refreshHearts().then(function () { if (redraw) redraw(); });
    return false;
  }
  /** A marked take's answer: its hearts kept, and the beat to show with its marks when it cost one (null otherwise). */
  function tookTake(after) {
    var lost = PP().heartLost(s.hearts, after, new Date());
    keepHearts(after);
    return lost;
  }
  /**
   * A take refused at none (`PRACTICE_NO_HEARTS`): the hearts are read again so the card says it; the API's own sentence
   * only when that read fails (or still shows a heart), so a refusal is never met with nothing. Resolves to that sentence
   * or null.
   */
  function noHearts(message) {
    return refreshHearts().then(function (p) {
      return !p || !heartsOut() ? message || "You're out of hearts." : null;
    });
  }
  /** The heart as text in the game's pink (U+FE0E: never a red emoji); decoration beside the words that say it. */
  function heartGlyph(cls) {
    var h = el("span", "pv-heart" + (cls ? " " + cls : ""), PP().HEART);
    h.setAttribute("aria-hidden", "true");
    return h;
  }
  /** "−1 ♥︎ · 3 left" or "Out of hearts", one quiet line with the marks; it fades in the first time only (never a dialog). */
  function heartBeatLine(lost) {
    if (!lost) return null;
    var p = el("p", "pv-heart-beat" + (lost.drawn ? "" : " is-new"));
    p.setAttribute("role", "status");
    p.setAttribute("aria-label", lost.left === 0 ? "One heart spent. Out of hearts." : "One heart spent. " + lost.left + " left.");
    p.appendChild(el("span", null, lost.line));
    lost.drawn = true;
    return p;
  }

  /**
   * At none, in the drill card's place and a marked mode's start: "You're out of hearts", Pro's unlimited hearts (the
   * plans, as the app opens them) and the next heart's clock, ticking each second while the card is on screen. When it
   * runs out the hearts are read again and `redraw` draws the view as the server now has them. No ad on the web.
   */
  function heartsCard(redraw) {
    var P = PP(), card = el("section", "card pv-hearts-out");
    card.id = "pv-hearts-out"; card.tabIndex = -1;
    card.setAttribute("aria-labelledby", "pv-hearts-out-title");
    var head = el("div", "pv-hearts-out-head");
    head.appendChild(heartGlyph("pv-hearts-out-ic"));
    var title = el("h2", "pv-title", "You're out of hearts"); title.id = "pv-hearts-out-title";
    head.appendChild(title);
    card.appendChild(head);
    if (ctx && ctx.upgrade) {
      card.appendChild(button("btn-primary pv-wide pv-hearts-pro", null, "Unlimited with Pro", function () {
        track("practice_hearts_pro", "");
        ctx.upgrade();
      }));
    }
    var clock = P.nextHeartIn(s.hearts, new Date());
    if (clock) {
      var line = el("p", "pv-hearts-clock");
      line.appendChild(document.createTextNode("Next heart in "));
      var b = el("b", null, clock); b.setAttribute("data-heart-clock", "");
      line.appendChild(b);
      card.appendChild(line);
    }
    watchClock(redraw);
    return card;
  }
  // The out-of-hearts card's clock: one interval while a card is on screen, gone with the last one (or the view).
  var heartClock = null, clockRedraw = null, clockAskedFor = null, clockHidden = false;
  function watchClock(redraw) {
    clockRedraw = redraw;
    if (!heartClock) heartClock = setInterval(tickClock, 1000);
  }
  function stopClock() {
    if (heartClock) clearInterval(heartClock);
    heartClock = null; clockRedraw = null; clockHidden = false;
  }
  function tickClock() {
    var shown = document.querySelectorAll(".pv-hearts-out");
    if (!shown.length) { stopClock(); return; }
    var redraw = clockRedraw, now = new Date(), clock = PP().nextHeartIn(s.hearts, now);
    document.querySelectorAll("[data-heart-clock]").forEach(function (b) { if (clock) b.textContent = clock; });
    // Back in the tab (from the plans' checkout, or anywhere): the hearts as the server has them now, Pro included.
    var hidden = document.visibilityState === "hidden";
    if (clockHidden && !hidden) refreshHearts().then(function () { if (redraw) redraw(); });
    clockHidden = hidden;
    var due = s.hearts && s.hearts.nextHeartAtUtc;
    if (clock === "0:00" && due && clockAskedFor !== due) {
      clockAskedFor = due;
      refreshHearts().then(function () { if (redraw) redraw(); });
    }
  }
  /** What the modes and the season's path are lent: the same hearts, the same card and the same refusal. */
  var heartsApi = {
    out: heartsOut, mayStart: marksMayStart, took: tookTake, refused: noHearts, card: heartsCard, beat: heartBeatLine
  };

  // ── More ways to practise (boards c-practice/6a–6d) ────────────────────
  /**
   * The modes' screens and the live pitch meter: loaded the first time a mode is opened, never with the view.
   * practice-modes.js (the words and arithmetic) comes with the view, for the hub's list.
   */
  var MODE_ASSETS = ["/assets/practice-modes.css?v=4", "/assets/pitch-track.js?v=1", "/assets/practice-mode-view.js?v=12"];
  /** The modes' icons, drawn inline (24 × 24, stroked): the app's sprite has none of these. */
  var MODE_ICONS = {
    "warm-up": '<circle cx="12" cy="4.6" r="1.9"/><path d="M4.5 9l7.5 1.6L19.5 9M12 10.6V15m0 0l-3.6 6M12 15l3.6 6"/>',
    "pitch-match": '<path d="M3.5 17a8.5 8.5 0 1 1 17 0"/><path d="M12 17l4.2-5.2"/><circle cx="12" cy="17" r="1.3"/>',
    scales: '<path d="M3 20h4.5v-4h4.5v-4h4.5V8H21"/><path d="M18 4.5 21 8l-3 3.5"/>',
    runs: '<path d="M9 18V6l10-2v12"/><circle cx="6.5" cy="18" r="2.5"/><circle cx="16.5" cy="16" r="2.5"/>',
    intervals: '<path d="M7 20V4M3.5 7.5L7 4l3.5 3.5M17 4v16M13.5 16.5L17 20l3.5-3.5"/>',
    harmony: '<path d="M12 3.5l8.5 4.6L12 12.7 3.5 8.1z"/><path d="M3.5 12.4l8.5 4.6 8.5-4.6M3.5 16.4l8.5 4.6 8.5-4.6"/>',
    rhythm: '<path d="M8 13V6.5a1.5 1.5 0 0 1 3 0V12m0-1V4.5a1.5 1.5 0 0 1 3 0V11m0 0V6a1.5 1.5 0 0 1 3 0v7.5c0 4-2.6 6.5-6 6.5-2.4 0-3.9-1.2-5.3-3.2l-2.4-3.3a1.5 1.5 0 0 1 2.4-1.8L8 14"/>',
    // The app's own glyphs (mobile/assets/icons-src/notefusion staff.svg and hymnal.svg), as the phone's game tiles draw them.
    staff: '<path d="M12.6 21.4c-1.2.9-3 .1-2.7-1.3.2-1 1.6-1.3 2.3-.5"/><path d="M12.4 19.8 10.9 4.9c-.2-1.7 1.5-2.6 2.4-1.2 1 1.7-.6 4.4-3.3 6.8-2.5 2.2-3.1 4.7-1.7 6.5 1.5 1.9 5 1.7 6.2-.4 1.1-1.9-.2-4.2-2.4-4-1.9.2-2.9 2-2 3.4"/>',
    hymn: '<path d="M12 7.6v12.9"/><path d="M12 7.6C10.4 5.9 7.9 5 3.5 5v13c4.4 0 6.9.8 8.5 2.5"/><path d="M12 7.6c1.6-1.7 4.1-2.6 8.5-2.6v13c-4.4 0-6.9.8-8.5 2.5"/><path d="M17.1 14.4V9.2c1.2.3 2 1 2.2 2"/><circle fill="currentColor" stroke="none" cx="15.65" cy="14.5" r="1.55"/>',
    headphones: '<path d="M4 15v-3a8 8 0 0 1 16 0v3"/><rect x="3" y="14" width="4.2" height="6.5" rx="1.6"/><rect x="16.8" y="14" width="4.2" height="6.5" rx="1.6"/>',
    smile: '<circle cx="12" cy="12" r="9"/><path d="M8.3 14.3c1 1.3 2.3 2 3.7 2s2.7-.7 3.7-2"/><path d="M9 9.6v.6M15 9.6v.6"/>',
    people: '<circle cx="9" cy="8" r="3.2"/><path d="M3 20c0-3.3 2.7-6 6-6s6 2.7 6 6"/><path d="M15.5 5.2a3.2 3.2 0 0 1 0 5.6M18 14.6c1.8.9 3 2.9 3 5.4"/>'
  };
  function modeIcon(name, cls) {
    var span = el("span", "pv-mic-ic" + (cls ? " " + cls : ""));
    span.setAttribute("aria-hidden", "true");
    span.innerHTML = '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">' + (MODE_ICONS[name] || "") + "</svg>";
    return span;
  }

  // ── The quiet hub (the phone's unslopped Practice tab, mobile/src/screens/PracticeScreen.tsx) ────────────────────
  // One blue for actions, mint for progress and done; the colour comes from the 3D objects (Icons8's Skeuomorphism
  // set, the phone's assets/practice-objects as small WebP in /assets/practice-objects/), never from the chrome.
  var OBJ_DIR = "/assets/practice-objects/", OBJ_V = "?v=1";
  /** One 3D object, decorative: the words beside it say what it is. */
  function obj(name, size, cls) {
    var img = document.createElement("img");
    img.src = OBJ_DIR + name + ".webp" + OBJ_V;
    img.alt = ""; img.decoding = "async"; img.draggable = false;
    img.width = size; img.height = size;
    img.className = "pv-obj" + (cls ? " " + cls : "");
    return img;
  }
  function L() { return window.NfPracticeLook; }

  /** The page's heading: "Practice", and the track as a raised "Playful ▾" button (never while a take is on its way). */
  function hubHead(tr, T) {
    var head = el("header", "pv-head");
    head.appendChild(el("h1", "pv-h1", "Practice"));
    if (tr && !showPicker() && s.phase === "idle") {
      var b = el("button", "pv-track-btn"); b.type = "button"; b.id = "pv-track-pill";
      b.setAttribute("aria-label", "Practice style: " + T.trackTitle(tr) + ". Change it");
      b.appendChild(el("span", null, T.trackTitle(tr)));
      b.appendChild(icon("/assets/icons.svg#i-chev-down"));
      b.addEventListener("click", function () { s.trackError = null; s.picking = true; stopHear(); render(); });
      head.appendChild(b);
    }
    return head;
  }

  // What the stats line showed last, so a rise counts up and a new day hops the flame (once, never on a redraw).
  var shown = { xp: null, days: null, gain: 0, hop: false, frame: 0 };
  /**
   * The one quiet stats line: the flame and the streak's days, the heart and the hearts left ("∞" on Pro), the jewel
   * and the XP, the ribbon and the grade. Numbers in JetBrains Mono; the objects carry the colour. A tap opens "Your
   * progress". When a take adds XP the number counts up to it with "+N" rising, and a new day hops the flame.
   */
  function statsLine(p) {
    var P = PP(), Lk = L(), strip = window.NfPracticeModes.progressStrip(p), H = s.hearts, heartsSaid = P.heartsA11y(H);
    var days = p.streak.current, week = p.weeklyGoal;
    if (shown.xp != null && p.xp > shown.xp && !reducedMotion()) countUp(shown.xp, p.xp);
    if (shown.days != null && days > shown.days && !reducedMotion()) shown.hop = true;
    shown.xp = p.xp; shown.days = days;
    var b = el("button", "pv-statline"); b.type = "button"; b.id = "pv-statline";
    b.setAttribute("aria-label", strip.label + (heartsSaid ? " " + heartsSaid + "." : "") +
      (week ? " " + week.daysDone + " of " + week.target + " days this week." : "") + " Your progress");
    var fire = el("span", "pv-stat-item");
    fire.appendChild(obj("fire", 20, shown.hop ? "is-hop" : ""));
    shown.hop = false;
    fire.appendChild(el("b", "pv-num", String(days)));
    fire.appendChild(el("span", "pv-unit-word", days === 1 ? "day" : "days"));
    b.appendChild(fire);
    if (H) {
      var heart = el("span", "pv-stat-item");
      heart.appendChild(obj("heart", 20));
      heart.appendChild(el("b", "pv-num", H.unlimited ? "∞" : String(P.heartsShown(H))));
      b.appendChild(heart);
    }
    var xp = el("span", "pv-stat-item pv-stat-xp");
    xp.appendChild(obj("jewel", 20));
    var num = el("b", "pv-num", Lk.grouped(shown.frame ? shown.from : p.xp)); num.setAttribute("data-xp", "");
    xp.appendChild(num);
    xp.appendChild(el("span", "pv-unit-word", "XP"));
    if (shown.gain > 0) { var g = el("span", "pv-gain", "+" + shown.gain); g.setAttribute("aria-hidden", "true"); xp.appendChild(g); }
    b.appendChild(xp);
    var grade = el("span", "pv-stat-item pv-stat-grade");
    grade.appendChild(obj("ribbon", 20));
    grade.appendChild(el("span", "pv-stat-word", (s.drill && s.drill.grade) || p.level.name));
    b.appendChild(grade);
    b.addEventListener("click", openProgress);
    return b;
  }
  /** The XP counting up to the server's (found again by `data-xp` each frame, so a redraw never cuts it short). */
  function countUp(from, to) {
    if (shown.frame) cancelAnimationFrame(shown.frame);
    var start = 0;
    shown.gain = to - from; shown.from = from;
    function step(t) {
      if (!start) start = t;
      var k = (t - start) / 700, now = L().countAt(from, to, k);
      shown.from = now;
      var n = root && root.querySelector("[data-xp]");
      if (n) n.textContent = L().grouped(now);
      if (k < 1) shown.frame = requestAnimationFrame(step);
      else { shown.frame = 0; setTimeout(function () { shown.gain = 0; }, 900); }
    }
    shown.frame = requestAnimationFrame(step);
  }

  // ── The hero, the reward track, the lesson's bar and its summary (practice-lesson.js; the phone's HeroCard,
  // PrizeTrack, LessonBar, LessonSummary and FoldedRow) ────────────────────────────────────────────────────────
  function LS() { return window.NfPracticeLesson; }
  /** The quiet between the drill's tune and its count-in. */
  var TUNE_GAP_SEC = 0.4;
  /** The bar rises this long after the marks show, over this long; it takes no tap before it has risen. */
  var BAR_WAIT_MS = 450, BAR_RISE_MS = 280;
  /** Each prize unwraps this long after the one before it. */
  var PRIZE_STEP_MS = 900;
  var NEXT_FAILED = "Couldn't get your next drill. Check your connection, then try again.";

  /**
   * Today's one thing (the phone's HeroCard), in the unit card's and the drill card's place: the heading and line
   * ("1 drill keeps your 6-day streak", "Lesson done"), where the drill sits ("Grade 2 · Unit 1 of 3 · Doh is C"), the
   * drill as a hymn book prints a line (the note sounding or due lit), the unit's rungs small under it, then the take's
   * state and marks, and the one big button: "Start lesson ▶", "Sing it ▶" (a lesson's drill not begun), "Another
   * lesson". `out`: no heart left and no lesson running: the out-of-hearts card stands in the button's place.
   */
  function heroCard(d, P, doh, out) {
    var tr = currentTrack(), playful = tr === "playful", focused = tr === "focused", Lk = L();
    var words = LS().heroLine(s.progress.streak, s.lessonDone), heading = Lk.unitHeading(d), barUp = barShown();
    var card = el("section", "card pv-hero");
    card.id = "pv-drill";
    card.setAttribute("aria-labelledby", "pv-hero-title");
    var head = el("div", "pv-hero-head"), text = el("div", "pv-hero-text");
    var h = el("h2", "pv-hero-title", words.title); h.id = "pv-hero-title";
    text.appendChild(h);
    text.appendChild(el("p", "pv-hero-line", words.line));
    text.appendChild(el("p", "pv-hero-where", (heading ? heading.meta + " · " : "") + d.dohHeader));
    head.appendChild(text);
    if (doh) head.appendChild(doh);
    card.appendChild(head);

    // The drill as a hymn book prints a line; the note sounding (the tune) or due (the take) lit and underlined.
    var score = el("div", "pv-score");
    score.setAttribute("role", "img");
    score.setAttribute("aria-label", d.title + ". Sing: " + Lk.syllables(d.notes));
    var line = Lk.hymnLine(d.notes, d.timeSignature);
    if (line) {
      var p0 = el("p", "pv-score-line");
      p0.style.setProperty("--len", String(line.map(function (part) { return part.text; }).join("").length));
      line.forEach(function (part) {
        var sp = el("span", part.note == null ? "pv-score-mark" : null, part.text);
        if (part.note != null) sp.setAttribute("data-note", String(part.note));
        p0.appendChild(sp);
      });
      score.appendChild(p0);
    } else {
      var spaced = el("p", "pv-score-spaced");
      d.notes.forEach(function (n, i) {
        var sp = el("span", null, (n.solfa || "") + (n.octaveMark || ""));
        sp.setAttribute("data-note", String(i));
        spaced.appendChild(sp);
      });
      score.appendChild(spaced);
    }
    card.appendChild(score);
    // The unit's rungs, small, low to high, the drill's own lit in soft blue.
    var rungs = Lk.modulatorRungs(d.notes).slice().reverse();
    if (rungs.length) {
      var row = el("div", "pv-hero-rungs"); row.setAttribute("aria-hidden", "true");
      rungs.forEach(function (r) { row.appendChild(el("span", "pv-hero-rung" + (r.lit ? " is-lit" : ""), r.label)); });
      card.appendChild(row);
    }

    var allowance = (s.progress && s.progress.drills) || d.allowance, left = P.drillsLeft(allowance), dayDone = left === 0;
    var live = el("div", "pv-live"); live.setAttribute("aria-live", "polite");
    var actions = el("div", "pv-hero-actions");
    if (s.phase === "starting") {
      live.appendChild(document.createTextNode("Getting ready…"));
      actions.appendChild(button("btn-ghost pv-wide", "/assets/icons.svg#i-x", "Cancel", function () { cancelTake(); }));
    } else if (s.phase === "tune") {
      live.appendChild(document.createTextNode("Listen to the tune…"));
      actions.appendChild(button("btn-ghost pv-wide", "/assets/icons.svg#i-stop", "Stop", function () { cancelTake(); }));
    } else if (s.phase === "leadin" || s.phase === "singing") {
      live.appendChild(el("span", "pv-dot"));
      live.appendChild(el("span", "pv-live-text", liveText()));
      actions.appendChild(button("btn-ghost pv-wide", "/assets/icons.svg#i-stop", s.phase === "leadin" ? "Cancel" : "Stop and mark it", function () {
        if (s.phase === "leadin") cancelTake(); else finishTake();
      }));
    } else if (s.phase === "grading") {
      live.appendChild(document.createTextNode("Marking your take…"));
      var wait = button("btn-primary pv-wide", "/assets/icons.svg#i-clock", "Marking your take…", function () {});
      wait.disabled = true; actions.appendChild(wait);
    } else {
      live.hidden = true;
      // The one button, while no take runs and the lesson's bar does not lead.
      if (!barUp && !(out && !s.lesson)) {
        var go = button("btn-primary pv-wide pv-hero-go", null,
          dayDone ? "Done for today" : s.lesson ? "Sing it ▶" : s.lessonDone ? "Another lesson" : "Start lesson ▶",
          function () { if (s.lesson) sing(true); else startLesson(); });
        go.id = "pv-sing";
        if (dayDone || s.advancing) go.disabled = true;
        if (s.advancing) go.setAttribute("aria-busy", "true");
        actions.appendChild(go);
      }
    }
    card.appendChild(live);
    if (actions.firstChild) card.appendChild(actions);
    if (out && !s.lesson && s.phase === "idle") card.appendChild(heartsCard(render));
    if (s.grade && s.grade.milestone && s.phase === "idle") {
      var ms = el("div", "pv-milestone"); ms.setAttribute("role", "status");
      ms.appendChild(el("strong", null, s.grade.milestone.title));
      ms.appendChild(el("p", null, s.grade.milestone.description));
      card.appendChild(ms);
    }
    if (s.grade && s.phase === "idle") {
      // The take's note-by-note marks; what it earned is the bar's (and the toast's) to say.
      card.appendChild(playful ? starGrade(s.grade, d.notes, PT(), true) : gradeMarks(s.grade, d.notes, P, true));
      if (!s.lesson) { var beat = heartBeatLine(s.heartBeat); if (beat) card.appendChild(beat); }
      if (s.grade.tip) card.appendChild(tipCard(s.grade.tip));
      if (focused) {
        var frow = el("div", "pv-focus-row");
        frow.appendChild(el("span", "pv-tuning", PT().tuningLine(s.grade.tuningCents)));
        if (s.takeUrl) {
          var rb = button("btn-ghost", "/assets/icons.svg#i-play", "Replay my take", replay);
          rb.id = "pv-replay";
          frow.appendChild(rb);
        }
        card.appendChild(frow);
      }
    }
    var allowLine = P.allowanceLine(allowance);
    if (allowLine && s.phase === "idle") card.appendChild(el("p", "pv-allow", allowLine));
    // The day's drills done is not the day's play done: the arcade and the quests still earn XP.
    if (dayDone && s.phase === "idle" && !out && !barUp && window.NfPracticeGames) {
      var way = el("button", "pv-way-on"); way.type = "button";
      way.setAttribute("aria-label", "Play the Arcade: quick games that still earn XP today");
      way.appendChild(document.createTextNode("Play the Arcade"));
      way.appendChild(icon("/assets/icons.svg#i-arrow-right"));
      way.addEventListener("click", function () {
        s.folds.arcade = true; render();
        var games = root && root.querySelector("#pv-fold-arcade");
        if (games) games.scrollIntoView({ behavior: reducedMotion() ? "auto" : "smooth", block: "start" });
      });
      card.appendChild(way);
    }
    // Outside a lesson a problem is said here; inside one, the bar says it with Retry.
    if (s.error && !barUp) { var err = el("p", "pv-error", s.error); err.setAttribute("role", "alert"); card.appendChild(err); }
    return card;
  }

  /** How far along the track's bar a streak sits: each prize's dot a quarter further, the days between spread evenly. */
  function trackFilled(days, streak) {
    if (!days.length) return 0;
    var from = 0;
    for (var i = 0; i < days.length; i++) {
      var to = days[i];
      if (streak < to) return (i + Math.max(0, streak - from) / Math.max(1, to - from)) / days.length;
      from = to;
    }
    return 1;
  }
  /** The track as the view reads it: a take that said a prize waits on the email counts even when the progress lags. */
  function prizeTrackNow() {
    var t = s.progress && s.progress.prizes;
    if (!t) return null;
    return s.lesson && s.lesson.waiting ? Object.assign({}, t, { waiting: true }) : t;
  }

  /**
   * The reward track (the phone's PrizeTrack): "Next prize" and its one line ("1 day to a free song"), four dots for the
   * streak's prizes (7 · 14 · 30 · 60), a thin mint bar filled to the streak. An earned dot is mint with a check, the next
   * one ringed in blue. None from an older server. `from` (the summary, once): the bar fills from the streak the lesson
   * began on to where it stands, and the dot it reached pops. Reduced motion: the end state, still.
   */
  function prizeTrackCard(trk, streak, from) {
    if (!trk || !trk.steps || !trk.steps.length) return null;
    var line = LS().prizeLine(trk), days = trk.steps.map(function (st) { return st.day; });
    var to = trackFilled(days, streak), moving = from != null && !reducedMotion(), start = moving ? trackFilled(days, from) : to;
    var sec = el("section", "pv-prizes");
    sec.setAttribute("aria-label", ("Next prize. " + (line || "")).trim());
    var head = el("div", "pv-prizes-head");
    head.appendChild(el("strong", "pv-prizes-title", "Next prize"));
    if (line) head.appendChild(el("span", "pv-prizes-line", line));
    sec.appendChild(head);
    var road = el("div", "pv-prizes-road"); road.setAttribute("aria-hidden", "true");
    var barEl = el("span", "pv-prizes-bar"), fill = el("i");
    fill.style.width = (start * 100).toFixed(1) + "%";
    barEl.appendChild(fill); road.appendChild(barEl);
    trk.steps.forEach(function (st, i) {
      var reached = moving && st.state === "earned" && st.day === streak && from < st.day;
      var stop = el("span", "pv-prizes-stop" + (st.state === "earned" ? " is-earned" : st.state === "next" ? " is-next" : ""));
      stop.style.left = ((i + 1) / trk.steps.length * 100).toFixed(1) + "%";
      var dot = el("span", "pv-prizes-dot" + (reached ? " is-pop" : ""));
      if (st.state === "earned") dot.appendChild(icon("/assets/icons.svg#i-check"));
      stop.appendChild(dot);
      stop.appendChild(el("span", "pv-prizes-day", String(st.day)));
      road.appendChild(stop);
    });
    sec.appendChild(road);
    if (moving && start !== to) {
      fill.classList.add("is-moving");
      requestAnimationFrame(function () { requestAnimationFrame(function () { fill.style.width = (to * 100).toFixed(1) + "%"; }); });
    }
    return sec;
  }

  /** The bar is up while a lesson runs and its last take was marked, or could not be, until the summary comes. */
  function barShown() { return !!s.lesson && !s.summary && s.phase === "idle" && (!!s.grade || !!s.error); }
  /** What follows the lesson's last mark: "next", "summary", "outOfHearts" or "retry" (practice-lesson.js). */
  function lessonNext(P) {
    var allowance = (s.progress && s.progress.drills) || (s.drill && s.drill.allowance), left = P.drillsLeft(allowance);
    return LS().lessonAfter({
      done: s.lesson.done, heartsLeft: s.hearts ? s.hearts.hearts : null, pro: !!(s.hearts && s.hearts.unlimited),
      marksLeftToday: left == null ? Number.MAX_SAFE_INTEGER : left, nextReady: !!s.next, error: !!s.nextFailed,
      refused: !!s.refused
    });
  }

  /**
   * The lesson's result bar (the phone's LessonBar): once a take's marks show it slides up from the bottom, over the tab
   * bar's edge, with the take's result (Playful's stars, Focused's score), the XP it earned, the heart it cost if one,
   * "Drill 2 of 3", and the one button: Continue (the next drill's tune, count-in and take at once), "See how it went"
   * after the lesson's last, or Retry with what stopped it. No tap reaches it before it has risen.
   */
  function lessonBar(P) {
    var g = s.grade, T = PT(), playful = currentTrack() === "playful", after = lessonNext(P);
    var said = g ? (after === "retry" ? s.error || NEXT_FAILED : null) : s.error;
    var label = !g ? (after === "summary" ? "Done" : "Retry") : after === "retry" ? "Retry" : after === "next" ? "Continue" : "See how it went";
    var key = g ? "g" + s.gradeSeq : "e:" + (s.error || ""), now = Date.now();
    if (!s.bar || s.bar.key !== key) {
      var up = now + (g && !reducedMotion() ? BAR_WAIT_MS : 0);
      s.bar = { key: key, upAt: up, risenAt: up + (reducedMotion() ? 0 : BAR_RISE_MS) };
    }
    var bar = el("div", "pv-lesson-bar");
    bar.setAttribute("role", "region"); bar.setAttribute("aria-label", "Your take");
    bar.setAttribute("data-key", key);
    if (g) {
      var stars = T.starsFor(g.score), xp = (g.reward && g.reward.xpGained) || 0, n = Math.min(s.lesson.done, LS().LESSON_DRILLS);
      var top = el("div", "pv-bar-top");
      top.setAttribute("role", "status");
      top.setAttribute("aria-label", (playful ? stars + " of 3 stars" : "Score " + Math.round(g.score)) + (xp > 0 ? ", " + xp + " XP" : "") +
        ". Drill " + n + " of " + LS().LESSON_DRILLS + ".");
      var res = el("strong", "pv-bar-result" + (playful ? " is-stars" : ""), playful ? "★★★".slice(0, stars) + "☆☆☆".slice(0, 3 - stars) : String(Math.round(g.score)));
      res.setAttribute("aria-hidden", "true");
      top.appendChild(res);
      if (xp > 0) {
        var x = el("span", "pv-bar-xp"); x.setAttribute("aria-hidden", "true");
        x.appendChild(obj("jewel", 18)); x.appendChild(el("span", "pv-num", "+" + xp + " XP"));
        top.appendChild(x);
      }
      var where = el("span", "pv-bar-where", "Drill " + n + " of " + LS().LESSON_DRILLS); where.setAttribute("aria-hidden", "true");
      top.appendChild(where);
      bar.appendChild(top);
      var beat = heartBeatLine(s.heartBeat);
      if (beat) bar.appendChild(beat);
    }
    if (said) { var err = el("p", "pv-error", said); err.setAttribute("role", "alert"); bar.appendChild(err); }
    var b = button("btn-primary pv-wide pv-bar-go", null, label, onBar);
    b.id = "pv-continue";
    if (s.advancing) { b.disabled = true; b.setAttribute("aria-busy", "true"); }
    bar.appendChild(b);
    // Up and taking taps by the bar's own clock, so a redraw while it rises never leaves it down or lets a tap in early.
    if (now >= s.bar.risenAt) bar.classList.add("is-up", "is-risen");
    else {
      if (now >= s.bar.upAt) bar.classList.add("is-up");
      else setTimeout(function () { var e = barNow(key); if (e) e.classList.add("is-up"); }, s.bar.upAt - now);
      setTimeout(function () { var e = barNow(key); if (e) e.classList.add("is-up", "is-risen"); }, s.bar.risenAt - now);
    }
    return bar;
  }
  function barNow(key) { return root && root.querySelector('.pv-lesson-bar[data-key="' + key.replace(/["\\]/g, "") + '"]'); }
  function barRisen() { return !!s.bar && Date.now() >= s.bar.risenAt; }
  /** The bar's place on the page: the toast and the chat button step out of its way while it is up. */
  function barOnPage(on) {
    var b = document.body;
    b.classList.toggle("pv-has-bar", on);
    // The chat button steps aside on a phone, as it does for a game (support.js), so it never covers Continue.
    if (on) b.classList.add("nf-in-game"); else if (s.mode !== "game") b.classList.remove("nf-in-game");
  }

  /**
   * The lesson's summary in the hero's place (the phone's LessonSummary): "Lesson done" (or "Out of hearts" when a free
   * singer's ran out), how many drills and how they went, the XP and the streak, the reward track filling once, each
   * prize the lesson earned unwrapped in turn (the chest jumps, a shine crosses it, the prize rises: Use it now opens
   * Record), the out-of-hearts card where a next drill would be, and Done. No ad on the web.
   */
  function summaryCard(P, T) {
    var l = s.lesson, playful = currentTrack() === "playful", outKind = s.summary === "outOfHearts";
    var first = !s.summaryDrawn, animate = first && !reducedMotion();
    s.summaryDrawn = true;
    var n = l.scores.length, total = LS().LESSON_DRILLS;
    var how = n === 0 ? "No drill marked this time"
      : playful ? l.scores.reduce(function (a, x) { return a + T.starsFor(x); }, 0) + " of " + n * 3 + " stars"
      : "Average score " + Math.round(l.scores.reduce(function (a, x) { return a + x; }, 0) / n);
    var card = el("section", "card pv-lesson-done");
    card.id = "pv-summary"; card.tabIndex = -1;
    card.setAttribute("aria-labelledby", "pv-summary-title");
    var h = el("h2", "pv-lesson-done-title", outKind ? "Out of hearts" : "Lesson done"); h.id = "pv-summary-title";
    card.appendChild(h);
    card.appendChild(el("p", "pv-lesson-done-line", n + " of " + total + " drills sung · " + how));
    var stats = el("div", "pv-lesson-done-stats"), streak = s.progress.streak.current;
    var xs = el("span", "pv-lesson-done-stat"); xs.setAttribute("aria-label", l.xp + " XP this lesson");
    xs.appendChild(obj("jewel", 24)); xs.appendChild(el("span", "pv-num", "+" + l.xp + " XP"));
    var fs = el("span", "pv-lesson-done-stat"); fs.setAttribute("aria-label", streak + "-day streak");
    fs.appendChild(obj("fire", 24)); fs.appendChild(el("span", "pv-num", streak + " " + (streak === 1 ? "day" : "days")));
    stats.appendChild(xs); stats.appendChild(fs);
    card.appendChild(stats);
    var trk = prizeTrackCard(prizeTrackNow(), streak, first ? l.fromStreak : null);
    if (trk) card.appendChild(trk);
    l.prizes.forEach(function (prize, i) { card.appendChild(prizeBox(prize, i, animate)); });
    if (animate && l.prizes.length) setTimeout(function () { if (s.summary) burst(); }, 500 + 700);
    if (outKind) card.appendChild(heartsCard(render));
    card.appendChild(button((outKind ? "btn-ghost" : "btn-primary") + " pv-wide", null, "Done", closeSummary));
    return card;
  }
  /** One prize: the chest crouches, jumps, lands and shines, then the prize rises from it (once; still with reduced motion). */
  function prizeBox(prize, i, animate) {
    var w = LS().prizeUnwrap(prize, isPro());
    var box = el("div", "pv-prize" + (animate ? " is-unwrapping" : ""));
    box.style.setProperty("--delay", (500 + i * PRIZE_STEP_MS) + "ms");
    var chest = el("span", "pv-prize-chest"); chest.setAttribute("aria-hidden", "true");
    chest.appendChild(obj("chest", 44));
    chest.appendChild(el("span", "pv-prize-shine"));
    box.appendChild(chest);
    var text = el("div", "pv-prize-text"); text.setAttribute("role", "status");
    text.appendChild(el("strong", null, w.title));
    text.appendChild(el("span", null, w.line));
    if (w.action === "record" && w.actionLabel) {
      text.appendChild(button("btn-ghost pv-prize-use", "/assets/icons.svg#i-mic", w.actionLabel, function () {
        track("practice_prize_use", "");
        if (ctx && ctx.record) ctx.record();
      }));
    }
    box.appendChild(text);
    return box;
  }

  /**
   * One folded row under the track (the season's path, the day's quests, the choir's league, the arcade, the modes): its
   * title, a note and a chevron, closed by default; a tap opens its card in place under it (drawn the first time it is
   * opened). The view keeps which are open.
   */
  function foldRow(key, title, meta, build) {
    var open = !!s.folds[key];
    var sec = el("section", "pv-fold" + (open ? " is-open" : ""));
    sec.id = "pv-fold-" + key;
    var b = el("button", "pv-fold-row"); b.type = "button";
    b.setAttribute("aria-expanded", String(open)); b.setAttribute("aria-controls", "pv-fold-body-" + key);
    b.appendChild(el("span", "pv-fold-title", title));
    if (meta) b.appendChild(el("span", "pv-fold-meta", meta));
    b.appendChild(icon("/assets/icons.svg#i-chev-down", "pv-fold-chev"));
    var body = el("div", "pv-fold-body"); body.id = "pv-fold-body-" + key;
    if (open) body.appendChild(build()); else body.hidden = true;
    b.addEventListener("click", function () {
      var on = !s.folds[key];
      s.folds[key] = on;
      if (on && !body.firstChild) body.appendChild(build());
      body.hidden = !on;
      body.classList.toggle("is-opening", on);
      b.setAttribute("aria-expanded", String(on));
      sec.classList.toggle("is-open", on);
    });
    sec.appendChild(b); sec.appendChild(body);
    return sec;
  }

  /**
   * The day's quests under their folded row ("Today's quests · 2 of 3 done"): one card led by the 3D chest ("Open
   * today's chest", "Finish all three for +20 XP"), each quest a line with a thin mint bar and its count in mono. The
   * chest jumps when it opens.
   */
  function questsCard(quests) {
    var A = window.NfPracticeArcade, Lk = L(), lead = Lk.chestLead(quests);
    var card = el("div", "card pv-quests-card");
    card.id = "pv-quests";
    var top = el("div", "pv-chest-lead");
    top.setAttribute("aria-label", quests.chestOpened ? "Chest opened, " + quests.chestXp + " XP" : "Chest: " + quests.chestXp + " XP for all three");
    var chest = el("span", "pv-chest-obj" + (s.chestJump ? " is-jump" : ""));
    s.chestJump = false;
    chest.appendChild(obj("chest", 40));
    top.appendChild(chest);
    var t = el("div", "pv-chest-text");
    t.appendChild(el("strong", null, lead.title));
    t.appendChild(el("span", quests.chestOpened ? "is-open" : null, lead.line));
    top.appendChild(t);
    card.appendChild(top);
    var list = el("ul", "pv-quest-list");
    quests.quests.forEach(function (q) {
      var pr = A.questProgress(q), li = el("li", "pv-quest" + (q.done ? " is-done" : ""));
      li.setAttribute("aria-label", q.title + ": " + pr.text + (q.done ? ", done" : ""));
      var row = el("div", "pv-quest-row");
      row.appendChild(el("span", "pv-quest-title", q.title));
      row.appendChild(el("span", "pv-quest-count", pr.text));
      li.appendChild(row);
      var bar0 = el("span", "pv-thin"), fill = el("i");
      fill.style.width = Math.round(pr.fraction * 100) + "%";
      bar0.appendChild(fill); li.appendChild(bar0);
      list.appendChild(li);
    });
    card.appendChild(list);
    return card;
  }

  /**
   * "More ways to sing", under its folded row: one list card of the modes the server says are live, each a 52 px row of
   * a muted line icon, the mode's name and a chevron (what it asks is read out with it). A list, never a wall of tiles.
   * Live Tonic Solfa (Pro, the app's live view) closes it; a free account's row says Pro. Null when there is none.
   */
  function modesSection(p, tr) {
    var M = window.NfPracticeModes, rows = M.hubModes(p.modes, tr, true);
    var live = !!(ctx && ctx.openLive);
    if (!rows.length && !live) return null;
    var list = el("ul", "pv-list");
    list.setAttribute("aria-label", "More ways to sing");
    function row(id, title, said, value, onClick) {
      var li = el("li"), b = el("button", "pv-list-row"); b.type = "button";
      if (id) b.setAttribute("data-mode", id);
      b.setAttribute("aria-label", said);
      b.appendChild(modeIcon(id || "pitch-match", "pv-list-ic"));
      b.appendChild(el("span", "pv-list-title", title));
      if (value) b.appendChild(el("span", "pv-list-value", value));
      b.appendChild(icon("/assets/icons.svg#i-chev", "pv-list-chev"));
      b.addEventListener("click", onClick);
      li.appendChild(b); list.appendChild(li);
    }
    rows.forEach(function (r) {
      row(r.id, r.title, [r.title, r.subtitle, r.value].filter(Boolean).join(". "), r.value, function () { openMode(r.id); });
    });
    if (live) {
      var pro = !(ctx.isPro && ctx.isPro());
      row(null, "Live Tonic Solfa", "Live Tonic Solfa. Sing and see your solfa as you go" + (pro ? ". Pro" : ""), pro ? "Pro" : null, function () {
        if (window.nfTrack) window.nfTrack("Practice: opened Live Tonic Solfa");
        ctx.openLive();
      });
    }
    return list;
  }

  // ── Quick games (board s-practice-fun/s3), tapped not sung ──────────────
  /** A game's screen and styles: loaded the first time a game is opened, never with the view. */
  var GAME_ASSETS = ["/assets/practice-modes.css?v=4", "/assets/practice-games.css?v=3", "/assets/practice-game-view.js?v=4"];
  /** Each game's 3D object (the phone's GameTiles): the piano, the clef, the hymn book, the note. */
  var GAME_OBJECT = { "which-note": "piano", staff: "clef", hymn: "book", "which-scale": "note" };

  /**
   * The arcade, under its folded row ("Arcade · Harder each level"): the quick games as neutral cards two by two, each
   * with its 3D object top right, its name and its level kept in this browser ("Level 4", or with the best when higher).
   * No tints or lips: the objects carry the colour.
   */
  function arcadeSection(tr) {
    var A = window.NfPracticeArcade, grid = el("div", "pv-game-grid");
    grid.id = "pv-games";
    window.NfPracticeGames.gameTiles(tr).forEach(function (t) {
      var kept = A ? A.recall(t.id, tr) : null;
      var b = el("button", "pv-game-card"); b.type = "button"; b.setAttribute("data-game", t.id);
      b.setAttribute("aria-label", t.title + ". " + t.line + (kept ? ". Level " + kept.level + ", best " + kept.best : ""));
      b.appendChild(obj(GAME_OBJECT[t.id] || "note", 56, "pv-game-obj"));
      b.appendChild(el("strong", null, t.title));
      b.appendChild(el("span", null, kept ? "Level " + kept.level + (kept.best > kept.level ? " · best " + kept.best : "") : "Level " + (A ? A.startLevel(tr) : 1)));
      b.addEventListener("click", function () { openGame(t.id); });
      grid.appendChild(b);
    });
    return grid;
  }

  /** Opens a game in the view's place, as a mode's screen opens (its script loads the first time); back returns to the hub. */
  function openGame(id) {
    if (s.phase !== "idle" || s.mode) return;
    stopHear(); stopReplay(); hideToast();
    var gen = s.gen;
    s.mode = "game"; inMode(true);
    if (window.NfBack) modeLayer = window.NfBack.push(function () { modeLayer = null; closeMode(); });
    track("practice_game_opened", "game=" + id);
    root.innerHTML = "";
    var sk = el("div", "pv-skel");
    for (var i = 0; i < 3; i++) sk.appendChild(el("div", "skel"));
    root.appendChild(sk);
    window.scrollTo({ top: 0 });
    Promise.all(GAME_ASSETS.map(ctx.loadAsset)).then(function () {
      if (gen !== s.gen || s.mode !== "game" || !root) return;
      window.NfPracticeGameView.open(root, {
        request: ctx.request, track: ctx.track, choir: ctx.choir, game: id, practiceTrack: currentTrack(),
        art: art, burst: burst, back: closeMode, prizes: sayPrizes
      });
    }, function () {
      if (gen !== s.gen || s.mode !== "game") return;
      modeDone(); s.mode = null; inMode(false); s.error = "That didn't load. Check your connection and try again."; render();
    });
  }

  /** A mode's screen is a pushed screen: the view's own heading steps aside while it is open. */
  function inMode(on) {
    if (on) barOnPage(false);
    if (root && root.parentNode) root.parentNode.classList.toggle("pv-in-mode", on);
  }

  /** The browser's Back closes an open mode's screen too (assets/back.js), as its own back button does. */
  var modeLayer = null;
  /** Opens a mode's screen in the view's place (its script loads the first time); back returns to the hub. */
  function openMode(id) {
    if (s.phase !== "idle" || s.mode) return;
    stopHear(); stopReplay(); hideToast();
    var gen = s.gen;
    s.mode = id; inMode(true);
    if (window.NfBack) modeLayer = window.NfBack.push(function () { modeLayer = null; closeMode(); });
    track("practice_mode_opened", "mode=" + id);
    root.innerHTML = "";
    var sk = el("div", "pv-skel");
    for (var i = 0; i < 3; i++) sk.appendChild(el("div", "skel"));
    root.appendChild(sk);
    window.scrollTo({ top: 0 });
    Promise.all(MODE_ASSETS.map(ctx.loadAsset)).then(function () {
      if (gen !== s.gen || s.mode !== id || !root) return;
      window.NfPracticeModeView.open(root, {
        request: ctx.request, track: ctx.track, choir: ctx.choir, mode: id, practiceTrack: currentTrack(),
        icon: modeIcon, art: art, back: closeMode, moment: rewardMoment, burst: burst, hearts: heartsApi, prizes: sayPrizes
      });
    }, function () {
      if (gen !== s.gen || s.mode !== id) return;
      modeDone(); s.mode = null; inMode(false); s.error = "That didn't load. Check your connection and try again."; render();
    });
  }
  function modeDone() { if (modeLayer) { window.NfBack.done(modeLayer); modeLayer = null; } }
  function closeMode() {
    modeDone();
    if (!s.mode) return;
    if (s.mode === "season") { if (window.NfPracticeCarols) window.NfPracticeCarols.leave(); }
    else if (s.mode === "game") { if (window.NfPracticeGameView) window.NfPracticeGameView.leave(); }
    else if (s.mode !== "progress" && window.NfPracticeModeView) window.NfPracticeModeView.leave();
    s.mode = null; inMode(false);
    render();
    window.scrollTo({ top: 0 });
    refreshProgress(); // a marked take moved the XP, the streak and today's allowance
  }

  // ── The season's path (boards d-christmas/03, j-halloween/03), only while its season is on for the singer ─────
  /** The path's screen (either season's): its script and styles load the first time it is opened, never with the view. */
  var SEASON_ASSETS = ["/assets/practice-modes.css?v=4", "/assets/practice-carols.css?v=2", "/assets/practice-carols.js?v=9"];
  // Three tiny still bats in the Midnight path card's corner: [left, top, width, degrees] (the phone's CARD_BATS).
  var CARD_BATS = [[4, 10, 14, -10], [58, 0, 11, 8], [80, 30, 9, -4]];
  var BAT_PATH = "M20 8L18.4 4.8L17.4 8.6C14.5 4.4 8.5 3.2 1.5 7.2C4.6 8.2 5.8 10.8 5.6 13.8C7.6 12 9.8 12 11 14C12.6 12 14.8 12.1 15.8 15C17 13.2 18.6 13.4 20 15.6C21.4 13.4 23 13.2 24.2 15C25.2 12.1 27.4 12 29 14C30.2 12 32.4 12 34.4 13.8C34.2 10.8 35.4 8.2 38.5 7.2C31.5 3.2 25.5 4.4 22.6 8.6L21.6 4.8Z";

  /**
   * The season's card under today's drill — the carols' pine one, the Midnight path's pumpkin one: until when, six
   * segments, how many sung and what is next, and the way in. With `withDoh`, Doh in the season's costume (at
   * Halloween with Boo at his shoulder); the Midnight path's corner holds three tiny still bats.
   */
  function seasonPathCard(season, withDoh) {
    var c = PP().seasonCard(season), halloween = c.season === "halloween";
    var card = el("section", "pv-carols" + (halloween ? " is-halloween" : ""));
    card.setAttribute("aria-labelledby", "pv-carols-title");
    if (halloween) {
      var sky = el("span", "pv-card-bats"); sky.setAttribute("aria-hidden", "true");
      sky.innerHTML = CARD_BATS.map(function (b) {
        return '<svg viewBox="0 0 40 20" style="left:' + b[0] + "px;top:" + b[1] + "px;width:" + b[2] + "px;height:" + b[2] / 2 + "px;transform:rotate(" + b[3] + 'deg)"><path fill="currentColor" d="' + BAT_PATH + '"/></svg>';
      }).join("");
      card.appendChild(sky);
    }
    var top = el("div", "pv-carols-top"), text = el("div", "pv-carols-text");
    text.appendChild(el("p", "pv-carols-eyebrow", c.eyebrow));
    var h = el("h2", "pv-carols-title", c.title); h.id = "pv-carols-title";
    text.appendChild(h);
    // The paragraph is the path's own page's; here, how far along and what is next.
    text.appendChild(el("p", "pv-carols-next", c.sung + " · " + c.next));
    top.appendChild(text);
    if (withDoh && halloween) {
      // Boo, Halloween's friendly ghost, floats beside Doh (never alone: board j-halloween/03).
      var pair = el("span", "pv-card-pair");
      pair.appendChild(dohArt("doh-wave", 72, "pv-carols-doh"));
      pair.appendChild(art("boo", 34, 34, "pv-card-boo"));
      top.appendChild(pair);
    } else if (withDoh) top.appendChild(dohArt("doh-wave", 88, "pv-carols-doh"));
    card.appendChild(top);
    var segs = el("div", "pv-carols-bar");
    segs.setAttribute("role", "progressbar"); segs.setAttribute("aria-label", c.label);
    segs.setAttribute("aria-valuemin", "0"); segs.setAttribute("aria-valuemax", String(season.total)); segs.setAttribute("aria-valuenow", String(season.sung));
    c.segments.forEach(function (on) { segs.appendChild(el("i", on ? "on" : null)); });
    var foot = el("div", "pv-carols-foot");
    foot.appendChild(segs);
    var go = el("button", "btn pv-carols-go"); go.type = "button"; go.id = "pv-carols-go";
    go.appendChild(document.createTextNode(c.action));
    go.appendChild(icon("/assets/icons.svg#i-arrow-right"));
    go.addEventListener("click", openSeasonPath);
    foot.appendChild(go);
    card.appendChild(foot);
    return card;
  }

  /** Opens the season's path in the view's place, as a mode's screen opens; back returns to the hub. */
  function openSeasonPath() {
    if (s.phase !== "idle" || s.mode || !s.progress || !s.progress.season) return;
    stopHear(); stopReplay(); hideToast();
    var gen = s.gen, season = PP().seasonOf(s.progress.season.season);
    s.mode = "season"; inMode(true);
    if (window.NfBack) modeLayer = window.NfBack.push(function () { modeLayer = null; closeMode(); });
    track(PP().seasonWords(season).opened, "sung=" + s.progress.season.sung);
    root.innerHTML = "";
    var sk = el("div", "pv-skel");
    for (var i = 0; i < 3; i++) sk.appendChild(el("div", "skel"));
    root.appendChild(sk);
    window.scrollTo({ top: 0 });
    Promise.all(SEASON_ASSETS.map(ctx.loadAsset)).then(function () {
      if (gen !== s.gen || s.mode !== "season" || !root) return;
      window.NfPracticeCarols.open(root, {
        season: season, request: ctx.request, track: ctx.track, choir: ctx.choir, practiceTrack: currentTrack(),
        art: art, dohArt: dohArt, icon: icon, modeIcon: modeIcon, starGrade: starGrade, gradeMarks: gradeMarks,
        toast: toast, burst: burst, back: closeMode, hearts: heartsApi, prizes: sayPrizes
      });
    }, function () {
      if (gen !== s.gen || s.mode !== "season") return;
      modeDone(); s.mode = null; inMode(false); s.error = "That didn't load. Check your connection and try again."; render();
    });
  }

  // ── Drawing ─────────────────────────────────────────────────────────────
  /** The choir's league this week, under its folded row: the top five and the singer's own place, XP from marked takes since Monday. */
  function leagueCard(league, P) {
    var card = el("section", "card pv-league");
    card.setAttribute("aria-label", "Choir league");
    var head = el("div", "pv-quests-head");
    head.appendChild(el("span", "pv-league-choir", league.choirName));
    card.appendChild(head);
    card.appendChild(el("p", "pv-league-headline", P.leagueHeadline(league.entries)));
    var list = el("ol", "pv-league-list");
    P.leagueRows(league.entries, 5).forEach(function (r) {
      var e = r.entry, li = el("li", "pv-league-row" + (e.isYou ? " is-you" : "") + (r.gapBefore ? " has-gap" : ""));
      li.setAttribute("aria-label", "Place " + e.rank + ": " + (e.isYou ? "you" : e.name) + ", " + e.xp + " XP");
      li.appendChild(el("span", "pv-league-rank", String(e.rank)));
      li.appendChild(el("span", "pv-league-name", (e.isYou ? "You" : e.name) + (e.isDirector ? " · director" : "")));
      li.appendChild(el("span", "pv-league-xp", e.xp + " XP"));
      list.appendChild(li);
    });
    card.appendChild(list);
    var resets = new Date(league.resetsAtUtc);
    card.appendChild(el("p", "pv-note", "Marked takes since Monday, by the same rules as your XP. A new week starts " +
      resets.toLocaleDateString(undefined, { weekday: "long" }) + " at " + resets.toLocaleTimeString(undefined, { hour: "numeric", minute: "2-digit" }) + "."));
    return card;
  }

  function render() {
    if (!root || s.mode) return; // a mode's screen has the view
    root.innerHTML = "";
    ownHead(true);
    root.setAttribute("aria-busy", String(!!(s.loading && !s.progress)));
    if (!s.progress) {
      barOnPage(false);
      var wrap = el("div", "pv");
      wrap.appendChild(hubHead(null, PT()));
      if (s.loadError && s.offline) {
        wrap.appendChild(emptyState("empty-offline", "You're offline", "Practice needs a connection to mark your singing. Check it, then try again.", function () { s.loadError = null; load(); }));
      } else if (s.loadError) {
        var failed = el("div", "card pv-failed");
        failed.appendChild(el("p", null, s.loadError));
        failed.appendChild(button("btn-ghost", "/assets/icons.svg#i-restart", "Try again", function () { s.loadError = null; load(); }));
        wrap.appendChild(failed);
      } else {
        // The page as it comes: the stats line, the hero and the track, so nothing jumps when they land.
        var sk = el("div", "pv-skel");
        sk.appendChild(el("div", "skel pv-skel-line"));
        sk.appendChild(el("div", "skel pv-skel-hero"));
        sk.appendChild(el("div", "skel pv-skel-track"));
        wrap.appendChild(sk);
      }
      root.appendChild(wrap);
      return;
    }
    // A lesson's take refused for want of hearts (nothing marked, nothing to continue): its summary comes early.
    if (s.lesson && !s.summary && !s.grade && s.phase === "idle" && !take && !s.advancing && heartsOut()) openSummary("outOfHearts");
    var p = s.progress, P = PP(), T = PT(), tr = currentTrack(), playful = tr === "playful", focused = tr === "focused";
    var picker = showPicker(), barUp = barShown() && !picker;
    var box = el("div", "pv" + (playful ? " is-playful" : focused ? " is-focused" : "") + (barUp ? " has-bar" : ""));
    // The heading with the style chosen (a tap changes it), then one quiet line of the numbers (a tap: Your progress).
    box.appendChild(hubHead(tr, T));
    box.appendChild(statsLine(p));
    // The season's path, while its season is on for the singer: one folded row under the track. Doh wears the season's
    // costume and there is still one Doh on screen. Christmas: on Focused the card's, on Playful the buddy's. Halloween:
    // on Playful the card's, with Boo beside him, so the buddy steps aside; Focused's card has neither.
    var pathSeason = p.season ? P.seasonOf(p.season.season) : null;
    var cardDoh = !!p.season && !picker && (pathSeason === "halloween" ? playful : !playful);
    // Playful's Doh stands beside the hero's heading: one Doh on screen, not while the Midnight path's card has him.
    var withBuddy = playful && !picker && !!s.drill && !s.summary && !(cardDoh && pathSeason === "halloween");
    if (playful && !picker && s.drill) warmConfetti();
    if (picker) box.appendChild(trackPicker(tr, T));
    // The hero: today's one thing, or the lesson's summary in its place.
    var out = !!s.drill && !picker && s.phase === "idle" && heartsOut();
    if (s.summary && s.lesson && !picker) box.appendChild(summaryCard(P, T));
    else if (s.drill && !picker) box.appendChild(heroCard(s.drill, P, withBuddy ? buddy(p, T) : null, out));
    if (!s.drill && !picker && !s.summary) box.appendChild(emptyState("empty-no-drill", "No drill yet", "Today's drill isn't here yet. Try again in a moment.", function () { load(); }));
    if (!picker) {
      // The reward track (the summary draws its own, moving), then the rest folded, one row each.
      var trk = s.summary ? null : prizeTrackCard(prizeTrackNow(), p.streak.current, null);
      if (trk) box.appendChild(trk);
      if (p.season) box.appendChild(foldRow("season", P.seasonCard(p.season).title, null, function () { return seasonPathCard(p.season, cardDoh); }));
      if (p.quests && p.quests.quests && p.quests.quests.length) {
        box.appendChild(foldRow("quests", "Today's quests · " + L().questsDone(p.quests), null, function () { return questsCard(p.quests); }));
        if (!s.folds.quests) s.chestJump = false; // the chest jumps when its opening is seen, never later
      }
      if (s.league && s.league.entries && s.league.entries.length > 1) box.appendChild(foldRow("league", "Choir league", null, function () { return leagueCard(s.league, P); }));
      if (window.NfPracticeGames) box.appendChild(foldRow("arcade", "Arcade", "Harder each level", function () { return arcadeSection(tr); }));
      var modes = modesSection(p, tr);
      if (modes) box.appendChild(foldRow("modes", "More ways to sing", null, function () { return modes; }));
    }
    if (barUp) box.appendChild(lessonBar(P));
    root.appendChild(box);
    barOnPage(barUp);
    if (barUp) {
      var barEl = box.querySelector(".pv-lesson-bar");
      if (barEl) document.body.style.setProperty("--pv-bar-h", barEl.offsetHeight + "px");
    }
  }

  /** The hub draws its own heading (with the track button), so the view's static one steps aside while it shows. */
  function ownHead(on) { if (root && root.parentNode) root.parentNode.classList.toggle("pv-own-head", on); }

  // ── Your progress: the stat cards, this week and the badges, a page of their own the stats line opens ─────────
  /** Opens "Your progress" in the view's place, as a mode's screen opens; back (its own, or the browser's) returns. */
  function openProgress() {
    if (s.phase !== "idle" || s.mode || !s.progress) return;
    stopHear(); stopReplay(); hideToast();
    s.mode = "progress"; inMode(true);
    if (window.NfBack) modeLayer = window.NfBack.push(function () { modeLayer = null; closeMode(); });
    track("practice_progress_opened", "");
    renderProgress();
    window.scrollTo({ top: 0 });
    refreshProgress(); // read fresh on every visit, as the phone's screen is
  }
  function renderProgress() {
    if (!root || s.mode !== "progress" || !s.progress) return;
    var p = s.progress, P = PP(), T = PT(), tr = currentTrack(), playful = tr === "playful", focused = tr === "focused";
    var refocus = !root.querySelector(".pv-progress");
    root.innerHTML = "";
    var box = el("div", "pv pv-progress" + (playful ? " is-playful" : focused ? " is-focused" : ""));
    var head = el("header", "pv-sub-head");
    var back = el("button", "pv-back"); back.type = "button";
    back.setAttribute("aria-label", "Back to Practice");
    back.appendChild(icon("/assets/icons.svg#i-back"));
    back.addEventListener("click", closeMode);
    head.appendChild(back);
    var h = el("h1", "pv-h1", "Your progress"); h.tabIndex = -1;
    head.appendChild(h);
    box.appendChild(head);
    // The account's first week, when no heart is spent: when hearts start, on this device's calendar.
    var heartsStart = P.heartsStartLine(s.hearts, new Date());
    if (heartsStart) {
      var hs = el("p", "pv-hearts-start");
      hs.appendChild(heartGlyph());
      hs.appendChild(document.createTextNode(heartsStart));
      box.appendChild(hs);
    }
    box.appendChild(statsCards(p, P));
    box.appendChild(weekCard(p, P));
    box.appendChild(el("h2", "pv-section", playful ? "My stickers" : "Badges"));
    box.appendChild(playful ? stickers(p, P, T) : focused ? badgeList(p, P) : badgeGrid(p, P));
    box.appendChild(el("p", "pv-note", playful
      ? "Every singing game earns XP and stars. Up to " + p.dailyXpCap + " XP a day."
      : "Practice counts when a take is marked: the daily drill, Sing it, or Learn my part. Up to " + p.dailyXpCap + " XP a day."));
    root.appendChild(box);
    if (refocus) h.focus({ preventScroll: true });
  }

  /** "How do you like to practise?": asked on the first visit, and again from the pill. A style, never an age. */
  function trackPicker(current, T) {
    var card = el("section", "card pv-picker");
    card.setAttribute("aria-labelledby", "pv-picker-q");
    var head = el("div", "pv-picker-head");
    head.appendChild(art(T.mascotArt("handoff"), 64));
    var headText = el("div");
    var q = el("h2", "pv-title", T.TRACK_QUESTION); q.id = "pv-picker-q";
    headText.appendChild(q);
    headText.appendChild(el("p", "pv-meta", "Your XP, streak and badges stay the same whichever you pick. Change it any time."));
    head.appendChild(headText);
    card.appendChild(head);
    var group = el("div", "pv-options"); group.setAttribute("role", "radiogroup"); group.setAttribute("aria-labelledby", "pv-picker-q");
    T.TRACK_OPTIONS.forEach(function (o) {
      var on = current === o.track, saving = s.savingTrack === o.track;
      var b = el("button", "pv-option is-" + o.track + (on ? " on" : ""));
      b.type = "button"; b.setAttribute("role", "radio"); b.setAttribute("aria-checked", String(on));
      b.setAttribute("data-track", o.track);
      if (s.savingTrack) { b.disabled = true; if (saving) b.setAttribute("aria-busy", "true"); }
      b.appendChild(art(T.trackArt(o.track), 320, 200, "pv-option-art"));
      var row = el("span", "pv-option-row");
      var text = el("span", "pv-option-text");
      text.appendChild(el("strong", null, o.title));
      text.appendChild(el("span", null, o.blurb));
      row.appendChild(text);
      if (saving) row.appendChild(el("span", "pv-spin"));
      else row.appendChild(icon(on ? "/assets/icons.svg#i-check" : "/assets/icons.svg#i-chev", "pv-option-end"));
      b.appendChild(row);
      b.addEventListener("click", function () { chooseTrack(o.track); });
      group.appendChild(b);
    });
    card.appendChild(group);
    if (s.trackError) { var err = el("p", "pv-error", s.trackError); err.setAttribute("role", "alert"); card.appendChild(err); }
    if (current) {
      var keep = el("button", "pv-keep", "Keep it as it is"); keep.type = "button";
      keep.setAttribute("aria-label", "Keep my practice style");
      keep.addEventListener("click", function () { s.picking = false; s.trackError = null; render(); });
      card.appendChild(keep);
    }
    return card;
  }

  /** "No drill yet" and "You're offline": Doh's picture, a line, and a way to try again. */
  function emptyState(picture, title, body, retry) {
    var card = el("section", "card pv-empty");
    card.appendChild(art(picture, 200, 154));
    card.appendChild(el("h2", "pv-title", title));
    card.appendChild(el("p", "pv-meta", body));
    card.appendChild(button("btn-ghost", "/assets/icons.svg#i-restart", "Try again", retry));
    return card;
  }

  /** Saves the track, then loads the drill it offers today (each track has its own drill of the day). */
  function chooseTrack(next) {
    if (s.phase !== "idle" || s.savingTrack) return;
    var gen = s.gen;
    s.savingTrack = next; s.trackError = null; render();
    ctx.request("/api/practice/track", { method: "PUT", body: { track: next } }).then(function (p) {
      return ctx.request("/api/practice/drills/next").then(function (d) { return [p, d]; });
    }).then(function (pair) {
      if (gen !== s.gen) return;
      s.progress = pair[0]; s.drill = pair[1]; s.next = null; s.grade = null; s.heartBeat = null; s.error = null; s.picking = false;
      s.lesson = null; s.summary = null; s.nextFailed = false; s.nextPending = false; s.nextAsk++;
      keepHearts(s.progress && s.progress.hearts);
      dropTakeUrl(); hideToast();
      if (ctx.onProgress) ctx.onProgress(s.progress);
      track("practice_track_chosen", "track=" + next);
    }, function (err) {
      if (gen !== s.gen) return;
      s.trackError = (err && err.message) || "We couldn't save that. Please try again.";
    }).then(function () {
      if (gen !== s.gen) return;
      s.savingTrack = null; render();
    });
  }

  /** Playful's practice buddy: Doh the doh bird, in the mood of the moment, and a speech bubble. */
  /**
   * Doh beside Playful's hero heading, his mood the take's; what he says is read out, not printed. Alive where
   * the browser has it (assets/doh-live.js on doh-moves.js): one Doh kept across renders, so a move is never cut off by
   * a redraw, moving to the moment (singing along, thinking while a take is marked, celebrating three stars) and
   * answering a tap; else his still picture.
   */
  function buddy(p, T) {
    var allowance = (s.progress && s.progress.drills) || (s.drill && s.drill.allowance);
    var scene = { picking: showPicker(), recording: s.phase !== "idle", grade: s.grade, hasDrill: !!s.drill, drillsLeft: allowance ? PP().drillsLeft(allowance) : null };
    var mood = T.mascotMood(p, scene), line = T.mascotLine(mood, p, scene), box = el("div", "pv-drill-doh");
    box.title = line;
    if (window.NfDohLive && window.NfDohMoves) {
      var key = seasonName() || "";
      if (!live || live.key !== key) {
        if (live) live.doh.destroy();
        live = { key: key, doh: window.NfDohLive.make({ size: DOH_SIZE, art: artUrl, costume: liveCostume, sing: dohSing }) };
      }
      live.doh.mood(liveMood(mood, T), line);
      box.appendChild(live.doh.el);
      return box;
    }
    box.setAttribute("role", "img"); box.setAttribute("aria-label", "Doh, your practice buddy, says: " + line);
    box.appendChild(dohArt(T.mascotArt(mood), DOH_SIZE));
    return box;
  }

  // ── Doh, alive: one buddy kept across renders ───────────────────────────
  var live = null, liveAudio = null;
  function artUrl(name) { return ART_DIR + name + ".svg" + ART_V; }
  /**
   * His move for the moment: thinking while a take is marked, and for a take just marked with nothing bigger to say
   * (his mood still the day's wave), three stars a celebration and one star a nudge to listen again.
   */
  function liveMood(mood, T) {
    if (s.phase === "grading") return "thinking";
    if (s.grade && s.phase === "idle" && mood === "wave") {
      var stars = T.starsFor(s.grade.score);
      if (stars === 3) return "cheer";
      if (stars === 1) return "encourage";
    }
    return mood;
  }
  /** The season's costume on him (the cap, the witch hat), following his pose; null when no season is on. */
  function liveCostume() {
    var S = window.NfSeason, season = seasonName();
    if (!season || !S || !S.costumeOf) return null;
    var costume = S.costumeOf(season), NS = "http://www.w3.org/2000/svg";
    var svg = document.createElementNS(NS, "svg"), g = document.createElementNS(NS, "g"), img = document.createElementNS(NS, "image");
    svg.setAttribute("viewBox", "0 0 200 200"); svg.setAttribute("aria-hidden", "true"); svg.setAttribute("class", "pv-cap");
    img.setAttribute("href", S.COSTUME_ART[costume]);
    img.setAttribute("x", "-100"); img.setAttribute("y", "-125"); img.setAttribute("width", "200"); img.setAttribute("height", "150");
    g.appendChild(img); svg.appendChild(g);
    return { el: svg, pose: function (name) { g.setAttribute("transform", S.costumeOnDoh(costume, name)); } };
  }
  function soundsOn() { try { return localStorage.getItem("nf.web.sounds") !== "off"; } catch (e) { return true; } }
  /** His doh: the drill's own (its first d, brought near C5), else C5. */
  function dohMidi() {
    var notes = (s.drill && s.drill.notes) || [];
    for (var i = 0; i < notes.length; i++) {
      var m = notes[i].pitchMidi;
      if (notes[i].solfa === "d" && m) { while (m < 67) m += 12; while (m > 78) m -= 12; return m; }
    }
    return 72;
  }
  /** Doh sings (a tap's "doh", three taps' d m s d'): a quarter-second a note on the rehearsal piano, with sounds on. */
  function dohSing(semitones) {
    if (!soundsOn() || !ctx || !ctx.choir) return;
    var C = ctx.choir;
    try {
      liveAudio = liveAudio || new (window.AudioContext || window.webkitAudioContext)();
      if (liveAudio.state === "suspended") liveAudio.resume();
    } catch (e) { return; }
    var doh = dohMidi();
    C.loadPiano(liveAudio).then(function () {
      var out = C.createPianoOutput(liveAudio), t0 = liveAudio.currentTime + 0.03;
      semitones.forEach(function (st, i) { C.pianoNote(liveAudio, out, doh + st, 0.32, t0 + i * 0.25, 0.7); });
    }, function () { /* no piano: he sings without a sound */ });
  }

  function statsCards(p, P) {
    var T = PT(), row = el("div", "pv-stats");
    var streak = el("section", "card pv-stat pv-streak" + (p.streak.current > 0 ? " is-on" : ""));
    streak.setAttribute("aria-label", P.streakLabel(p.streak.current, p.streak.best));
    var head = el("div", "pv-stat-head");
    head.appendChild(art(T.flameArt(p.streak), 32));
    head.appendChild(el("strong", "pv-big", String(p.streak.current)));
    streak.appendChild(head);
    streak.appendChild(el("span", "pv-label", "day streak"));
    streak.appendChild(el("span", "pv-sub", P.streakLine(p.streak)));
    var freeze = el("span", "pv-foot");
    freeze.appendChild(art("freeze", 16, 16, p.streak.freezeAvailable ? "" : "is-spent"));
    freeze.appendChild(document.createTextNode(P.freezeLine(p.streak)));
    streak.appendChild(freeze);
    row.appendChild(streak);

    var level = el("section", "card pv-stat pv-level");
    level.setAttribute("aria-label", "Level " + p.level.name);
    var lhead = el("div", "pv-level-head"), ltext = el("div", "pv-level-text");
    lhead.appendChild(art(T.levelArt(p.level.index), 44));
    ltext.appendChild(el("strong", "pv-level-name" + (p.level.name.length > 6 ? " is-long" : ""), p.level.name));
    ltext.appendChild(el("span", "pv-label", "level " + (p.level.index + 1) + " of " + LEVELS));
    lhead.appendChild(ltext);
    level.appendChild(lhead);
    var brow = el("div", "pv-bar-row");
    brow.appendChild(bar(P.levelFraction(p.level, p.xp), P.xpAmount(p.xp) + ". " + P.nextLevelLine(p.level)));
    if (p.level.nextName) brow.appendChild(art(T.levelArt(p.level.index + 1), 22));
    level.appendChild(brow);
    level.appendChild(el("span", "pv-sub", P.xpAmount(p.xp)));
    level.appendChild(el("span", "pv-foot", P.nextLevelLine(p.level)));
    row.appendChild(level);
    return row;
  }

  /**
   * Playful's marked take: one to three stars and a friendly word, never the number; the notes marked, no cents.
   * `quiet`: what it earned is left to the lesson's bar and the toast.
   */
  function starGrade(g, notes, T, quiet) {
    var stars = T.starsFor(g.score), box = el("div", "pv-stars-result");
    var row = el("div", "pv-stars");
    row.setAttribute("role", "img"); row.setAttribute("aria-label", stars + " of 3 stars. " + T.starWord(stars));
    row.appendChild(art(T.starsArt(stars), 148, 72));
    box.appendChild(row);
    box.appendChild(el("p", "pv-star-word", T.starWord(stars)));
    box.appendChild(el("p", "pv-star-hint", T.starHint(g, stars)));
    if (g.octaveShift) box.appendChild(el("p", "pv-star-hint", "You sang it " + (g.octaveShift > 0 ? "higher up" : "lower down") + ". That's fine!"));
    var marks = el("div", "marks pv-play-marks");
    (g.notes || []).forEach(function (m) {
      var n = notes[m.index];
      if (!n) return;
      marks.appendChild(ctx.mark((n.solfa || "") + (n.octaveMark || ""), m.status, null, true));
    });
    box.appendChild(marks);
    box.appendChild(el("p", "pv-legend", "✓ spot on · ~ close · struck through: try again · – not heard"));
    var earned = !quiet && T.playfulRewardLine(g.reward);
    if (earned) box.appendChild(el("p", "pv-earned", earned));
    return box;
  }

  /** Focused: the take just marked, played back from the recording. */
  function replay() {
    if (!s.takeUrl || s.phase !== "idle") return;
    stopHear();
    try {
      if (replayAudio) replayAudio.pause();
      replayAudio = new Audio(s.takeUrl);
      var p = replayAudio.play();
      if (p && p.catch) p.catch(function () { s.error = "We couldn't play your take back."; render(); });
      track("Practice take replayed");
    } catch (e) { s.error = "We couldn't play your take back."; render(); }
  }
  function stopReplay() { if (replayAudio) { try { replayAudio.pause(); } catch (e) { /* gone */ } replayAudio = null; } }
  function dropTakeUrl() {
    stopReplay();
    if (s.takeUrl) { try { URL.revokeObjectURL(s.takeUrl); } catch (e) { /* gone */ } }
    s.takeUrl = null;
  }

  /**
   * The marked take: score, verdict, every note marked (✓ ~ struck dashed) with its cents off, and what it earned
   * (`quiet`: left to the lesson's bar and the toast).
   */
  function gradeMarks(g, notes, P, quiet) {
    var box = el("div", "pv-result");
    box.setAttribute("aria-label", "Your take, marked");
    var row = el("div", "pv-score-row");
    row.appendChild(el("strong", "pv-score " + (g.score >= 80 ? "good" : g.score >= 50 ? "fair" : "poor"), String(g.score)));
    var text = el("div");
    text.appendChild(el("p", "pv-summary", g.summary));
    if (g.octaveShift) text.appendChild(el("p", "pv-legend", "Sung " + (g.octaveShift > 0 ? "an octave up" : "an octave down") + " — that's fine."));
    row.appendChild(text);
    box.appendChild(row);
    var marks = el("div", "marks");
    (g.notes || []).forEach(function (m) {
      var n = notes[m.index];
      if (!n) return;
      marks.appendChild(ctx.mark((n.solfa || "") + (n.octaveMark || ""), m.status, m.cents, false));
    });
    box.appendChild(marks);
    box.appendChild(el("p", "pv-legend", "✓ in tune · ~ close · struck through: off the note · – not sung. Numbers are cents off."));
    var earned = !quiet && P.rewardMoment(g.reward);
    if (earned) {
      var e = el("p", "pv-earned");
      e.appendChild(icon("/assets/icons.svg#i-sparkle"));
      e.appendChild(document.createTextNode(earned.line));
      box.appendChild(e);
    }
    return box;
  }

  function weekCard(p, P) {
    var card = el("section", "card pv-week");
    card.setAttribute("aria-labelledby", "pv-week-title");
    var row = el("div", "pv-week-row");
    row.appendChild(ring(p.weeklyGoal));
    var text = el("div", "pv-week-text");
    var h = el("h2", "pv-title", p.weeklyGoal.daysDone + " of " + p.weeklyGoal.target + " days this week"); h.id = "pv-week-title";
    text.appendChild(h);
    text.appendChild(el("p", "pv-meta", p.weeklyGoal.daysDone >= p.weeklyGoal.target ? "Weekly goal met." : "Practise " + p.weeklyGoal.target + " days a week to meet the goal."));
    row.appendChild(text);
    card.appendChild(row);
    var days = el("ol", "pv-days");
    days.setAttribute("aria-label", "The last seven days");
    P.dayDots(p.lastSevenDays).forEach(function (d) {
      var li = el("li", d.status), dot = el("span", "dot");
      li.setAttribute("aria-label", d.label);
      if (d.status === "done") dot.appendChild(icon("/assets/icons.svg#i-check"));
      if (d.status === "frozen") dot.appendChild(art("freeze", 26));
      li.appendChild(dot);
      var letter = el("span", null, d.letter); letter.setAttribute("aria-hidden", "true");
      li.appendChild(letter);
      days.appendChild(li);
    });
    card.appendChild(days);
    card.appendChild(el("p", "pv-meta", p.xpToday + " of " + p.dailyXpCap + " XP today"));
    return card;
  }

  /**
   * The weekly goal as the art draws it: one arc per practice day of the goal, lit as the days are sung, and a ticked
   * disc in the middle once the week is met (the phone's GoalRing).
   */
  function ring(goal) {
    var size = 64, stroke = 7, c = size / 2, r = c - stroke / 2 - 1, NS = "http://www.w3.org/2000/svg";
    var n = Math.max(1, Math.min(7, goal.target)), done = Math.min(goal.daysDone, n), met = goal.target > 0 && goal.daysDone >= goal.target;
    var seg = 360 / n, gap = n > 1 ? 14 : 0;
    function at(deg) { var a = (deg - 90) * Math.PI / 180; return (c + r * Math.cos(a)).toFixed(2) + " " + (c + r * Math.sin(a)).toFixed(2); }
    var box = el("div", "pv-ring" + (met ? " is-met" : ""));
    box.setAttribute("role", "img");
    box.setAttribute("aria-label", "Weekly goal: " + goal.daysDone + " of " + goal.target + " days" + (met ? ", met" : ""));
    var svg = document.createElementNS(NS, "svg");
    svg.setAttribute("width", size); svg.setAttribute("height", size); svg.setAttribute("viewBox", "0 0 " + size + " " + size);
    svg.setAttribute("aria-hidden", "true");
    for (var i = 0; i < n; i++) {
      var arc = document.createElementNS(NS, n === 1 ? "circle" : "path");
      if (n === 1) { arc.setAttribute("cx", c); arc.setAttribute("cy", c); arc.setAttribute("r", r); }
      else arc.setAttribute("d", "M" + at(i * seg + gap / 2) + "A" + r + " " + r + " 0 0 1 " + at((i + 1) * seg - gap / 2));
      arc.setAttribute("class", i < done ? "on" : "off");
      svg.appendChild(arc);
    }
    if (met) {
      var disc = document.createElementNS(NS, "circle");
      disc.setAttribute("class", "disc"); disc.setAttribute("cx", c); disc.setAttribute("cy", c); disc.setAttribute("r", r - 9);
      var tick = document.createElementNS(NS, "path");
      tick.setAttribute("class", "tick"); tick.setAttribute("d", "M24.5 32.5l5 5 10-11");
      svg.appendChild(disc); svg.appendChild(tick);
    }
    box.appendChild(svg);
    return box;
  }

  function badgeGrid(p, P) {
    var list = el("ul", "pv-badges");
    P.sortBadges(p.badges).forEach(function (b) {
      var li = el("li", "pv-badge " + (b.earned ? "earned" : "locked"));
      li.setAttribute("aria-label", b.title + ". " + b.description + " " + (b.earned ? "Earned." : b.progress + " of " + b.target + "."));
      li.appendChild(art(PT().badgeArt(b.code, b.earned), 40, 41));
      li.appendChild(el("strong", null, b.title));
      li.appendChild(el("p", null, b.description));
      if (!b.earned) {
        var prog = el("div", "pv-badge-progress");
        prog.setAttribute("aria-hidden", "true");
        prog.appendChild(bar(P.badgeFraction(b)));
        prog.appendChild(el("span", null, Math.min(b.progress, b.target) + "/" + b.target));
        li.appendChild(prog);
      }
      list.appendChild(li);
    });
    return list;
  }

  /** Playful's sticker book: each badge its own die-cut sticker, tilted as if stuck by hand; locked ones grey and flat. */
  function stickers(p, P, T) {
    var list = el("ul", "pv-stickers");
    P.sortBadges(p.badges).forEach(function (b) {
      var li = el("li", "pv-sticker" + (b.earned ? " earned" : ""));
      li.setAttribute("aria-label", b.title + " sticker. " + b.description + " " + (b.earned ? "Earned." : b.progress + " of " + b.target + "."));
      var pic = art(T.badgeArt(b.code, b.earned), 76, 79);
      if (b.earned) pic.style.transform = "rotate(" + T.stickerTilt(b.code) + "deg)";
      li.appendChild(pic);
      li.appendChild(el("strong", null, b.title));
      if (!b.earned) li.appendChild(el("small", null, Math.min(b.progress, b.target) + "/" + b.target));
      list.appendChild(li);
    });
    return list;
  }

  /** Focused's badges: the same stickers, small and flat, in a plain list, earned or how far along. */
  function badgeList(p, P) {
    var list = el("ul", "card pv-badge-list");
    P.sortBadges(p.badges).forEach(function (b) {
      var li = el("li", b.earned ? "earned" : "locked");
      li.setAttribute("aria-label", b.title + ". " + b.description + " " + (b.earned ? "Earned." : b.progress + " of " + b.target + "."));
      li.appendChild(art(PT().badgeArt(b.code, b.earned), 34, 35));
      var text = el("span", "pv-badge-row-text");
      text.appendChild(el("strong", null, b.title));
      text.appendChild(el("span", null, b.description));
      li.appendChild(text);
      li.appendChild(el("span", "pv-badge-row-count", b.earned ? "Earned" : Math.min(b.progress, b.target) + "/" + b.target));
      list.appendChild(li);
    });
    return list;
  }

  /**
   * Playful's burst: a couple of dozen paper bits flung from the middle and gone in about a second. CSS only (each
   * bit's path is two custom properties), never touchable, and nothing at all for reduced motion — the stars say it.
   */
  var confettiWarm = false;
  /** Playful fetches the burst's eight tiny pieces once, ahead of the first burst, so it never flies blank. */
  function warmConfetti() {
    if (confettiWarm || reducedMotion()) return;
    confettiWarm = true;
    PT().CONFETTI_ART.forEach(function (n) { art(n, 1); });
  }
  /** `pieces` swaps the paper bits (the Carol singer's snowflakes and quavers); the usual ones by default. */
  function burst(pieces) {
    if (reducedMotion()) return;
    var bits = pieces && pieces.length ? pieces : PT().CONFETTI_ART;
    var layer = el("div", "pv-confetti"); layer.setAttribute("aria-hidden", "true");
    for (var i = 0; i < 24; i++) {
      var angle = (i / 24) * Math.PI * 2 + ((i * 37) % 11) / 20, reach = 90 + ((i * 53) % 70);
      var size = 14 + ((i * 7) % 9), bit = art(bits[i % bits.length], size);
      bit.style.setProperty("--dx", Math.round(Math.cos(angle) * reach) + "px");
      bit.style.setProperty("--dy", Math.round(Math.sin(angle) * reach - 40) + "px");
      bit.style.setProperty("--r", ((i * 47) % 360) + "deg");
      layer.appendChild(bit);
    }
    document.body.appendChild(layer);
    setTimeout(function () { layer.remove(); }, 1500);
  }

  // ── The reward moments (assets/moments.js) ─────────────────────────────
  // A level reached spins its 3D emblem in and a badge earned pops in (assets/moment-3d.js, WebGL2); the rest of what a
  // take earns (Playful's stars, a unit or grade finished, the week's goal, the day's streak, a run in tune, Doh
  // cheering) is drawn on a canvas (assets/moment-art.js; chosen by assets/practice-moments.js).
  /** The 3D piece for a reward's picture: `level-3-me` spins in as `levelup-3`, a badge pops in as itself. */
  function livePiece(picture) {
    var m = /^level-(\d)-/.exec(picture || "");
    return m ? "levelup-" + m[1] : /^badge-[a-z-]+$/.test(picture || "") && !/-locked$/.test(picture) ? picture : null;
  }
  function moment3d(picture) {
    var piece = livePiece(picture);
    if (piece && window.NfMoments && window.NfMoments.play({ piece: piece, className: "pv-moment" })) track("Practice 3D moment", piece);
  }
  /** A reward moment (practice-moments.js's {piece, values}): Doh's own steps aside while the moment's Doh cheers. */
  function rewardMoment(m) {
    if (!window.NfMoments) return;
    var doh = m.piece === "doh";
    var played = window.NfMoments.play({
      piece: m.piece, values: m.values,
      onStart: function () { if (doh) document.body.classList.add("nf-moment-doh"); },
      onEnd: function () { if (doh) document.body.classList.remove("nf-moment-doh"); }
    });
    if (played) track("Practice moment", m.piece);
  }

  /** The syllable of the note sounding (Listen) or due (Sing it), lit and underlined on the drill's line. */
  function highlight(i) {
    if (!root) return;
    var notes = root.querySelectorAll(".pv-score [data-note]");
    for (var k = 0; k < notes.length; k++) notes[k].classList.toggle("on", notes[k].getAttribute("data-note") === String(i));
  }

  /** Nothing of the drill lit any more (a take ended, a screen opened). */
  function stopHear() { highlight(-1); }

  // ── Sing it: the drill's tune, a count-in, the singer alone, marked by the server ─────────
  function liveText() {
    if (!take) return "";
    var t = Math.max(0, take.audio.currentTime - take.t0);
    if (t < take.lead) return "Starting note… sing in " + Math.max(1, Math.ceil(take.lead - t));
    return "Sing!";
  }

  /**
   * The count-in on the audio clock: `beats` clicks (higher a whole bar before beat one), and the first note held on
   * the piano through the first `holdBeats` as a pitch pipe. Returns when the count-in's first click sounds.
   */
  function countIn(audio, lead, withPiano) {
    var C = ctx.choir, t0 = audio.currentTime + 0.05;
    if (withPiano) C.pianoNote(audio, C.createPianoOutput(audio), lead.pitchMidi, lead.holdBeats * lead.beatSec, t0, 0.9);
    for (var i = 0; i < lead.beats; i++) {
      var at = t0 + i * lead.beatSec, osc = audio.createOscillator(), g = audio.createGain();
      osc.frequency.value = (lead.beats - i) % lead.beatsPerBar === 0 ? 1500 : 1000;
      g.gain.setValueAtTime(0.4, at); g.gain.exponentialRampToValueAtTime(0.0001, at + 0.05);
      osc.connect(g); g.connect(audio.destination); osc.start(at); osc.stop(at + 0.06);
    }
    return t0;
  }

  /**
   * The drill's tune on the piano, as the singer will match it (on the take's own audio clock): each note at its beat.
   * Returns when it starts and how long it lasts, in seconds.
   */
  function playTune(audio, d) {
    var C = ctx.choir, out = C.createPianoOutput(audio), t0 = audio.currentTime + 0.05, beat = 60 / (d.tempoBpm || 80), end = 0;
    d.notes.forEach(function (n) {
      end = Math.max(end, (n.startBeat + n.durBeats) * beat);
      if (n.pitchMidi) C.pianoNote(audio, out, n.pitchMidi, n.durBeats * beat, t0 + n.startBeat * beat, 0.8);
    });
    return { t0: t0, seconds: end };
  }

  /**
   * A take of the drill on screen: with `tune` (a lesson's Start and Continue), the drill is played once first, what
   * the singer matches, then the count-in and the listening. Never twice at once: a take, or a lesson moving on, holds it.
   */
  function sing(tune) {
    var d = s.drill, P = PP();
    if (!d || s.phase !== "idle" || take || s.advancing) return;
    var allowance = (s.progress && s.progress.drills) || d.allowance;
    if (P.drillsLeft(allowance) === 0) return;
    // At none the microphone stays shut: the out-of-hearts card stands in the card's place.
    if (!marksMayStart(render)) { render(); return; }
    stopHear(); dropTakeUrl();
    s.error = null; s.grade = null; s.heartBeat = null; s.refused = false;
    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia || !window.MediaRecorder) {
      s.error = P.micError({ name: "Unsupported" }); render(); return;
    }
    var gen = s.gen, AC = window.AudioContext || window.webkitAudioContext;
    // Made on the press, so the browser lets it play; the piano is decoded into it while the microphone opens.
    var audio = new AC();
    var mine = take = { audio: audio, cancelled: false, lead: P.leadIn(d).seconds };
    s.phase = "starting"; render();
    var piano = Promise.race([
      ctx.choir.loadPiano(audio).then(function () { return true; }, function () { return false; }),
      new Promise(function (resolve) { setTimeout(function () { resolve(false); }, PIANO_WAIT_MS); })
    ]);
    var mic = navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1, echoCancellation: false, noiseSuppression: false, autoGainControl: false } });
    Promise.all([mic, piano]).then(function (got) {
      var stream = got[0];
      if (gen !== s.gen || mine.cancelled || take !== mine) { stream.getTracks().forEach(function (t) { t.stop(); }); return; }
      mine.stream = stream;
      var mime = MediaRecorder.isTypeSupported && MediaRecorder.isTypeSupported("audio/webm;codecs=opus") ? "audio/webm;codecs=opus"
        : MediaRecorder.isTypeSupported && MediaRecorder.isTypeSupported("audio/mp4") ? "audio/mp4" : "";
      // One voice at 32 kbps (the phone's data-saver rate): a drill take is tens of kilobytes on 3G, not hundreds.
      var opts = { audioBitsPerSecond: 32000 };
      if (mime) opts.mimeType = mime;
      var chunks = [], rec = new MediaRecorder(stream, opts);
      mine.recorder = rec;
      rec.addEventListener("dataavailable", function (e) { if (e.data && e.data.size) chunks.push(e.data); });
      rec.addEventListener("stop", function () {
        stream.getTracks().forEach(function (t) { t.stop(); });
        if (gen !== s.gen || mine.cancelled) return; // cancelled: nothing is sent and no drill is spent
        var type = rec.mimeType || mime || "audio/webm";
        send(new Blob(chunks, { type: type }), type.indexOf("mp4") >= 0 ? "drill.m4a" : "drill.webm", d, gen, mine.lead);
      });
      if (audio.state === "suspended") audio.resume();
      function begin() {
        if (mine.timer) clearInterval(mine.timer);
        mine.timer = null;
        highlight(-1);
        rec.start();
        var lead = P.leadIn(d);
        mine.t0 = countIn(audio, lead, got[1]);
        mine.lead = lead.seconds;
        s.phase = "leadin"; render();
        document.body.classList.add("is-recording");
        track("drill_started", "drill=" + d.id + ";level=" + d.level);
        mine.timer = setInterval(function () { tick(mine, d); }, 100);
        // A second after the last note (the server keeps no more than maxTakeSeconds anyway).
        mine.stopAt = setTimeout(function () { if (take === mine) finishTake(); }, (P.takeSeconds(d) + 0.05) * 1000);
      }
      // The tune first (only with the piano: without it there is nothing to hear), its notes lit as they sound.
      if (!tune || !got[1]) { begin(); return; }
      var heard = playTune(audio, d), beatSec = 60 / (d.tempoBpm || 80);
      s.phase = "tune"; render();
      track("drill_tune_played", "drill=" + d.id);
      mine.timer = setInterval(function () {
        if (take !== mine) return;
        var at = (audio.currentTime - heard.t0) / beatSec, lit = -1;
        d.notes.forEach(function (n, k) { if (at >= n.startBeat && at < n.startBeat + n.durBeats) lit = k; });
        highlight(lit);
      }, 60);
      mine.tuneAt = setTimeout(function () {
        mine.tuneAt = null;
        if (gen !== s.gen || mine.cancelled || take !== mine) return;
        begin();
      }, (heard.seconds + TUNE_GAP_SEC) * 1000 + 50);
    }, function (err) {
      if (take === mine) take = null;
      try { audio.close(); } catch (e) { /* already closed */ }
      if (gen !== s.gen || mine.cancelled) return;
      s.phase = "idle"; s.error = P.micError(err); render();
    });
  }

  function tick(mine, d) {
    if (take !== mine || !root) return;
    var t = mine.audio.currentTime - mine.t0;
    if (s.phase === "leadin" && t >= mine.lead) { s.phase = "singing"; render(); }
    var text = root.querySelector(".pv-live-text");
    if (text) text.textContent = liveText();
    highlight(PP().noteDueAt(d.notes, d.tempoBpm, mine.lead, t));
  }

  /** Ends the recording; `cancelled` takes are dropped, the rest go to be marked. */
  function endTake(cancelled) {
    var mine = take;
    if (!mine) return;
    take = null;
    mine.cancelled = mine.cancelled || cancelled;
    if (mine.timer) clearInterval(mine.timer);
    if (mine.stopAt) clearTimeout(mine.stopAt);
    if (mine.tuneAt) clearTimeout(mine.tuneAt);
    document.body.classList.remove("is-recording");
    highlight(-1);
    if (mine.recorder && mine.recorder.state !== "inactive") mine.recorder.stop();
    else if (mine.stream) mine.stream.getTracks().forEach(function (t) { t.stop(); });
    try { mine.audio.close(); } catch (e) { /* already closed */ }
  }
  function finishTake() { endTake(false); s.phase = "grading"; render(); }
  function cancelTake() { var had = !!take; endTake(true); if (had) { s.phase = "idle"; render(); } }

  /** `lead` is the take's count-in in seconds: the server finds beat one there. */
  function send(blob, name, d, gen, lead) {
    var P = PP(), form = new FormData(), before = s.progress;
    form.append("audio", blob, name);
    form.append("drillId", d.id);
    form.append("leadInSec", String(lead));
    ctx.request("/api/practice/drills/grade", { method: "POST", form: form }).then(function (g) {
      if (gen !== s.gen) return;
      s.grade = g; s.phase = "idle"; s.error = null; s.gradeSeq++;
      s.heartBeat = tookTake(g.hearts);
      if (s.lesson) {
        var won = (g.reward && g.reward.prizes) || [];
        s.lesson.done++;
        s.lesson.xp += (g.reward && g.reward.xpGained) || 0;
        s.lesson.scores.push(g.score);
        s.lesson.prizes = s.lesson.prizes.concat(won.filter(function (x) { return !s.lesson.prizes.some(function (y) { return y.key === x.key; }); }));
        s.lesson.waiting = s.lesson.waiting || !!(g.reward && g.reward.prizeWaiting);
      } else sayPrizes(g.reward && g.reward.prizes);
      track("drill_completed", "drill=" + d.id + ";score=" + g.score + ";xp=" + ((g.reward && g.reward.xpGained) || 0));
      P.rewardEvents(g.reward).forEach(function (e) { track(e.name, e.detail); });
      if (g.reward && s.progress) s.progress = Object.assign({}, s.progress, { xp: g.reward.xp, level: g.reward.level });
      dropTakeUrl();
      try { s.takeUrl = URL.createObjectURL(blob); } catch (e) { s.takeUrl = null; } // Focused's "Replay my take"
      render();
      // The moment, by the track the drill was sung on: a burst, a line, or nothing (practice-track.js).
      var T = PT(), sungOn = d.track !== undefined ? d.track : currentTrack();
      var how = T.celebrationFor(sungOn, g.score, g.reward, !!g.milestone), moment = P.rewardMoment(g.reward);
      var line = g.milestone ? g.milestone.title : sungOn === "playful" ? T.playfulRewardLine(g.reward) : moment && moment.line;
      if (how === "burst") burst();
      if (how !== "quiet" && line) toast(line, T.rewardArt(g.reward));
      // The moments: Playful's stars first, then a level or badge's 3D piece, or else the biggest other thing it earned.
      var moments = window.NfPracticeMoments ? window.NfPracticeMoments.momentsFor(sungOn, before, g) : [];
      if (moments.length && moments[0].piece === "stars") rewardMoment(moments.shift());
      if (how !== "quiet" && g.reward && (g.reward.levelUp || (g.reward.newBadges || []).length)) moment3d(T.rewardArt(g.reward));
      moments.forEach(rewardMoment);
      refreshProgress();
      fetchNext();
      askTip(g, gen);
    }, function (err) {
      if (gen !== s.gen) return;
      s.phase = "idle";
      // Out of hearts (refused before it was marked): the card says it, read afresh; the API's sentence if that fails.
      if (err && err.code === "PRACTICE_NO_HEARTS") {
        s.error = null; render();
        noHearts(err.message).then(function (said) { if (gen !== s.gen) return; s.error = said; if (s.phase === "idle") render(); });
        return;
      }
      s.error = P.gradeError(err);
      if (err && err.code === "PRACTICE_DAILY_LIMIT" && s.progress) {
        var a = s.progress.drills || d.allowance;
        s.progress.drills = { used: a.limit, limit: a.limit, resetsAtUtc: a.resetsAtUtc || null };
      }
      // Turned down for good (the day's marked drills spent, the drill gone): never a Retry that sings it again. The
      // day's end goes straight to the lesson's summary (the hero then says Done for today); the rest wait on the
      // bar's Done, and the next lesson reads a fresh drill.
      if (err && LS().refusedForGood(err.code)) {
        s.refused = true; s.nextFailed = true;
        if (err.code === "PRACTICE_DAILY_LIMIT" && s.lesson) { openSummary("summary"); render(); focusSummary(); return; }
      }
      render();
    });
  }

  /**
   * Doh's tip for the take just marked (the marks' coachId; none while the server has no coach): written from the marks,
   * shown under them when it comes. Nothing is shown if it does not.
   */
  function askTip(g, gen) {
    if (!g.coachId) return;
    ctx.request("/api/practice/coach/" + encodeURIComponent(g.coachId), { method: "POST" }).then(function (t) {
      if (gen !== s.gen || s.grade !== g || !t || !t.tip) return;
      g.tip = t.tip;
      track("practice_tip_shown");
      if (s.phase === "idle") render();
    }, function () { /* no tip is no loss */ });
  }

  /** Doh's tip under a marked take. */
  function tipCard(tip) {
    var box = el("div", "pv-tip");
    box.setAttribute("role", "status");
    box.appendChild(dohArt("doh-encourage", 48, "pv-tip-doh"));
    var text = el("p", null);
    text.appendChild(el("strong", null, "Doh's tip: "));
    text.appendChild(document.createTextNode(tip));
    box.appendChild(text);
    return box;
  }

  /**
   * After a marked take: the path's next drill, kept for Continue even if the connection drops after it came. When it
   * cannot be read the lesson's bar says so with Retry (`nextFailed`). A later read (`nextAsk`) wins over this one.
   */
  function fetchNext() {
    var gen = s.gen, ask = ++s.nextAsk;
    s.next = null; s.nextFailed = false; s.nextPending = true;
    return ctx.request("/api/practice/drills/next").then(function (d) {
      if (gen !== s.gen || ask !== s.nextAsk) return;
      s.nextPending = false;
      // Read only after the summary opened (or the lesson ended): straight onto the hero, never the drill just sung.
      if (d && s.phase === "idle" && (s.summary || (s.lessonDone && !s.lesson))) s.drill = d;
      else if (d) s.next = d; else s.nextFailed = true;
      if (s.phase === "idle") render();
    }, function () {
      if (gen !== s.gen || ask !== s.nextAsk) return;
      s.nextPending = false; s.nextFailed = true;
      if (s.phase === "idle") render();
    });
  }

  /**
   * On along the path: the drill fetched after the take (or read now), its marks cleared. Resolves to the drill, or null
   * when it could not be read: the error is kept, `nextFailed` set, and the drill on screen stays (never a blank hero).
   */
  function goNext() {
    if (s.phase !== "idle" || take || s.advancing) return Promise.resolve(null);
    var gen = s.gen, kept = s.next;
    s.advancing = true; s.nextAsk++; s.error = null; s.refused = false;
    stopHear(); stopReplay();
    if (!kept) render(); // the button says it is on its way
    var ready = kept ? Promise.resolve(kept) : ctx.request("/api/practice/drills/next");
    return ready.then(function (d) {
      if (gen !== s.gen) return null;
      s.advancing = false;
      if (!d) throw new Error(NEXT_FAILED);
      s.drill = d; s.next = null; s.nextFailed = false; s.nextPending = false; s.grade = null; s.heartBeat = null; s.error = null;
      dropTakeUrl(); hideToast(); render();
      var title = root && root.querySelector("#pv-hero-title");
      if (title) { title.setAttribute("tabindex", "-1"); title.focus({ preventScroll: true }); }
      return d;
    }).then(null, function (err) {
      if (gen !== s.gen) return null;
      s.advancing = false; s.nextFailed = true; s.nextPending = false;
      s.error = (err && err.message) || NEXT_FAILED;
      render();
      return null;
    });
  }

  // ── The lesson: three drills in a row (practice-lesson.js) ─────────────
  /** Start lesson / Another lesson: a lesson of three, its first drill's tune, count-in and take at once. */
  function startLesson() {
    if (s.phase !== "idle" || take || s.advancing || !s.progress) return;
    s.lesson = { done: 0, xp: 0, scores: [], prizes: [], waiting: false, fromStreak: s.progress.streak.current };
    s.summary = null; s.lessonDone = false; s.summaryDrawn = false; s.grade = null; s.heartBeat = null; s.error = null;
    track("practice_lesson_started", "");
    // A drill read after the last lesson (or one still on its way, or one that could not be read) is the one to sing.
    if (s.next || s.nextFailed || s.nextPending) goNext().then(function (d) { if (d) sing(true); });
    else sing(true);
  }

  /** The bar's one button: on to the next drill (sung at once), the summary, or Retry. Never before the bar has risen. */
  function onBar() {
    if (!s.lesson || s.phase !== "idle" || take || s.advancing || !barRisen()) return;
    if (!s.grade) {
      // Turned down for good, or nothing left to mark today: the lesson ends here, never another take.
      if (lessonNext(PP()) === "summary") { openSummary("summary"); render(); focusSummary(); return; }
      // The take was not marked (or not begun): with the next drill not read, read it and sing what comes; else the
      // same drill again (it was never marked).
      if (s.nextFailed) goNext().then(function (d) { if (d) sing(true); });
      else sing(true);
      return;
    }
    var after = lessonNext(PP());
    if (after === "summary" || after === "outOfHearts") { openSummary(after); render(); focusSummary(); return; }
    // "next", or "retry" (no next drill in hand): read it (kept if it came) and sing it straight away.
    goNext().then(function (d) { if (d) sing(true); });
  }

  /** The summary in the hero's place; the drill already read comes onto the hero for another lesson. */
  function openSummary(kind) {
    s.summary = kind; s.lessonDone = true; s.summaryDrawn = false;
    s.grade = null; s.heartBeat = null; s.error = null; s.refused = false;
    dropTakeUrl();
    if (s.next) { s.drill = s.next; s.next = null; }
    track("practice_lesson_summary", "drills=" + (s.lesson ? s.lesson.done : 0) + ";kind=" + kind);
  }
  function focusSummary() {
    var card = root && root.querySelector("#pv-summary");
    if (!card) return;
    card.scrollIntoView({ behavior: reducedMotion() ? "auto" : "smooth", block: "start" });
    card.focus({ preventScroll: true });
  }
  /** Done on the summary: the hero again, "Lesson done" with Another lesson. No ad on the web. */
  function closeSummary() {
    s.summary = null; s.lesson = null;
    render();
    var go = root && root.querySelector("#pv-sing");
    if (go) go.focus({ preventScroll: true });
  }

  // ── The reward toast ────────────────────────────────────────────────────
  /** One line, with the new level's emblem or the new badge's sticker beside it when it is one. */
  function toast(line, picture) {
    if (!toastEl) {
      toastEl = el("div", "pv-toast");
      toastEl.setAttribute("role", "status");
      toastEl.appendChild(el("span", "pv-toast-pic"));
      toastEl.appendChild(el("span"));
      document.body.appendChild(toastEl);
    }
    var pic = toastEl.firstChild;
    pic.innerHTML = "";
    pic.appendChild(picture ? art(picture, 28) : icon("/assets/icons.svg#i-sparkle"));
    toastEl.lastChild.textContent = line;
    // Re-inserted so the entrance plays again for a second reward (the CSS drops it for reduced motion).
    toastEl.hidden = true; void toastEl.offsetWidth; toastEl.hidden = false;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(function () { toastEl.hidden = true; }, TOAST_MS);
  }
  function hideToast() { clearTimeout(toastTimer); if (toastEl) toastEl.hidden = true; }
  /**
   * Prizes a take collected where no lesson summary unwraps them (a mode, a game, a season's path, a lesson the view
   * dropped): one toast (practice-lesson.js `prizeToast`), after the take's own reward line (`after` ms) so neither
   * replaces the other. Lent to the mode, game and season views.
   */
  function sayPrizes(prizes, after) {
    var line = LS().prizeToast(prizes, isPro());
    if (!line) return;
    setTimeout(function () { toast(line); }, after == null ? TOAST_MS + 300 : after);
  }

  // ── The view's way in and out ───────────────────────────────────────────
  function open(rootEl, context) {
    ctx = context;
    root = rootEl;
    render();
    // The home's season link opens on the season's path, once the progress says it is there.
    var toSeason = context && (context.show === "season" || context.show === "carols");
    if (s.phase === "idle") load().then(function () { if (toSeason && s.progress && s.progress.season) openSeasonPath(); });
  }
  /** Another view: nothing keeps sounding or listening, and coming back opens on the hub. */
  function leave() {
    stopHear(); stopReplay(); stopClock();
    if (take) cancelTake();
    hideToast();
    barOnPage(false);
    if (s.mode) {
      if (s.mode === "season") { if (window.NfPracticeCarols) window.NfPracticeCarols.leave(); }
      else if (s.mode === "game") { if (window.NfPracticeGameView) window.NfPracticeGameView.leave(); }
      else if (s.mode !== "progress" && window.NfPracticeModeView) window.NfPracticeModeView.leave();
      modeDone(); s.mode = null; inMode(false);
    }
  }
  /** Signed out: the next person on this browser sees none of it. */
  function reset() {
    s.gen++;
    leave();
    if (live) { live.doh.destroy(); live = null; }
    if (window.NfPracticeModeView) window.NfPracticeModeView.reset();
    if (window.NfPracticeCarols) window.NfPracticeCarols.reset();
    if (window.NfPracticeGameView) window.NfPracticeGameView.reset();
    dropTakeUrl();
    s.progress = null; s.drill = null; s.next = null; s.grade = null; s.error = null; s.loadError = null; s.loading = false; s.phase = "idle";
    s.lesson = null; s.summary = null; s.lessonDone = false; s.nextFailed = false; s.nextPending = false; s.nextAsk++; s.advancing = false;
    s.refused = false; s.bar = null; s.summaryDrawn = false; s.folds = {};
    s.hearts = null; s.heartBeat = null; heartsRead = null; clockAskedFor = null;
    s.picking = false; s.savingTrack = null; s.trackError = null;
    if (root) root.innerHTML = "";
  }

  window.NfPracticeView = { open: open, leave: leave, reset: reset };
})();
