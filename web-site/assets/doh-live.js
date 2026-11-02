/* Doh, alive, in the web app's Practice (the Playful buddy in the drill card): plays assets/doh-moves.js on his own
 * pictures (practice-art/doh-<pose>.svg and its blink twin) and the effect pieces around him, every frame while he is
 * on screen and moving. The phone's components/practice/LiveDoh.tsx does the same from lib/dohMoves.ts.
 *
 *   var doh = NfDohLive.make({ size: 92, art: function (name) { return url; }, costume: fn|null, sing: fn|null });
 *   box.appendChild(doh.el);
 *   doh.mood("cheer", "Hooray!")   // the buddy's mood (practice-track.js), as a move: hello, celebrate, sing, think…
 *   doh.destroy()
 *
 * He reacts: a tap squishes him (and he sings his note, "doh", with the app's sounds on), three quick taps and he sings
 * d m s d'; he leans a little toward a pointer near him. He keeps to the craft's manners: one Doh on screen (the view
 * decides), the big moves only for real wins (the view's moods), idle breathing and blinks only for 30 s after the last
 * thing that happened, nothing at all while he is off screen or the tab is hidden, and with Reduce Motion only his
 * pose changes (a tap still sings). Exposes window.NfDohLive.
 */
(function () {
  "use strict";

  var D = window.NfDohMoves;
  /** Each effect piece's width on his 200 box, before its own scale. */
  var BASE = { "fx-bubble": 72, "fx-heart": 30, "fx-z": 30, "fx-note": 26, "confetti-sparkle": 26 };
  var FX_POOL = 18;
  var seeds = 0;

  function reduced() {
    try { return window.matchMedia("(prefers-reduced-motion: reduce)").matches; } catch (e) { return false; }
  }

  function make(opts) {
    var size = opts.size || 92, k = size / 200, art = opts.art, seed = ++seeds;
    var el = document.createElement("button");
    el.type = "button";
    el.className = "dl-doh";
    el.style.width = size + "px"; el.style.height = size + "px";
    var fig = document.createElement("span"); fig.className = "dl-fig";
    var pic = new Image(), shut = new Image();
    [pic, shut].forEach(function (img) { img.alt = ""; img.draggable = false; img.decoding = "async"; img.width = size; img.height = size; });
    shut.className = "dl-shut";
    fig.appendChild(pic); fig.appendChild(shut);
    var cap = opts.costume ? opts.costume() : null;
    if (cap) fig.appendChild(cap.el);
    var fx = document.createElement("span"); fx.className = "dl-fx"; fx.setAttribute("aria-hidden", "true");
    var pool = [];
    for (var i = 0; i < FX_POOL; i++) { var p = new Image(); p.alt = ""; p.draggable = false; p.className = "dl-piece"; fx.appendChild(p); pool.push(p); }
    el.appendChild(fig); el.appendChild(fx);

    var state = { mood: null, move: "idle", pose: "wave", restPose: "wave", start: 0, born: now(), active: now(), poke: null, taps: [], back: null };
    var frame = 0, seen = true, lean = 0, leanTo = 0, shownPose = "", shownBlink = false;

    function now() { return performance.now() / 1000; }
    function setPose(pose, blink) {
      if (pose !== shownPose) {
        shownPose = pose;
        pic.src = art("doh-" + pose);
        if (D.BLINKS.indexOf(pose) >= 0) shut.src = art("doh-" + pose + "-blink");
        if (cap) cap.pose("doh-" + pose);
      }
      if (blink !== shownBlink) { shownBlink = blink; shut.style.visibility = blink ? "visible" : "hidden"; }
    }

    /** Go into a move; one-shots come back to rest (idle in the rest pose) by themselves. */
    function play(move, restPose) {
      state.move = move; state.start = now(); state.active = state.start;
      if (restPose) state.restPose = restPose;
      wake();
    }

    function draw() {
      frame = 0;
      var t = now(), age = t - state.start;
      if (D.finished(state.move, age)) { state.move = "idle"; state.start = t; state.pose = state.restPose; age = 0; }
      var resting = t - state.active > D.IDLE_FOR;
      var pokeAge = state.poke == null ? null : t - state.poke;
      var still = reduced();
      var f = D.sample(resting || still ? "idle" : state.move, resting || still ? 0 : age,
        { pose: state.pose, poke: still ? null : pokeAge, since: resting || still ? null : t - state.born, seed: seed });
      if (still || resting) f.pose = D.MOVES[state.move].pose || state.pose;
      if (f.pose !== state.pose && !D.finished(state.move, age)) state.pose = f.pose;
      setPose(f.pose, f.blink);
      lean += (leanTo - lean) * 0.15;
      fig.style.transform = still ? "" : "translateY(" + (f.ty * k).toFixed(2) + "px) rotate(" + (f.rot + lean).toFixed(2) + "deg) scale(" + f.sx.toFixed(4) + "," + f.sy.toFixed(4) + ")";
      var pieces = still || resting ? [] : D.effects(state.move, age);
      for (var i = 0; i < pool.length; i++) {
        var img = pool[i], q = pieces[i];
        if (!q) { if (img.style.visibility !== "hidden") img.style.visibility = "hidden"; continue; }
        var w = (BASE[q.art] || 22) * k;
        if (img.dataset.art !== q.art) { img.dataset.art = q.art; img.src = art(q.art); }
        img.style.width = w + "px";
        img.style.transform = "translate(" + (q.x * k - w / 2).toFixed(1) + "px," + (q.y * k - w / 2).toFixed(1) + "px) rotate(" + q.r.toFixed(1) + "deg) scale(" + Math.max(0, q.s).toFixed(3) + ")";
        img.style.opacity = String(Math.max(0, Math.min(1, q.o)).toFixed(3));
        img.style.visibility = "visible";
      }
      // Keep moving while something is: a move, a poke, a lean settling, or the idle breath for its 30 s.
      var moving = !still && (!resting || (pokeAge != null && pokeAge < D.POKE.dur) || Math.abs(leanTo - lean) > 0.05);
      if (moving && seen && el.isConnected && !document.hidden) frame = requestAnimationFrame(draw);
    }
    function wake() { if (!frame) frame = requestAnimationFrame(draw); }

    // ── Taps: a squish and his note; three quick ones, a song ────────────────
    el.addEventListener("click", function () {
      var ms = Date.now(), reaction = D.tapReaction(state.taps, ms);
      state.taps = state.taps.filter(function (x) { return ms - x <= D.SING_WITHIN_MS; }).concat(ms);
      state.poke = now(); state.active = state.poke;
      if (reaction === "sing") {
        state.taps = [];
        var before = { move: D.moveForMood(state.mood).move, pose: state.restPose };
        play("sing");
        if (opts.sing) opts.sing(D.SING_TUNE);
        clearTimeout(state.back);
        state.back = setTimeout(function () {
          // Back to his mood's rest (a loop picks up again; a one-shot is not played twice).
          var m = D.MOVES[before.move];
          play(m.loopFrom == null ? "idle" : before.move, before.pose);
          if (m.loopFrom == null) state.pose = before.pose;
        }, D.SING_FOR * 1000);
      } else {
        if (opts.sing) opts.sing(D.CHIRP);
        wake();
      }
    });

    // ── A pointer near him: he leans toward it ───────────────────────────────
    function onMove(e) {
      if (reduced() || !el.isConnected) return;
      var r = el.getBoundingClientRect(), cx = r.left + r.width / 2, cy = r.top + r.height / 2;
      var dx = e.clientX - cx, dy = e.clientY - cy, near = Math.hypot(dx, dy) < size * 3;
      var to = near ? Math.max(-1, Math.min(1, dx / (size * 2))) * 5 : 0;
      if (Math.abs(to - leanTo) > 0.3) { leanTo = to; if (near) state.active = now(); wake(); }
    }
    window.addEventListener("pointermove", onMove, { passive: true });
    function onVisible() { if (!document.hidden) wake(); }
    document.addEventListener("visibilitychange", onVisible);
    var io = "IntersectionObserver" in window ? new IntersectionObserver(function (entries) {
      seen = entries[entries.length - 1].isIntersecting;
      if (seen) wake();
    }) : null;
    if (io) io.observe(el);

    return {
      el: el,
      /** The buddy's mood, as a move: only a change moves him (each render hands in the same mood again). */
      mood: function (mood, line) {
        if (line) el.setAttribute("aria-label", "Doh, your practice buddy, says: " + line + " Tap him to hear him sing.");
        if (mood === state.mood) return;
        state.mood = mood;
        var x = D.moveForMood(mood);
        clearTimeout(state.back);
        if (shownPose === "") { state.pose = x.pose; setPose(x.pose, false); }
        play(x.move, x.pose);
      },
      destroy: function () {
        if (frame) cancelAnimationFrame(frame);
        frame = 0;
        clearTimeout(state.back);
        window.removeEventListener("pointermove", onMove);
        document.removeEventListener("visibilitychange", onVisible);
        if (io) io.disconnect();
      },
    };
  }

  window.NfDohLive = { make: make };
})();
