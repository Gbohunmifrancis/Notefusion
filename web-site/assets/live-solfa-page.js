/* Live Tonic Solfa, the page (/tools/live-tonic-solfa): the microphone, the syllable the voice is on, how in tune it is,
 * its place on the modulator, and the line written as it is sung. The rules are assets/live-solfa.js; the pitch is
 * assets/pitch-track.js; the names are the solfa engine's (assets/choir.js). Nothing is recorded or sent: the sound is
 * read in the browser, a frame at a time, and thrown away.
 */
(function () {
  "use strict";
  var L = window.NfLiveSolfa, P = window.NfPitchTrack, C = window.NfChoir;
  var box = document.getElementById("live");
  if (!box || !L || !P || !C) return;
  function $(id) { return document.getElementById(id); }
  function track(name, detail) { if (window.nfTrack) window.nfTrack(name, detail); }

  /** A reading is believed only this clear (YIN's clarity, 0–1). */
  var MIN_CLARITY = 0.6;
  var LADDER = [[0, "d"], [2, "r"], [4, "m"], [5, "f"], [7, "s"], [9, "l"], [11, "t"], [12, "d'"]];
  var KEEP_NOTES = 64;

  var tracker = L.createTracker(), smoother = P.createSmoother(5);
  var mic = null; // { stream, audio, analyser, buf, raf }
  var doh = { pc: null, tuning: 0, sung: false }; // pc null: waiting for the singer's doh
  var started = 0, wrote = 0;

  var start = $("live-start"), keySel = $("live-doh"), say = $("live-say"), now = $("live-now"), word = $("live-word");
  var needle = $("live-needle"), line = $("live-line"), ladder = $("live-ladder");

  // The doh: sung (the default), or one of the twelve.
  (function fillKeys() {
    var sung = document.createElement("option"); sung.value = "sing"; sung.textContent = "Sing my doh first"; keySel.appendChild(sung);
    L.DOH_NAMES.forEach(function (name, pc) {
      var o = document.createElement("option"); o.value = String(pc); o.textContent = "Doh is " + name; keySel.appendChild(o);
    });
  })();
  keySel.addEventListener("change", function () {
    if (keySel.value === "sing") { doh = { pc: null, tuning: 0, sung: false }; }
    else { doh = { pc: Number(keySel.value), tuning: 0, sung: false }; }
    track("Live solfa: doh", keySel.value);
    redrawLine(); prompt();
  });

  function drawLadder() {
    ladder.innerHTML = "";
    LADDER.slice().reverse().forEach(function (r) {
      var li = document.createElement("li");
      li.style.bottom = (r[0] / 12) * 100 + "%";
      li.textContent = r[1];
      li.setAttribute("data-step", String(r[0]));
      ladder.appendChild(li);
    });
  }
  drawLadder();

  function prompt() {
    if (!mic) { say.textContent = "Press Start, allow the microphone, then sing."; return; }
    say.textContent = doh.pc == null ? "Sing your doh and hold it for a moment." : "Doh is " + L.dohName(doh.pc) + ". Sing!";
  }

  function redrawLine() {
    var notes = tracker.notes;
    if (doh.pc == null || !notes.length) { line.textContent = ""; line.classList.add("is-empty"); return; }
    var from = doh.sung ? doh.index : 0;
    var shown = notes.slice(Math.max(from, notes.length - KEEP_NOTES));
    line.textContent = L.lineText(shown, L.names(shown, doh.pc, doh.tuning, C));
    line.classList.toggle("is-empty", !shown.length);
  }

  function showNow(midi) {
    if (midi == null || doh.pc == null) {
      now.textContent = doh.pc == null && midi != null ? "♪" : "–";
      word.textContent = midi == null ? "" : "Hold it…";
      box.classList.remove("is-sounding", "in-tune");
      needle.hidden = true;
      return;
    }
    var at = L.nowAt(midi, doh.pc, doh.tuning), place = L.ladder(midi, doh.pc, doh.tuning);
    now.textContent = at.syllable;
    word.textContent = L.tuneWord(at.cents) + (at.inTune ? "" : " · " + (at.cents > 0 ? "+" : "") + at.cents + "¢");
    box.classList.add("is-sounding");
    box.classList.toggle("in-tune", at.inTune);
    needle.hidden = false;
    needle.style.bottom = Math.max(0, Math.min(100, (place.at / 12) * 100)) + "%";
    ladder.querySelectorAll("li").forEach(function (li) {
      li.classList.toggle("is-on", Math.abs(Number(li.getAttribute("data-step")) - place.at) < 0.5);
    });
  }

  function frame() {
    if (!mic) return;
    mic.analyser.getFloatTimeDomainData(mic.buf);
    var r = P.detectPitch(mic.buf, mic.audio.sampleRate);
    var raw = r && r.clarity >= MIN_CLARITY ? 69 + 12 * Math.log2(r.freq / 440) : null;
    var midi = smoother.push(raw);
    var t = performance.now();
    var got = tracker.push(raw == null ? null : midi, t);
    if (doh.pc == null) {
      var s = L.sungDoh(tracker.notes);
      if (s) {
        doh = { pc: s.pc, tuning: s.tuning, sung: true, index: s.index };
        keySel.value = String(s.pc);
        track("Live solfa: doh sung", L.dohName(s.pc));
        prompt(); got.changed = true;
      }
    }
    if (got.changed) { wrote++; redrawLine(); }
    showNow(raw == null ? null : midi);
    mic.raf = requestAnimationFrame(frame);
  }

  function begin() {
    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) { say.textContent = "This browser can't use the microphone. Try Chrome or Safari."; return; }
    start.disabled = true; start.textContent = "Starting…";
    navigator.mediaDevices.getUserMedia({ audio: { channelCount: 1, echoCancellation: false, noiseSuppression: false, autoGainControl: true } }).then(function (stream) {
      var AC = window.AudioContext || window.webkitAudioContext, audio = new AC();
      var src = audio.createMediaStreamSource(stream), an = audio.createAnalyser();
      an.fftSize = 2048; src.connect(an);
      mic = { stream: stream, audio: audio, analyser: an, buf: new Float32Array(an.fftSize), raf: 0 };
      started = Date.now(); wrote = 0;
      box.classList.add("is-live");
      start.disabled = false; start.textContent = "Stop";
      track("Live solfa: started");
      prompt();
      mic.raf = requestAnimationFrame(frame);
    }, function (err) {
      start.disabled = false; start.textContent = "Start";
      say.textContent = err && err.name === "NotAllowedError"
        ? "The microphone is blocked. Allow it in your browser's site settings, then press Start."
        : "The microphone didn't start. Check that no other app is using it, then try again.";
    });
  }
  function end() {
    if (!mic) return;
    cancelAnimationFrame(mic.raf);
    mic.stream.getTracks().forEach(function (t) { t.stop(); });
    try { mic.audio.close(); } catch (e) { /* closed already */ }
    track("Live solfa: stopped", "notes=" + wrote + ";seconds=" + Math.round((Date.now() - started) / 1000));
    mic = null; smoother.reset();
    box.classList.remove("is-live", "is-sounding", "in-tune");
    start.textContent = "Start";
    showNow(null); prompt();
  }

  start.addEventListener("click", function () { mic ? end() : begin(); });
  $("live-clear").addEventListener("click", function () {
    // A doh that was sung goes with the line it began; a chosen one stays.
    var wasSung = doh.sung;
    tracker.clear();
    if (wasSung) { doh = { pc: null, tuning: 0, sung: false }; keySel.value = "sing"; }
    redrawLine(); prompt();
  });
  $("live-copy").addEventListener("click", function () {
    var text = line.textContent.trim();
    if (!text) return;
    var full = "Doh is " + L.dohName(doh.pc) + "\n" + text;
    var btn = $("live-copy");
    (navigator.clipboard ? navigator.clipboard.writeText(full) : Promise.reject()).then(function () {
      btn.textContent = "Copied"; track("Live solfa: copied");
      setTimeout(function () { btn.textContent = "Copy"; }, 1500);
    }, function () { /* the line stays on screen to select */ });
  });
  document.addEventListener("visibilitychange", function () { if (document.hidden) end(); });
  prompt();
})();
