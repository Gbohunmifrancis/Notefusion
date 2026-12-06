/* The rehearsal kit (Pro), from any sheet in /app: everything a choir needs for Sunday in one place.
 *   - the four parts, written under the tune if the sheet has none yet (the "Four parts" harmoniser);
 *   - a practice track for every voice, that voice loud and the others soft, with a count-in, in the choir's key and at
 *     either speed, played here or sent to WhatsApp (assets/part-audio.js; the carol pack's own tracks);
 *   - the lead sheet: chords over the solfa, the words under it, a line a syllable, in the key as written, sent with
 *     the staff score and the rehearsal track in one message to the choir group (assets/lead-sheet.js);
 *   - the parts PDF: all four voices in solfa, stacked bar by bar as a hymn book prints them (assets/kit-rules.js);
 *   - the choir pack: every track plus the parts PDF in one message to the choir's WhatsApp group (assets/choir-pack.js);
 *   - one choir link: the shared sheet opened on "Learn your part", where each singer picks theirs (assets/sheet.js).
 * Loaded the first time it opens. The rules are assets/kit-rules.js and assets/carol-tracks.js.
 *
 * ctx: { result, title, savedId, choir, lyrics, track(name, detail), writeParts() → Promise<bool>, partsPdf(lines, subtitle),
 *        partsPdfFile(lines, subtitle) → Promise<File>, leadSheetPdf(lines, subtitle), leadSheetPdfFile(lines, subtitle) → Promise<File>,
 *        sheetPdfFile(result) → Promise<File>, choirLink() → Promise<url> }
 */
(function () {
  "use strict";
  var K = window.NfKitRules, T = window.NfCarolTracks, A = window.NfPartAudio;
  var root = null, ctx = null, song = null, choice = { shift: 0, set: "satb", speed: 1 }, live = null, epoch = 0;

  function el(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text != null) e.textContent = text;
    return e;
  }
  function icon(name) {
    var svg = document.createElementNS("http://www.w3.org/2000/svg", "svg"), use = document.createElementNS("http://www.w3.org/2000/svg", "use");
    svg.setAttribute("class", "ic"); svg.setAttribute("aria-hidden", "true");
    use.setAttribute("href", "/assets/icons.svg#i-" + name);
    svg.appendChild(use);
    return svg;
  }
  function button(cls, iconName, text, onClick) {
    var b = el("button", cls); b.type = "button";
    if (iconName) b.appendChild(icon(iconName));
    if (text) b.appendChild(document.createTextNode(text));
    b.addEventListener("click", onClick);
    return b;
  }
  function step(title, lead) {
    var s = el("section", "kit-step");
    s.appendChild(el("h3", null, title));
    if (lead) s.appendChild(el("p", "kit-lead", lead));
    root.appendChild(s);
    return s;
  }
  function say(where, text) {
    var p = where.querySelector(".kit-said") || where.appendChild(el("p", "kit-said"));
    p.setAttribute("role", "status"); p.textContent = text || "";
  }
  function key() { return T.keyName(song.key, choice.shift); }

  function render() {
    stop();
    root.innerHTML = "";
    var r = ctx.result;
    root.appendChild(el("p", "kit-head", ctx.title + " · " + T.dohOf(r.key)));
    if (!K.hasParts(r)) { renderNeedsParts(); renderLeadSheet(); return; }
    song = K.songFromSheet(r, { id: ctx.savedId || ctx.title, title: ctx.title });
    var sets = K.setsFor(song);
    if (sets.indexOf(choice.set) < 0) choice.set = sets[0];
    renderTracks(sets);
    renderLeadSheet();
    renderPdf();
    renderLink();
  }

  function renderNeedsParts() {
    var s = step("1. The four parts", "Your kit starts with alto, tenor and bass written under the tune, the way a hymn arranger would.");
    var b = button("btn btn-primary", "plus", "Write the four parts", function () {
      b.disabled = true; b.textContent = "Writing alto, tenor and bass…";
      ctx.track("Kit: wrote parts");
      ctx.writeParts().then(function (ok) {
        if (ok) render();
        else { b.disabled = false; b.textContent = "Write the four parts"; say(s, "The tune needs a few more notes before parts can be written under it."); }
      }, function (err) {
        b.disabled = false; b.textContent = "Write the four parts";
        say(s, "The parts could not be written: " + ((err && err.message) || "try again."));
      });
    });
    s.appendChild(b);
  }

  // ── Practice tracks ──────────────────────────────────────────────────────
  function renderTracks(sets) {
    var s = step("Practice tracks", "Each voice loud with the others soft, after a bar of count-in. Send the whole choir pack to the choir's WhatsApp group, tracks and parts PDF in one message, or save them.");
    var controls = el("div", "kit-controls");
    var keyWrap = el("label", "kit-field"), sel = el("select");
    keyWrap.appendChild(el("span", null, "Choir's key"));
    T.keyOptions(song.key).forEach(function (o) {
      var opt = el("option", null, T.dohOf(o.key) + (o.shift === 0 ? " (as written)" : ""));
      opt.value = String(o.shift); if (o.shift === choice.shift) opt.selected = true; sel.appendChild(opt);
    });
    sel.addEventListener("change", function () { choice.shift = Number(sel.value) || 0; stop(); ctx.track("Kit: key", key()); drawList(); });
    keyWrap.appendChild(sel); controls.appendChild(keyWrap);
    if (sets.length > 1) controls.appendChild(segmented("Voices", [["satb", "Four (SATB)"], ["sat", "Three (SAT)"]], choice.set, function (v) { choice.set = v; stop(); drawList(); }));
    controls.appendChild(segmented("Speed", [["1", "As written"], ["0.75", "Slower"]], String(choice.speed), function (v) { choice.speed = Number(v); stop(); drawList(); }));
    s.appendChild(controls);
    var list = el("ul", "kit-tracks"); list.id = "kit-tracks";
    s.appendChild(list);
    var all = button("btn btn-primary kit-all", "share", "Send the choir pack", function () { sendAll(all, s); });
    s.appendChild(all);
    function drawList() {
      list.innerHTML = "";
      T.tracksFor(choice.set).forEach(function (track) {
        var li = el("li", "kit-track"); li.dataset.track = track.id;
        var play = button("kit-play", "play", null, function () { toggle(track, play, li); });
        play.setAttribute("aria-label", "Play " + track.label);
        li.appendChild(play);
        li.appendChild(el("span", "kit-track-name", track.label));
        var acts = el("span", "kit-track-acts");
        acts.appendChild(button("btn btn-ghost btn-sm", "share", "Send", function (e) { one(track, e.currentTarget, true, s); }));
        acts.appendChild(button("btn btn-ghost btn-sm", "download", "Save", function (e) { one(track, e.currentTarget, false, s); }));
        li.appendChild(acts);
        list.appendChild(li);
      });
    }
    drawList();
  }

  function segmented(labelText, options, value, onChange) {
    var wrap = el("div", "kit-field"), seg = el("div", "kit-seg");
    wrap.appendChild(el("span", null, labelText));
    seg.setAttribute("role", "radiogroup"); seg.setAttribute("aria-label", labelText);
    options.forEach(function (o) {
      var b = el("button", null, o[1]); b.type = "button";
      b.setAttribute("role", "radio"); b.setAttribute("aria-checked", String(o[0] === value));
      b.addEventListener("click", function () {
        seg.querySelectorAll("button").forEach(function (x) { x.setAttribute("aria-checked", String(x === b)); });
        onChange(o[0]);
      });
      seg.appendChild(b);
    });
    wrap.appendChild(seg);
    return wrap;
  }

  function toggle(track, btn, row) {
    if (live && live.trackId === track.id) { stop(); return; }
    stop();
    var mine = live = { trackId: track.id, btn: btn, row: row, handle: null };
    ctx.track("Kit: played", track.id);
    mine.handle = A.play(song, choice, track, function (state) {
      if (live !== mine) return;
      if (state === "loading" || state === "playing") setPlaying(mine, true, state === "loading");
      else { live = null; setPlaying(mine, false); if (state === "failed") say(row.closest(".kit-step"), "The piano didn't load. Check your connection and try again."); }
    });
  }
  function setPlaying(p, on, loading) {
    p.btn.innerHTML = ""; p.btn.appendChild(icon(on ? "stop" : "play"));
    p.row.classList.toggle("is-playing", on);
    var name = p.row.querySelector(".kit-track-name"), t = T.tracksFor(choice.set).filter(function (x) { return x.id === p.trackId; })[0];
    if (name && t) name.textContent = loading ? "Loading…" : t.label;
  }
  function stop() {
    if (!live) return;
    var was = live; live = null;
    if (was.handle) was.handle.stop();
    setPlaying(was, false);
  }

  function one(track, btn, send, where) {
    stop();
    var was = btn.innerHTML, k = key();
    btn.disabled = true; btn.textContent = "Making…";
    A.makeFile(song, choice, track).then(function (file) {
      ctx.track(send ? "Kit: sent track" : "Kit: saved track", track.id + " · " + file.type);
      return A.deliver([file], song.title + " · " + track.label, T.shareText(song.title, track, k), send);
    }).catch(function () { say(where, "That track couldn't be made on this browser. Try again, or use Chrome."); })
      .then(function () { btn.disabled = false; btn.innerHTML = was; });
  }
  function pdfSubtitle() {
    var r = ctx.result;
    return T.dohOf(r.key) + " · " + (r.timeSignature || "4/4") + " · " + Math.round(r.tempo || 0) + " BPM";
  }

  // ── The lead sheet ───────────────────────────────────────────────────────
  // Chords over the solfa, the words under it, a line a syllable, in the key as written (assets/lead-sheet.js),
  // with the staff score and the rehearsal track: one message to the choir group holds all three. From any sheet,
  // parts or none: the tune alone is the rehearsal track when no parts are written yet.
  function renderLeadSheet() {
    var L = window.NfLeadSheet;
    var s = step("Lead sheet", "Chords over the solfa, the words under it, a line a syllable, in the key as written. Send it with the staff score and the rehearsal track, in one message to the choir group.");
    if (!L) { say(s, "The lead sheet didn't load. Check your connection and try again."); return; }
    var lines = L.lines(ctx.result, { choir: ctx.choir, chords: window.NfChords }, ctx.lyrics || "");
    if (!lines.length) { say(s, "This sheet has no tune to write a lead sheet from yet."); return; }
    var pre = el("pre", "kit-lead-sheet");
    pre.textContent = lines.join("\n");
    s.appendChild(pre);
    var row = el("div", "kit-link-row");
    row.appendChild(button("btn btn-primary", "share", "Send the lead sheet", function (e) { sendLeadSheet(e.currentTarget, s, lines); }));
    row.appendChild(button("btn btn-ghost", "download", "Download the lead sheet", function (e) { downloadLeadSheet(e.currentTarget, s, lines); }));
    s.appendChild(row);
  }
  function sendLeadSheet(btn, where, lines) {
    stop();
    var was = btn.innerHTML, r = ctx.result, L = window.NfLeadSheet;
    btn.disabled = true; btn.textContent = "Making the lead sheet…";
    var all = T.tracksFor("satb").filter(function (t) { return t.id === "all"; })[0];
    var leadSong = K.songFromSheet(r, { id: ctx.savedId || ctx.title, title: ctx.title });
    ctx.leadSheetPdfFile(lines, pdfSubtitle()).then(function (leadPdf) {
      // The staff score rides with it; a staff that could not be made still sends the lead sheet.
      return ctx.sheetPdfFile(r).then(function (staffPdf) { return [leadPdf, staffPdf]; }, function () {
        say(where, "The staff score could not be made, so the lead sheet goes on its own.");
        return [leadPdf];
      });
    }).then(function (files) {
      btn.textContent = "Making the rehearsal track…";
      return A.makeFile(leadSong, { shift: 0, set: "satb", speed: 1 }, all).then(function (track) {
        files.push(track); return files;
      }, function () {
        say(where, "The rehearsal track could not be made, so the sheets go on their own.");
        return files;
      });
    }).then(function (files) {
      ctx.track("Kit: sent lead sheet", files.length + " files");
      return A.deliver(files, L.title(ctx.title), L.shareText(ctx.title, T.dohOf(r.key)), true);
    }).catch(function () { say(where, "The lead sheet could not be made on this browser. Try again, or use Chrome."); })
      .then(function () { btn.disabled = false; btn.innerHTML = was; });
  }
  function downloadLeadSheet(btn, where, lines) {
    var was = btn.innerHTML;
    btn.disabled = true; btn.textContent = "Making the PDF…";
    ctx.track("Kit: lead sheet PDF");
    Promise.resolve().then(function () { return ctx.leadSheetPdf(lines, pdfSubtitle()); })
      .catch(function (err) { say(where, "The PDF couldn't be made: " + ((err && err.message) || "try again.")); })
      .then(function () { btn.disabled = false; btn.innerHTML = was; });
  }
  function sendAll(btn, where) {
    stop();
    var at = epoch, was = btn.innerHTML, tracks = T.tracksFor(choice.set), files = [], k = key();
    btn.disabled = true;
    var next = function (i) {
      if (at !== epoch) return Promise.reject(new Error("closed"));
      if (i >= tracks.length) return Promise.resolve();
      btn.textContent = "Making " + (i + 1) + " of " + tracks.length + "…";
      return A.makeFile(song, choice, tracks[i]).then(function (f) { files.push(f); return next(i + 1); });
    };
    next(0).then(function () {
      // The parts PDF rides with the tracks: one message to the choir group holds the whole pack.
      btn.textContent = "Making the parts PDF…";
      return ctx.partsPdfFile(K.stackedLines(ctx.result, ctx.choir), pdfSubtitle()).then(function (pdf) { return pdf; },
        function () { say(where, "The parts PDF could not be made, so the tracks go on their own."); return null; });
    }).then(function (pdf) {
      var P = window.NfChoirPack;
      var pack = P ? P.pack(files, pdf) : files.concat(pdf ? [pdf] : []);
      ctx.track("Kit: sent choir pack", choice.set + " · " + pack.length);
      return A.deliver(pack, P ? P.packTitle(song.title) : song.title + " · choir pack",
        P ? P.packText(song.title, T.dohOf(k), tracks.length) : song.title + " · " + T.dohOf(k) + " — choir pack from NoteFusion", true);
    }).catch(function (e) { if (!e || e.message !== "closed") say(where, "The tracks couldn't be made on this browser. Try again, or use Chrome."); })
      .then(function () { btn.disabled = false; btn.innerHTML = was; });
  }

  // ── The parts PDF ────────────────────────────────────────────────────────
  function renderPdf() {
    var s = step("Parts sheet", "All four parts in Tonic Solfa, lined up bar by bar, to print or send.");
    var b = button("btn btn-ghost", "download", "Download the parts PDF", function () {
      var was = b.innerHTML;
      b.disabled = true; b.textContent = "Making the PDF…";
      ctx.track("Kit: parts PDF");
      var r = ctx.result;
      Promise.resolve().then(function () {
        return ctx.partsPdf(K.stackedLines(r, ctx.choir), pdfSubtitle());
      }).catch(function (err) { say(s, "The PDF couldn't be made: " + ((err && err.message) || "try again.")); })
        .then(function () { b.disabled = false; b.innerHTML = was; });
    });
    s.appendChild(b);
  }

  // ── The choir link ───────────────────────────────────────────────────────
  function renderLink() {
    var s = step("Choir link", "One link for the whole choir: each singer opens it, picks their part and practises with it loud. No account or app needed.");
    if (!ctx.savedId) { s.appendChild(el("p", "kit-said", "Save the sheet to your library first, then the link can be made.")); return; }
    var row = el("div", "kit-link-row");
    var send = button("btn btn-primary", "share", "Send the link", function () { link(send, true, s); });
    var copy = button("btn btn-ghost", "link", "Copy the link", function () { link(copy, false, s); });
    row.appendChild(send); row.appendChild(copy);
    s.appendChild(row);
  }
  function link(btn, send, where) {
    var was = btn.innerHTML;
    btn.disabled = true;
    ctx.choirLink().then(function (url) {
      var text = K.choirMessage(ctx.title, url);
      ctx.track(send ? "Kit: sent link" : "Kit: copied link");
      if (send && navigator.share) return navigator.share({ title: ctx.title, text: text }).catch(function () { /* closed */ });
      return (navigator.clipboard ? navigator.clipboard.writeText(text) : Promise.reject()).then(function () {
        btn.textContent = "Copied"; setTimeout(function () { btn.innerHTML = was; }, 1500);
      }, function () { say(where, text); });
    }).catch(function (err) { say(where, "The link couldn't be made: " + ((err && err.message) || "try again.")); })
      .then(function () { btn.disabled = false; if (btn.textContent !== "Copied") btn.innerHTML = was; });
  }

  window.NfRehearsalKit = {
    open: function (rootEl, context) { root = rootEl; ctx = context; epoch++; choice = { shift: 0, set: "satb", speed: 1 }; render(); },
    leave: function () { stop(); epoch++; }
  };
})();
