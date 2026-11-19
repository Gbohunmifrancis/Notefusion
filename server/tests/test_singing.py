"""How much of a song's voice is sung, and where it is rapped (app/pipeline/singing.py)."""

from __future__ import annotations

import numpy as np

from app.pipeline import singing, vocal

HOP = vocal.HOP / vocal.SAMPLE_RATE


def _contour(midi: np.ndarray) -> vocal.Contour:
    n = midi.size
    times = np.arange(n) * HOP
    return vocal.Contour(times=times, midi=midi, voiced_prob=np.ones(n), rms=np.ones(n), rms_fast=np.ones(n))


def _sung(seconds: float, rng: np.random.Generator) -> np.ndarray:
    """Held notes of 0.4-0.7 s on a scale, a little vibrato, a breath now and then."""
    out = []
    scale = [60, 62, 64, 65, 67, 69, 71, 72]
    while len(out) * HOP < seconds:
        length = int(rng.uniform(0.4, 0.7) / HOP)
        pitch = float(rng.choice(scale))
        k = np.arange(length)
        out.extend(pitch + 0.08 * np.sin(2 * np.pi * 5.5 * k * HOP))
        if rng.random() < 0.15:
            out.extend([np.nan] * int(0.2 / HOP))
    return np.array(out[: int(seconds / HOP)])


def _rapped(seconds: float, rng: np.random.Generator) -> np.ndarray:
    """Speech-like: syllables of 0.1-0.2 s gliding through pitch off any scale, short gaps between."""
    out = []
    centre = 57.0
    while len(out) * HOP < seconds:
        length = max(3, int(rng.uniform(0.1, 0.2) / HOP))
        start = centre + rng.uniform(-3, 3)
        out.extend(start + np.linspace(0, rng.uniform(-1.5, 1.5), length))
        out.extend([np.nan] * int(rng.uniform(0.03, 0.08) / HOP))
    return np.array(out[: int(seconds / HOP)])


def test_a_sung_line_is_very_melodic_and_keeps_every_note():
    s = singing.assess(_contour(_sung(30, np.random.default_rng(1))))
    assert s.score >= 80 and s.label == "Very melodic"
    assert not s.rapped


def test_a_rapped_line_reads_as_rapped():
    s = singing.assess(_contour(_rapped(30, np.random.default_rng(2))))
    assert s.score < 20
    assert s.rapped and s.rapped_seconds >= 20


def test_a_rapped_verse_between_sung_hooks_is_its_own_section():
    rng = np.random.default_rng(3)
    midi = np.concatenate([_sung(15, rng), _rapped(15, rng), _sung(15, rng)])
    s = singing.assess(_contour(midi))
    rapped = s.rapped
    assert len(rapped) == 1
    assert 12 <= rapped[0].start <= 18 and 27 <= rapped[0].end <= 33
    assert 20 <= s.score <= 80


def test_a_short_spoken_bit_keeps_its_notes():
    rng = np.random.default_rng(4)
    midi = np.concatenate([_sung(15, rng), _rapped(3, rng), _sung(15, rng)])
    assert not singing.assess(_contour(midi)).rapped


def test_no_voice_is_no_singing_heard():
    s = singing.assess(_contour(np.full(int(20 / HOP), np.nan)))
    assert s.score == 0 and s.label == "No singing heard"


def test_mask_silences_rapped_sections_only():
    sr = 1000
    y = np.ones(10 * sr, dtype=np.float32)
    out = singing.mask(y, sr, [singing.Section(0, 3, "sung"), singing.Section(3, 6, "rapped")], fade_seconds=0.01)
    assert out[1000] == 1.0 and out[4500] == 0.0 and out[8000] == 1.0


def test_labels():
    assert [singing.label_for(x) for x in (95, 65, 45, 25, 5)] == [
        "Very melodic", "Mostly sung", "Sung and rapped", "Mostly rapped", "Rapped or spoken"]
