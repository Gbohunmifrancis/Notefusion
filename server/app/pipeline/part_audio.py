"""A choir part's rehearsal track as audio: the parts of a sheet played on the recorded soft piano (or another
instrument), one voice loud and the others soft beside it (or every part even), after a bar of count-in clicks, encoded
as Ogg Opus (WhatsApp's voice-note format) or, where this ffmpeg has no Opus encoder, as MP3.

The rules are the web's (``web-site/assets/carol-tracks.js``): the count-in is one bar of clicks on whole beats, the last
on the beat before the first note, the bar's first beat accented; the tempo is the sheet's times the speed; the piano
rings on for a moment after the last note.

The sound is the web's and the phone's rehearsal piano (``web-site/assets/choir.js``, ``mobile/src/lib/synth.ts``): the
same 17 recorded notes (``app/data/samples``), a note the nearest of them run at the rate that puts it on pitch (the
interval plus the cents in ``tuning.json``), held until its end and then let go by the damper (an 80 ms fade inside a
0.35 s ring); a held instrument (sax, trumpet, violin, cello) repeats its seamless loop for as long as the note lasts and
is let go over 0.4 s; the guitar is plucked like the piano. The mix goes through the same soundboard (three damped combs
and an allpass, 7% wet) and the phone's limiter: a gain that only ever turns a pile-up of voices *down* to
``LIMIT_CEILING``, then a soft knee at ``LIMIT_KNEE`` that a single note never reaches. Nothing is normalised up: a soft
part is as soft as it was asked to be. Pure numpy and scipy; ffmpeg only encodes our own PCM, read from a pipe.
"""

from __future__ import annotations

import functools
import json
import logging
import math
import shutil
import subprocess
from dataclasses import dataclass
from pathlib import Path

import numpy as np

logger = logging.getLogger(__name__)

#: The samples' own rate: a note is resampled once, by its pitch ratio, and never again before the encoder.
SAMPLE_RATE = 22050
#: The longest track made: a carol at three-quarter speed is two or three minutes.
MAX_SECONDS = 900.0
#: Every part's notes together.
MAX_NOTES = 4000
#: Silence after the last note's end: its ring, the damper and the soundboard's tail.
RING_OUT_SEC = 1.6
CLICK_GAIN = 0.35
#: 48 kbps: a soft piano through Opus at 32 kbps smears its attacks; a minute is still about 360 kB.
OPUS_BITRATE = "48k"

SAMPLES_DIR = Path(__file__).resolve().parent.parent / "data" / "samples"
SAMPLE_NAMES = ("C2", "Ds2", "Fs2", "A2", "C3", "Ds3", "Fs3", "A3", "C4", "Ds4", "Fs4", "A4", "C5", "Ds5", "Fs5", "A5", "C6")
SAMPLE_MIDI_LOW, SAMPLE_STEP = 36, 3

PIANO = "piano"
#: Every instrument a part may be played on, the piano first (web ``assets/instruments.js``).
INSTRUMENTS = (PIANO, "sax", "trumpet", "violin", "cello", "guitar")

#: The piano's (and a plucked instrument's) damper: an 80 ms fade inside a 0.35 s ring past the note's end.
RELEASE_SEC, DAMPER_TAU_SEC = 0.35, 0.08
#: A held instrument's release (choir.js ``HELD_RELEASE_*``).
HELD_RELEASE_SEC, HELD_RELEASE_TAU_SEC = 0.4, 0.06
MIN_NOTE_SEC = 0.04
#: Decoded samples are trimmed to this onset (an MP3 decoder may keep the encoder's delay); a loop counts from it.
ONSET_LEVEL, ONSET_BACKOFF_SEC = 0.01, 0.002

#: Each note's level: the web's tracks play every note at 0.85 of its part's level (part-audio.js).
NOTE_LEVEL = 0.85
#: A fixed lift for a phone's speaker, the same for every track: the loudest single piano note then peaks near 0.6,
#: under the limiter's ceiling, so one voice is never bent and a soft one stays soft.
OUTPUT_GAIN = 1.6

BOARD_DELAYS_SEC = (0.0297, 0.0371, 0.0411)
BOARD_RT60_SEC, BOARD_DAMP = 0.55, 0.35
BOARD_ALLPASS_SEC, BOARD_ALLPASS_GAIN, BOARD_WET = 0.0051, 0.5, 0.07

#: The phone's limiter (synth.ts ``rideGain``/``softLimit``): windowed peaks held at the ceiling, then a soft knee.
LIMIT_CEILING, LIMIT_BLOCK, LIMIT_HOLD_BLOCKS, LIMIT_KNEE = 0.8, 256, 4, 0.9


class RenderError(ValueError):
    """The request cannot be rendered (too long, too many notes, nothing to play); its message is plain."""


@dataclass(frozen=True)
class Encoded:
    data: bytes
    content_type: str


@dataclass(frozen=True)
class Sample:
    midi: int
    cents: float
    pcm: np.ndarray
    #: A held instrument's loop, in samples from the trimmed onset; None for a struck or plucked one.
    loop: tuple[int, int] | None


def beats_per_bar(time_signature: str | None) -> float:
    try:
        top, bottom = (int(x) for x in str(time_signature or "4/4").split("/"))
        return top * 4 / bottom if top > 0 and bottom > 0 else 4.0
    except ValueError:
        return 4.0


def count_in(first_beat: float, bpb: float, pickup_beats: float = 0.0) -> list[tuple[float, bool]]:
    """The count-in's clicks as (beat, accented): one bar of whole beats up to the first note. The bar line falls
    ``pickup_beats`` after the first note (none: on it), and a click on it is accented."""
    lead = max(1, round(bpb))
    first_click = math.ceil(first_beat - 1e-9) - lead
    origin = first_beat + max(0.0, pickup_beats)
    clicks = []
    b = first_click
    while b < first_beat - 1e-9:
        in_bar = (b - origin) % bpb
        clicks.append((float(b), min(in_bar, bpb - in_bar) < 1e-9))
        b += 1
    return clicks


def _decode(path: Path) -> np.ndarray:
    """One sample file as mono float32 at ``SAMPLE_RATE``: soundfile reads FLAC and (libsndfile 1.1+) MP3; ffmpeg else."""
    try:
        import soundfile as sf

        pcm, rate = sf.read(str(path), dtype="float32", always_2d=True)
        pcm = pcm.mean(axis=1)
    except Exception:  # noqa: BLE001 - an older libsndfile without MP3: ffmpeg reads our own file instead
        ffmpeg = shutil.which("ffmpeg")
        if not ffmpeg:
            raise
        done = subprocess.run(
            [ffmpeg, "-v", "error", "-nostdin", "-protocol_whitelist", "file", "-i", str(path), "-ac", "1",
             "-ar", str(SAMPLE_RATE), "-f", "f32le", "pipe:1"], capture_output=True, timeout=30, check=True)
        pcm, rate = np.frombuffer(done.stdout, dtype="<f4").astype(np.float32), SAMPLE_RATE
    if rate != SAMPLE_RATE and len(pcm) > 1:
        n = int(round(len(pcm) * SAMPLE_RATE / rate))
        pcm = np.interp(np.arange(n) * (rate / SAMPLE_RATE), np.arange(len(pcm)), pcm).astype(np.float32)
    return pcm


def _trim_onset(pcm: np.ndarray) -> np.ndarray:
    loud = np.flatnonzero(np.abs(pcm) >= ONSET_LEVEL)
    if loud.size == 0:
        return pcm
    return pcm[max(0, int(loud[0]) - int(round(ONSET_BACKOFF_SEC * SAMPLE_RATE))):]


@functools.lru_cache(maxsize=len(INSTRUMENTS))
def samples_of(instrument: str) -> tuple[Sample, ...]:
    """The instrument's 17 notes, read once per process (FLAC for the piano, the web's MP3s for the rest)."""
    if instrument not in INSTRUMENTS:
        raise RenderError("That instrument is not one I can play.")
    folder = SAMPLES_DIR / instrument
    tuning = json.loads((folder / "tuning.json").read_text(encoding="utf-8"))
    cents, loops = tuning.get("centsSharp") or {}, tuning.get("loop") or {}
    ext = ".flac" if instrument == PIANO else ".mp3"
    out = []
    for i, name in enumerate(SAMPLE_NAMES):
        pcm = _trim_onset(_decode(folder / (name + ext)))
        loop = None
        lp = loops.get(name)
        if isinstance(lp, list) and len(lp) == 2:
            a, b = int(round(lp[0] * SAMPLE_RATE)), int(round(lp[1] * SAMPLE_RATE))
            if 0 <= a < b <= len(pcm) - 1:
                loop = (a, b)
        out.append(Sample(SAMPLE_MIDI_LOW + i * SAMPLE_STEP, float(cents.get(name) or 0.0), pcm, loop))
    return tuple(out)


def _playable(instrument: str) -> tuple[Sample, ...]:
    """The instrument's notes, or the piano's when its pack cannot be read (a part never goes silent, as on the web)."""
    if instrument == PIANO:
        return samples_of(PIANO)
    try:
        return samples_of(instrument)
    except RenderError:
        raise
    except Exception as ex:  # noqa: BLE001 - logged; the piano plays the part
        logger.warning("part_audio instrument=%s unreadable (%s): the piano plays it", instrument, type(ex).__name__)
        return samples_of(PIANO)


def _smooth_ramp(n: int) -> np.ndarray:
    """Raised cosine from 1 down to 0 over ``n`` samples (the damper's last sample is silence)."""
    if n <= 1:
        return np.zeros(max(0, n), dtype=np.float64)
    return 0.5 + 0.5 * np.cos(np.pi * np.arange(n) / (n - 1))


def _note(samples: tuple[Sample, ...], midi: float, seconds: float) -> np.ndarray:
    """One note: the nearest sample at the rate that puts it on pitch, held ``seconds`` (looped if it is a held
    instrument's), then let go: an exponential fade inside the release, ending on zero."""
    best = min(samples, key=lambda s: abs(s.midi - midi))
    held = best.loop is not None
    release = HELD_RELEASE_SEC if held else RELEASE_SEC
    tau = HELD_RELEASE_TAU_SEC if held else DAMPER_TAU_SEC
    hold = int(math.floor(max(seconds, MIN_NOTE_SEC) * SAMPLE_RATE))
    tail = int(round(release * SAMPLE_RATE))
    rate = 2 ** ((midi - best.midi) / 12 - best.cents / 1200)
    pos = np.arange(hold + tail, dtype=np.float64) * rate
    pcm = best.pcm
    if held:
        start, end = best.loop
        over = pos >= end
        pos[over] = start + np.mod(pos[over] - start, end - start)
    else:
        # A note that outlives the recording simply fades with it.
        pos = pos[pos < len(pcm) - 1]
    out = np.interp(pos, np.arange(len(pcm)), pcm)
    if len(out) > hold:
        k = np.arange(len(out) - hold, dtype=np.float64)
        out[hold:] *= np.exp(-k / (tau * SAMPLE_RATE)) * _smooth_ramp(tail)[: len(k)]
    return out


@functools.lru_cache(maxsize=1)
def _board_impulse() -> np.ndarray:
    """The soundboard as an impulse response (choir.js ``boardImpulse``): the comb network run on a unit impulse,
    through the allpass, at its wet level."""
    n = int(math.ceil(0.7 * SAMPLE_RATE))
    wet = np.zeros(n)
    for delay_sec in BOARD_DELAYS_SEC:
        d = int(round(delay_sec * SAMPLE_RATE))
        g = 10 ** (-3 * d / (BOARD_RT60_SEC * SAMPLE_RATE))
        y = np.zeros(n)
        s = 0.0
        for i in range(n):
            s = (1 - BOARD_DAMP) * (y[i - d] if i >= d else 0.0) + BOARD_DAMP * s
            y[i] = (1.0 if i == 0 else 0.0) + g * s
        wet += y
    ap = int(round(BOARD_ALLPASS_SEC * SAMPLE_RATE))
    o = np.zeros(n)
    for i in range(n):
        o[i] = -BOARD_ALLPASS_GAIN * wet[i] + (wet[i - ap] if i >= ap else 0.0) + BOARD_ALLPASS_GAIN * (o[i - ap] if i >= ap else 0.0)
    return BOARD_WET * o


def _soundboard(dry: np.ndarray) -> np.ndarray:
    from scipy.signal import fftconvolve

    return dry + fftconvolve(dry, _board_impulse())[: len(dry)]


def _ride_gain(x: np.ndarray) -> np.ndarray:
    """The limiter's first stage (synth.ts ``rideGain``): each block's peak widened over ``LIMIT_HOLD_BLOCKS`` either
    side, a gain of min(1, ceiling / peak), raised-cosine between block centres. Only ever turns the mix down."""
    from scipy.ndimage import maximum_filter1d

    n = len(x)
    if n == 0:
        return x
    blocks = int(math.ceil(n / LIMIT_BLOCK))
    padded = np.zeros(blocks * LIMIT_BLOCK)
    padded[:n] = np.abs(x)
    peak = padded.reshape(blocks, LIMIT_BLOCK).max(axis=1)
    held = maximum_filter1d(peak, size=2 * LIMIT_HOLD_BLOCKS + 1, mode="nearest")
    gain = np.minimum(1.0, LIMIT_CEILING / np.maximum(held, 1e-9))
    if blocks == 1:
        return x * gain[0]
    half = LIMIT_BLOCK // 2
    i = np.arange(n)
    idx = np.clip((i - half) // LIMIT_BLOCK, 0, blocks - 2)
    k = np.clip(i - (idx * LIMIT_BLOCK + half), 0, LIMIT_BLOCK)
    w = 0.5 - 0.5 * np.cos(np.pi * k / LIMIT_BLOCK)
    return x * (gain[idx] + (gain[idx + 1] - gain[idx]) * w)


def soft_limit(x: np.ndarray) -> np.ndarray:
    """Identity up to ``LIMIT_KNEE``, tanh over the rest: bounded below 1, and a signal under the knee is untouched."""
    a = np.abs(x)
    span = 1 - LIMIT_KNEE
    return np.where(a <= LIMIT_KNEE, x, np.sign(x) * (LIMIT_KNEE + span * np.tanh((a - LIMIT_KNEE) / span)))


def _click(accent: bool) -> np.ndarray:
    n = int(0.03 * SAMPLE_RATE)
    t = np.arange(n, dtype=np.float64) / SAMPLE_RATE
    freq = 2000.0 if accent else 1500.0
    ramp = np.minimum(1.0, np.arange(n) / 8.0)
    return np.sin(2 * np.pi * freq * t) * np.exp(-t / 0.006) * ramp * (1.0 if accent else 0.7)


def render(parts: dict[str, list[list[float]]], gains: dict[str, float], tempo: float, time_signature: str = "4/4",
           pickup_beats: float = 0.0, with_count_in: bool = True, speed: float = 1.0, instrument: str = PIANO,
           instruments: dict[str, str] | None = None) -> np.ndarray:
    """The track's samples (float32, mono, ``SAMPLE_RATE``), bounded below 1. A voice missing from ``gains`` is not
    played; each part's rows are ``[pitchMidi, startBeat, durBeats]`` (a fourth value, the note's confidence 0 to 1,
    sets its velocity as the web's player does). Each voice is played on ``instruments[voice]``, else ``instrument``."""
    voices = {v: rows for v, rows in parts.items() if gains.get(v, 0) > 0 and rows}
    if not voices:
        raise RenderError("There are no notes to play.")
    if sum(len(rows) for rows in voices.values()) > MAX_NOTES:
        raise RenderError("That is too many notes for one track.")
    for rows in voices.values():
        for row in rows:
            if len(row) < 3 or not all(math.isfinite(x) for x in row[:3]) or row[2] <= 0 or row[1] < -64 or not 0 < row[0] < 128:
                raise RenderError("A note is not a [pitch, start, length] row.")
    played = {v: (instruments or {}).get(v) or instrument for v in voices}
    if any(i not in INSTRUMENTS for i in played.values()):
        raise RenderError("That instrument is not one I can play.")

    first = min(r[1] for rows in voices.values() for r in rows)
    end = max(r[1] + r[2] for rows in voices.values() for r in rows)
    bpb = beats_per_bar(time_signature)
    clicks = count_in(first, bpb, pickup_beats) if with_count_in else []
    start = clicks[0][0] if clicks else first
    sec_per_beat = 60.0 / max(20.0, float(tempo)) / max(0.25, float(speed))
    total = (end - start) * sec_per_beat + RING_OUT_SEC
    if total > MAX_SECONDS:
        raise RenderError("That track would be longer than fifteen minutes.")

    out = np.zeros(int(math.ceil(total * SAMPLE_RATE)) + SAMPLE_RATE // 10, dtype=np.float64)
    made: dict[tuple[str, float, int], np.ndarray] = {}
    for voice, rows in voices.items():
        gain = float(gains[voice]) * NOTE_LEVEL * OUTPUT_GAIN
        inst = played[voice]
        samples = _playable(inst)
        for row in rows:
            midi, beat, dur = row[:3]
            conf = row[3] if len(row) > 3 and math.isfinite(row[3]) else 1.0
            velocity = 0.55 + 0.35 * min(max(conf, 0.0), 1.0) if len(row) > 3 else 1.0
            key = (inst, float(midi), int(math.floor(max(dur * sec_per_beat, MIN_NOTE_SEC) * SAMPLE_RATE)))
            tone = made.get(key)
            if tone is None:
                tone = made[key] = _note(samples, float(midi), dur * sec_per_beat)
            at = int(round((beat - start) * sec_per_beat * SAMPLE_RATE))
            stop = min(len(out), at + len(tone))
            if stop > at:
                out[at:stop] += tone[: stop - at] * (gain * velocity)

    out = _soundboard(out)
    for beat, accent in clicks:
        click = _click(accent) * CLICK_GAIN
        at = int(round((beat - start) * sec_per_beat * SAMPLE_RATE))
        n = max(0, min(len(click), len(out) - at))
        out[at:at + n] += click[:n]
    return soft_limit(_ride_gain(out)).astype(np.float32)


@functools.lru_cache(maxsize=1)
def opus_available() -> bool:
    """Whether this ffmpeg can write Opus (Debian's can; the fallback is MP3)."""
    ffmpeg = shutil.which("ffmpeg")
    if not ffmpeg:
        return False
    try:
        listed = subprocess.run([ffmpeg, "-hide_banner", "-encoders"], capture_output=True, text=True, timeout=20).stdout
    except (OSError, subprocess.SubprocessError):
        return False
    return " libopus " in listed


def encode(samples: np.ndarray) -> Encoded:
    """Ogg Opus, mono, 48 kHz, ~48 kbps (WhatsApp's voice note); MP3 when this ffmpeg has no Opus encoder."""
    ffmpeg = shutil.which("ffmpeg")
    if not ffmpeg:
        raise RuntimeError("ffmpeg is not installed")
    pcm = (np.clip(samples, -1.0, 1.0) * 32767).astype("<i2").tobytes()
    if opus_available():
        codec = ["-c:a", "libopus", "-b:a", OPUS_BITRATE, "-application", "audio", "-ar", "48000", "-f", "ogg"]
        content_type = "audio/ogg"
    else:
        codec = ["-c:a", "libmp3lame", "-b:a", "64k", "-f", "mp3"]
        content_type = "audio/mpeg"
    # Our own PCM from a pipe: nothing outside is read, and only the pipe may be opened.
    done = subprocess.run(
        [ffmpeg, "-v", "error", "-nostdin", "-protocol_whitelist", "pipe", "-f", "s16le", "-ar", str(SAMPLE_RATE),
         "-ac", "1", "-i", "pipe:0", "-ac", "1", *codec, "pipe:1"],
        input=pcm, capture_output=True, timeout=120, check=False)
    if done.returncode != 0 or not done.stdout:
        raise RuntimeError(f"ffmpeg could not encode the track ({done.returncode})")
    return Encoded(done.stdout, content_type)
