/* The Christmas carol pack in /app (?view=carols): every carol's soprano, alto, tenor and bass, in the choir's key, to
 * play here or save as a rehearsal track and send to the singers on WhatsApp. Loaded the first time the view opens.
 *
 * GET /api/carols lists the carols and the caller's access (guest, free, owned, pro); GET /api/carols/{slug} hands a carol's
 * parts to an account with the pack or Pro, and the free carol (Silent Night) to anyone. A free account buys the pack at
 * GET /api/billing/plans/carols through app.js's own checkout (ctx.buyPack), on the website only.
 *
 * The sound is the rehearsal piano's (assets/choir.js): played live on an AudioContext, or rendered on an
 * OfflineAudioContext and saved as Ogg Opus through the browser's own encoder (WebCodecs), WAV where it has none
 * (assets/carol-tracks.js has the rules and the file formats). Nothing is uploaded: a track is made on this device.
 *
 * ctx: { request, track, choir, money, buyPack(plan, btn, say), upgrade(), signUp(), guest() }
 */
(function () {
  "use strict";
  var T = window.NfCarolTracks;
  var RENDER_RATE = 24000, OPUS_BITRATE = 32000, CLICK_GAIN = 0.22;
  var ctx = null, root = null, list = null, plan = null, carol = null, epoch = 0;
  var choice = { shift: 0, set: "satb", speed: 1 };
  var live = null; // { audio, trackId, timer }
  var made = new Map(); // a rendered file per carol, key, voices, speed and track

  function el(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  }
  function icon(name, cls) {
    var ns = "http://www.w3.org/2000/svg", svg = document.createElementNS(ns, "svg"), use = document.createElementNS(ns, "use");
    svg.setAttribute("class", "ic" + (cls ? " " + cls : "")); svg.setAttribute("aria-hidden", "true");
    use.setAttribute("href", "/assets/icons.svg#i-" + name); svg.appendChild(use);
    return svg;
  }
  function button(cls, iconName, text, onClick) {
    var b = el("button", cls); b.type = "button";
    if (iconName) b.appendChild(icon(iconName));
    if (text) b.appendChild(el("span", null, text));
    if (onClick) b.addEventListener("click", onClick);
    return b;
  }
  function clear() { while (root.firstChild) root.removeChild(root.firstChild); }

  // ── The banner: the season's welcome, in pine, with the access it gives ─
  function banner(sub) {
    var b = el("section", "cv-banner");
    b.setAttribute("aria-labelledby", "cv-title");
    var flakes = el("div", "cv-flakes"); flakes.setAttribute("aria-hidden", "true");
    for (var i = 0; i < 9; i++) { var f = el("span", "cv-flake"); f.style.setProperty("--i", String(i)); f.appendChild(icon("snowflake")); flakes.appendChild(f); }
    b.appendChild(flakes);
    var k = el("p", "cv-kicker"); k.appendChild(icon("snowflake")); k.appendChild(el("span", null, "Christmas carol pack"));
    b.appendChild(k);
    var h = el("h2", "cv-title", "Every part, in your choir's key"); h.id = "cv-title";
    b.appendChild(h);
    b.appendChild(el("p", "cv-sub", sub));
    return b;
  }

  // ── The list ─────────────────────────────────────────────────────────────
  function renderList() {
    clear();
    var count = list.carols.length;
    root.appendChild(banner(count + " carols with soprano, alto, tenor and bass in Tonic Solfa. Play them here, or send each singer their part on WhatsApp."));
    root.appendChild(accessCard());
    var ul = el("ul", "cv-list"); ul.setAttribute("aria-label", "Carols");
    list.carols.forEach(function (c) {
      var li = el("li");
      var b = el("button", "cv-row" + (c.open ? "" : " is-locked")); b.type = "button";
      var text = el("span", "cv-row-text");
      text.appendChild(el("span", "cv-row-title", c.title));
      text.appendChild(el("span", "cv-row-line", c.firstLine));
      b.appendChild(text);
      var meta = el("span", "cv-row-meta");
      if (c.free) meta.appendChild(el("span", "cv-chip cv-chip-free", "Free"));
      meta.appendChild(el("span", "cv-row-key", T.dohOf(c.key)));
      meta.appendChild(icon(c.open ? "chev" : "lock", "cv-row-go"));
      b.appendChild(meta);
      b.setAttribute("aria-label", c.title + (c.free ? ", free" : "") + (c.open ? "" : ", locked") + ". " + T.dohOf(c.key));
      b.addEventListener("click", function () { c.open ? openCarol(c) : locked(c); });
      li.appendChild(b); ul.appendChild(li);
    });
    root.appendChild(ul);
    var fine = el("p", "cv-fine", "Tunes in the public domain, parts written by NoteFusion. Tracks are made on your device; nothing you play is uploaded.");
    root.appendChild(fine);
  }

  function accessCard() {
    var card = el("div", "cv-access");
    if (list.access === "pro" || list.access === "owned") {
      card.classList.add("is-yours");
      card.appendChild(icon("check"));
      card.appendChild(el("p", null, list.access === "pro" ? "Every carol is included with your Pro plan." : "Every carol is yours. Merry Christmas!"));
      return card;
    }
    if (list.access === "guest") {
      card.appendChild(el("p", "cv-access-lead", "Silent Night is free to rehearse. Sign up to keep its tracks and see the rest."));
      card.appendChild(button("btn btn-primary", "user", "Sign up free", function () { ctx.track("Carols: sign up"); ctx.signUp(); }));
      return card;
    }
    card.appendChild(el("p", "cv-access-lead", "Silent Night is free. Get every carol's part tracks for your choir, yours to keep."));
    var row = el("div", "cv-access-actions");
    var buy = button("btn btn-primary", "snowflake", plan ? "Get all " + list.carols.length + " carols · " + ctx.money(plan) : "Get all " + list.carols.length + " carols", function () { buyPack(buy); });
    row.appendChild(buy);
    row.appendChild(button("btn btn-ghost", "crown", "Or go Pro", function () { ctx.track("Carols: Pro instead"); ctx.upgrade(); }));
    card.appendChild(row);
    var said = el("p", "cv-access-said"); said.setAttribute("aria-live", "polite"); said.hidden = true;
    card.appendChild(said);
    card._say = function (text) { said.textContent = text; said.hidden = !text; };
    return card;
  }
  function buyPack(btn) {
    if (!plan) { ctx.upgrade(); return; }
    ctx.track("Carols: buy pack", plan.code);
    var card = btn.closest(".cv-access");
    ctx.buyPack(plan, btn, function (text) { if (card && card._say) card._say(text); });
  }
  function locked(c) {
    ctx.track("Carols: tapped locked", c.slug);
    if (list.access === "guest") { ctx.signUp(); return; }
    var card = root.querySelector(".cv-access");
    if (card) {
      card.classList.remove("is-nudged"); void card.offsetWidth; card.classList.add("is-nudged");
      card.scrollIntoView({ behavior: "smooth", block: "center" });
      if (card._say) card._say(c.title + " comes with the carol pack or Pro.");
    }
  }

  // ── One carol ────────────────────────────────────────────────────────────
  function openCarol(summary) {
    stop();
    var at = ++epoch;
    clear();
    root.appendChild(el("p", "cv-loading", "Opening " + summary.title + "…"));
    ctx.request("/api/carols/" + encodeURIComponent(summary.slug)).then(function (c) {
      if (at !== epoch) return;
      carol = c; choice.shift = 0;
      ctx.track("Carols: opened", c.slug);
      renderCarol();
    }, function (err) {
      if (at !== epoch) return;
      if (err && err.code === "CAROL_PACK_REQUIRED") { renderList(); locked(summary); return; }
      clear();
      root.appendChild(el("p", "cv-error", "That carol didn't open. Check your connection and try again."));
      root.appendChild(button("btn btn-ghost", "back", "All carols", renderList));
    });
  }

  function key() { return T.keyName(carol.key, choice.shift); }

  function renderCarol() {
    clear();
    var back = button("cv-back", "back", "All carols", function () { stop(); carol = null; renderList(); });
    root.appendChild(back);
    var head = banner(carol.credit);
    head.querySelector(".cv-title").textContent = carol.title;
    root.appendChild(head);

    // Key, voices and speed.
    var controls = el("div", "cv-controls");
    var keyWrap = el("label", "cv-field");
    keyWrap.appendChild(el("span", "cv-field-label", "Your choir's key"));
    var sel = el("select", "cv-select");
    T.keyOptions(carol.key).forEach(function (o) {
      var opt = el("option", null, T.dohOf(o.key).replace("Doh is ", "Doh ") + " · " + o.key + (o.shift === 0 ? " (book)" : ""));
      opt.value = String(o.shift); if (o.shift === choice.shift) opt.selected = true;
      sel.appendChild(opt);
    });
    sel.addEventListener("change", function () { choice.shift = Number(sel.value) || 0; stop(); ctx.track("Carols: key", key()); renderTracks(); renderSolfa(); });
    keyWrap.appendChild(sel);
    controls.appendChild(keyWrap);
    controls.appendChild(segmented("Voices", [["satb", "Four (SATB)"], ["sat", "Three (SAT)"]], choice.set, function (v) { choice.set = v; stop(); renderTracks(); renderSolfa(); }));
    controls.appendChild(segmented("Speed", [["1", "As written"], ["0.75", "Slower"]], String(choice.speed), function (v) { choice.speed = Number(v); stop(); renderTracks(); }));
    root.appendChild(controls);

    var tracks = el("section", "cv-tracks"); tracks.setAttribute("aria-label", "Rehearsal tracks"); tracks.id = "cv-tracks";
    root.appendChild(tracks);
    var solfa = el("details", "cv-solfa"); solfa.id = "cv-solfa";
    root.appendChild(solfa);
    renderTracks(); renderSolfa();
  }

  function segmented(labelText, options, value, onChange) {
    var wrap = el("div", "cv-field");
    wrap.appendChild(el("span", "cv-field-label", labelText));
    var seg = el("div", "cv-seg"); seg.setAttribute("role", "radiogroup"); seg.setAttribute("aria-label", labelText);
    options.forEach(function (o) {
      var b = el("button", null, o[1]); b.type = "button"; b.setAttribute("role", "radio");
      b.setAttribute("aria-checked", String(o[0] === value));
      b.addEventListener("click", function () {
        seg.querySelectorAll("button").forEach(function (x) { x.setAttribute("aria-checked", String(x === b)); });
        onChange(o[0]);
      });
      seg.appendChild(b);
    });
    wrap.appendChild(seg);
    return wrap;
  }

  function renderTracks() {
    var box = document.getElementById("cv-tracks");
    if (!box) return;
    while (box.firstChild) box.removeChild(box.firstChild);
    var top = el("div", "cv-tracks-head");
    top.appendChild(el("h3", null, "Rehearsal tracks"));
    top.appendChild(el("span", "cv-doh", T.dohOf(key())));
    box.appendChild(top);
    var canSend = !!(navigator.canShare && navigator.share && typeof File !== "undefined");
    T.tracksFor(choice.set).forEach(function (track) {
      var row = el("div", "cv-track" + (track.focus ? "" : " is-all"));
      row.dataset.track = track.id;
      var play = button("cv-play", "play", null, function () { toggle(track, play); });
      play.setAttribute("aria-label", "Play " + track.label);
      row.appendChild(play);
      var name = el("span", "cv-track-name", track.label);
      row.appendChild(name);
      var actions = el("span", "cv-track-actions");
      if (canSend) actions.appendChild(button("btn btn-ghost btn-sm cv-send", "share", "Send", function (e) { deliver(track, e.currentTarget, true); }));
      actions.appendChild(button("btn btn-ghost btn-sm cv-save", "download", "Save", function (e) { deliver(track, e.currentTarget, false); }));
      row.appendChild(actions);
      box.appendChild(row);
    });
    box.appendChild(el("p", "cv-fine", "Each part is loud with the others soft beside it, after a bar of clicks. Send puts the file straight into WhatsApp or anywhere your phone shares to."));
  }

  function renderSolfa() {
    var box = document.getElementById("cv-solfa");
    if (!box || !ctx.choir) return;
    while (box.firstChild) box.removeChild(box.firstChild);
    box.appendChild(el("summary", null, "See every part in Tonic Solfa"));
    var C = ctx.choir, k = key();
    var soprano = T.notesOf(carol.parts.soprano, choice.shift);
    T.voicesOf(choice.set).forEach(function (v) {
      var labelled = C.label(T.notesOf(carol.parts[v], choice.shift), k, soprano);
      var lines = C.renderLines(labelled, T.dohOf(k) + " · " + T.VOICE_NAMES[v], carol.time);
      var block = el("div", "cv-solfa-part");
      block.appendChild(el("h4", null, T.VOICE_NAMES[v]));
      block.appendChild(el("pre", "cv-solfa-lines", lines.slice(1).join("\n")));
      box.appendChild(block);
    });
  }

  // ── Sound ────────────────────────────────────────────────────────────────
  /** Every note of a track and its count-in onto `audio` (live or offline), into `out`. */
  function schedule(audio, out, track, offset) {
    var C = ctx.choir, clock = T.timeline(carol, choice.set, choice.speed), gains = T.gainsFor(track, choice.set);
    T.voicesOf(choice.set).forEach(function (v) {
      T.notesOf(carol.parts[v], choice.shift).forEach(function (n) {
        C.pianoNote(audio, out, n.pitchMidi, n.durBeats * clock.secPerBeat, offset + clock.at(n.startBeat), gains[v] * 0.85);
      });
    });
    clock.clicks.forEach(function (c) {
      var at = offset + clock.at(c.beat), osc = audio.createOscillator(), g = audio.createGain();
      osc.frequency.value = c.accent ? 1760 : 1320;
      g.gain.setValueAtTime(0, at); g.gain.linearRampToValueAtTime(CLICK_GAIN, at + 0.003); g.gain.exponentialRampToValueAtTime(0.0001, at + 0.06);
      osc.connect(g); g.connect(audio.destination); osc.start(at); osc.stop(at + 0.08);
    });
    return clock;
  }

  function toggle(track, btn) {
    if (live && live.trackId === track.id) { stop(); return; }
    stop();
    var AC = window.AudioContext || window.webkitAudioContext;
    if (!AC) return;
    var audio = new AC(), C = ctx.choir;
    live = { audio: audio, trackId: track.id, timer: null, btn: btn };
    setPlaying(btn, true, "Loading…");
    ctx.track("Carols: played", carol.slug + " · " + track.id);
    C.loadPiano(audio).then(function () {
      if (!live || live.audio !== audio) return;
      var clock = schedule(audio, C.createPianoOutput(audio), track, audio.currentTime + 0.1);
      setPlaying(btn, true);
      live.timer = setTimeout(stop, (clock.durationSec + 0.3) * 1000);
    }, function () {
      stop();
      sayInTracks("The piano didn't load. Check your connection and try again.");
    });
  }
  function setPlaying(btn, on, text) {
    if (!btn) return;
    btn.classList.toggle("is-playing", on);
    while (btn.firstChild) btn.removeChild(btn.firstChild);
    btn.appendChild(icon(on ? "stop" : "play"));
    var row = btn.closest(".cv-track");
    if (row) {
      row.classList.toggle("is-playing", on);
      var name = row.querySelector(".cv-track-name");
      var t = T.tracksFor(choice.set).filter(function (x) { return x.id === row.dataset.track; })[0];
      if (name && t) name.textContent = text || t.label;
    }
  }
  function stop() {
    if (!live) return;
    clearTimeout(live.timer);
    try { live.audio.close(); } catch (e) { /* closed already */ }
    setPlaying(live.btn, false);
    live = null;
  }
  function sayInTracks(text) {
    var box = document.getElementById("cv-tracks");
    if (!box) return;
    var p = box.querySelector(".cv-said") || box.appendChild(el("p", "cv-said"));
    p.setAttribute("role", "status"); p.textContent = text;
  }

  /** The track as a file: rendered once, then kept for this carol, key, voices and speed. */
  function makeFile(track) {
    var id = [carol.slug, choice.shift, choice.set, choice.speed, track.id].join("|");
    if (made.has(id)) return Promise.resolve(made.get(id));
    var C = ctx.choir, k = key();
    var frames = Math.ceil(T.timeline(carol, choice.set, choice.speed).durationSec * RENDER_RATE);
    var OAC = window.OfflineAudioContext || window.webkitOfflineAudioContext;
    var audio = new OAC(1, frames, RENDER_RATE);
    return C.loadPiano(audio).then(function () {
      schedule(audio, C.createPianoOutput(audio), track, 0);
      return audio.startRendering();
    }).then(function (buffer) {
      var samples = buffer.getChannelData(0);
      return encodeOpus(samples, RENDER_RATE).then(function (bytes) {
        return { bytes: bytes, type: "audio/ogg", ext: "ogg" };
      }, function () {
        return { bytes: T.wav(samples, RENDER_RATE), type: "audio/wav", ext: "wav" };
      });
    }).then(function (out) {
      var file = new File([out.bytes], T.fileName(carol.title, track, k, out.ext), { type: out.type });
      made.set(id, file);
      if (made.size > 12) made.delete(made.keys().next().value);
      return file;
    });
  }

  /** Ogg Opus from the browser's own encoder (WebCodecs); rejects where there is none, so the caller writes WAV. */
  function encodeOpus(samples, rate) {
    if (typeof AudioEncoder === "undefined" || typeof AudioData === "undefined") return Promise.reject(new Error("no encoder"));
    var config = { codec: "opus", sampleRate: rate, numberOfChannels: 1, bitrate: OPUS_BITRATE };
    return AudioEncoder.isConfigSupported(config).then(function (s) {
      if (!s || !s.supported) throw new Error("opus unsupported");
      return new Promise(function (resolve, reject) {
        var packets = [], frameSamples = 960, preSkip = 312;
        var encoder = new AudioEncoder({
          output: function (chunk, meta) {
            var buf = new Uint8Array(chunk.byteLength); chunk.copyTo(buf); packets.push(buf);
            if (chunk.duration) frameSamples = Math.round(chunk.duration * 48 / 1000);
            var desc = meta && meta.decoderConfig && meta.decoderConfig.description;
            if (desc && desc.byteLength >= 12) {
              var d = new DataView(desc.buffer || desc, desc.byteOffset || 0);
              preSkip = d.getUint16(10, true);
            }
          },
          error: reject
        });
        encoder.configure(config);
        var step = rate; // a second at a time
        for (var i = 0; i < samples.length; i += step) {
          var part = samples.subarray(i, Math.min(samples.length, i + step));
          var data = new AudioData({ format: "f32-planar", sampleRate: rate, numberOfFrames: part.length, numberOfChannels: 1, timestamp: Math.round((i / rate) * 1e6), data: part });
          encoder.encode(data); data.close();
        }
        encoder.flush().then(function () {
          encoder.close();
          resolve(T.oggOpus(packets, { frameSamples: frameSamples, preSkip: preSkip, inputRate: rate, totalSamples: Math.round(samples.length * 48000 / rate) }));
        }, reject);
      });
    });
  }

  function deliver(track, btn, send) {
    stop();
    var was = btn.innerHTML;
    btn.disabled = true; btn.textContent = "Making…";
    var k = key();
    makeFile(track).then(function (file) {
      ctx.track(send ? "Carols: sent track" : "Carols: saved track", carol.slug + " · " + track.id + " · " + file.type);
      if (send && navigator.canShare && navigator.canShare({ files: [file] })) {
        return navigator.share({ files: [file], title: carol.title + " · " + track.label, text: T.shareText(carol.title, track, k) })
          .catch(function (err) { if (err && err.name !== "AbortError") save(file); });
      }
      save(file);
    }).catch(function () {
      sayInTracks("That track couldn't be made on this browser. Try again, or use Chrome.");
    }).then(function () { btn.disabled = false; btn.innerHTML = was; });
  }
  function save(file) {
    var a = document.createElement("a");
    a.href = URL.createObjectURL(file); a.download = file.name;
    document.body.appendChild(a); a.click();
    setTimeout(function () { URL.revokeObjectURL(a.href); a.remove(); }, 1000);
  }

  // ── Open and leave ───────────────────────────────────────────────────────
  function load() {
    var at = ++epoch;
    clear();
    root.appendChild(el("p", "cv-loading", "Opening the carols…"));
    var plans = ctx.guest() ? Promise.resolve([]) : ctx.request("/api/billing/plans/carols").catch(function () { return []; });
    return Promise.all([ctx.request("/api/carols"), plans]).then(function (got) {
      if (at !== epoch) return;
      list = got[0]; plan = (got[1] || [])[0] || null;
      if (carol && list.carols.some(function (c) { return c.slug === carol.slug && c.open; })) renderCarol();
      else { carol = null; renderList(); }
    }, function () {
      if (at !== epoch) return;
      clear();
      root.appendChild(el("p", "cv-error", "The carols didn't load. Check your connection and try again."));
      root.appendChild(button("btn btn-ghost", "restart", "Try again", load));
    });
  }

  window.NfCarolsView = {
    open: function (rootEl, context) { root = rootEl; ctx = context; return load(); },
    /** The pack has just been bought (or Pro has): read the access again, staying on the carol in view. */
    refresh: function () { made.clear(); if (root && ctx) return load(); },
    leave: function () { stop(); epoch++; }
  };
})();
