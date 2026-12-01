"""Tests for the pluggable neural adapters (``f0.fuse_hybrid``, ``neural_key``, ``neural_beats``)
and their pipeline integration in ``transcriber`` and ``downbeats``.
"""

from __future__ import annotations

import numpy as np
import pytest

from app.pipeline import downbeats, f0, neural_beats, neural_key, transcriber


class TestFuseHybrid:
    def test_leaves_confident_pyin_and_fifth_intervals_untouched(self):
        n = 40
        pyin_f0 = np.full(n, 440.0)  # A4 (MIDI 69)
        pyin_vp = np.full(n, 0.90)
        sf_f0 = np.full(n, 440.0)
        sf_vp = np.full(n, 0.95)
        # Simulated stem-bleed fifth (D4 = 293.66 Hz) inside a confident pYIN frame
        sf_f0[10:15] = 293.66
        out_f0, out_vp = f0.fuse_hybrid(pyin_f0, pyin_vp, sf_f0, sf_vp)
        assert np.allclose(out_f0, pyin_f0)
        assert np.allclose(out_vp, pyin_vp)

    def test_repairs_weak_pyin_octave_outlier_with_confident_swiftf0(self):
        n = 40
        pyin_f0 = np.full(n, 440.0)  # vocal median A4
        pyin_vp = np.full(n, 0.90)
        sf_f0 = np.full(n, 440.0)
        sf_vp = np.full(n, 0.95)
        # Weak pYIN subharmonic lock an octave down (220 Hz, low vp) while SwiftF0 is certain at 440 Hz
        pyin_f0[12:18] = 220.0
        pyin_vp[12:18] = 0.40
        out_f0, out_vp = f0.fuse_hybrid(pyin_f0, pyin_vp, sf_f0, sf_vp)
        assert np.allclose(out_f0[12:18], 440.0)
        assert np.all(out_vp[12:18] >= 0.90)


class TestNeuralKey:
    @pytest.mark.parametrize(
        ("raw", "expected"),
        [
            ("A minor", (9, "minor")),
            ("F# major", (6, "major")),
            ("Bbm", (10, "minor")),
            ("Eb:min", (3, "minor")),
            ("C#", (1, "major")),
            ("nonsense", None),
        ],
    )
    def test_parse_key_label(self, raw: str, expected: tuple[int, str] | None):
        assert neural_key._parse_key_label(raw) == expected

    def test_disabled_by_default(self, tmp_path, monkeypatch):
        monkeypatch.delenv("NF_NEURAL_KEY", raising=False)
        wav = tmp_path / "dummy.wav"
        wav.write_bytes(b"")
        assert neural_key.detect_key(wav) is None

    def test_uses_skey_backend_when_enabled(self, tmp_path, monkeypatch):
        class FakeSkey:
            @staticmethod
            def detect_key(path: str, device: str = "cpu") -> str:
                return "F# minor"

        monkeypatch.setenv("NF_NEURAL_KEY", "1")
        monkeypatch.setattr(neural_key, "_CHECKED", True)
        monkeypatch.setattr(neural_key, "_BACKEND", FakeSkey)
        assert neural_key.detect_key(tmp_path / "song.wav") == ((6, "minor"), 0.85)


class TestNeuralBeats:
    def test_from_neural_downbeats_identifies_3_4_and_4_4_meter_and_pickup(self):
        # 120 BPM => spb = 0.5 s; 3/4 downbeats every 1.5 s starting on beat 1.0 (1-beat pickup)
        bpm = 120.0
        downbeats_3_4 = np.arange(0.5, 20.0, 1.5)
        band_3_4 = downbeats.from_neural_downbeats(downbeats_3_4, origin_sec=0.0, bpm=bpm, first_beat=0.0, last_beat=30.0)
        assert band_3_4 is not None
        assert band_3_4.clear()
        starts = np.arange(1.0, 30.0, 1.0)
        durs = np.ones_like(starts)
        meter, pickup = transcriber._meter_and_pickup(starts, durs, None, band=band_3_4)
        assert meter == "3/4"

        # 4/4 downbeats every 2.0 s starting on beat 0.0
        downbeats_4_4 = np.arange(0.0, 20.0, 2.0)
        band_4_4 = downbeats.from_neural_downbeats(downbeats_4_4, origin_sec=0.0, bpm=bpm, first_beat=0.0, last_beat=30.0)
        assert band_4_4 is not None
        assert band_4_4.clear()
        meter4, _ = transcriber._meter_and_pickup(starts, durs, None, band=band_4_4)
        assert meter4 == "4/4"

    def test_estimate_tempo_and_beats_uses_neural_beats_on_mix(self, tmp_path):
        beats = np.arange(0.25, 16.25, 0.5)  # 120.0 BPM steady beat grid
        events = [transcriber.Event(t, t + 0.4, 60, 0.8) for t in beats[:12]]
        bpm, out_beats = transcriber._estimate_tempo_and_beats(
            tmp_path / "missing.wav", events, tempo_override=None, mix=True, neural_beat_times=beats
        )
        assert bpm == pytest.approx(120.0, abs=0.2)
        assert np.allclose(out_beats, beats)

    def test_track_disabled_by_default(self, tmp_path, monkeypatch):
        monkeypatch.delenv("NF_BEAT_THIS", raising=False)
        assert neural_beats.track_beats_and_downbeats(tmp_path / "dummy.wav") is None
