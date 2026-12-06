"""A choir part's rehearsal track as audio: the parts of a sheet played on a soft piano, one voice loud and the
others soft beside it (or every part even), after a bar of count-in clicks, encoded as Ogg Opus (WhatsApp's voice-note
format) or, where this ffmpeg has no Opus encoder, as MP3.

The rules are the web's (``web-site/assets/carol-tracks.js``): the count-in is one bar of clicks on whole beats, the last
on the beat before the first note, the bar's first beat accented; the tempo is the sheet's times the speed; the piano
rings on for a moment after the last note. Pure numpy; ffmpeg only encodes our own PCM, read from a pipe.
"""

from __future__ import annotations

import functools
import math
import shutil
import subprocess
from dataclasses import dataclass

import numpy as np

SAMPLE_RATE = 24000
#: The longest track made: a carol at three-quarter speed is two or three minutes.
MAX_SECONDS = 900.0
#: Every part's notes together.
MAX_NOTES = 4000
RING_OUT_SEC = 1.6
#: Peak level after the mix: -3 dBFS.
PEAK = 10 ** (-3 / 20)
CLICK_GAIN = 0.35
OPUS_BITRATE = "32k"


class RenderError(ValueError):
    """The request cannot be rendered (too long, too many notes, nothing to play); its message is plain."""


@dataclass(frozen=True)
class Encoded:
    data: bytes
    content_type: str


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


def _tone(midi: float, seconds: float) -> np.ndarray:
    """One piano-like note: a few harmonics, a 5 ms attack, an exponential decay, released over 80 ms at its end."""
    hold = max(0.05, seconds)
    n = int((hold + 0.08) * SAMPLE_RATE)
    t = np.arange(n, dtype=np.float32) / SAMPLE_RATE
    freq = 440.0 * 2 ** ((midi - 69) / 12)
    # Higher notes die away sooner, as a piano's strings do.
    decay = 1.2 * 2 ** (-(midi - 60) / 24)
    wave = np.zeros(n, dtype=np.float32)
    for k, amp in ((1, 1.0), (2, 0.45), (3, 0.2), (4, 0.1)):
        if freq * k < SAMPLE_RATE / 2:
            wave += amp * np.sin(2 * np.pi * freq * k * t, dtype=np.float32) * np.exp(-t * k / decay, dtype=np.float32)
    env = np.minimum(1.0, t / 0.005)
    release = t > hold
    env[release] *= np.maximum(0.0, 1.0 - (t[release] - hold) / 0.08)
    return (wave * env * 0.3).astype(np.float32)


def _click(accent: bool) -> np.ndarray:
    n = int(0.03 * SAMPLE_RATE)
    t = np.arange(n, dtype=np.float32) / SAMPLE_RATE
    freq = 2000.0 if accent else 1500.0
    return (np.sin(2 * np.pi * freq * t) * np.exp(-t / 0.006) * (1.0 if accent else 0.7)).astype(np.float32)


def render(parts: dict[str, list[list[float]]], gains: dict[str, float], tempo: float, time_signature: str = "4/4",
           pickup_beats: float = 0.0, with_count_in: bool = True, speed: float = 1.0) -> np.ndarray:
    """The track's samples (float32, mono, ``SAMPLE_RATE``), peak at -3 dBFS. A voice missing from ``gains`` is not
    played; each part's rows are ``[pitchMidi, startBeat, durBeats]``."""
    voices = {v: rows for v, rows in parts.items() if gains.get(v, 0) > 0 and rows}
    if not voices:
        raise RenderError("There are no notes to play.")
    if sum(len(rows) for rows in voices.values()) > MAX_NOTES:
        raise RenderError("That is too many notes for one track.")
    for rows in voices.values():
        for row in rows:
            if len(row) < 3 or not all(math.isfinite(x) for x in row[:3]) or row[2] <= 0 or row[1] < -64 or not 0 < row[0] < 128:
                raise RenderError("A note is not a [pitch, start, length] row.")

    first = min(r[1] for rows in voices.values() for r in rows)
    end = max(r[1] + r[2] for rows in voices.values() for r in rows)
    bpb = beats_per_bar(time_signature)
    clicks = count_in(first, bpb, pickup_beats) if with_count_in else []
    start = clicks[0][0] if clicks else first
    sec_per_beat = 60.0 / max(20.0, float(tempo)) / max(0.25, float(speed))
    total = (end - start) * sec_per_beat + RING_OUT_SEC
    if total > MAX_SECONDS:
        raise RenderError("That track would be longer than fifteen minutes.")

    out = np.zeros(int(math.ceil(total * SAMPLE_RATE)) + SAMPLE_RATE // 10, dtype=np.float32)
    for voice, rows in voices.items():
        gain = float(gains[voice])
        for midi, beat, dur in (r[:3] for r in rows):
            tone = _tone(midi, dur * sec_per_beat) * gain
            at = int(round((beat - start) * sec_per_beat * SAMPLE_RATE))
            stop = min(len(out), at + len(tone))
            out[at:stop] += tone[: stop - at]

    peak = float(np.max(np.abs(out))) if out.size else 0.0
    if peak > 0:
        out *= PEAK / peak
    for beat, accent in clicks:
        click = _click(accent) * CLICK_GAIN
        at = int(round((beat - start) * sec_per_beat * SAMPLE_RATE))
        out[at:at + len(click)] += click[: max(0, len(out) - at)]
    return np.clip(out, -1.0, 1.0)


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
    """Ogg Opus, mono, 48 kHz, ~32 kbps (WhatsApp's voice note); MP3 when this ffmpeg has no Opus encoder."""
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
