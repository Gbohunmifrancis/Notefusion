"""A choir part's rehearsal track (``app/pipeline/part_audio.py``, ``POST /v1/render/part``): the count-in, the levels,
the recorded piano and the other instruments, the caps, and a file WhatsApp takes as a voice note."""

import shutil
import subprocess

import numpy as np
import pytest
from fastapi.testclient import TestClient

from app.main import app
from app.pipeline import part_audio

FFMPEG = shutil.which("ffmpeg")
needs_ffmpeg = pytest.mark.skipif(FFMPEG is None, reason="ffmpeg is not installed")

# Four bars of 4/4 in C: the soprano on top, the bass two octaves under, a note a beat.
SOPRANO = [[72, b, 1] for b in range(16)]
BASS = [[48, b, 1] for b in range(16)]


def _level(samples, start_sec, end_sec):
    a, b = int(start_sec * part_audio.SAMPLE_RATE), int(end_sec * part_audio.SAMPLE_RATE)
    return float(np.sqrt(np.mean(samples[a:b] ** 2)))


def _band(samples, freq):
    """How much of ``freq`` (Hz) the samples hold."""
    spectrum = np.abs(np.fft.rfft(samples))
    freqs = np.fft.rfftfreq(len(samples), 1 / part_audio.SAMPLE_RATE)
    near = (freqs > freq * 0.97) & (freqs < freq * 1.03)
    return float(spectrum[near].max())


def test_the_count_in_is_a_bar_of_whole_beats_up_to_the_first_note_accented_on_the_bar_line():
    assert part_audio.count_in(0, 4) == [(-4.0, True), (-3.0, False), (-2.0, False), (-1.0, False)]
    # A one-beat pickup on beat 3 of a 3/4 bar (as the pack pads it): the clicks count 3, 1, 2, the 1 accented.
    assert part_audio.count_in(2, 3, pickup_beats=1) == [(-1.0, False), (0.0, True), (1.0, False)]
    # Two beats of pickup written from beat 0: the bar line falls on beat 2.
    assert [a for _, a in part_audio.count_in(0, 4, pickup_beats=2)] == [False, False, True, False]


def test_the_focus_voice_is_loud_and_the_others_soft():
    alto_loud = part_audio.render({"soprano": SOPRANO, "bass": BASS}, {"soprano": 0.3, "bass": 1.0}, tempo=120,
                                  with_count_in=False)
    soprano_loud = part_audio.render({"soprano": SOPRANO, "bass": BASS}, {"soprano": 1.0, "bass": 0.3}, tempo=120,
                                     with_count_in=False)
    c5, c3 = 440 * 2 ** (3 / 12) * 2, 440 * 2 ** (3 / 12) / 2
    assert _band(soprano_loud, c5) / _band(soprano_loud, c3) > 2 * _band(alto_loud, c5) / _band(alto_loud, c3)
    # Never past the limiter's ceiling, however the voices pile up.
    for track in (alto_loud, soprano_loud):
        assert float(np.max(np.abs(track))) <= part_audio.LIMIT_CEILING + 1e-3


def test_a_soft_part_stays_soft_nothing_is_normalised_up():
    loud = part_audio.render({"s": [[72, 0, 1]]}, {"s": 1.0}, tempo=120, with_count_in=False)
    soft = part_audio.render({"s": [[72, 0, 1]]}, {"s": 0.3}, tempo=120, with_count_in=False)
    # One note is under the limiter's knee, so its level is exactly the one asked for.
    assert float(np.max(np.abs(loud))) < part_audio.LIMIT_CEILING
    assert float(np.max(np.abs(soft))) == pytest.approx(0.3 * float(np.max(np.abs(loud))), rel=1e-3)


def test_a_pile_up_is_turned_down_to_the_ceiling_never_clipped():
    chord = {f"v{i}": [[48 + 4 * i, b, 1] for b in range(8)] for i in range(8)}
    track = part_audio.render(chord, {v: 1.0 for v in chord}, tempo=120, with_count_in=False)
    assert float(np.max(np.abs(track))) <= part_audio.LIMIT_CEILING + 1e-3
    assert float(np.max(np.abs(track))) > 0.6 * part_audio.LIMIT_CEILING


@pytest.mark.parametrize("instrument", part_audio.INSTRUMENTS)
def test_every_instrument_plays_a_note_on_its_pitch(instrument):
    # A4 for two seconds: its fundamental (or the strongest of its low partials) on 440 Hz, within a few cents.
    track = part_audio.render({"s": [[69, 0, 4]]}, {"s": 1.0}, tempo=120, with_count_in=False, instrument=instrument)
    a, b = int(0.1 * part_audio.SAMPLE_RATE), int(1.9 * part_audio.SAMPLE_RATE)
    window = track[a:b] * np.hanning(b - a)
    spectrum = np.abs(np.fft.rfft(window, n=1 << 18))
    freqs = np.fft.rfftfreq(1 << 18, 1 / part_audio.SAMPLE_RATE)
    near = (freqs > 400) & (freqs < 480)
    peak = float(freqs[near][np.argmax(spectrum[near])])
    assert abs(1200 * np.log2(peak / 440.0)) < 15


def test_a_held_instrument_loops_for_as_long_as_the_note_and_the_piano_fades_with_its_recording():
    # Six seconds of one note: longer than any recording (the violin's is 2.4 s, the piano's 3.5 s).
    def late(instrument):
        track = part_audio.render({"s": [[60, 0, 12]]}, {"s": 1.0}, tempo=120, with_count_in=False, instrument=instrument)
        return _level(track, 5.0, 5.8), _level(track, 0.2, 1.0)

    violin_late, violin_early = late("violin")
    piano_late, piano_early = late("piano")
    assert violin_late > 0.3 * violin_early        # still bowing at five seconds
    assert piano_late < 0.05 * piano_early         # a struck string has died away
    # And let go at its end: nothing a second after the note and its release.
    track = part_audio.render({"s": [[60, 0, 2]]}, {"s": 1.0}, tempo=120, with_count_in=False, instrument="violin")
    assert _level(track, 1.0 + part_audio.HELD_RELEASE_SEC + 0.75, len(track) / part_audio.SAMPLE_RATE) < 1e-3


def test_each_voice_may_have_its_own_instrument():
    both = {"soprano": [[72, 0, 4]], "bass": [[48, 0, 4]]}
    ensemble = part_audio.render(both, {"soprano": 1.0, "bass": 1.0}, tempo=120, with_count_in=False,
                                 instruments={"soprano": "violin", "bass": "cello"})
    piano = part_audio.render(both, {"soprano": 1.0, "bass": 1.0}, tempo=120, with_count_in=False)
    assert not np.allclose(ensemble, piano)
    with pytest.raises(part_audio.RenderError):
        part_audio.render(both, {"soprano": 1.0}, tempo=120, instrument="kazoo")


def test_a_voice_at_zero_or_left_out_is_not_played_and_the_track_starts_with_the_clicks():
    track = part_audio.render({"soprano": SOPRANO, "bass": BASS}, {"soprano": 1.0}, tempo=120)
    # A bar of four clicks at 120 BPM is two seconds; the notes start after it and last eight seconds more.
    assert len(track) / part_audio.SAMPLE_RATE == pytest.approx(2 + 8 + part_audio.RING_OUT_SEC, abs=0.15)
    assert _level(track, 0.0, 0.03) > 0.01            # the first click
    assert _level(track, 0.2, 0.45) < 1e-4            # silence between clicks
    # The bass left out: its C3 is only the recorded C5's own faint body, not a note.
    with_bass = part_audio.render({"soprano": SOPRANO, "bass": BASS}, {"soprano": 1.0, "bass": 1.0}, tempo=120)
    notes = slice(2 * part_audio.SAMPLE_RATE, None)
    assert _band(track[notes], 130.8) < 0.05 * _band(with_bass[notes], 130.8)


def test_half_speed_is_twice_as_long():
    whole = part_audio.render({"soprano": SOPRANO}, {"soprano": 1}, tempo=120, with_count_in=False)
    slow = part_audio.render({"soprano": SOPRANO}, {"soprano": 1}, tempo=120, with_count_in=False, speed=0.5)
    assert (len(slow) - part_audio.RING_OUT_SEC * part_audio.SAMPLE_RATE) == pytest.approx(
        2 * (len(whole) - part_audio.RING_OUT_SEC * part_audio.SAMPLE_RATE), rel=0.02)


def test_too_long_too_many_or_nothing_is_refused():
    with pytest.raises(part_audio.RenderError):
        part_audio.render({"s": [[60, 0, 1000]]}, {"s": 1}, tempo=60)            # 1000 s
    with pytest.raises(part_audio.RenderError):
        part_audio.render({"s": [[60, b * 0.01, 0.01] for b in range(part_audio.MAX_NOTES + 1)]}, {"s": 1}, tempo=60)
    with pytest.raises(part_audio.RenderError):
        part_audio.render({"s": SOPRANO}, {"s": 0}, tempo=60)
    with pytest.raises(part_audio.RenderError):
        part_audio.render({"s": [[60, 0, -1]]}, {"s": 1}, tempo=60)


@needs_ffmpeg
def test_the_route_answers_an_ogg_opus_voice_note_ffprobe_reads():
    body = {"tempo": 100, "time_signature": "4/4", "pickup_beats": 0, "parts": {"soprano": SOPRANO, "bass": BASS},
            "gains": {"soprano": 1.0, "bass": 0.3}, "count_in": True, "speed": 1.0}
    with TestClient(app) as client:
        r = client.post("/v1/render/part", json=body)
        assert r.status_code == 200, r.text
        if part_audio.opus_available():
            assert r.headers["content-type"] == "audio/ogg"
            assert r.content[:4] == b"OggS"
        probe = subprocess.run(
            [FFMPEG.replace("ffmpeg", "ffprobe"), "-v", "error", "-show_entries", "stream=codec_name,channels,sample_rate",
             "-of", "default=nw=1", "-"], input=r.content, capture_output=True, timeout=30)
        info = probe.stdout.decode()
        assert "channels=1" in info
        if part_audio.opus_available():
            assert "codec_name=opus" in info and "sample_rate=48000" in info
        # About 48 kbps: 14 s of track is well under 160 kB.
        assert len(r.content) < 160_000

        violin = client.post("/v1/render/part", json={**body, "instrument": "violin", "instruments": {"bass": "cello"}})
        assert violin.status_code == 200, violin.text
        assert violin.content != r.content
        assert client.post("/v1/render/part", json={**body, "instrument": "kazoo"}).status_code == 422
        assert client.post("/v1/render/part", json={**body, "gains": {"soprano": 2}}).status_code == 422
        assert client.post("/v1/render/part", json={**body, "parts": {"soprano": [[60, 0, 2000]]}}).status_code == 422


def test_the_route_wants_the_api_key(monkeypatch):
    monkeypatch.setenv("NF_API_KEY", "secret_test_key_123")
    with TestClient(app) as client:
        r = client.post("/v1/render/part", json={"tempo": 100, "parts": {"s": SOPRANO}, "gains": {"s": 1}})
        assert r.status_code == 401
