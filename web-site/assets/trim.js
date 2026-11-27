/* Pro's Trim, the view (loaded on first open by app.js openTrim; the rules are assets/trim-window.js): the recording
 * this tab sent, drawn as its waveform with two handles for the clean part, played back, and sent again with only
 * that part read ("Transcribe this part"). Nothing leaves the browser until then. Exposes window.NfTrimView.
 */
(function () {
  "use strict";
  var T = window.NfTrimWindow;
  var BARS = 120;

  function el(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  }
  function button(cls, text) { var b = el("button", cls, text); b.type = "button"; return b; }

  var live = null; // the view on screen: its audio and timers, stopped by leave()

  function leave() {
    if (!live) return;
    live.stop();
    live = null;
  }

  /** The take is gone (another tab, a reload, a sheet from the library): said plainly, with the two ways to send it again. */
  function gone(root, opts) {
    var box = el("div", "trim-gone");
    box.appendChild(el("p", "trim-lead", "This recording isn’t on this browser any more, so it can’t be trimmed here. Trim works on a recording you made or uploaded in this tab."));
    box.appendChild(el("p", "trim-lead", "Record it again, or upload the file, and pick the clean part once it’s transcribed."));
    var row = el("div", "trim-row");
    var rec = button("btn btn-primary", "Record again"), up = button("btn btn-ghost", "Upload a file");
    rec.addEventListener("click", function () { opts.again("record"); });
    up.addEventListener("click", function () { opts.again("upload"); });
    row.appendChild(rec); row.appendChild(up);
    box.appendChild(row);
    root.appendChild(box);
  }

  /**
   * Draws the view into `root`. opts: take ({blob, name, song}) or null, send(win) → Promise (rejects with a sentence),
   * again("record"|"upload"), track(name).
   */
  function mount(root, opts) {
    leave();
    root.innerHTML = "";
    if (!opts.take || !opts.take.blob) { gone(root, opts); return; }
    var take = opts.take;
    var state = { duration: 0, win: null, buffer: null, peaks: [], ctx: null, node: null, media: null, url: null, raf: 0, playFrom: 0, startedAt: 0, playing: false };

    root.appendChild(el("p", "trim-lead", "Drag the two handles to the clean part of your recording, play it to check, then transcribe just that part."));
    var frame = el("div", "trim-frame");
    var canvas = el("canvas", "trim-wave"); canvas.setAttribute("aria-hidden", "true");
    var shadeL = el("div", "trim-shade trim-shade-l"), shadeR = el("div", "trim-shade trim-shade-r");
    var head = el("div", "trim-head hidden");
    var hStart = button("trim-handle trim-handle-start"), hEnd = button("trim-handle trim-handle-end");
    [[hStart, "Start of the part"], [hEnd, "End of the part"]].forEach(function (p) {
      p[0].setAttribute("role", "slider"); p[0].setAttribute("aria-label", p[1]); p[0].setAttribute("aria-valuemin", "0");
      p[0].appendChild(el("span", "trim-grip"));
    });
    [canvas, shadeL, shadeR, head, hStart, hEnd].forEach(function (x) { frame.appendChild(x); });
    var loading = el("p", "trim-loading small muted", "Reading your recording…");
    root.appendChild(frame);
    root.appendChild(loading);
    var said = el("p", "trim-label"); said.setAttribute("aria-live", "polite");
    root.appendChild(said);
    var row = el("div", "trim-row");
    var play = button("btn btn-ghost", "Play the part"), send = button("btn btn-primary", "Transcribe this part");
    play.disabled = send.disabled = true;
    row.appendChild(play); row.appendChild(send);
    root.appendChild(row);
    var note = el("p", "trim-note small muted", take.song
      ? "A new transcription of just this part. A song uses one of your song credits; the sheet you have stays in your library."
      : "A new transcription of just this part. The sheet you have stays in your library.");
    root.appendChild(note);
    var problem = el("p", "trim-problem hidden"); problem.setAttribute("role", "alert");
    root.appendChild(problem);

    function pct(sec) { return state.duration > 0 ? (sec / state.duration) * 100 : 0; }
    function render() {
      var w = state.win;
      if (!w) return;
      hStart.style.left = pct(w.start) + "%"; hEnd.style.left = pct(w.end) + "%";
      shadeL.style.width = pct(w.start) + "%"; shadeR.style.left = pct(w.end) + "%";
      hStart.setAttribute("aria-valuemax", String(Math.round(state.duration))); hEnd.setAttribute("aria-valuemax", String(Math.round(state.duration)));
      hStart.setAttribute("aria-valuenow", String(w.start)); hEnd.setAttribute("aria-valuenow", String(w.end));
      hStart.setAttribute("aria-valuetext", T.clock(w.start)); hEnd.setAttribute("aria-valuetext", T.clock(w.end));
      var whole = T.isWhole(w, state.duration), why = T.problem(w, state.duration);
      said.textContent = T.label(w) + (whole ? " · all of it" : "");
      send.disabled = whole || !!why || !!state.sending;
      drawWave();
    }
    function drawWave() {
      var dpr = window.devicePixelRatio || 1, cw = frame.clientWidth || 300, ch = frame.clientHeight || 96;
      if (canvas.width !== Math.round(cw * dpr)) { canvas.width = Math.round(cw * dpr); canvas.height = Math.round(ch * dpr); }
      var g = canvas.getContext("2d"); if (!g) return;
      g.setTransform(dpr, 0, 0, dpr, 0, 0);
      g.clearRect(0, 0, cw, ch);
      var css = getComputedStyle(frame), on = css.getPropertyValue("--trim-on").trim() || "#2563eb", off = css.getPropertyValue("--trim-off").trim() || "#94a3b8";
      var n = state.peaks.length || BARS, step = cw / n, w = state.win;
      for (var i = 0; i < n; i++) {
        var p = state.peaks.length ? state.peaks[i] : 0.15, x = i * step, h = Math.max(2, p * (ch - 16));
        var t = state.duration * (i + 0.5) / n;
        g.fillStyle = w && t >= w.start && t <= w.end ? on : off;
        g.fillRect(x + step * 0.2, (ch - h) / 2, Math.max(1, step * 0.6), h);
      }
    }

    // ── Dragging: the handle nearest the finger moves; the keyboard moves a focused one by 0.1 s (shift: 1 s) ──
    var dragging = null;
    function timeAt(clientX) {
      var r = frame.getBoundingClientRect();
      return state.duration * Math.min(1, Math.max(0, (clientX - r.left) / (r.width || 1)));
    }
    function moveTo(which, t) {
      stopPlay();
      state.win = which === "start" ? T.moveStart(state.win, t, state.duration) : T.moveEnd(state.win, t, state.duration);
      hide(problem);
      render();
    }
    frame.addEventListener("pointerdown", function (e) {
      if (!state.win) return;
      var t = timeAt(e.clientX);
      dragging = e.target === hStart || e.target.parentNode === hStart ? "start"
        : e.target === hEnd || e.target.parentNode === hEnd ? "end"
        : Math.abs(t - state.win.start) <= Math.abs(t - state.win.end) ? "start" : "end";
      try { frame.setPointerCapture(e.pointerId); } catch (x) { /* an old browser: the drag still follows */ }
      moveTo(dragging, t);
      (dragging === "start" ? hStart : hEnd).focus({ preventScroll: true });
      e.preventDefault();
    });
    frame.addEventListener("pointermove", function (e) { if (dragging) moveTo(dragging, timeAt(e.clientX)); });
    function endDrag() { if (dragging) { dragging = null; opts.track("Trim: moved a handle"); } }
    frame.addEventListener("pointerup", endDrag);
    frame.addEventListener("pointercancel", endDrag);
    [[hStart, "start"], [hEnd, "end"]].forEach(function (p) {
      p[0].addEventListener("keydown", function (e) {
        var by = e.key === "ArrowLeft" || e.key === "ArrowDown" ? -1 : e.key === "ArrowRight" || e.key === "ArrowUp" ? 1 : 0;
        if (!by || !state.win) return;
        e.preventDefault();
        moveTo(p[1], state.win[p[1]] + by * (e.shiftKey ? 1 : 0.1));
      });
    });

    // ── Playing the part ──
    function stopPlay() {
      if (!state.playing) return;
      state.playing = false;
      cancelAnimationFrame(state.raf);
      if (state.node) { try { state.node.onended = null; state.node.stop(); } catch (x) { /* already stopped */ } state.node = null; }
      if (state.media) state.media.pause();
      head.classList.add("hidden");
      play.textContent = "Play the part";
    }
    function tick() {
      if (!state.playing) return;
      var at = state.media ? state.media.currentTime : state.playFrom + (state.ctx.currentTime - state.startedAt);
      if (at >= state.win.end) { stopPlay(); return; }
      head.style.left = pct(at) + "%";
      state.raf = requestAnimationFrame(tick);
    }
    play.addEventListener("click", function () {
      if (state.playing) { stopPlay(); return; }
      var w = state.win;
      state.playing = true; play.textContent = "Stop";
      head.classList.remove("hidden");
      if (state.buffer) {
        if (state.ctx.state === "suspended") state.ctx.resume();
        var node = state.ctx.createBufferSource();
        node.buffer = state.buffer; node.connect(state.ctx.destination);
        node.onended = function () { if (state.node === node) stopPlay(); };
        state.node = node; state.playFrom = w.start; state.startedAt = state.ctx.currentTime;
        node.start(0, w.start, w.end - w.start);
      } else {
        state.media.currentTime = w.start;
        state.media.play().catch(stopPlay);
      }
      state.raf = requestAnimationFrame(tick);
      opts.track("Trim: played the part");
    });

    send.addEventListener("click", function () {
      var why = T.problem(state.win, state.duration);
      if (why) { problem.textContent = why; show(problem); return; }
      stopPlay();
      state.sending = true; send.disabled = true; send.textContent = "Sending…";
      opts.send(state.win).then(function () {
        state.sending = false;
      }, function (message) {
        state.sending = false; send.textContent = "Transcribe this part";
        problem.textContent = message || "Couldn’t send it. Check your connection and try again.";
        show(problem); render();
      });
    });

    function show(x) { x.classList.remove("hidden"); }
    function hide(x) { x.classList.add("hidden"); }
    function ready(duration) {
      if (!(duration > 0) || !isFinite(duration)) { loading.textContent = "This recording couldn’t be read in the browser."; return; }
      state.duration = duration;
      state.win = T.wholeWindow(duration);
      hide(loading);
      play.disabled = false;
      render();
    }

    // ── Reading it: Web Audio draws the waveform; a browser that cannot decode the file plays it from an <audio> ──
    var Ctx = window.AudioContext || window.webkitAudioContext;
    function fallback() {
      state.url = URL.createObjectURL(take.blob);
      state.media = new Audio(state.url);
      state.media.preload = "metadata";
      state.media.addEventListener("loadedmetadata", function () { ready(state.media.duration); }, { once: true });
      state.media.addEventListener("error", function () { loading.textContent = "This recording couldn’t be read in the browser."; }, { once: true });
    }
    if (Ctx && take.blob.arrayBuffer) {
      state.ctx = new Ctx();
      take.blob.arrayBuffer().then(function (bytes) {
        return new Promise(function (resolve, reject) {
          var p = state.ctx.decodeAudioData(bytes, resolve, reject);
          if (p && p.then) p.then(resolve, reject);
        });
      }).then(function (buffer) {
        if (live !== view) return;
        state.buffer = buffer;
        var data = buffer.getChannelData(0);
        if (buffer.numberOfChannels > 1) {
          var other = buffer.getChannelData(1), mixed = new Float32Array(data.length);
          for (var i = 0; i < data.length; i++) mixed[i] = (data[i] + other[i]) / 2;
          data = mixed;
        }
        state.peaks = T.peaks(data, BARS);
        ready(buffer.duration);
      }).catch(function () { if (live === view) fallback(); });
    } else fallback();

    var onResize = function () { drawWave(); };
    window.addEventListener("resize", onResize);
    var view = {
      stop: function () {
        stopPlay();
        window.removeEventListener("resize", onResize);
        if (state.ctx && state.ctx.close) state.ctx.close().catch(function () {});
        if (state.url) URL.revokeObjectURL(state.url);
      }
    };
    live = view;
    drawWave();
  }

  window.NfTrimView = { mount: mount, leave: leave };
})();
