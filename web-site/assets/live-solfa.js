/* Live Tonic Solfa: the solfa written as you sing, on the page (/tools/live-tonic-solfa).
 *
 * The microphone's pitch (assets/pitch-track.js, read in the page's own loop) comes here as MIDI numbers with their
 * time. This file turns that stream into notes and names them:
 *   - a note: the voice held within HOLD_ST of one pitch for MIN_NOTE_MS; it ends at silence (GAP_MS without a pitch)
 *     or when another pitch has held that long, so a slide or a wobble between notes never becomes a note of its own;
 *   - the doh: chosen, or sung (the first note held DOH_HOLD_MS), which also sets the singer's own tuning, so a choir
 *     a little under concert pitch is read in tune;
 *   - the names: the solfa engine's own (assets/choir.js `label`, the same rules as every sheet NoteFusion writes), so a
 *     chromatic is named for where it goes and the octave marks sit where a hymn book puts them; the line is named
 *     afresh as each note lands, so a note is renamed when the next one shows where it went.
 * Nothing is sent anywhere: the sound never leaves the device.
 *
 * Pure (numbers in, notes and names out) and unit-tested (web-site/tests/live-solfa.test.mjs). Exposes window.NfLiveSolfa
 * and module.exports for the tests.
 */
(function (root) {
  "use strict";

  /** A note is the voice held within this many semitones of one pitch… */
  var HOLD_ST = 0.6;
  /** …for at least this long. */
  var MIN_NOTE_MS = 110;
  /** This long without a pitch ends the note (a breath, a consonant). */
  var GAP_MS = 90;
  /** The first note held this long is the doh, when the singer is asked to sing it. */
  var DOH_HOLD_MS = 500;
  /** A note held this long is drawn with a dash after it, as a held note is in a hymn book. */
  var LONG_MS = 650;
  /** Within this many cents of the note is "in tune". */
  var IN_TUNE_CENTS = 20;

  /** The doh's name as the key signature spells it ("Bb", never "A#"), as the engine's headers do. */
  var DOH_NAMES = ["C", "Db", "D", "Eb", "E", "F", "F#", "G", "Ab", "A", "Bb", "B"];
  /** Each semitone above doh by itself, a chromatic named as the engine names one whose way on is not known yet. */
  var STATIC = ["d", "de", "r", "ma", "m", "f", "fe", "s", "se", "l", "ta", "t"];

  function median(values) {
    var s = values.slice().sort(function (a, b) { return a - b; }), m = s.length >> 1;
    return s.length % 2 ? s[m] : (s[m - 1] + s[m]) / 2;
  }
  function pcOf(midi) { return ((Math.round(midi) % 12) + 12) % 12; }

  /**
   * The note tracker. `push(midi, t)` takes one reading (null for silence or no clear pitch) at `t` milliseconds and
   * answers `{ changed }`, true when a note was added; `notes` are the notes so far
   * ({ midi, centre, startMs, endMs }), the last still growing while it is sung (`open`).
   */
  function createTracker() {
    var notes = [], run = null, quietSince = null, open = false;

    function closeOpen(at) {
      if (open && notes.length) notes[notes.length - 1].endMs = at;
      open = false;
    }
    function startNote(r) {
      var c = median(r.values);
      notes.push({ midi: Math.round(c), centre: c, startMs: r.start, endMs: r.last, values: r.values.slice(-12) });
      open = true;
    }

    return {
      notes: notes,
      isOpen: function () { return open; },
      push: function (midi, t) {
        if (midi == null || !isFinite(midi)) {
          if (quietSince == null) quietSince = t;
          if (t - quietSince >= GAP_MS) { closeOpen(quietSince); run = null; }
          return { changed: false };
        }
        quietSince = null;
        var cur = open ? notes[notes.length - 1] : null;
        if (cur && Math.abs(midi - cur.centre) <= HOLD_ST) {
          // Still the same note: it grows, and its pitch is the median of its latest readings.
          cur.endMs = t;
          cur.values.push(midi);
          if (cur.values.length > 24) cur.values.shift();
          cur.centre = median(cur.values);
          cur.midi = Math.round(cur.centre);
          run = null;
          return { changed: false };
        }
        // Somewhere else: a new note only once it has held there long enough.
        if (!run || Math.abs(midi - median(run.values)) > HOLD_ST) run = { start: t, last: t, values: [midi] };
        else { run.last = t; run.values.push(midi); }
        if (run.last - run.start >= MIN_NOTE_MS) {
          closeOpen(run.start);
          startNote(run);
          run = null;
          return { changed: true };
        }
        return { changed: false };
      },
      clear: function () { notes.length = 0; run = null; quietSince = null; open = false; }
    };
  }

  /** "C major" for doh 0: the key the engine is asked to name the notes in. */
  function keyFor(dohPc) { return DOH_NAMES[((dohPc % 12) + 12) % 12] + " major"; }
  function dohName(dohPc) { return DOH_NAMES[((dohPc % 12) + 12) % 12]; }

  /**
   * The doh a singer sang: the first note held DOH_HOLD_MS, as { pc, tuning } (tuning: how far the singer's pitch sits
   * from concert pitch, in semitones, -0.5…0.5), or null while there is none.
   */
  function sungDoh(notes) {
    for (var i = 0; i < notes.length; i++) {
      var n = notes[i];
      if (n.endMs - n.startMs >= DOH_HOLD_MS) return { pc: pcOf(n.centre), tuning: n.centre - Math.round(n.centre), index: i };
    }
    return null;
  }

  /**
   * The notes' names by the solfa engine (`choir`: window.NfChoir), in the key of `dohPc`, with the singer's `tuning`
   * taken out first. Returns the syllables, octave marks and all, one per note.
   */
  function names(notes, dohPc, tuning, choir) {
    if (!notes.length) return [];
    var rows = notes.map(function (n, i) { return { pitchMidi: Math.round(n.centre - (tuning || 0)), startBeat: i, durBeats: 1 }; });
    return choir.label(rows, keyFor(dohPc)).map(function (n) { return n.solfa + (n.octaveMark || ""); });
  }

  /** The line as text: each syllable, a held one followed by a dash, as a hymn book draws a held note. */
  function lineText(notes, syllables) {
    return syllables.map(function (s, i) {
      var n = notes[i];
      return n && n.endMs - n.startMs >= LONG_MS ? s + " –" : s;
    }).join("  ");
  }

  /**
   * What the voice is on this moment: the nearest semitone's syllable from doh (a chromatic by its static name) and how
   * far off it is, in cents (+ sharp, − flat), with the singer's tuning taken out.
   */
  function nowAt(midi, dohPc, tuning) {
    var m = midi - (tuning || 0), nearest = Math.round(m);
    var cents = Math.round((m - nearest) * 100);
    return { syllable: STATIC[(((nearest - dohPc) % 12) + 12) % 12], cents: cents, inTune: Math.abs(cents) <= IN_TUNE_CENTS };
  }

  /** "In tune", "A little sharp", "Sharp"…: the word under the syllable. */
  function tuneWord(cents) {
    var a = Math.abs(cents);
    if (a <= IN_TUNE_CENTS) return "In tune";
    return (a <= 35 ? "A little " : "") + (cents > 0 ? (a <= 35 ? "sharp" : "Sharp") : (a <= 35 ? "flat" : "Flat"));
  }

  /**
   * Where the voice sits on the modulator, the column of syllables a solfa class sings from: the doh at or below the
   * voice is the ladder's foot, so the ladder shows d … d' around it; `at` is how far up (0 = its doh, 12 = the doh above).
   */
  function ladder(midi, dohPc, tuning) {
    var m = midi - (tuning || 0);
    var foot = Math.floor((m - dohPc) / 12) * 12 + dohPc;
    return { footMidi: foot, at: m - foot };
  }

  var api = {
    HOLD_ST: HOLD_ST, MIN_NOTE_MS: MIN_NOTE_MS, GAP_MS: GAP_MS, DOH_HOLD_MS: DOH_HOLD_MS, LONG_MS: LONG_MS, IN_TUNE_CENTS: IN_TUNE_CENTS,
    DOH_NAMES: DOH_NAMES, createTracker: createTracker, keyFor: keyFor, dohName: dohName, sungDoh: sungDoh, names: names,
    lineText: lineText, nowAt: nowAt, tuneWord: tuneWord, ladder: ladder
  };
  if (typeof module !== "undefined" && module.exports) module.exports = api;
  else root.NfLiveSolfa = api;
})(typeof window !== "undefined" ? window : this);
