/* Live Tonic Solfa, the web app's view (/app?view=live; Pro): the microphone, the syllable the voice is on, how in tune it
 * is, its place on the modulator, and the line written as it is sung. The rules are assets/live-solfa.js; the pitch is
 * assets/pitch-track.js; the names are the solfa engine's (assets/choir.js). The sound is read in the browser a frame at a
 * time and thrown away; the server only meters it (GET/POST /api/live-solfa…): a session runs 3 minutes at most, a member
 * 30 minutes a day, and the view beats every 15 s and stops when a beat says so, when its own clock runs out, or when two
 * beats go unanswered. Exposes window.NfLiveSolfaView.open(root, ctx) / leave().
 *
 * ctx: { request(path, opts) → Promise, track(name, detail), guest() → bool, signUp(), upgrade(why) }
 */
(function () {
  "use strict";
  var L = window.NfLiveSolfa, P = window.NfPitchTrack, C = window.NfChoir;

  /** A reading is believed only this clear (YIN's clarity, 0–1). */
  var MIN_CLARITY = 0.6;
  var LADDER = [[0, "d"], [2, "r"], [4, "m"], [5, "f"], [7, "s"], [9, "l"], [11, "t"], [12, "d'"]];
  var KEEP_NOTES = 64, MISSED_BEATS = 2;

  var root = null, ctx = null, epoch = 0, status = null, els = {};
  var tracker = null, smoother = null, doh = { pc: null, tuning: 0, sung: false };
  var mic = null; // { stream, audio, analyser, buf, raf }
  var run = null; // { id, endsAt, beat, tick, missed, wrote, started }

  function el(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  }
  function button(cls, text, onClick) {
    var b = el("button", cls, text); b.type = "button";
    b.addEventListener("click", onClick);
    return b;
  }
  function clock(seconds) {
    var s = Math.max(0, Math.ceil(seconds));
    return Math.floor(s / 60) + ":" + String(s % 60).padStart(2, "0");
  }
  function minutes(seconds) { var m = Math.floor(Math.max(0, seconds) / 60); return m + (m === 1 ? " minute" : " minutes"); }
  function backAt(utc) {
    try { return new Date(utc).toLocaleTimeString([], { hour: "numeric", minute: "2-digit" }); } catch (e) { return "midnight"; }
  }

  // ── What a free account, a visitor or a member out of minutes sees ──────────
  function card(title, text, actions) {
    root.innerHTML = "";
    var c = el("div", "card live-gate");
    c.appendChild(el("h2", null, title));
    c.appendChild(el("p", null, text));
    if (actions && actions.length) {
      var row = el("div", "live-gate-actions");
      actions.forEach(function (a) { row.appendChild(a); });
      c.appendChild(row);
    }
    root.appendChild(c);
  }
  function proCard() {
    card("Live Tonic Solfa is part of Pro",
      "Sing and see every note in Tonic Solfa the moment you sing it, with a tuning needle on the modulator. Pro members get " +
      minutes(status ? status.dailySeconds : 1800) + " a day, up to " + minutes(status ? status.sessionSeconds : 180) + " at a time.",
      [button("btn btn-primary", "See Pro", function () { ctx.track("Live solfa: upgrade tap"); ctx.upgrade("Live Tonic Solfa is part of Pro."); })]);
  }

  // ── The live box ─────────────────────────────────────────────────────────
  function render() {
    root.innerHTML = "";
    var box = el("div", "live-box"); els.box = box;
    var controls = el("div", "live-controls");
    els.start = button("btn btn-primary", "Start", function () { run ? stop() : begin(); });
    controls.appendChild(els.start);
    var keyLabel = el("label", "sr-only", "Doh"); keyLabel.htmlFor = "live-doh";
    els.key = el("select"); els.key.id = "live-doh";
    var sung = el("option", null, "Sing my doh first"); sung.value = "sing"; els.key.appendChild(sung);
    L.DOH_NAMES.forEach(function (name, pc) { var o = el("option", null, "Doh is " + name); o.value = String(pc); els.key.appendChild(o); });
    els.key.addEventListener("change", function () {
      doh = els.key.value === "sing" ? { pc: null, tuning: 0, sung: false } : { pc: Number(els.key.value), tuning: 0, sung: false };
      ctx.track("Live solfa: doh", els.key.value);
      redrawLine(); prompt();
    });
    controls.appendChild(keyLabel); controls.appendChild(els.key);
    els.time = el("span", "live-time"); controls.appendChild(els.time);
    box.appendChild(controls);
    els.say = el("p", "live-say"); els.say.setAttribute("aria-live", "polite"); box.appendChild(els.say);

    var stage = el("div", "live-stage");
    var nowBox = el("div", "live-now-box");
    els.now = el("span", "live-now", "–"); els.word = el("span", "live-word");
    nowBox.appendChild(els.now); nowBox.appendChild(els.word); stage.appendChild(nowBox);
    var wrap = el("div", "live-ladder-wrap"); wrap.setAttribute("aria-hidden", "true");
    els.ladder = el("ol", "live-ladder");
    LADDER.slice().reverse().forEach(function (r) {
      var li = el("li", null, r[1]); li.style.bottom = (r[0] / 12) * 100 + "%"; li.setAttribute("data-step", String(r[0]));
      els.ladder.appendChild(li);
    });
    els.needle = el("span", "live-needle"); els.needle.hidden = true;
    wrap.appendChild(els.ladder); wrap.appendChild(els.needle); stage.appendChild(wrap);
    box.appendChild(stage);

    var head = el("div", "live-line-head");
    head.appendChild(el("h2", null, "What you sang"));
    var acts = el("span", "live-line-actions");
    acts.appendChild(button("btn btn-ghost btn-sm", "Copy", copy));
    acts.appendChild(button("btn btn-ghost btn-sm", "Clear", clear));
    head.appendChild(acts); box.appendChild(head);
    els.line = el("p", "live-line is-empty"); els.line.setAttribute("aria-live", "polite"); box.appendChild(els.line);
    box.appendChild(el("p", "live-note", "Your singing is read on this device and never recorded or sent. A session runs up to " +
      minutes(status.sessionSeconds) + "; you have " + minutes(status.dailySeconds) + " a day."));
    root.appendChild(box);
    showLeft(); prompt();
  }

  function showLeft() {
    if (!els.time) return;
    if (run) { els.time.textContent = clock((run.endsAt - Date.now()) / 1000) + " left"; return; }
    els.time.textContent = status.secondsLeftToday > 0 ? minutes(status.secondsLeftToday) + " left today" : "None left today";
  }
  function prompt(text) {
    if (text) { els.say.textContent = text; return; }
    if (!run) { els.say.textContent = status.secondsLeftToday > 0 ? "Press Start, allow the microphone, then sing." : "You've used today's live minutes. They're back at " + backAt(status.resetsAtUtc) + "."; return; }
    els.say.textContent = doh.pc == null ? "Sing your doh and hold it for a moment." : "Doh is " + L.dohName(doh.pc) + ". Sing!";
  }

  function redrawLine() {
    var notes = tracker.notes;
    if (doh.pc == null || !notes.length) { els.line.textContent = ""; els.line.classList.add("is-empty"); return; }
    var from = doh.sung ? doh.index : 0;
    var shown = notes.slice(Math.max(from, notes.length - KEEP_NOTES));
    els.line.textContent = L.lineText(shown, L.names(shown, doh.pc, doh.tuning, C));
    els.line.classList.toggle("is-empty", !shown.length);
  }

  function showNow(midi) {
    var box = els.box;
    if (midi == null || doh.pc == null) {
      els.now.textContent = doh.pc == null && midi != null ? "♪" : "–";
      els.word.textContent = midi == null ? "" : "Hold it…";
      box.classList.remove("is-sounding", "in-tune");
      els.needle.hidden = true;
      return;
    }
    var at = L.nowAt(midi, doh.pc, doh.tuning), place = L.ladder(midi, doh.pc, doh.tuning);
    els.now.textContent = at.syllable;
    els.word.textContent = L.tuneWord(at.cents) + (at.inTune ? "" : " · " + (at.cents > 0 ? "+" : "") + at.cents + "¢");
    box.classList.add("is-sounding");
    box.classList.toggle("in-tune", at.inTune);
    els.needle.hidden = false;
    els.needle.style.bottom = Math.max(0, Math.min(100, (place.at / 12) * 100)) + "%";
    els.ladder.querySelectorAll("li").forEach(function (li) {
      li.classList.toggle("is-on", Math.abs(Number(li.getAttribute("data-step")) - place.at) < 0.5);
    });
  }

  function frame() {
    if (!mic || !run) return;
    mic.analyser.getFloatTimeDomainData(mic.buf);
    var r = P.detectPitch(mic.buf, mic.audio.sampleRate);
    var raw = r && r.clarity >= MIN_CLARITY ? 69 + 12 * Math.log2(r.freq / 440) : null;
    var midi = smoother.push(raw);
    var got = tracker.push(raw == null ? null : midi, performance.now());
    if (doh.pc == null) {
      var s = L.sungDoh(tracker.notes);
      if (s) {
        doh = { pc: s.pc, tuning: s.tuning, sung: true, index: s.index };
        els.key.value = String(s.pc);
        ctx.track("Live solfa: doh sung", L.dohName(s.pc));
        prompt(); got.changed = true;
      }
    }
    if (got.changed) { run.wrote++; redrawLine(); }
    showNow(raw == null ? null : midi);
    mic.raf = requestAnimationFrame(frame);
  }

  // ── A session: the server's word first, then the microphone ───────────────
  function begin() {
    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) { prompt("This browser can't use the microphone. Try Chrome or Safari."); return; }
    var at = epoch;
    els.start.disabled = true; els.start.textContent = "Starting…";
    ctx.request("/api/live-solfa/sessions", { method: "POST" }).then(function (s) {
      if (at !== epoch) { endOnServer(s.id); return; }
      return navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1, echoCancellation: false, noiseSuppression: false, autoGainControl: true } }).then(function (stream) {
        if (at !== epoch) { stream.getTracks().forEach(function (t) { t.stop(); }); endOnServer(s.id); return; }
        var AC = window.AudioContext || window.webkitAudioContext, audio = new AC();
        var src = audio.createMediaStreamSource(stream), an = audio.createAnalyser();
        an.fftSize = 2048; src.connect(an);
        mic = { stream: stream, audio: audio, analyser: an, buf: new Float32Array(an.fftSize), raf: 0 };
        run = { id: s.id, endsAt: Date.now() + s.allowedSeconds * 1000, short: s.allowedSeconds < status.sessionSeconds, missed: 0, wrote: 0, started: Date.now() };
        run.beat = setInterval(beat, (s.beatSeconds || 15) * 1000);
        run.tick = setInterval(function () { // A session given less than its 3 minutes was given the end of the day.
          if (run && Date.now() >= run.endsAt) stop(null, run.short ? "day" : "session"); else showLeft(); }, 250);
        els.box.classList.add("is-live");
        els.start.disabled = false; els.start.textContent = "Stop";
        ctx.track("Live solfa: started");
        showLeft(); prompt();
        mic.raf = requestAnimationFrame(frame);
      }, function (err) {
        endOnServer(s.id);
        els.start.disabled = false; els.start.textContent = "Start";
        prompt(err && err.name === "NotAllowedError"
          ? "The microphone is blocked. Allow it in your browser's site settings, then press Start."
          : "The microphone didn't start. Check that no other app is using it, then try again.");
      });
    }, function (err) {
      if (at !== epoch) return;
      els.start.disabled = false; els.start.textContent = "Start";
      if (err && err.code === "LIVE_SOLFA_PRO_ONLY") { status.pro = false; proCard(); return; }
      if (err && err.code === "LIVE_SOLFA_DAY_USED") { status.secondsLeftToday = 0; showLeft(); prompt(); return; }
      prompt((err && err.message) || "Live Tonic Solfa didn't start. Check your connection and try again.");
    });
  }

  function beat() {
    if (!run) return;
    var mine = run;
    ctx.request("/api/live-solfa/sessions/" + mine.id + "/beat", { method: "POST" }).then(function (b) {
      if (run !== mine) return;
      mine.missed = 0;
      status.secondsLeftToday = b.secondsLeftToday;
      // The server's clock wins when it has less left than this page thinks.
      mine.endsAt = Math.min(mine.endsAt, Date.now() + b.secondsLeft * 1000);
      if (!b.go) stop(null, b.stopped);
    }, function () {
      if (run !== mine) return;
      if (++mine.missed >= MISSED_BEATS) stop("Lost the connection, so live listening stopped. Press Start to go on.");
    });
  }

  function stopMic() {
    if (!mic) return;
    cancelAnimationFrame(mic.raf);
    mic.stream.getTracks().forEach(function (t) { t.stop(); });
    try { mic.audio.close(); } catch (e) { /* closed already */ }
    mic = null;
  }
  function endOnServer(id) {
    return ctx.request("/api/live-solfa/sessions/" + id + "/end", { method: "POST", keepalive: true }).then(function (b) {
      if (status && b) status.secondsLeftToday = b.secondsLeftToday;
      if (els.time && !run) showLeft();
    }, function () { /* the server counts it to its last beat */ });
  }
  /** Ends the session: the microphone off, the server told, and why said. */
  function stop(text, why) {
    if (!run) return;
    var was = run; run = null;
    clearInterval(was.beat); clearInterval(was.tick);
    stopMic(); smoother.reset();
    endOnServer(was.id);
    ctx.track("Live solfa: stopped", "notes=" + was.wrote + ";seconds=" + Math.round((Date.now() - was.started) / 1000) + ";why=" + (why || "stop"));
    if (!els.box) return;
    els.box.classList.remove("is-live", "is-sounding", "in-tune");
    els.start.textContent = "Start";
    showNow(null); showLeft();
    if (why === "pro") { status.pro = false; proCard(); return; }
    if (why === "day") status.secondsLeftToday = 0;
    prompt(text || (why === "day" ? "That's today's live minutes. They're back at " + backAt(status.resetsAtUtc) + "."
      : why === "session" ? "That's " + minutes(status.sessionSeconds) + ". Press Start to go on." : null));
  }

  function clear() {
    var wasSung = doh.sung;
    tracker.clear();
    if (wasSung) { doh = { pc: null, tuning: 0, sung: false }; els.key.value = "sing"; }
    redrawLine(); prompt();
  }
  function copy(e) {
    var text = els.line.textContent.trim(), btn = e.currentTarget;
    if (!text) return;
    (navigator.clipboard ? navigator.clipboard.writeText("Doh is " + L.dohName(doh.pc) + "\n" + text) : Promise.reject()).then(function () {
      btn.textContent = "Copied"; ctx.track("Live solfa: copied");
      setTimeout(function () { btn.textContent = "Copy"; }, 1500);
    }, function () { /* the line stays on screen to select */ });
  }

  function onHidden() { if (document.hidden && run) stop("Stopped while the page was out of sight."); }

  function open(rootEl, context) {
    leave();
    root = rootEl; ctx = context; epoch++; els = {};
    tracker = L.createTracker(); smoother = P.createSmoother(5); doh = { pc: null, tuning: 0, sung: false };
    if (ctx.guest()) {
      card("Live Tonic Solfa is part of Pro", "Sign in to sing and see every note in Tonic Solfa as you sing it.",
        [button("btn btn-primary", "Sign in", function () { ctx.signUp(); })]);
      return;
    }
    var at = epoch;
    root.innerHTML = "";
    root.appendChild(el("p", "live-loading", "Loading…"));
    ctx.request("/api/live-solfa").then(function (s) {
      if (at !== epoch) return;
      status = s;
      s.pro ? render() : proCard();
    }, function () {
      if (at !== epoch) return;
      card("Live Tonic Solfa didn't load", "Check your connection and try again.",
        [button("btn btn-ghost", "Try again", function () { open(root, ctx); })]);
    });
    document.addEventListener("visibilitychange", onHidden);
  }
  function leave() {
    epoch++;
    document.removeEventListener("visibilitychange", onHidden);
    if (run) stop();
  }

  window.NfLiveSolfaView = { open: open, leave: leave };
})();
