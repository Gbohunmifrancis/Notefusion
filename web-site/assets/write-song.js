/* Write a song and Practice grooves, the rules (the view is assets/write-song-view.js; the groove tool is app.js's).
 *
 * The form's limits are the API's own (src/NoteFusion.Application/Music/MusicDtos.cs SongRequestDto, checked again there):
 * words or an idea is enough; an idea, when given, is 3 to 500 characters; words at most 2,000; a custom style's words at
 * most 200. The allowance in words, what the view shows each account (`gate`: switched off it is "soon" and nothing is
 * sent, Review Focus 5), the stages in words, a failed song's words, and the groove's allowance and lock.
 *
 * Pure and unit-tested (web-site/tests/write-song.test.mjs). Exposes window.NfWriteSong and module.exports.
 */
(function (root) {
  "use strict";

  var LIMITS = { WORDS_MAX: 2000, IDEA_MIN: 3, IDEA_MAX: 500, STYLE_TEXT_MAX: 200, FEEL_TEXT_MAX: 200 };
  var CUSTOM = "custom";
  var CHOICES = {
    language: ["en", "yo"],
    voice: ["female", "male"],
    pace: ["slow", "medium", "lively"],
    length: ["short", "full"],
    meter: ["4/4", "3/4"]
  };
  /** The stages a song moves through, in order (the API's MusicSongDto.Stage). */
  var STAGES = ["writing", "composing", "reading", "ready"];

  function text(v) { return typeof v === "string" ? v.trim() : ""; }

  /** The form's own rules: { ok, errors: { field: sentence } }. */
  function validate(form) {
    var f = form || {}, errors = {};
    var idea = text(f.idea), words = typeof f.words === "string" ? f.words : "";
    if (!idea && !text(words)) errors.idea = "Describe the song, or write its words.";
    else if (idea && (idea.length < LIMITS.IDEA_MIN || idea.length > LIMITS.IDEA_MAX))
      errors.idea = "Describe the song in " + LIMITS.IDEA_MIN + " to " + LIMITS.IDEA_MAX + " characters.";
    if (words.length > LIMITS.WORDS_MAX) errors.words = "Words are at most 2,000 characters.";
    if (!f.style) errors.style = "Pick a style.";
    else if (f.style === CUSTOM) {
      var style = text(f.styleText);
      if (!style) errors.styleText = "Say what style you want.";
      else if (style.length > LIMITS.STYLE_TEXT_MAX) errors.styleText = "A style is at most 200 characters.";
    }
    Object.keys(CHOICES).forEach(function (k) {
      if (CHOICES[k].indexOf(f[k]) < 0) errors[k] = "Pick one.";
    });
    return { ok: Object.keys(errors).length === 0, errors: errors };
  }

  /** What POST /api/music/songs is sent: trimmed, a preset's style words left out. */
  function requestBody(form) {
    var f = form || {};
    return {
      words: text(f.words) || null,
      idea: text(f.idea),
      language: f.language,
      style: f.style,
      styleText: f.style === CUSTOM ? text(f.styleText) || null : null,
      voice: f.voice,
      pace: f.pace,
      length: f.length,
      meter: f.meter
    };
  }

  /** What the view shows: "soon" (switched off), "signin" (a visitor), "form", "month" (Pro's used), "pro" (a free account's try used). */
  function gate(home) {
    if (!home || !home.enabled) return "soon";
    if (!home.signedIn) return "signin";
    if (home.pro) return (home.songsLeft || 0) > 0 ? "form" : "month";
    return home.trialSong === true && (home.songsLeft == null || home.songsLeft > 0) ? "form" : "pro";
  }

  /** The Send button may go: the view shows the form and the form keeps its rules. */
  function canSend(home, form) { return gate(home) === "form" && validate(form).ok; }

  /** "7 of 10 songs left this month", "Your free song", "Coming soon". */
  function allowanceLine(home) {
    var g = gate(home);
    if (g === "soon") return "Coming soon";
    if (g === "signin") return "One free song to try";
    if (home.pro) return (home.songsLeft || 0) + " of " + home.songsPerMonth + " songs left this month";
    return g === "form" ? "Your free song" : "Writing songs is part of Pro";
  }

  function stageWords(stage) {
    switch (stage) {
      case "writing": return "Writing the words";
      case "composing": return "Composing the song";
      case "reading": return "Reading the notes";
      case "ready": return "Your song is ready";
      case "failed": return "This song didn't come out";
      default: return "Starting";
    }
  }

  /** A failed song's code (MusicSongDto.error) in plain words. A failed song is never counted, so it says so. */
  function failureWords(code) {
    if (code === "AI_DECLINED") return "We couldn't write a song from that. Try other words or another idea. It didn't count against your songs.";
    if (code === "MUSIC_REFUSED") return "The music couldn't be made from that. Try other words or another style. It didn't count against your songs.";
    return "Something went wrong writing this song. It didn't count against your songs, so you can try again.";
  }

  /** A failed groove's code in plain words. */
  function grooveFailureWords(code) {
    if (code === "AI_DECLINED" || code === "MUSIC_REFUSED") return "That feel couldn't be made. Try another one. It didn't count against your grooves.";
    return "We couldn't make a groove that keeps time with this sheet. It didn't count against your grooves, so you can try again.";
  }

  /** "12 of 30 grooves left this month", "Your free groove". */
  function grooveLine(home) {
    if (!home || !home.enabled) return "Coming soon";
    if (!home.signedIn) return "One free groove to try";
    if (home.pro) return (home.groovesLeft || 0) + " of " + home.groovesPerMonth + " grooves left this month";
    return home.trialGroove === true ? "Your free groove" : "Grooves are part of Pro";
  }

  /** The groove tile is Pro's, the one free try open; switched off it is "Coming soon", never a lock. */
  function grooveLocked(home) { return !!home && !!home.enabled && !!home.signedIn && !home.pro && home.trialGroove !== true; }

  /** Grooves are made for 4/4 and 3/4 sheets. */
  function grooveFits(meter) { return meter === "4/4" || meter === "3/4"; }

  /** The feel picked: a preset's id, or "custom" with its words (at most 200). */
  function validateFeel(pick) {
    var p = pick || {}, errors = {};
    if (!p.feel) errors.feel = "Pick a feel.";
    else if (p.feel === CUSTOM) {
      var t = text(p.feelText);
      if (!t) errors.feelText = "Say what feel you want.";
      else if (t.length > LIMITS.FEEL_TEXT_MAX) errors.feelText = "A feel is at most 200 characters.";
    }
    return { ok: Object.keys(errors).length === 0, errors: errors };
  }

  /**
   * Whether a sheet's band backing (and its recording) may be offered as a file: always, unless the API says the sheet is a
   * written song (`writtenSong`), whose audio is the music partner's: then only while GET /api/music said allowDownload.
   * Unread, unanswered or anything but true is off (fail closed).
   */
  function filesOpen(f) { return !(f && f.writtenSong === true) || f.allowDownload === true; }

  var api = {
    LIMITS: LIMITS, CUSTOM: CUSTOM, CHOICES: CHOICES, STAGES: STAGES,
    validate: validate, requestBody: requestBody, gate: gate, canSend: canSend, allowanceLine: allowanceLine,
    stageWords: stageWords, failureWords: failureWords, grooveFailureWords: grooveFailureWords,
    grooveLine: grooveLine, grooveLocked: grooveLocked, grooveFits: grooveFits, validateFeel: validateFeel,
    filesOpen: filesOpen
  };
  if (typeof module !== "undefined" && module.exports) module.exports = api;
  else root.NfWriteSong = api;
})(typeof window !== "undefined" ? window : this);
