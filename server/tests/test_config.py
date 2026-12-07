"""Tests for the env-driven accuracy flags.

Both flags are read per access rather than at import, because the accuracy harness
A/Bs them inside a single process.  These tests pin that behaviour along with the
parsing, since a flag that silently froze at its first value would make every
measured before/after comparison a lie.
"""

import pytest
from app.config import settings

# ── beat_align ────────────────────────────────────────────────────────────────


class TestBeatAlign:
    def test_defaults_on(self, monkeypatch):
        monkeypatch.delenv("NF_BEAT_ALIGN", raising=False)
        assert settings.beat_align is True

    @pytest.mark.parametrize("value", ["0", "false", "False", "NO", " no "])
    def test_disabled_by_falsey_values(self, monkeypatch, value):
        monkeypatch.setenv("NF_BEAT_ALIGN", value)
        assert settings.beat_align is False

    @pytest.mark.parametrize("value", ["1", "true", "yes", "on"])
    def test_anything_else_leaves_it_on(self, monkeypatch, value):
        monkeypatch.setenv("NF_BEAT_ALIGN", value)
        assert settings.beat_align is True

    def test_reads_the_environment_on_every_access(self, monkeypatch):
        monkeypatch.setenv("NF_BEAT_ALIGN", "1")
        assert settings.beat_align is True
        monkeypatch.setenv("NF_BEAT_ALIGN", "0")
        assert settings.beat_align is False


# ── quantize_divisors ─────────────────────────────────────────────────────────


class TestQuantizeDivisors:
    def test_defaults_to_eighths(self, monkeypatch):
        # Sixteenths were the default until the corpus showed they cost degree
        # accuracy; see the property docstring for the numbers.
        monkeypatch.delenv("NF_QUANTIZE_DIVISORS", raising=False)
        assert settings.quantize_divisors == (2,)

    def test_parses_a_comma_list(self, monkeypatch):
        monkeypatch.setenv("NF_QUANTIZE_DIVISORS", "4,3")
        assert settings.quantize_divisors == (4, 3)

    def test_tolerates_whitespace(self, monkeypatch):
        monkeypatch.setenv("NF_QUANTIZE_DIVISORS", " 4 , 3 ")
        assert settings.quantize_divisors == (4, 3)

    @pytest.mark.parametrize("value", ["", "eighth", "-2", "4.5", ","])
    def test_unparseable_values_fall_back_to_the_default(self, monkeypatch, value):
        # A typo in a deploy must not fail every transcription with a ValueError.
        monkeypatch.setenv("NF_QUANTIZE_DIVISORS", value)
        assert settings.quantize_divisors == (2,)

    def test_zero_is_dropped(self, monkeypatch):
        # music21 divides by the divisor; 0 would raise inside quantize().
        monkeypatch.setenv("NF_QUANTIZE_DIVISORS", "0,4")
        assert settings.quantize_divisors == (4,)


class TestChromaticSpelling:
    def test_defaults_to_direction(self, monkeypatch):
        monkeypatch.delenv("NF_CHROMATIC_SPELLING", raising=False)
        assert settings.chromatic_spelling == "direction"

    @pytest.mark.parametrize("value", ["direction", "ascending", "descending"])
    def test_accepts_supported_values(self, monkeypatch, value):
        monkeypatch.setenv("NF_CHROMATIC_SPELLING", value)
        assert settings.chromatic_spelling == value

    def test_invalid_values_fall_back_to_direction(self, monkeypatch):
        monkeypatch.setenv("NF_CHROMATIC_SPELLING", "flat-first")
        assert settings.chromatic_spelling == "direction"


class TestF0Backend:
    """pYIN is the default: the hybrid backend's SwiftF0 register moved pYIN's search range and cost real
    singers their doh (Vocadito 30/34 -> 26/34); `hybrid` stays available by name."""

    def test_defaults_to_pyin(self, monkeypatch):
        monkeypatch.delenv("NF_F0_BACKEND", raising=False)
        assert settings.f0_backend == "pyin"

    @pytest.mark.parametrize("value", ["hybrid", "swiftf0", "auto", " PYIN "])
    def test_named_backends_are_kept(self, monkeypatch, value):
        monkeypatch.setenv("NF_F0_BACKEND", value)
        assert settings.f0_backend == value.strip().lower()

    def test_an_unknown_name_falls_back_to_pyin(self, monkeypatch):
        monkeypatch.setenv("NF_F0_BACKEND", "crepe")
        assert settings.f0_backend == "pyin"


class TestSongF0Backend:
    """A song's separated vocal keeps the hybrid tracker: on real songs it writes about half the octave leaps
    pyin does (Davido's "Unavailable": 11 against 24) and the simulated-stem song set reads better with it."""

    def test_defaults_to_hybrid(self, monkeypatch):
        monkeypatch.delenv("NF_SONG_F0_BACKEND", raising=False)
        assert settings.song_f0_backend == "hybrid"

    def test_can_be_named(self, monkeypatch):
        monkeypatch.setenv("NF_SONG_F0_BACKEND", "pyin")
        assert settings.song_f0_backend == "pyin"

    def test_an_unknown_name_falls_back_to_hybrid(self, monkeypatch):
        monkeypatch.setenv("NF_SONG_F0_BACKEND", "crepe")
        assert settings.song_f0_backend == "hybrid"


class TestTrackerPerSource:
    """``vocal.track`` asks the neural tracker only for the source whose backend wants it."""

    @staticmethod
    def _calls(monkeypatch, song):
        import numpy as np
        from app.pipeline import f0 as neural_f0
        from app.pipeline import vocal

        calls = []
        monkeypatch.setattr(neural_f0, "track_neural", lambda *a, **k: calls.append(1))
        t = np.arange(int(0.5 * vocal.SAMPLE_RATE)) / vocal.SAMPLE_RATE
        vocal.track((0.3 * np.sin(2 * np.pi * 220 * t)).astype(np.float32), vocal.SAMPLE_RATE, song=song)
        return len(calls)

    def test_a_voice_alone_uses_its_own_backend(self, monkeypatch):
        monkeypatch.setenv("NF_F0_BACKEND", "pyin")
        monkeypatch.setenv("NF_SONG_F0_BACKEND", "hybrid")
        assert self._calls(monkeypatch, song=False) == 0

    def test_a_song_stem_uses_the_song_backend(self, monkeypatch):
        monkeypatch.setenv("NF_F0_BACKEND", "pyin")
        monkeypatch.setenv("NF_SONG_F0_BACKEND", "hybrid")
        assert self._calls(monkeypatch, song=True) == 1

    def test_the_neural_tracker_answers_whatever_the_voice_alone_backend(self, monkeypatch):
        """``f0.track_neural`` leaves the choice to its caller: a song stem asks it while a voice alone is on pyin."""
        import numpy as np
        from app.pipeline import f0 as neural_f0

        if neural_f0._load_swiftf0() is None:
            pytest.skip("swift_f0 is not installed")
        monkeypatch.setenv("NF_F0_BACKEND", "pyin")
        sr = 22_050
        t = np.arange(sr) / sr
        y = (0.3 * np.sin(2 * np.pi * 220 * t)).astype(np.float32)
        assert neural_f0.track_neural(y, sr, np.linspace(0.1, 0.9, 50), 65.0, 1000.0) is not None
