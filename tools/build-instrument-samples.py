#!/usr/bin/env python3
"""Build the sample packs the web player sounds a part with when it is not the piano.

Source: MuseScore_General.sf3 (MIT; built on Frank Wen's FluidR3 and Michael Cowgill's
FluidR3Mono, adapted by S. Christian Collins), from
https://ftp.osuosl.org/pub/musescore/soundfont/MuseScore_General/. Each note is
rendered on its own by fluidsynth (reverb and chorus off) from a one-note MIDI file,
the same 17 notes as the piano (C2..C6, every three semitones), so the player picks a
sample and a playback rate exactly as it does for the piano (assets/choir.js).

Each note is mixed to mono at 22 050 Hz and trimmed to its onset (−40 dB, backed off
2 ms), as the piano is. Then by kind:

  plucked (the guitar): kept for KEEP_SEC with a cosine fade, as the piano; its first
    300 ms matched to the piano's level.
  held (sax, trumpet, violin, cello): a note that lasts as long as it is held. A loop
    is chosen in the steady part of the note (LOOP_FROM_SEC to about LOOP_TO_SEC, its
    end moved to where the waveform best matches its start) and the last XFADE_SEC
    before the loop's end is cross-faded into what comes before the loop's start, so
    the player can repeat [start, end) with no seam; the file stops just past the end.
    The loop's level is matched to the piano's first 300 ms, less HELD_UNDER_DB, as a
    held note sounds louder than a decaying one at the same level.

Each instrument is then scaled as one so its loudest peak is at most PEAK_CEILING (the
piano's), the player's velocity (0.55..0.9) being the only other gain on a note.

tuning.json per instrument: `centsSharp` (each note's fundamental against equal
temperament, as the piano's) and, for a held instrument, `loop`: each note's
[start, end] in seconds from its onset as the player finds it (the first sample at or
above 0.01, less 2 ms), so the MP3 encoder's delay does not move it.

Outputs (checked in):
  web-site/assets/instruments/<id>/<Note>.mp3   64 kbps
  web-site/assets/instruments/<id>/tuning.json
  web-site/assets/instruments/LICENSE.txt

Usage: python tools/build-instrument-samples.py [--soundfont PATH]
Needs fluidsynth, ffmpeg (with libmp3lame), numpy and soundfile. The soundfont is
downloaded to .cache/soundfont/ when no path is given.
"""

from __future__ import annotations

import argparse
import json
import struct
import subprocess
import sys
import tempfile
import urllib.request
from pathlib import Path

import numpy as np
import soundfile as sf

ROOT = Path(__file__).resolve().parents[1]
SOUNDFONT_URL = "https://ftp.osuosl.org/pub/musescore/soundfont/MuseScore_General/MuseScore_General.sf3"

SAMPLE_RATE = 22_050
RENDER_RATE = 44_100
NOTE_NAMES = ["C", "Cs", "D", "Ds", "E", "F", "Fs", "G", "Gs", "A", "As", "B"]
MIDIS = list(range(36, 85, 3))  # C2 .. C6, as the piano

# id, General MIDI program (0-based), kind
INSTRUMENTS = [
    ("sax", 65, "held"),  # alto sax
    ("guitar", 24, "plucked"),  # nylon-string guitar
    ("trumpet", 56, "held"),
    ("violin", 40, "held"),
    ("cello", 42, "held"),
]

VELOCITY = 96
HOLD_SEC = 3.0
KEEP_SEC = 3.5
FADE_SEC = 0.6
ONSET_DB = -40.0
ONSET_BACKOFF_SEC = 0.002
RMS_WINDOW_SEC = 0.3
LOOP_FROM_SEC = 0.7
LOOP_TO_SEC = 2.3
XFADE_SEC = 0.15
TAIL_SEC = 0.05
HELD_UNDER_DB = 4.0
PEAK_CEILING = 0.8
MP3_BITRATE = "64k"
# The player's onset rule (choir.js trimOnset): first sample at or above this, less 2 ms.
CLIENT_ONSET_LEVEL = 0.01

WEB_DIR = ROOT / "web-site" / "assets" / "instruments"
PIANO_WAVS = ROOT / "mobile" / "assets" / "piano"

LICENSE_TEXT = """Instrument sounds (saxophone, guitar, trumpet, violin, cello): rendered by NoteFusion
from MuseScore_General.sf3 (https://ftp.osuosl.org/pub/musescore/soundfont/MuseScore_General/),
released under the MIT License, whose text follows. Each note was rendered on its own with
FluidSynth, mixed to mono, resampled to 22 050 Hz, trimmed to its onset, level-matched, and,
for the held instruments, given a seamless loop.

MIT License

Copyright (c) 2000-2002, 2008, 2012 Frank Wen <getfrank@gmail.com>
Copyright (c) 2014-2017 Michael Cowgill <cowgill@mikecowgill.com>
Copyright (c) 2018-2019 S. Christian Collins <s_chriscollins@hotmail.com>

Permission is hereby granted, free of charge, to any person obtaining a copy of this
software and associated documentation files (the "Software"), to deal in the Software
without restriction, including without limitation the rights to use, copy, modify, merge,
publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons
to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or
substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED,
INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR
PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE
FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER
DEALINGS IN THE SOFTWARE.

Acknowledgements, as the soundfont's licence asks: FluidR3 by Frank Wen; FluidR3Mono by
Michael Cowgill; MuseScore General by S. Christian Collins.
"""


def note_name(midi: int) -> str:
    return f"{NOTE_NAMES[midi % 12]}{midi // 12 - 1}"


def nominal_hz(midi: int) -> float:
    return 440.0 * 2.0 ** ((midi - 69) / 12.0)


def one_note_midi(program: int, midi: int) -> bytes:
    """A format-0 MIDI file: the program, one note held HOLD_SEC at 120 BPM, then a second of silence."""
    division = 480
    ticks = int(HOLD_SEC * 2 * division)

    def var(n: int) -> bytes:
        out = [n & 0x7F]
        n >>= 7
        while n:
            out.insert(0, (n & 0x7F) | 0x80)
            n >>= 7
        return bytes(out)

    events = (
        var(0) + bytes([0xB0, 91, 0]) + var(0) + bytes([0xB0, 93, 0])  # no reverb or chorus send
        + var(0) + bytes([0xC0, program])
        + var(0) + bytes([0x90, midi, VELOCITY])
        + var(ticks) + bytes([0x80, midi, 0])
        + var(2 * division) + bytes([0xFF, 0x2F, 0x00])
    )
    return b"MThd" + struct.pack(">IHHH", 6, 0, 1, division) + b"MTrk" + struct.pack(">I", len(events)) + events


def render(soundfont: Path, program: int, midi: int, work: Path) -> np.ndarray:
    mid = work / "note.mid"
    wav = work / "note.wav"
    mid.write_bytes(one_note_midi(program, midi))
    subprocess.run(
        ["fluidsynth", "-ni", "-q", "-R", "0", "-C", "0", "-g", "0.6", "-r", str(RENDER_RATE), "-T", "wav", "-F", str(wav), str(soundfont), str(mid)],
        check=True, capture_output=True,
    )
    raw = subprocess.run(
        ["ffmpeg", "-v", "error", "-i", str(wav), "-ac", "1", "-ar", str(SAMPLE_RATE), "-f", "f32le", "-"],
        check=True, capture_output=True,
    ).stdout
    return np.frombuffer(raw, dtype=np.float32).astype(np.float64)


def trim_onset(x: np.ndarray) -> np.ndarray:
    peak = np.abs(x).max()
    onset = int(np.argmax(np.abs(x) > peak * 10 ** (ONSET_DB / 20)))
    return x[max(0, onset - int(ONSET_BACKOFF_SEC * SAMPLE_RATE)):].copy()


def fade_out(x: np.ndarray) -> np.ndarray:
    y = x[: int(KEEP_SEC * SAMPLE_RATE)].copy()
    fade = int(FADE_SEC * SAMPLE_RATE)
    y[-fade:] *= 0.5 + 0.5 * np.cos(np.pi * np.arange(fade) / fade)
    return y


def make_loop(x: np.ndarray, midi: int) -> tuple[np.ndarray, int, int]:
    """Bakes a seamless loop into x: returns (samples, start, end), where playing [start, end) on repeat has no seam."""
    start = int(LOOP_FROM_SEC * SAMPLE_RATE)
    aim = int(LOOP_TO_SEC * SAMPLE_RATE)
    period = SAMPLE_RATE / nominal_hz(midi)
    span = int(max(period * 2, 64))
    probe = int(max(period * 3, 128))
    ref = x[start:start + probe]
    best, best_err = aim, None
    for end in range(aim - span, aim + span + 1):
        cand = x[end:end + probe]
        err = float(np.sum((cand - ref) ** 2))
        if best_err is None or err < best_err:
            best, best_err = end, err
    end = best
    fade = int(XFADE_SEC * SAMPLE_RATE)
    y = x[: end + int(TAIL_SEC * SAMPLE_RATE)].copy()
    t = np.arange(fade) / fade
    into = np.sin(0.5 * np.pi * t)  # equal-power
    out = np.cos(0.5 * np.pi * t)
    # The fade's last sample sits just before `end`; what follows `end` is then what follows `start`.
    y[end - fade:end] = x[end - fade:end] * out + x[start - fade:start] * into
    # Past the end, what playing on from the start would sound: a cushion for a decoder's rounding.
    tail = len(y) - end
    y[end:] = x[start:start + tail]
    return y, start, end


def client_onset(y: np.ndarray) -> int:
    i = int(np.argmax(np.abs(y) >= CLIENT_ONSET_LEVEL))
    return max(0, i - round(ONSET_BACKOFF_SEC * SAMPLE_RATE))


def cents_sharp(x: np.ndarray, midi: int) -> float:
    """The fundamental against equal temperament, measured on 0.1..1.1 s as the piano's is (tools/build-piano-samples.py)."""
    seg = x[int(0.1 * SAMPLE_RATE): int(1.1 * SAMPLE_RATE)]
    seg = seg - seg.mean()
    n = len(seg) * 16
    spectrum = np.abs(np.fft.rfft(seg * np.hanning(len(seg)), n))
    freqs = np.fft.rfftfreq(n, 1.0 / SAMPLE_RATE)
    f0 = nominal_hz(midi)
    window = np.where((freqs > f0 * 2 ** (-50 / 1200)) & (freqs < f0 * 2 ** (50 / 1200)))[0]
    j = window[int(np.argmax(spectrum[window]))]
    a, b, c = spectrum[j - 1], spectrum[j], spectrum[j + 1]
    shift = 0.5 * (a - c) / (a - 2 * b + c)
    cents = float(1200.0 * np.log2((freqs[j] + shift * (freqs[1] - freqs[0])) / f0))
    # A fundamental too weak to find (a violin's C2) reads as noise: the soundfont is in equal temperament.
    return cents if abs(cents) <= 20 else 0.0


def rms(x: np.ndarray) -> float:
    return float(np.sqrt(np.mean(x ** 2)))


def piano_level() -> float:
    """The piano's level as the players hear it: the mean RMS of its notes' first 300 ms."""
    levels = [rms(sf.read(str(p))[0][: int(RMS_WINDOW_SEC * SAMPLE_RATE)]) for p in sorted(PIANO_WAVS.glob("*.wav"))]
    return float(np.mean(levels))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--soundfont", type=Path, default=ROOT / ".cache" / "soundfont" / "MuseScore_General.sf3")
    args = parser.parse_args()
    if not args.soundfont.is_file():
        args.soundfont.parent.mkdir(parents=True, exist_ok=True)
        print(f"downloading {SOUNDFONT_URL}")
        with urllib.request.urlopen(SOUNDFONT_URL, timeout=300) as resp, open(args.soundfont, "wb") as out:
            out.write(resp.read())

    target = piano_level()
    WEB_DIR.mkdir(parents=True, exist_ok=True)
    (WEB_DIR / "LICENSE.txt").write_text(LICENSE_TEXT)
    total = 0
    with tempfile.TemporaryDirectory() as tmp:
        work = Path(tmp)
        for inst, program, kind in INSTRUMENTS:
            folder = WEB_DIR / inst
            folder.mkdir(parents=True, exist_ok=True)
            notes: dict[int, np.ndarray] = {}
            loops: dict[int, tuple[int, int]] = {}
            for midi in MIDIS:
                x = trim_onset(render(args.soundfont, program, midi, work))
                if kind == "held":
                    y, start, end = make_loop(x, midi)
                    level = rms(y[start:end])
                    gain = target * 10 ** (-HELD_UNDER_DB / 20) / level
                    loops[midi] = (start, end)
                else:
                    y = fade_out(x)
                    gain = target / rms(y[: int(RMS_WINDOW_SEC * SAMPLE_RATE)])
                notes[midi] = y * gain
            # One gain for the instrument, only ever down: its loudest peak at the ceiling at most.
            set_gain = min(1.0, PEAK_CEILING / max(np.abs(y).max() for y in notes.values()))
            tuning: dict[str, float] = {}
            loop_secs: dict[str, list[float]] = {}
            size = 0
            for midi in MIDIS:
                name = note_name(midi)
                y = notes[midi] * set_gain
                tuning[name] = round(cents_sharp(y, midi), 1)
                if midi in loops:
                    c = client_onset(y)
                    start, end = loops[midi]
                    loop_secs[name] = [round((start - c) / SAMPLE_RATE, 5), round((end - c) / SAMPLE_RATE, 5)]
                wav = work / f"{name}.wav"
                sf.write(str(wav), y, SAMPLE_RATE, subtype="PCM_16")
                mp3 = folder / f"{name}.mp3"
                subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", str(wav), "-c:a", "libmp3lame", "-b:a", MP3_BITRATE, str(mp3)], check=True)
                size += mp3.stat().st_size
            meta = {"sampleRate": SAMPLE_RATE, "centsSharp": tuning}
            if loop_secs:
                meta["loop"] = loop_secs
            (folder / "tuning.json").write_text(json.dumps(meta, indent=2) + "\n")
            total += size
            print(f"{inst:8s} {kind:8s} gain {set_gain:5.2f}  {size // 1024} KB")
    print(f"{len(INSTRUMENTS)} instruments, {total // 1024} KB")
    return 0


if __name__ == "__main__":
    sys.exit(main())
