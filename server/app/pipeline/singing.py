"""How much of a song is sung, and where it is rapped or spoken (a song's separated vocal only).

Afrobeats and Nigerian hip hop mix sung hooks with rapped verses and chants. A sung line holds
notes; a rapped one glides through syllables like speech, and read as a tune it came out as a
spray of short notes that were never sung. So before the notes are read, the vocal's pitch
track (``vocal.track``) is judged in 4-second windows a second apart on three things:

  steady   the share of its voiced frames that hold a pitch (within 0.35 st of their
           160 ms median, for at least 0.12 s)
  hold     how long those held pitches last (median, seconds)
  in tune  the share of held frames within 0.2 st of the song's own semitone grid

A logistic rule on them (``_sung_probability``) gives each window the chance it is sung.
Fitted on 4-second windows of: 40 real singers (Vocadito, many untrained), the vocal stems of
five sung hooks from Apple Music Nigeria's top songs (19 Nov 2026), read speech (LibriSpeech)
and the vocal stems of three Nigerian rap previews: sung hooks 99% sung, real singers 89%,
speech 12%, the rap previews 29% (verses rapped, hooks sung, as they are).

Each second takes the mean of the windows over it; a run of seconds read as rapped
(under ``RAPPED_BELOW``) for at least ``MIN_RAPPED_SECONDS``, averaging under
``RUN_MEAN_BELOW``, is a rapped section, and
everything else the voice sings stays sung: an unsure stretch keeps its notes. A rapped
section is silenced in the vocal before its notes are read (``mask``) and its words are
kept as lyrics (``app.pipeline.lyrics``).

``Singing.score`` (0-100) is how much of the voice is a tune to write down, and how clearly:
the sung share of the voiced seconds, times 0.6 + 0.4 x the mean sung probability over them.
"""

from __future__ import annotations

from dataclasses import dataclass, field

import numpy as np

from app.pipeline import vocal

WINDOW_SECONDS = 4.0
WINDOW_HOP_SECONDS = 1.0
STEADY_BAND_ST = 0.35
STEADY_MIN_SECONDS = 0.12
IN_TUNE_ST = 0.2
# A window is judged only with enough voice in it.
MIN_PRESENT_SHARE = 0.3
MIN_VOICED_FRAMES = 20
# The logistic rule (see the module notes): bias, steady, ln(hold), in tune.
_COEF = (-2.0, 6.0, 3.6, 3.3)
# A second under this chance of being sung is a rapped one ...
RAPPED_BELOW = 0.35
# ... and only a run of them this long, and this far under on average, is a rapped section;
# otherwise the notes stay. Rap verses average 0.10-0.20 over their run; an untrained singer
# misread (2 of Vocadito's 40 takes) 0.24.
MIN_RAPPED_SECONDS = 6
RUN_MEAN_BELOW = 0.22
# Rapped sections are left out of the notes only when at least this much singing is left;
# a song rapped nearly throughout is read whole, as before, and its score says so.
MIN_SUNG_SECONDS_TO_MASK = 8.0
# Voiceless gaps up to this long inside a section of one kind do not break it.
BRIDGE_SECONDS = 3

LABELS = ((80, "Very melodic"), (60, "Mostly sung"), (40, "Sung and rapped"), (20, "Mostly rapped"), (0, "Rapped or spoken"))


@dataclass(frozen=True)
class Section:
    start: float
    end: float
    kind: str  # "sung" | "rapped"


@dataclass
class Singing:
    score: int
    label: str
    sung_seconds: float
    rapped_seconds: float
    sections: list[Section] = field(default_factory=list)

    @property
    def rapped(self) -> list[Section]:
        return [s for s in self.sections if s.kind == "rapped"]

    def as_dict(self) -> dict:
        return {
            "score": self.score, "label": self.label,
            "sung_seconds": round(self.sung_seconds, 1), "rapped_seconds": round(self.rapped_seconds, 1),
            "sections": [{"start": round(s.start, 2), "end": round(s.end, 2), "kind": s.kind} for s in self.sections],
        }


def label_for(score: int) -> str:
    return next(name for floor, name in LABELS if score >= floor)


def _steady(midi: np.ndarray, hop: float) -> tuple[np.ndarray, list[tuple[int, int, float]]]:
    """Frames that hold a pitch, and the runs they make: (first frame, end frame, median pitch)."""
    voiced = ~np.isnan(midi)
    n = midi.size
    med = np.full(n, np.nan)
    for i in np.flatnonzero(voiced):
        med[i] = np.nanmedian(midi[max(0, i - 3): i + 4])
    near = voiced & (np.abs(midi - med) < STEADY_BAND_ST)
    steady = np.zeros(n, dtype=bool)
    runs: list[tuple[int, int, float]] = []
    i = 0
    while i < n:
        if not near[i]:
            i += 1
            continue
        j = i
        while j < n and near[j]:
            j += 1
        if (j - i) * hop >= STEADY_MIN_SECONDS:
            steady[i:j] = True
            runs.append((i, j, float(np.nanmedian(midi[i:j]))))
        i = j
    return steady, runs


def _sung_probability(steady: float, hold: float, in_tune: float) -> float:
    b, a1, a2, a3 = _COEF
    z = b + a1 * steady + a2 * np.log(max(hold, 0.05)) + a3 * in_tune
    return float(1.0 / (1.0 + np.exp(-z)))


def window_probabilities(c: vocal.Contour) -> tuple[np.ndarray, np.ndarray]:
    """Each window's start (seconds) and its chance of being sung (NaN without enough voice)."""
    t, m = c.times, c.midi
    if t.size < 2:
        return np.zeros(0), np.zeros(0)
    hop = float(t[1] - t[0])
    loud = float(np.percentile(c.rms, 95)) if c.rms.size else 0.0
    present = c.rms > loud * 10 ** (-30 / 20) if loud > 0 else np.zeros(t.size, dtype=bool)
    voiced = ~np.isnan(m)
    steady, runs = _steady(m, hop)
    run_of = np.full(t.size, -1)
    for k, (a, b, _p) in enumerate(runs):
        run_of[a:b] = k
    held = m[steady]
    offset = float(np.angle(np.mean(np.exp(2j * np.pi * held))) / (2 * np.pi)) if held.size else 0.0
    off_grid = np.abs(((m - offset + 0.5) % 1.0) - 0.5)

    starts = np.arange(0.0, max(0.0, float(t[-1]) - WINDOW_SECONDS) + 1e-6, WINDOW_HOP_SECONDS)
    probs = np.full(starts.size, np.nan)
    for w, a in enumerate(starts):
        s = (t >= a) & (t < a + WINDOW_SECONDS)
        if not s.any() or present[s].mean() < MIN_PRESENT_SHARE or voiced[s].sum() < MIN_VOICED_FRAMES:
            continue
        steady_share = steady[s].sum() / voiced[s].sum()
        in_tune = float((off_grid[s & steady] < IN_TUNE_ST).mean()) if (s & steady).sum() >= 8 else 0.5
        ids = set(run_of[s & steady].tolist()) - {-1}
        hold = float(np.median([(runs[k][1] - runs[k][0]) * hop for k in ids])) if ids else 0.0
        probs[w] = _sung_probability(steady_share, hold, in_tune)
    return starts, probs


def assess(c: vocal.Contour) -> Singing:
    """How much of the voice in ``c`` is sung, and its rapped sections."""
    starts, probs = window_probabilities(c)
    duration = float(c.times[-1]) if c.times.size else 0.0
    seconds = int(np.ceil(duration))
    per_second = np.full(seconds, np.nan)
    for k in range(seconds):
        covering = probs[(starts <= k) & (starts + WINDOW_SECONDS > k)]
        covering = covering[~np.isnan(covering)]
        if covering.size:
            per_second[k] = float(np.mean(covering))

    kinds = np.full(seconds, "", dtype=object)
    voiced = ~np.isnan(per_second)
    kinds[voiced] = "sung"
    # Rapped runs (bridging short voiceless gaps), kept only when long enough.
    k = 0
    while k < seconds:
        if not (voiced[k] and per_second[k] < RAPPED_BELOW):
            k += 1
            continue
        j, last, gap = k, k, 0
        while j < seconds and gap <= BRIDGE_SECONDS:
            if voiced[j] and per_second[j] < RAPPED_BELOW:
                last, gap = j, 0
            elif voiced[j]:
                break
            else:
                gap += 1
            j += 1
        run = [per_second[x] for x in range(k, last + 1) if voiced[x]]
        if len(run) >= MIN_RAPPED_SECONDS and float(np.mean(run)) < RUN_MEAN_BELOW:
            for x in range(k, last + 1):
                if voiced[x]:
                    kinds[x] = "rapped"
        k = last + 1

    sections = _sections(kinds, duration)
    sung = float(sum(1 for x in kinds if x == "sung"))
    rapped = float(sum(1 for x in kinds if x == "rapped"))
    voice = sung + rapped
    if voice < 3:
        return Singing(0, "No singing heard", sung, rapped, sections)
    clarity = float(np.nanmean(per_second[kinds == "sung"])) if sung else 0.0
    score = int(round(100 * (sung / voice) * (0.6 + 0.4 * clarity)))
    return Singing(score, label_for(score), sung, rapped, sections)


def _sections(kinds: np.ndarray, duration: float) -> list[Section]:
    """Runs of one kind over voiced seconds; voiceless gaps up to ``BRIDGE_SECONDS`` inside a run are its own."""
    out: list[Section] = []
    k, n = 0, kinds.size
    while k < n:
        if not kinds[k]:
            k += 1
            continue
        kind, j, last = kinds[k], k, k
        while j < n:
            if kinds[j] == kind:
                last = j
            elif kinds[j] or j - last > BRIDGE_SECONDS:
                break
            j += 1
        out.append(Section(float(k), float(min(duration, last + 1)), kind))
        k = last + 1
    return out


def mask(y: np.ndarray, sr: int, sections: list[Section], fade_seconds: float = 0.03) -> np.ndarray:
    """``y`` with each rapped section silenced (short fades either side), the rest untouched."""
    out = np.array(y, dtype=np.float32, copy=True)
    fade = max(1, int(fade_seconds * sr))
    for s in sections:
        if s.kind != "rapped":
            continue
        a, b = max(0, int(s.start * sr)), min(out.size, int(s.end * sr))
        if b <= a:
            continue
        out[a:b] = 0.0
        if a - fade > 0:
            out[a - fade:a] *= np.linspace(1.0, 0.0, fade, dtype=np.float32)
        if b + fade < out.size:
            out[b:b + fade] *= np.linspace(0.0, 1.0, fade, dtype=np.float32)
    return out


def mask_contour(c: vocal.Contour, sections: list[Section]) -> vocal.Contour:
    """``c`` with the frames of each rapped section unvoiced."""
    midi = np.array(c.midi, copy=True)
    for s in sections:
        if s.kind == "rapped":
            midi[(c.times >= s.start) & (c.times < s.end)] = np.nan
    return vocal.Contour(times=c.times, midi=midi, voiced_prob=c.voiced_prob, rms=c.rms, rms_fast=c.rms_fast,
                         stable=c.stable, onset=c.onset)
