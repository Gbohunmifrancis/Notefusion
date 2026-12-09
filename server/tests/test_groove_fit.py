"""``groove.fit`` (``POST /v1/groove/fit``): a generated percussion loop measured, stretched to exactly the asked tempo
and cut from its first downbeat to a whole number of bars, as an MP3. Loops here are synthetic numpy percussion."""

import shutil
import subprocess

import numpy as np
import pytest
import soundfile as sf
from fastapi.testclient import TestClient

from app.main import app
from app.pipeline import groove
from app.pipeline.ffmpeg_input import INPUT_GUARD

pytestmark = pytest.mark.skipif(shutil.which("ffmpeg") is None, reason="ffmpeg not installed")

SR = 22050


def loop(bpm: float, beats_per_bar: int = 4, seconds: float = 30.0, lead: float = 0.9, phase: int = 0,
         kicks: dict | None = None, backbeat: bool = False) -> np.ndarray:
    """Percussion with ``lead`` s of silence: a kick (amplitude per bar position in ``kicks``, default 1 on the
    downbeat), a noise 'snare' on the other beats (or only the even positions when ``backbeat``), a soft hat between.
    The file starts on bar position ``phase`` (0 = the downbeat)."""
    rng = np.random.default_rng(1)
    kicks = {0: 1.0} if kicks is None else kicks
    out = np.zeros(int(seconds * SR))
    beat = 60.0 / bpm
    t = np.arange(int(0.15 * SR)) / SR
    kick = np.sin(2 * np.pi * 70 * t) * np.exp(-t * 25)
    nt = np.arange(int(0.06 * SR)) / SR
    snare = rng.standard_normal(nt.size) * np.exp(-nt * 60)
    hat = rng.standard_normal(nt.size) * np.exp(-nt * 150)
    i = 0
    while True:
        s = int((lead + i * beat / 2) * SR)
        if s + kick.size >= out.size:
            break
        if i % 2 == 0:
            pos = (i // 2 + phase) % beats_per_bar
            if pos in kicks:
                out[s:s + kick.size] += kicks[pos] * kick
            elif not backbeat or pos % 2 == 1:
                out[s:s + snare.size] += 0.5 * snare
        else:
            out[s:s + hat.size] += 0.12 * hat
        i += 1
    return out


def write(tmp_path, bpm, beats_per_bar=4, name="loop.wav", **kw) -> str:
    path = tmp_path / name
    sf.write(path, loop(bpm, beats_per_bar, **kw), SR)
    return str(path)


def decode(mp3: bytes, tmp_path):
    path = tmp_path / "out.mp3"
    path.write_bytes(mp3)
    wav = tmp_path / "out.wav"
    subprocess.run(["ffmpeg", "-nostdin", "-v", "error", "-y", "-i", str(path), "-ac", "1", "-ar", str(SR), str(wav)],
                   check=True)
    y, _ = sf.read(str(wav), dtype="float32")
    return y


def test_a_loop_slightly_off_is_fitted_to_the_asked_tempo_in_whole_bars(tmp_path):
    fitted = groove.fit(write(tmp_path, 97), 100, "4/4")
    assert abs(fitted.measured_bpm - 97) < 0.7
    assert fitted.bars >= 4
    bar = 4 * 60.0 / 100
    assert fitted.seconds == pytest.approx(fitted.bars * bar, abs=0.02)
    y = decode(fitted.mp3, tmp_path)
    assert len(y) / SR == pytest.approx(fitted.seconds, abs=0.1)
    # the first downbeat's kick begins within 30 ms of 0: the head is loud and the 60 ms before it is not a lead-in
    assert np.abs(y[:int(0.03 * SR)]).max() > 0.5 * np.abs(y).max()


def test_the_fitted_tempo_is_the_asked_one(tmp_path):
    fitted = groove.fit(write(tmp_path, 97), 100, "4/4")
    y = decode(fitted.mp3, tmp_path)
    low = np.convolve(y, np.ones(40) / 40, mode="same")      # the kicks only: the noise hits average away
    bar = 4 * 0.6
    for k in range(fitted.bars):
        at = int(k * bar * SR)
        assert np.abs(low[max(0, at - int(0.02 * SR)):at + int(0.04 * SR)]).max() > 0.3, k
        beat2 = at + int(0.6 * SR)
        assert np.abs(low[beat2 - int(0.02 * SR):beat2 + int(0.04 * SR)]).max() < 0.15, k


def _low(y):
    return np.convolve(y, np.ones(40) / 40, mode="same")


def _peak(low, t, before=0.02, after=0.04):
    at = int(t * SR)
    return np.abs(low[max(0, at - int(before * SR)):at + int(after * SR)]).max()


@pytest.mark.parametrize("phase", [0, 1, 2, 3])
def test_a_groove_kicking_on_one_and_three_starts_on_the_true_one(tmp_path, phase):
    path = write(tmp_path, 100, phase=phase, kicks={0: 1.0, 2: 0.7}, backbeat=True)
    fitted = groove.fit(path, 100, "4/4")
    low = _low(decode(fitted.mp3, tmp_path))
    for k in range(fitted.bars - 1):
        bar_start = k * 2.4
        assert _peak(low, bar_start) > 1.2 * _peak(low, bar_start + 1.2), (phase, k)


@pytest.mark.parametrize("phase", [0, 1, 2])
def test_a_three_four_groove_with_one_kick_starts_on_it_wherever_the_file_starts(tmp_path, phase):
    fitted = groove.fit(write(tmp_path, 100, 3, phase=phase), 100, "3/4")
    low = _low(decode(fitted.mp3, tmp_path))
    for k in range(fitted.bars - 1):
        assert _peak(low, k * 1.8) > 0.3, (phase, k)
        assert _peak(low, k * 1.8 + 0.6) < 0.15, (phase, k)


def test_half_and_double_readings_are_folded(tmp_path):
    fitted = groove.fit(write(tmp_path, 200), 100, "4/4")  # played twice as fast: folded to 100
    assert fitted.measured_bpm == pytest.approx(100, abs=1.5)
    assert fitted.seconds == pytest.approx(fitted.bars * 4 * 0.6, abs=0.02)


def test_more_than_eight_percent_off_is_refused(tmp_path):
    with pytest.raises(groove.OffTempo):
        groove.fit(write(tmp_path, 130), 100, "4/4")


def test_a_three_four_loop_counts_bars_in_threes(tmp_path):
    fitted = groove.fit(write(tmp_path, 96, 3), 100, "3/4")
    assert fitted.bars >= 4
    assert fitted.seconds == pytest.approx(fitted.bars * 3 * 0.6, abs=0.02)


def test_a_silent_or_unreadable_file_is_refused(tmp_path):
    silent = tmp_path / "s.wav"
    sf.write(silent, np.zeros(SR * 5), SR)
    with pytest.raises(groove.GrooveError):
        groove.fit(str(silent), 100, "4/4")
    junk = tmp_path / "j.mp3"
    junk.write_bytes(b"not audio at all")
    with pytest.raises(groove.GrooveError):
        groove.fit(str(junk), 100, "4/4")


def test_ffmpeg_runs_under_the_input_guard(tmp_path, monkeypatch):
    calls = []
    real = subprocess.run

    def spy(cmd, *a, **kw):
        calls.append(list(cmd))
        return real(cmd, *a, **kw)

    monkeypatch.setattr(groove.subprocess, "run", spy)
    groove.fit(write(tmp_path, 100), 100, "4/4")
    assert calls
    for cmd in calls:
        assert cmd[0] in ("ffmpeg", "ffprobe")
        assert cmd[cmd.index("-i") - 4:cmd.index("-i")] == INPUT_GUARD


def test_the_route_answers_an_mp3_with_its_numbers_and_refuses_an_off_tempo_loop(tmp_path):
    good = write(tmp_path, 97)
    with TestClient(app) as client:
        with open(good, "rb") as f:
            r = client.post("/v1/groove/fit", files={"audio": ("loop.wav", f, "audio/wav")},
                            data={"tempo": "100", "meter": "4/4"})
        assert r.status_code == 200, r.text
        assert r.headers["content-type"] == "audio/mpeg"
        assert int(r.headers["x-groove-bars"]) >= 4
        assert float(r.headers["x-groove-seconds"]) == pytest.approx(int(r.headers["x-groove-bars"]) * 2.4, abs=0.02)
        assert float(r.headers["x-groove-measured-bpm"]) == pytest.approx(97, abs=0.7)
        bad = write(tmp_path, 130, name="bad.wav")
        with open(bad, "rb") as f:
            r = client.post("/v1/groove/fit", files={"audio": ("loop.wav", f, "audio/wav")},
                            data={"tempo": "100", "meter": "4/4"})
        assert r.status_code == 422 and r.json()["code"] == "groove_off_tempo"
        with open(good, "rb") as f:
            assert client.post("/v1/groove/fit", files={"audio": ("loop.wav", f, "audio/wav")},
                               data={"tempo": "300", "meter": "4/4"}).status_code == 422
            f.seek(0)
            assert client.post("/v1/groove/fit", files={"audio": ("loop.wav", f, "audio/wav")},
                               data={"tempo": "100", "meter": "6/8"}).status_code == 422
