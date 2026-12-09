"""A practice groove: a ~30 s percussion loop a generator made at a requested tempo and meter, measured, stretched to
exactly that tempo and cut from its first downbeat to a whole number of bars, as an MP3 the web app loops under a sheet.

Generators follow a tempo closely but not exactly (a loop asked at 100 came back at 99.4) and start a beat or so in,
so the loop is never used as it comes: its beats are tracked and fitted by a line (half and double readings folded to
the asked tempo), a loop more than ``MAX_OFF`` away from it is refused, ffmpeg ``atempo`` stretches it by the ratio, and
the cut starts on the downbeat the beats and the low-end accents agree on. Every ffmpeg call reads the outside file under
``INPUT_GUARD``.
"""

from __future__ import annotations

import subprocess
import tempfile
from dataclasses import dataclass
from pathlib import Path

import numpy as np

from app.config import TEMP_PREFIX
from app.pipeline.ffmpeg_input import INPUT_GUARD

SAMPLE_RATE = 22050
HOP = 128
N_FFT = 1024
#: The kick's band, read off the STFT directly.
LOW_FMAX = 250
#: A loop whose measured tempo (after folding) is further than this from the asked one is refused.
MAX_OFF = 0.08
MP3_BITRATE = "128k"
MIN_BARS = 2
MAX_SECONDS = 120.0
BEATS_PER_BAR = {"4/4": 4, "3/4": 3}
FFMPEG_TIMEOUT = 60


class GrooveError(Exception):
    """The loop cannot be used (unreadable, silent, too short for two bars)."""


class OffTempo(GrooveError):
    """The loop's tempo is more than ``MAX_OFF`` from the asked one."""

    def __init__(self, measured: float, asked: float):
        super().__init__(f"The loop measures {measured:.1f} BPM, asked {asked:.0f}.")
        self.measured = measured


@dataclass(frozen=True)
class Fitted:
    mp3: bytes
    bars: int
    seconds: float
    measured_bpm: float


def _decode(path: str, out: Path) -> np.ndarray:
    cmd = ["ffmpeg", "-nostdin", "-v", "error", "-y", *INPUT_GUARD, "-i", str(path), "-t", str(MAX_SECONDS),
           "-ac", "1", "-ar", str(SAMPLE_RATE), "-f", "wav", str(out)]
    done = subprocess.run(cmd, capture_output=True, timeout=FFMPEG_TIMEOUT)
    if done.returncode != 0 or not out.exists():
        raise GrooveError("The loop could not be read.")
    import soundfile as sf

    y, _ = sf.read(str(out), dtype="float32")
    return y


def _fold(measured: float, asked: float) -> float:
    """The reading, or half or double of it, nearest the asked tempo."""
    return min((measured * k for k in (0.5, 1.0, 2.0)), key=lambda m: abs(np.log(m / asked)))


def fit(path: str, tempo: int, meter: str) -> Fitted:
    """The loop at ``path`` as an MP3 of whole bars at exactly ``tempo`` BPM, its first downbeat at 0."""
    import librosa

    beats_per_bar = BEATS_PER_BAR.get(meter)
    if beats_per_bar is None:
        raise GrooveError(f"Unsupported meter {meter!r}.")
    with tempfile.TemporaryDirectory(prefix=TEMP_PREFIX) as tmp:
        work = Path(tmp)
        y = _decode(path, work / "in.wav")
        if len(y) < SAMPLE_RATE * 3:
            raise GrooveError("The loop is too short.")
        env = librosa.onset.onset_strength(y=y, sr=SAMPLE_RATE, hop_length=HOP)
        if not np.isfinite(env).all() or env.max() <= 1e-3:
            raise GrooveError("The loop is silent.")
        _, frames = librosa.beat.beat_track(onset_envelope=env, sr=SAMPLE_RATE, hop_length=HOP, start_bpm=tempo,
                                            tightness=200, trim=False)
        if len(frames) < 2 * beats_per_bar:
            raise GrooveError("No steady beat was found in the loop.")
        times = librosa.frames_to_time(frames, sr=SAMPLE_RATE, hop_length=HOP)
        # Beats the tracker found at half or double the loop's pulse are a whole multiple apart: take the median
        # gap as the pulse and fit a line through the beats lying on it.
        gap = float(np.median(np.diff(times)))
        index = np.round((times - times[0]) / gap)
        step, _ = np.polyfit(index, times, 1)
        tracked = 60.0 / step
        measured = _fold(tracked, tempo)
        if abs(measured / tempo - 1.0) > MAX_OFF:
            raise OffTempo(measured, tempo)
        # The tracker's line is good to a fraction of a percent, which over 30 s is a tenth of a second: the period
        # is settled finally by the comb of beats gathering most onset, searched within 1.5% of it.
        env_lin, low_lin = _flux(y)
        beat, offset = _refine(env_lin, 60.0 / measured)
        measured = 60.0 / beat
        down = _first_downbeat(len(y) / SAMPLE_RATE, env_lin, low_lin, offset, beat, beats_per_bar)
        factor = tempo / measured                   # atempo: > 1 plays faster
        ratio = measured / tempo                    # a loop second becomes this many seconds
        bar_out = beats_per_bar * 60.0 / tempo
        start_out = down * ratio
        total_out = (len(y) / SAMPLE_RATE) * ratio
        bars = int((total_out - start_out + 0.02) // bar_out)
        if bars < MIN_BARS:
            raise GrooveError("The loop is too short for two bars.")
        seconds = bars * bar_out
        out = work / "fit.mp3"
        flt = (f"atempo={factor:.6f},atrim=start={start_out:.5f}:duration={seconds:.5f},asetpts=PTS-STARTPTS")
        cmd = ["ffmpeg", "-nostdin", "-v", "error", "-y", *INPUT_GUARD, "-i", str(path), "-t", str(MAX_SECONDS),
               "-af", flt, "-ac", "1", "-ar", "44100", "-c:a", "libmp3lame", "-b:a", MP3_BITRATE, str(out)]
        done = subprocess.run(cmd, capture_output=True, timeout=FFMPEG_TIMEOUT)
        if done.returncode != 0 or not out.exists():
            raise GrooveError("The loop could not be stretched.")
        return Fitted(mp3=out.read_bytes(), bars=bars, seconds=round(seconds, 4), measured_bpm=round(measured, 2))


def _flux(y: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    """Linear spectral flux (all bands, and below ``LOW_FMAX``) per hop. Linear, not the log-mel envelope the tempo is
    tracked on: the log makes a quiet hat's onset as big as a kick's, and the accents are what tell the downbeat."""
    import librosa

    mag = np.abs(librosa.stft(y, n_fft=N_FFT, hop_length=HOP))
    rise = np.maximum(np.diff(mag, axis=1, prepend=mag[:, :1]), 0.0)
    return rise.sum(axis=0), rise[:int(LOW_FMAX * N_FFT / SAMPLE_RATE) + 1].sum(axis=0)


def _refine(env: np.ndarray, beat: float) -> tuple[float, float]:
    """(period, offset in seconds) of the beat comb that gathers most onset, the period within 1.5% of ``beat``."""
    frame = HOP / SAMPLE_RATE
    positions = np.arange(len(env)) * frame
    best = (-1.0, beat, 0.0)
    for period in np.linspace(beat * 0.985, beat * 1.015, 121):
        for offset in np.arange(0.0, period, frame):
            ticks = np.arange(offset, positions[-1], period)
            score = float(np.interp(ticks, positions, env).sum())
            if score > best[0]:
                best = (score, float(period), float(offset))
    return best[1], best[2]


def _first_downbeat(duration: float, env: np.ndarray, low: np.ndarray, offset: float, beat: float,
                    beats_per_bar: int) -> float:
    """The loop second of the first downbeat. The beats are the comb (``offset``, ``beat``); each beat's place in the
    bar is scored by its low-end energy (the kick), with a little of the whole onset beside it, and the phase scoring
    highest is bar 1: a groove that kicks on 1 and 3 is told apart by its stronger 1, and phases within 2% of each
    other (a true tie) go to the earliest."""
    n = len(env)
    grid = np.arange(offset, duration, beat)

    def at(t: float, curve: np.ndarray) -> float:
        f = int(round(t * SAMPLE_RATE / HOP))
        lo, hi = max(0, f - 3), min(n, f + 4)
        return float(curve[lo:hi].max()) if hi > lo else 0.0

    scale_low, scale_all = max(float(low.max()), 1e-9), max(float(env.max()), 1e-9)
    scores = []
    for phase in range(beats_per_bar):
        beats = grid[phase::beats_per_bar]
        k = max(1, len(beats))
        scores.append(sum(at(t, low) / scale_low + 0.1 * at(t, env) / scale_all for t in beats) / k)
    best = max(scores)
    phase = next(p for p, sc in enumerate(scores) if sc >= best * 0.98)
    start = float(grid[phase])
    # not in the silence before the loop's first hit: move on by whole bars
    heard = np.nonzero(env > 0.2 * env.max())[0]
    first_hit = float(heard[0]) * HOP / SAMPLE_RATE if heard.size else 0.0
    while start < first_hit - 0.1 * beat:
        start += beats_per_bar * beat
    # snap to the strongest onset within a quarter beat, where the hit really begins
    f0 = int(round(start * SAMPLE_RATE / HOP))
    reach = int(0.25 * beat * SAMPLE_RATE / HOP)
    lo, hi = max(0, f0 - reach), min(n, f0 + reach + 1)
    peak = lo + int(np.argmax(env[lo:hi]))
    return max(0.0, peak * HOP / SAMPLE_RATE - 0.02)
