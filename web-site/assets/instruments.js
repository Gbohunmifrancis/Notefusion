/* Which instrument sounds each part when a sheet plays (the rehearsal player, assets/choir.js).
 *
 * The piano is everyone's. The others (saxophone, guitar, trumpet, violin, cello) are Pro's: a
 * choice made by a member is kept, and played only while the account is Pro, the piano standing in
 * otherwise. A preset sets all four parts at once, an ensemble; a part can then be changed on its
 * own, and the choice no longer matches a preset ("Custom"). Plain functions over plain objects;
 * app.js draws the controls and tells the player.
 */
(function () {
  "use strict";

  var VOICES = ["soprano", "alto", "tenor", "bass"];

  /** Every instrument the player has, piano first. `pro`: only a member hears it. */
  var INSTRUMENTS = [
    { id: "piano", label: "Piano", pro: false },
    { id: "sax", label: "Saxophone", pro: true },
    { id: "trumpet", label: "Trumpet", pro: true },
    { id: "violin", label: "Violin", pro: true },
    { id: "cello", label: "Cello", pro: true },
    { id: "guitar", label: "Guitar", pro: true }
  ];

  /** One-tap ensembles: soprano (the tune), alto, tenor, bass. */
  var PRESETS = [
    { id: "piano", label: "Piano", parts: { soprano: "piano", alto: "piano", tenor: "piano", bass: "piano" } },
    { id: "orchestra", label: "Orchestra", parts: { soprano: "violin", alto: "trumpet", tenor: "sax", bass: "cello" } },
    { id: "strings", label: "Strings", parts: { soprano: "violin", alto: "violin", tenor: "cello", bass: "cello" } },
    { id: "horns", label: "Horns", parts: { soprano: "trumpet", alto: "sax", tenor: "sax", bass: "cello" } },
    { id: "band", label: "Band", parts: { soprano: "sax", alto: "guitar", tenor: "guitar", bass: "piano" } }
  ];

  function find(id) {
    for (var i = 0; i < INSTRUMENTS.length; i++) if (INSTRUMENTS[i].id === id) return INSTRUMENTS[i];
    return null;
  }

  /** Whether `id` is an instrument this account cannot hear: a Pro one, for anyone not Pro. */
  function isLocked(id, pro) {
    var inst = find(id);
    return !!inst && inst.pro && !pro;
  }

  /** A stored choice made safe: every voice named, an unknown instrument (or none) the piano. */
  function read(stored) {
    var choice = {};
    VOICES.forEach(function (v) {
      var id = stored && typeof stored === "object" ? stored[v] : null;
      choice[v] = find(id) ? id : "piano";
    });
    return choice;
  }

  /** What each voice plays now: the choice, with the piano wherever this account may not hear it. */
  function effective(choice, pro) {
    var c = read(choice), out = {};
    VOICES.forEach(function (v) { out[v] = isLocked(c[v], pro) ? "piano" : c[v]; });
    return out;
  }

  /** The choice after picking preset `id` (unknown: unchanged). */
  function applyPreset(choice, id) {
    for (var i = 0; i < PRESETS.length; i++) if (PRESETS[i].id === id) return read(PRESETS[i].parts);
    return read(choice);
  }

  /** The choice with one voice changed. */
  function setPart(choice, voice, id) {
    var next = read(choice);
    if (VOICES.indexOf(voice) >= 0 && find(id)) next[voice] = id;
    return next;
  }

  /**
   * The preset the choice is, over the voices the sheet has (a tune alone: only the soprano counts, so a
   * tune on the violin is both Orchestra and Strings, and the first wins); null when it is none of them.
   */
  function presetOf(choice, voices) {
    var c = read(choice), names = (voices && voices.length ? voices : VOICES).filter(function (v) { return VOICES.indexOf(v) >= 0; });
    for (var i = 0; i < PRESETS.length; i++) {
      var p = PRESETS[i];
      if (names.every(function (v) { return p.parts[v] === c[v]; })) return p.id;
    }
    return null;
  }

  /** Whether the choice uses anything but the piano (what a free account is asked to go Pro for). */
  function usesPro(choice) {
    var c = read(choice);
    return VOICES.some(function (v) { var inst = find(c[v]); return !!inst && inst.pro; });
  }

  /** Whether preset `id` holds any Pro instrument (the piano preset does not). */
  function presetIsPro(id) {
    for (var i = 0; i < PRESETS.length; i++) if (PRESETS[i].id === id) return usesPro(PRESETS[i].parts);
    return false;
  }

  window.NfInstruments = {
    VOICES: VOICES, INSTRUMENTS: INSTRUMENTS, PRESETS: PRESETS,
    find: find, isLocked: isLocked, read: read, effective: effective, applyPreset: applyPreset, setPart: setPart,
    presetOf: presetOf, usesPro: usesPro, presetIsPro: presetIsPro
  };
})();
