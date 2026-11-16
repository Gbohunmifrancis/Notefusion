/* The Christmas carol pack's rehearsal tracks, as plain rules (the view is assets/carols-view.js). A carol comes from
 * GET /api/carols/{slug} with its soprano, alto, tenor and bass as [pitchMidi, startBeat, durBeats] rows in its book key.
 * From those this file works out:
 *   - the choir's key: every part moved by the same semitones (-5 … +6 from the book's), named as the key signature names it;
 *   - the voices: four (SATB) or three (SAT, the gospel choir's soprano, alto and tenor);
 *   - the tracks: each voice loud with the others soft beside it, as Learn my part plays them, and every part even;
 *   - the clock: a bar of count-in clicks on the beat before the first note (a pickup counts in from its own bar), the
 *     tempo × the speed, and the length with the piano's ring-out;
 *   - the file: a name a choir member recognises in WhatsApp, and its bytes, as Ogg Opus (WhatsApp's own voice-note
 *     format, about 180 kB a minute, from the browser's encoder) or, where a browser has none, 16-bit WAV.
 * Plain script, no build step; exposes window.NfCarolTracks, and module.exports for the tests (web-site/tests).
 */
(function (root) {
  "use strict";

  var VOICE_SETS = { satb: ["soprano", "alto", "tenor", "bass"], sat: ["soprano", "alto", "tenor"] };
  var VOICE_NAMES = { soprano: "Soprano", alto: "Alto", tenor: "Tenor", bass: "Bass" };
  /** A loud part over the others, as Learn my part's "mine loud" plays it. */
  var FOCUS_GAIN = 1, OTHER_GAIN = 0.3, EVEN_GAIN = 0.8;
  var SHIFTS = [-5, -4, -3, -2, -1, 0, 1, 2, 3, 4, 5, 6];
  var SPEEDS = [1, 0.75];
  var RING_OUT_SEC = 1.6;

  function voicesOf(set) { return VOICE_SETS[set] || VOICE_SETS.satb; }

  /** One part's rows as notes, moved by `shift` semitones. */
  function notesOf(rows, shift) {
    return (rows || []).map(function (r) { return { pitchMidi: r[0] + (shift || 0), startBeat: r[1], durBeats: r[2] }; });
  }

  /** The tracks a set makes: each voice loud, then every part even. */
  function tracksFor(set) {
    var voices = voicesOf(set);
    return voices.map(function (v) { return { id: v, focus: v, label: VOICE_NAMES[v] + " loud" }; })
      .concat([{ id: "all", focus: null, label: voices.length === 3 ? "All three parts" : "All four parts" }]);
  }

  /** Each voice's level in a track. */
  function gainsFor(track, set) {
    var out = {};
    voicesOf(set).forEach(function (v) { out[v] = track.focus ? (v === track.focus ? FOCUS_GAIN : OTHER_GAIN) : EVEN_GAIN; });
    return out;
  }

  function beatsPerBar(time) {
    var p = String(time || "4/4").split("/").map(Number);
    return p[0] && p[1] ? (p[0] * 4) / p[1] : 4;
  }

  /**
   * Where a track starts and ends, in beats and seconds. The count-in is one bar of clicks on whole beats, the last on the
   * beat before the first note's (a pickup on beat 3 of 4/4 is counted 3, 4, 1, 2); the bar's first beat is accented.
   */
  function timeline(carol, set, speed) {
    var voices = voicesOf(set), first = Infinity, end = 0;
    voices.forEach(function (v) {
      (carol.parts[v] || []).forEach(function (r) { first = Math.min(first, r[1]); end = Math.max(end, r[1] + r[2]); });
    });
    if (!isFinite(first)) first = 0;
    var bpb = beatsPerBar(carol.time), lead = Math.max(1, Math.round(bpb));
    var firstClick = Math.ceil(first - 1e-9) - lead, clicks = [];
    for (var b = firstClick; b < first - 1e-9; b++) {
      var inBar = ((b % bpb) + bpb) % bpb;
      clicks.push({ beat: b, accent: Math.abs(inBar) < 1e-9 });
    }
    var secPerBeat = 60 / Math.max(20, carol.tempo || 100) / (speed || 1);
    return {
      startBeat: firstClick, firstBeat: first, endBeat: end, secPerBeat: secPerBeat, clicks: clicks,
      at: function (beat) { return (beat - firstClick) * secPerBeat; },
      durationSec: (end - firstClick) * secPerBeat + RING_OUT_SEC
    };
  }

  // ── Keys ─────────────────────────────────────────────────────────────────
  var DOH_NAMES = ["C", "Db", "D", "Eb", "E", "F", "F#", "G", "Ab", "A", "Bb", "B"];
  var NATURAL = { c: 0, d: 2, e: 4, f: 5, g: 7, a: 9, b: 11 };
  function tonicOf(key) {
    var m = /^([A-Ga-g])([#b]?)/.exec(String(key || "").trim());
    if (!m) return null;
    return (NATURAL[m[1].toLowerCase()] + (m[2] === "#" ? 1 : m[2] === "b" ? -1 : 0) + 12) % 12;
  }
  /** The key `shift` semitones from the book's, named as its signature names it ("Bb major", never "A# major"). */
  function keyName(bookKey, shift) {
    var pc = tonicOf(bookKey);
    if (pc === null) return bookKey;
    var mode = /minor/i.test(bookKey) ? "minor" : "major";
    return DOH_NAMES[(((pc + (shift || 0)) % 12) + 12) % 12] + " " + mode;
  }
  /** The keys the picker offers, nearest the book's first in the list's order (-5 … +6). */
  function keyOptions(bookKey) {
    return SHIFTS.map(function (s) { return { shift: s, key: keyName(bookKey, s) }; });
  }
  /** The doh as the sheet's header says it: "Doh is Bb". A minor key's doh is its relative major's. */
  function dohOf(key) {
    var pc = tonicOf(key);
    if (pc === null) return "";
    return "Doh is " + DOH_NAMES[/minor/i.test(key) ? (pc + 3) % 12 : pc];
  }

  // ── The file ─────────────────────────────────────────────────────────────
  function slug(text) {
    return String(text || "").toLowerCase().normalize("NFKD").replace(/[̀-ͯ]/g, "")
      .replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "").slice(0, 60) || "carol";
  }
  /** "silent-night-alto-loud-doh-bb.ogg": the carol, the track and the doh, so a singer can tell the files apart. */
  function fileName(title, track, key, ext) {
    return [slug(title), slug(track.label), "doh", slug(dohOf(key).replace(/^Doh is /, ""))].join("-") + "." + (ext || "ogg");
  }
  /** What goes with the file into WhatsApp. */
  function shareText(title, track, key) {
    return title + " · " + track.label + " · " + dohOf(key) + " — rehearsal track from NoteFusion";
  }

  /** 16-bit mono WAV of `samples` (floats, -1…1) at `rate`. */
  function wav(samples, rate) {
    var n = samples.length, out = new Uint8Array(44 + n * 2), v = new DataView(out.buffer);
    function str(at, s) { for (var i = 0; i < s.length; i++) out[at + i] = s.charCodeAt(i); }
    str(0, "RIFF"); v.setUint32(4, 36 + n * 2, true); str(8, "WAVE");
    str(12, "fmt "); v.setUint32(16, 16, true); v.setUint16(20, 1, true); v.setUint16(22, 1, true);
    v.setUint32(24, rate, true); v.setUint32(28, rate * 2, true); v.setUint16(32, 2, true); v.setUint16(34, 16, true);
    str(36, "data"); v.setUint32(40, n * 2, true);
    for (var i = 0; i < n; i++) {
      var s = Math.max(-1, Math.min(1, samples[i]));
      v.setInt16(44 + i * 2, s < 0 ? Math.round(s * 0x8000) : Math.round(s * 0x7fff), true);
    }
    return out;
  }

  // ── Ogg Opus (RFC 7845) ──────────────────────────────────────────────────
  var CRC_TABLE = (function () {
    var t = new Uint32Array(256);
    for (var i = 0; i < 256; i++) {
      var r = i << 24;
      for (var k = 0; k < 8; k++) r = r & 0x80000000 ? (r << 1) ^ 0x04c11db7 : r << 1;
      t[i] = r >>> 0;
    }
    return t;
  })();
  /** Ogg's CRC-32 (polynomial 0x04c11db7, no reflection, no final xor). */
  function oggCrc(bytes) {
    var crc = 0;
    for (var i = 0; i < bytes.length; i++) crc = ((crc << 8) ^ CRC_TABLE[((crc >>> 24) ^ bytes[i]) & 0xff]) >>> 0;
    return crc >>> 0;
  }
  /** One Ogg page holding whole packets (each under 255 × 255 bytes, as one Opus frame always is). */
  function oggPage(packets, granule, serial, seq, flags) {
    var lacing = [];
    packets.forEach(function (p) {
      var n = p.length;
      while (n >= 255) { lacing.push(255); n -= 255; }
      lacing.push(n);
    });
    var bodyLen = packets.reduce(function (a, p) { return a + p.length; }, 0);
    var out = new Uint8Array(27 + lacing.length + bodyLen), v = new DataView(out.buffer);
    out.set([0x4f, 0x67, 0x67, 0x53], 0); // "OggS"
    out[4] = 0; out[5] = flags;
    // The granule position is 64 bits; a track is far under 2^32 samples, and -1 (no packet ends here) is all ones.
    if (granule < 0) { v.setUint32(6, 0xffffffff, true); v.setUint32(10, 0xffffffff, true); }
    else { v.setUint32(6, granule >>> 0, true); v.setUint32(10, Math.floor(granule / 4294967296), true); }
    v.setUint32(14, serial >>> 0, true); v.setUint32(18, seq, true); v.setUint32(22, 0, true);
    out[26] = lacing.length;
    out.set(lacing, 27);
    var at = 27 + lacing.length;
    packets.forEach(function (p) { out.set(p, at); at += p.length; });
    v.setUint32(22, oggCrc(out), true);
    return out;
  }
  function opusHead(inputRate, preSkip) {
    var out = new Uint8Array(19), v = new DataView(out.buffer);
    out.set([0x4f, 0x70, 0x75, 0x73, 0x48, 0x65, 0x61, 0x64], 0); // "OpusHead"
    out[8] = 1; out[9] = 1; // version 1, mono
    v.setUint16(10, preSkip, true); v.setUint32(12, inputRate, true); v.setInt16(16, 0, true); out[18] = 0;
    return out;
  }
  function opusTags(vendor) {
    var enc = new TextEncoder().encode(vendor), out = new Uint8Array(8 + 4 + enc.length + 4), v = new DataView(out.buffer);
    out.set([0x4f, 0x70, 0x75, 0x73, 0x54, 0x61, 0x67, 0x73], 0); // "OpusTags"
    v.setUint32(8, enc.length, true); out.set(enc, 12); v.setUint32(12 + enc.length, 0, true);
    return out;
  }
  /**
   * An Ogg Opus file from Opus packets (`packets`: Uint8Arrays, each `frameSamples` long at 48 kHz). `totalSamples` is the
   * audio's length at 48 kHz, so the last page's granule trims the encoder's padding; `preSkip` the encoder's delay.
   */
  function oggOpus(packets, opts) {
    opts = opts || {};
    var serial = opts.serial == null ? 0x4e46 : opts.serial, frame = opts.frameSamples || 960, preSkip = opts.preSkip == null ? 312 : opts.preSkip;
    var total = opts.totalSamples == null ? packets.length * frame : opts.totalSamples;
    var pages = [oggPage([opusHead(opts.inputRate || 48000, preSkip)], 0, serial, 0, 0x02), oggPage([opusTags("NoteFusion")], 0, serial, 1, 0)];
    var seq = 2, granule = 0, perPage = 50; // a second of 20 ms frames on a page
    for (var i = 0; i < packets.length; i += perPage) {
      var chunk = packets.slice(i, i + perPage), last = i + perPage >= packets.length;
      granule += chunk.length * frame;
      var g = last ? Math.min(granule, preSkip + total) : granule;
      pages.push(oggPage(chunk, g, serial, seq++, last ? 0x04 : 0));
    }
    if (!packets.length) pages.push(oggPage([], 0, serial, seq, 0x04));
    var size = pages.reduce(function (a, p) { return a + p.length; }, 0), out = new Uint8Array(size), at = 0;
    pages.forEach(function (p) { out.set(p, at); at += p.length; });
    return out;
  }

  var api = {
    VOICE_SETS: VOICE_SETS, VOICE_NAMES: VOICE_NAMES, SPEEDS: SPEEDS, SHIFTS: SHIFTS, FOCUS_GAIN: FOCUS_GAIN, OTHER_GAIN: OTHER_GAIN,
    voicesOf: voicesOf, notesOf: notesOf, tracksFor: tracksFor, gainsFor: gainsFor, beatsPerBar: beatsPerBar, timeline: timeline,
    keyName: keyName, keyOptions: keyOptions, dohOf: dohOf, fileName: fileName, shareText: shareText,
    wav: wav, oggCrc: oggCrc, oggPage: oggPage, oggOpus: oggOpus
  };
  if (typeof module !== "undefined" && module.exports) module.exports = api;
  else root.NfCarolTracks = api;
})(typeof window !== "undefined" ? window : this);
