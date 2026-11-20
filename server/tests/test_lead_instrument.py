"""An instrument's lead line read off the separated stem (the queue's "An instrument") takes none of the singer's own
steps: no band gate, no rap masking, no slides folded or low notes dropped. On a real sax over a live band those cost
9 points of the sax's pitch."""

import numpy as np
import pytest
import soundfile as sf

from app.pipeline import singing, transcriber

SR = 22050


def _line(path, freqs, seconds=0.5, level=0.3):
    t = np.arange(int(seconds * SR)) / SR
    y = np.concatenate([level * np.sin(2 * np.pi * f * t) for f in freqs]).astype(np.float32)
    sf.write(path, y, SR)
    return path


@pytest.mark.parametrize("lead_instrument", [False, True])
def test_a_lead_instrument_skips_the_singers_own_steps(tmp_path, monkeypatch, lead_instrument):
    stem = _line(tmp_path / "vocals.wav", [440, 494, 523, 587, 659, 587, 523, 494] * 2)
    band = _line(tmp_path / "backing.wav", [110, 147] * 8, level=0.1)
    mix = _line(tmp_path / "mix.wav", [440, 494, 523, 587, 659, 587, 523, 494] * 2)
    calls = []
    monkeypatch.setattr(transcriber, "_gate_bleed", lambda y, band_y, sr: calls.append("gate") or y)
    real_assess = singing.assess
    monkeypatch.setattr(singing, "assess", lambda contour: calls.append("rap") or real_assess(contour))
    real_segment = transcriber._segment_vocal

    def segment(*a, song=False, **k):
        calls.append(f"song={song}")
        return real_segment(*a, song=song, **k)

    monkeypatch.setattr(transcriber, "_segment_vocal", segment)
    transcriber.transcribe(stem, mode="melody", audio_preview=False, tempo_source=mix, chord_source=band, fast=True,
                           lead_instrument=lead_instrument)
    if lead_instrument:
        assert "gate" not in calls and "rap" not in calls and "song=True" not in calls
    else:
        assert "gate" in calls and "rap" in calls and "song=True" in calls


def test_the_lead_line_follows_the_top_line_over_a_bass():
    """The strongest path through the pitch map above the bass: a held line at MIDI 69 then 71 over a louder bass at 40."""
    from app.pipeline.transcriber import Posteriorgram, _lead_line_contour

    frames = 200
    contour = np.zeros((frames, 264), dtype=np.float32)
    contour[:, (40 - 21) * 3] = 0.9  # bass, under LEAD_LINE_LOW_MIDI
    contour[:100, (69 - 21) * 3] = 0.6
    contour[100:, (71 - 21) * 3] = 0.6
    contour[150:160] = 0.0  # a rest
    times = np.arange(frames) / (22050 / 256)
    post = Posteriorgram(onset=np.zeros((frames, 88)), note=np.zeros((frames, 88)), contour=contour, times=times)
    y = (0.2 * np.sin(2 * np.pi * 440 * np.arange(int(times[-1] * SR) + 2048) / SR)).astype(np.float32)
    line = _lead_line_contour(y, SR, post)
    first, second = line.midi[(line.times > 0.2) & (line.times < 1.0)], line.midi[(line.times > 1.25) & (line.times < 1.7)]
    assert np.allclose(first, 69) and np.allclose(second, 71)
    assert np.all(np.isnan(line.midi[(line.times > 1.79) & (line.times < 1.84)]))


def test_an_instruments_mixture_read_takes_the_lead_line_and_a_song_does_not(monkeypatch, tmp_path):
    from app.pipeline import transcriber as t

    mix = _line(tmp_path / "mix.wav", [440, 494, 523, 587] * 4)
    seen = []

    def lead_line(y, sr, post):
        seen.append(1)
        raise RuntimeError("stop here")

    monkeypatch.setattr(t, "_lead_line_contour", lead_line)
    t.transcribe(mix, mode="melody", audio_preview=False, chord_source=mix)
    assert seen == []
    t.transcribe(mix, mode="melody", audio_preview=False, chord_source=mix, lead_from_mix=True)  # a failure falls back
    assert seen == [1]
