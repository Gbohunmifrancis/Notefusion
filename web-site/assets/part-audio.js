/* Rehearsal tracks as sound: a song's parts played on the rehearsal piano, or rendered and saved as a file to send.
 * The carol pack (assets/carols-view.js), the rehearsal kit (assets/rehearsal-kit.js) and a shared sheet's "Learn your
 * part" (assets/sheet.js) all play and make their tracks here, from the same rules (assets/carol-tracks.js).
 *
 * A song: { id, title, key, time, tempo, parts: { soprano: [[pitchMidi, startBeat, durBeats], …], alto, tenor, bass } }.
 * The choice: { set: "satb" | "sat", shift: semitones, speed: 1 | 0.75 }. A track: one of NfCarolTracks.tracksFor(set).
 *
 * The sound is the rehearsal piano's (assets/choir.js): played live on an AudioContext, or rendered on an
 * OfflineAudioContext and encoded as Ogg Opus by the browser's own encoder (WebCodecs), WAV where it has none. Nothing is
 * uploaded: a track is made on this device. Exposes window.NfPartAudio.
 */
(function () {
  "use strict";
  var RENDER_RATE = 24000, OPUS_BITRATE = 32000, CLICK_GAIN = 0.22, KEEP_FILES = 12;
  var made = new Map(); // a rendered file per song, choice and track

  function T() { return window.NfCarolTracks; }
  function C() { return window.NfChoir; }

  /** Every note of a track and its count-in onto `audio` (live or offline), into `out`, from `offset` seconds. */
  function schedule(audio, out, song, choice, track, offset) {
    var clock = T().timeline(song, choice.set, choice.speed), gains = T().gainsFor(track, choice.set);
    T().voicesOf(choice.set).forEach(function (v) {
      T().notesOf(song.parts[v], choice.shift).forEach(function (n) {
        C().pianoNote(audio, out, n.pitchMidi, n.durBeats * clock.secPerBeat, offset + clock.at(n.startBeat), gains[v] * 0.85);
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

  /**
   * Plays a track now. `onState(state)` hears "loading", "playing", "ended" or "failed". Answers a handle whose
   * `stop()` ends it (and says "ended").
   */
  function play(song, choice, track, onState) {
    var AC = window.AudioContext || window.webkitAudioContext, said = onState || function () {};
    var handle = { stop: function () {} };
    if (!AC) { said("failed"); return handle; }
    var audio = new AC(), timer = null, done = false;
    function finish(state) {
      if (done) return;
      done = true; clearTimeout(timer);
      try { audio.close(); } catch (e) { /* closed already */ }
      said(state);
    }
    handle.stop = function () { finish("ended"); };
    said("loading");
    C().loadPiano(audio).then(function () {
      if (done) return;
      var clock = schedule(audio, C().createPianoOutput(audio), song, choice, track, audio.currentTime + 0.1);
      said("playing");
      timer = setTimeout(function () { finish("ended"); }, (clock.durationSec + 0.3) * 1000);
    }, function () { finish("failed"); });
    return handle;
  }

  /** The track as a file: rendered once, then kept for this song, choice and track. */
  function makeFile(song, choice, track) {
    var id = [song.id || song.slug || song.title, choice.shift, choice.set, choice.speed, track.id].join("|");
    if (made.has(id)) return Promise.resolve(made.get(id));
    var key = T().keyName(song.key, choice.shift);
    var frames = Math.ceil(T().timeline(song, choice.set, choice.speed).durationSec * RENDER_RATE);
    var OAC = window.OfflineAudioContext || window.webkitOfflineAudioContext;
    if (!OAC) return Promise.reject(new Error("no offline audio"));
    var audio = new OAC(1, frames, RENDER_RATE);
    return C().loadPiano(audio).then(function () {
      schedule(audio, C().createPianoOutput(audio), song, choice, track, 0);
      return audio.startRendering();
    }).then(function (buffer) {
      var samples = buffer.getChannelData(0);
      return encodeOpus(samples, RENDER_RATE).then(function (bytes) {
        return { bytes: bytes, type: "audio/ogg", ext: "ogg" };
      }, function () {
        return { bytes: T().wav(samples, RENDER_RATE), type: "audio/wav", ext: "wav" };
      });
    }).then(function (out) {
      var file = new File([out.bytes], T().fileName(song.title, track, key, out.ext), { type: out.type });
      made.set(id, file);
      if (made.size > KEEP_FILES) made.delete(made.keys().next().value);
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
          resolve(T().oggOpus(packets, { frameSamples: frameSamples, preSkip: preSkip, inputRate: rate, totalSamples: Math.round(samples.length * 48000 / rate) }));
        }, reject);
      });
    });
  }

  /**
   * Sends files where the browser can share them (WhatsApp from a phone's share sheet), else saves them. Answers
   * "shared", "saved" or "cancelled".
   */
  function deliver(files, title, text, send) {
    if (send && navigator.canShare && navigator.canShare({ files: files })) {
      return navigator.share({ files: files, title: title, text: text }).then(function () { return "shared"; }, function (err) {
        if (err && err.name === "AbortError") return "cancelled";
        files.forEach(save); return "saved";
      });
    }
    files.forEach(save);
    return Promise.resolve("saved");
  }
  function save(file) {
    var a = document.createElement("a");
    a.href = URL.createObjectURL(file); a.download = file.name;
    document.body.appendChild(a); a.click();
    setTimeout(function () { URL.revokeObjectURL(a.href); a.remove(); }, 1000);
  }

  window.NfPartAudio = { schedule: schedule, play: play, makeFile: makeFile, encodeOpus: encodeOpus, deliver: deliver, save: save, forget: function () { made.clear(); } };
})();
