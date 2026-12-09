/* Write a song, the web app's view (/app?view=write): describe a song (or bring its words), pick a style, a voice, the pace,
 * the length and the beats in a bar, and NoteFusion writes it, has it sung over a band and reads it into a sheet. The rules
 * are assets/write-song.js; the API is GET /api/music (on or off, the allowance, the presets), POST /api/music/songs (202, the
 * row to follow), GET /api/music/songs[/{id}] and the live stages at GET /api/music/songs/{id}/events (`ready`, `stage`
 * {stage}, `ended`; read the song once on ready and ended; after three failed opens it is read every 10 s meanwhile, as
 * app.js follows a job). A ready song opens as its saved sheet, with the recording above it (app.js).
 *
 * Switched off, it is "Coming soon": what it is, and nothing to send (Review Focus 5). A free account past its one try sees
 * what it is and the plans (Pro first, app.js openUpgrade). Send waits while one is in flight, and a send the connection
 * lost is looked for among the account's songs before the button comes back, so a retry never asks for a second song.
 *
 * Exposes window.NfWriteSongView.open(root, ctx) / leave().
 * ctx: { request(path, opts) → Promise, stream(path, signal) → Promise<Response>, track(name, detail), guest() → bool,
 *        signIn(), signUp(), upgrade(why), openSheet(savedId, songId), onHome(home) }
 */
(function () {
  "use strict";
  var W = window.NfWriteSong;
  var CHOICE_WORDS = {
    voice: { female: "Female", male: "Male" },
    pace: { slow: "Slow", medium: "Medium", lively: "Lively" },
    length: { short: "Short", full: "Full song" },
    meter: { "4/4": "4 beats", "3/4": "3 beats" }
  };
  var ABOUT = "Describe a song, or bring your own words, and NoteFusion writes it, sings it over a band and turns it into a Tonic Solfa sheet you can learn, play and share with your choir.";

  var root = null, ctx = null, home = null, epoch = 0;
  var form = { idea: "", words: "", language: "en", style: "", styleText: "", voice: "female", pace: "medium", length: "short", meter: "4/4" };
  var sending = false, following = null, songs = [], lockedTold = false;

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
  function errText(err) { return (err && err.message) || "Something went wrong. Check your connection and try again."; }

  // ── The gates ────────────────────────────────────────────────────────────
  function card(title, text, actions, cls) {
    var c = el("div", "card ws-gate" + (cls ? " " + cls : ""));
    c.appendChild(el("h2", null, title));
    c.appendChild(el("p", null, text));
    if (actions && actions.length) {
      var row = el("div", "ws-actions");
      actions.forEach(function (a) { row.appendChild(a); });
      c.appendChild(row);
    }
    return c;
  }
  function resetsOn() {
    if (!home || !home.resetsAtUtc) return "next month";
    try { return new Date(home.resetsAtUtc).toLocaleDateString(undefined, { day: "numeric", month: "long" }); } catch (e) { return "next month"; }
  }

  function render() {
    if (!root) return;
    root.innerHTML = "";
    var g = W.gate(home);
    if (g === "soon") {
      root.appendChild(card("Coming soon", ABOUT, null, "ws-soon"));
      return;
    }
    if (g === "signin") {
      root.appendChild(card("Write a song", ABOUT + " Create a free account to write your first one.", [
        button("btn btn-primary", "Create a free account", function () { ctx.signUp(); }),
        button("btn btn-ghost", "I have an account", function () { ctx.signIn(); })
      ]));
      return;
    }
    if (following) { root.appendChild(stagesBox()); renderSongs(); return; }
    if (g === "pro") {
      if (!lockedTold) { lockedTold = true; ctx.track("Write a song: locked"); }
      root.appendChild(card("Writing songs is part of Pro", ABOUT + " Pro members write " + home.songsPerMonth + " songs a month.", [
        button("btn btn-primary", "See Pro", function () { ctx.upgrade("Writing songs is part of Pro."); })
      ]));
    } else if (g === "month") {
      root.appendChild(card("You've written this month's songs", "Your " + home.songsPerMonth + " songs come back on " + resetsOn() + "."));
    } else {
      root.appendChild(formBox());
    }
    renderSongs();
  }

  // ── The form ─────────────────────────────────────────────────────────────
  var els = {};
  function seg(name, label, values, words) {
    var row = el("div", "ws-row");
    var lab = el("span", "ws-label", label); lab.id = "ws-" + name + "-label";
    var box = el("div", "pr-seg ws-seg"); box.setAttribute("role", "group"); box.setAttribute("aria-labelledby", lab.id);
    values.forEach(function (v) {
      var b = button("", words[v] || v, function () {
        form[name] = v;
        box.querySelectorAll("button").forEach(function (x) { x.setAttribute("aria-pressed", String(x === b)); });
      });
      b.setAttribute("aria-pressed", String(form[name] === v));
      box.appendChild(b);
    });
    row.appendChild(lab); row.appendChild(box);
    return row;
  }
  function fieldError(name) { var p = el("p", "field-error hidden"); p.id = "ws-err-" + name; els["err_" + name] = p; return p; }

  function formBox() {
    els = {};
    var c = el("form", "card ws-form"); c.noValidate = true;
    var line = el("p", "ws-allowance", W.allowanceLine(home)); c.appendChild(line);

    var ideaLabel = el("label", null, "What's the song about?"); ideaLabel.htmlFor = "ws-idea";
    var idea = el("textarea"); idea.id = "ws-idea"; idea.rows = 3; idea.maxLength = W.LIMITS.IDEA_MAX;
    idea.placeholder = "A thanksgiving song for my mother's 60th birthday";
    idea.value = form.idea; idea.setAttribute("aria-describedby", "ws-err-idea");
    idea.addEventListener("input", function () { form.idea = idea.value; });
    c.appendChild(ideaLabel); c.appendChild(idea); c.appendChild(fieldError("idea"));

    var more = el("details", "ws-words");
    if (form.words) more.open = true;
    more.appendChild(el("summary", null, "Have your own words?"));
    var wordsLabel = el("label", "sr-only", "Your words"); wordsLabel.htmlFor = "ws-words";
    var words = el("textarea"); words.id = "ws-words"; words.rows = 6; words.maxLength = W.LIMITS.WORDS_MAX;
    words.placeholder = "Paste or type the words. We'll set them to music as they are.";
    words.value = form.words; words.setAttribute("aria-describedby", "ws-err-words");
    words.addEventListener("input", function () { form.words = words.value; });
    more.appendChild(wordsLabel); more.appendChild(words); more.appendChild(fieldError("words"));
    c.appendChild(more);

    var langs = (home.languages && home.languages.length ? home.languages : [{ id: "en", name: "English" }]);
    if (!langs.some(function (l) { return l.id === form.language; })) form.language = langs[0].id;
    var langWords = {}; langs.forEach(function (l) { langWords[l.id] = l.name; });
    c.appendChild(seg("language", "Language", langs.map(function (l) { return l.id; }), langWords));

    // The style: the presets as chips, then Custom with its own words.
    var styleRow = el("div", "ws-row ws-row-wrap");
    var styleLab = el("span", "ws-label", "Style"); styleLab.id = "ws-style-label";
    var chips = el("div", "ws-chips"); chips.setAttribute("role", "group"); chips.setAttribute("aria-labelledby", styleLab.id);
    var presets = (home.presets || []).concat([{ id: W.CUSTOM, name: "Something else" }]);
    if (!form.style && presets.length) form.style = presets[0].id;
    var styleText = el("input"); styleText.type = "text"; styleText.id = "ws-style-text"; styleText.maxLength = W.LIMITS.STYLE_TEXT_MAX;
    styleText.placeholder = "Highlife with a talking drum"; styleText.value = form.styleText;
    styleText.setAttribute("aria-label", "Describe the style"); styleText.setAttribute("aria-describedby", "ws-err-styleText");
    styleText.addEventListener("input", function () { form.styleText = styleText.value; });
    var styleTextWrap = el("div", "ws-style-text" + (form.style === W.CUSTOM ? "" : " hidden"));
    presets.forEach(function (p) {
      var b = button("ws-chip", p.name, function () {
        form.style = p.id;
        chips.querySelectorAll("button").forEach(function (x) { x.setAttribute("aria-pressed", String(x === b)); });
        styleTextWrap.classList.toggle("hidden", p.id !== W.CUSTOM);
        if (p.id === W.CUSTOM) styleText.focus();
      });
      b.setAttribute("aria-pressed", String(form.style === p.id));
      chips.appendChild(b);
    });
    styleRow.appendChild(styleLab); styleRow.appendChild(chips);
    styleTextWrap.appendChild(styleText); styleTextWrap.appendChild(fieldError("styleText"));
    styleRow.appendChild(styleTextWrap);
    c.appendChild(styleRow);

    c.appendChild(seg("voice", "Voice", W.CHOICES.voice, CHOICE_WORDS.voice));
    c.appendChild(seg("pace", "Pace", W.CHOICES.pace, CHOICE_WORDS.pace));
    c.appendChild(seg("length", "Length", W.CHOICES.length, CHOICE_WORDS.length));
    c.appendChild(seg("meter", "Beats in a bar", W.CHOICES.meter, CHOICE_WORDS.meter));

    var alert = el("p", "field-error ws-alert hidden"); alert.setAttribute("role", "alert"); els.alert = alert;
    c.appendChild(alert);
    var send = el("button", "btn btn-primary ws-send"); send.type = "submit";
    send.innerHTML = '<svg class="ic" aria-hidden="true"><use href="/assets/icons.svg#i-sparkle"/></svg><span>Write my song</span>';
    els.send = send;
    c.appendChild(send);
    c.appendChild(el("p", "ws-note", "It takes a few minutes. You can leave this page and come back."));
    c.addEventListener("submit", function (e) { e.preventDefault(); submit(); });
    return c;
  }

  function showErrors(errors) {
    ["idea", "words", "styleText"].forEach(function (k) {
      var p = els["err_" + k]; if (!p) return;
      if (errors[k]) { p.textContent = errors[k]; p.classList.remove("hidden"); } else p.classList.add("hidden");
    });
    if (errors.words && root) { var d = root.querySelector(".ws-words"); if (d) d.open = true; }
  }
  function say(text) {
    if (!els.alert) return;
    if (text) { els.alert.textContent = text; els.alert.classList.remove("hidden"); } else els.alert.classList.add("hidden");
  }
  function setSending(on) {
    sending = on;
    if (els.send) { els.send.disabled = on; els.send.querySelector("span").textContent = on ? "Sending…" : "Write my song"; }
  }

  function submit() {
    if (sending) return;
    var check = W.validate(form);
    showErrors(check.errors);
    say("");
    if (!check.ok) {
      var first = root.querySelector(".field-error:not(.hidden)");
      if (first && first.previousElementSibling && first.previousElementSibling.focus) first.previousElementSibling.focus();
      return;
    }
    if (!W.canSend(home, form)) return;
    setSending(true);
    var known = songs.map(function (s) { return s.id; }), at = epoch;
    ctx.request("/api/music/songs", { method: "POST", body: W.requestBody(form) }).then(function (r) {
      if (at !== epoch) return;
      ctx.track("Write a song: sent", form.style);
      setSending(false);
      started(r.id);
    }, function (err) {
      if (at !== epoch) return;
      // The connection dropped or the API stumbled: the song may have been taken all the same. Look before offering
      // Send again, so a second tap never asks for (or spends) a second song.
      if (!err || !err.status || err.status >= 500) {
        lookForSent(known).then(function (id) {
          if (at !== epoch) return;
          setSending(false);
          if (id) { ctx.track("Write a song: sent", form.style); started(id); }
          else say(errText(err));
        });
        return;
      }
      setSending(false);
      say(errText(err));
      refreshHome();
    });
  }
  /** A song of the account's that was not there before the send: the one it asked for. */
  function lookForSent(known) {
    return ctx.request("/api/music/songs").then(function (list) {
      var fresh = (list || []).filter(function (s) { return known.indexOf(s.id) < 0; });
      return fresh.length ? fresh[0].id : null;
    }, function () { return null; });
  }
  function started(id) {
    follow(id, "writing");
    refreshHome();
  }

  // ── The stages ───────────────────────────────────────────────────────────
  function stagesBox() {
    var f = following, c = el("div", "card ws-stages");
    c.setAttribute("aria-live", "polite");
    if (f.stage === "failed") {
      c.classList.add("is-failed");
      c.appendChild(el("h2", null, W.stageWords("failed")));
      c.appendChild(el("p", null, W.failureWords(f.error)));
      c.appendChild(el("div", "ws-actions")).appendChild(button("btn btn-primary", "Try again", function () {
        stopFollow(); following = null; render();
      }));
      return c;
    }
    c.appendChild(el("h2", null, f.title ? "“" + f.title + "”" : "Your song"));
    var list = el("ol", "ws-steps");
    var at = W.STAGES.indexOf(f.stage);
    W.STAGES.slice(0, 3).forEach(function (s, i) {
      var li = el("li", i < at ? "is-done" : i === at ? "is-now" : "", W.stageWords(s));
      if (i === at) li.setAttribute("aria-current", "step");
      list.appendChild(li);
    });
    c.appendChild(list);
    c.appendChild(el("p", "ws-note", f.stage === "ready" ? "Opening your sheet…" : "It takes a few minutes. You can leave this page and come back."));
    return c;
  }

  function follow(id, stage) {
    stopFollow();
    var f = { id: id, stage: stage || "writing", title: null, error: null, ctrl: null, fails: 0, timer: null, poll: null, done: false };
    following = f;
    render();
    openStream(f);
    readSong(f);
  }
  function stopFollow() {
    var f = following; if (!f) return;
    f.done = true;
    clearTimeout(f.timer); clearInterval(f.poll);
    if (f.ctrl) { try { f.ctrl.abort(); } catch (e) { /* gone */ } f.ctrl = null; }
  }
  function openStream(f) {
    if (following !== f || f.done || f.ctrl) return;
    var ctrl = new AbortController(), subscribed = false;
    f.ctrl = ctrl;
    function mine() { return following === f && f.ctrl === ctrl && !f.done; }
    ctx.stream("/api/music/songs/" + encodeURIComponent(f.id) + "/events" + (document.hidden ? "?away=true" : ""), ctrl.signal).then(function (r) {
      if (!mine()) return;
      if (!r.ok || !r.body) { f.ctrl = null; streamFailed(f); return; }
      var reader = r.body.getReader(), decoder = new TextDecoder(), parse = window.NfSse.parser();
      function pump() {
        return reader.read().then(function (chunk) {
          if (!mine()) return;
          if (chunk.done) {
            f.ctrl = null;
            if (!subscribed) { streamFailed(f); return; }
            f.timer = setTimeout(function () { openStream(f); }, window.NfSse.RECONNECT_MS[0]);
            return;
          }
          var events = parse.feed(decoder.decode(chunk.value, { stream: true }));
          for (var i = 0; i < events.length && mine(); i++) {
            var e = events[i];
            if (e.event === "ready") { subscribed = true; f.fails = 0; clearInterval(f.poll); f.poll = null; readSong(f); }
            else if (e.event === "stage") {
              var d = window.NfSse.json(e);
              if (d && d.stage) { if (d.stage === "ready" || d.stage === "failed") readSong(f); else setStage(f, d.stage); }
            } else if (e.event === "ended") { readSong(f); }
          }
          if (mine()) return pump();
        });
      }
      return pump();
    }).catch(function () {
      if (!mine()) return;
      f.ctrl = null;
      streamFailed(f);
    });
  }
  function streamFailed(f) {
    if (following !== f || f.done) return;
    f.fails++;
    if (f.fails >= 3 && !f.poll) f.poll = setInterval(function () { readSong(f); }, 10000);
    clearTimeout(f.timer);
    f.timer = setTimeout(function () { openStream(f); }, window.NfSse.reconnectDelay(f.fails));
  }
  function setStage(f, stage) {
    if (following !== f || f.stage === stage) return;
    f.stage = stage;
    render();
  }
  /** The song read: its outcome is never taken from an event. */
  function readSong(f) {
    ctx.request("/api/music/songs/" + encodeURIComponent(f.id)).then(function (song) {
      if (following !== f || f.done) return;
      f.title = song.title || f.title;
      if (song.stage === "ready") {
        stopFollow();
        f.stage = "ready";
        ctx.track("Write a song: ready");
        refreshHome();
        if (song.savedId) { following = null; ctx.openSheet(song.savedId, song.id); }
        else { following = null; render(); }
        return;
      }
      if (song.stage === "failed") {
        stopFollow();
        f.stage = "failed"; f.error = song.error || null;
        ctx.track("Write a song: failed", song.error || "");
        refreshHome();
        render();
        return;
      }
      setStage(f, song.stage);
    }, function (err) {
      if (following !== f || f.done) return;
      if (err && err.status === 404) { stopFollow(); following = null; render(); }
    });
  }

  // ── Your songs ───────────────────────────────────────────────────────────
  function renderSongs() {
    if (!root || !songs.length) return;
    var box = el("section", "ws-songs");
    box.appendChild(el("h2", null, "Your songs"));
    var list = el("ul", "ws-song-list");
    songs.slice(0, 20).forEach(function (s) {
      var li = el("li");
      var name = s.title || "Untitled song";
      if (s.stage === "ready" && s.savedId) {
        li.appendChild(button("ws-song", name, function () { ctx.openSheet(s.savedId, s.id); }));
      } else {
        var row = el("span", "ws-song is-static", name);
        li.appendChild(row);
      }
      li.appendChild(el("span", "ws-song-stage", s.stage === "ready" ? "" : W.stageWords(s.stage)));
      list.appendChild(li);
    });
    box.appendChild(list);
    root.appendChild(box);
  }
  function loadSongs() {
    var at = epoch;
    return ctx.request("/api/music/songs").then(function (list) {
      if (at !== epoch) return;
      songs = list || [];
      // A song still on its way when the view opens is followed again.
      var running = songs.filter(function (s) { return s.stage !== "ready" && s.stage !== "failed"; })[0];
      if (running && (!following || following.id !== running.id)) follow(running.id, running.stage);
      else render();
    }, function () { /* the list is a nicety: the form stands without it */ });
  }
  function refreshHome() {
    var at = epoch;
    return ctx.request("/api/music").then(function (h) {
      if (at !== epoch) return;
      home = h;
      if (ctx.onHome) ctx.onHome(h);
      if (!sending) render();
      if (h.enabled && h.signedIn) loadSongs();
    });
  }

  function open(r, c) {
    root = r; ctx = c; epoch++; lockedTold = false;
    ctx.track("Write a song: opened");
    if (!home) { root.innerHTML = ""; root.appendChild(el("p", "ws-note", "Loading…")); }
    else render();
    var at = epoch;
    refreshHome().catch(function (err) {
      if (at !== epoch) return;
      root.innerHTML = "";
      root.appendChild(card("Write a song didn't load", errText(err), [button("btn btn-ghost", "Try again", function () { open(root, ctx); })]));
    });
  }
  function leave() {
    epoch++;
    stopFollow(); following = null;
    sending = false;
  }

  window.NfWriteSongView = { open: open, leave: leave };
})();
