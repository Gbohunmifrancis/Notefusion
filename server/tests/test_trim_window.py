"""Pro's Trim: an upload sent again with the clean part of it chosen (start_seconds/end_seconds on /v1/transcribe).

The part is cut out of the upload with ffmpeg (``-ss`` before the input, ``-t`` the part's length, the same input
guard), validated first: it starts at 0 or later, ends more than two seconds after it starts, and is no longer than the
cap. A part is what the person asked for, so its result is never reported as truncated.
"""

import shutil
import subprocess
from io import BytesIO

import numpy as np
import pytest
import soundfile as sf
from fastapi import HTTPException
from fastapi.testclient import TestClient

from app.api import routes
from app.jobs.queue import STATUS_DONE
from app.main import app
from app.pipeline import ffmpeg_input


def _wav(seconds: float, sr: int = 22_050) -> bytes:
    t = np.arange(int(seconds * sr)) / sr
    buffer = BytesIO()
    sf.write(buffer, 0.4 * np.sin(2 * np.pi * 440 * t), sr, format="WAV")
    return buffer.getvalue()


def _wait_done(client: TestClient, job_id: str) -> dict:
    import time
    deadline = time.monotonic() + 10
    while time.monotonic() < deadline:
        body = client.get(f"/v1/jobs/{job_id}").json()
        if body["status"] == STATUS_DONE:
            return body
        time.sleep(0.05)
    raise TimeoutError(job_id)


def test_no_window_is_the_start_and_the_cap():
    assert routes._trim_window(None, None, 360.0) == (None, 360.0)


def test_a_window_is_its_start_and_its_length():
    assert routes._trim_window(12.5, 40.0, 360.0) == (12.5, 27.5)
    assert routes._trim_window(None, 30.0, 360.0) == (0.0, 30.0)
    # A start alone runs to the cap.
    assert routes._trim_window(5.0, None, 360.0) == (5.0, 360.0)


@pytest.mark.parametrize("start,end", [
    (-1.0, 10.0),            # before the recording
    (float("nan"), 10.0),
    (5.0, 7.0),              # two seconds is not enough
    (5.0, 6.0),
    (10.0, 5.0),             # ends before it starts
    (0.0, float("inf")),
    (0.0, 400.0),            # longer than the cap
])
def test_a_bad_window_is_refused(start, end):
    with pytest.raises(HTTPException) as refused:
        routes._trim_window(start, end, 360.0)
    assert refused.value.status_code == 422


def test_the_cut_starts_at_the_window_and_keeps_the_input_guard(tmp_path, monkeypatch):
    seen = {}

    def run(args, **kwargs):
        seen["args"] = list(args)
        out = args[-1]
        sf.write(out, np.zeros(22_050), 22_050)
        return subprocess.CompletedProcess(args, 0)

    monkeypatch.setattr(shutil, "which", lambda name: "/usr/bin/ffmpeg")
    monkeypatch.setattr(subprocess, "run", run)
    src = tmp_path / "take.m4a"
    src.write_bytes(b"\0" * 16)
    out = routes._trim_head(src, 6.0, start=3.25)
    args = seen["args"]
    i = args.index("-i")
    assert args[args.index("-ss") + 1] == "3.250" and args.index("-ss") < i
    assert args[args.index("-t") + 1] == "6.000" and args.index("-t") > i
    guard = args.index("-protocol_whitelist")
    assert args[guard:guard + len(ffmpeg_input.INPUT_GUARD)] == ffmpeg_input.INPUT_GUARD and guard < i
    out.unlink()


@pytest.mark.skipif(shutil.which("ffmpeg") is None, reason="needs ffmpeg")
def test_ffmpeg_cuts_the_part_chosen(tmp_path):
    src = tmp_path / "take.wav"
    src.write_bytes(_wav(8.0))
    out = routes._trim_head(src, 3.0, start=2.0)
    assert abs(sf.info(str(out)).duration - 3.0) < 0.05
    out.unlink()


def _fake_transcribe(seen):
    def transcribe(audio_path, mode="melody", **kwargs):
        import librosa

        from app.pipeline.transcriber import TranscriptionResult
        seen["duration"] = librosa.get_duration(path=str(audio_path))
        return TranscriptionResult(key="C", key_confidence=1.0, tempo=120, time_signature="4/4", musicxml="<score/>",
                                   midi_base64="", notes=[], solfa_lines=["Doh is C"], overall_confidence=1.0)
    return transcribe


def test_an_upload_sent_with_a_window_reads_only_that_part(monkeypatch):
    from app.jobs import queue as queue_mod

    seen = {}
    monkeypatch.setattr(queue_mod, "transcribe", _fake_transcribe(seen))
    with TestClient(app) as client:
        r = client.post("/v1/transcribe", files={"audio": ("take.wav", BytesIO(_wav(8.0)), "audio/wav")},
                        data={"start_seconds": "2", "end_seconds": "5.5"})
        assert r.status_code == 202, r.text
        body = _wait_done(client, r.json()["jobId"])
    assert abs(seen["duration"] - 3.5) < 0.05
    # The part chosen is what was asked for: never "truncated", whatever the recording's length.
    assert not body["result"].get("truncated")


def test_a_window_from_the_start_is_not_reported_as_truncated(monkeypatch):
    from app.jobs import queue as queue_mod

    seen = {}
    monkeypatch.setattr(queue_mod, "transcribe", _fake_transcribe(seen))
    with TestClient(app) as client:
        r = client.post("/v1/transcribe", files={"audio": ("take.wav", BytesIO(_wav(8.0)), "audio/wav")},
                        data={"start_seconds": "0", "end_seconds": "4"})
        assert r.status_code == 202, r.text
        body = _wait_done(client, r.json()["jobId"])
    assert abs(seen["duration"] - 4.0) < 0.05
    assert not body["result"].get("truncated")


def test_an_upload_with_a_bad_window_is_refused_before_it_is_read():
    with TestClient(app) as client:
        for data in ({"start_seconds": "4", "end_seconds": "5"}, {"start_seconds": "-1", "end_seconds": "5"},
                     {"start_seconds": "0", "end_seconds": "30", "max_seconds": "20"}):
            r = client.post("/v1/transcribe", files={"audio": ("take.wav", BytesIO(_wav(1.0)), "audio/wav")}, data=data)
            assert r.status_code == 422, (data, r.text)


def test_a_window_past_the_end_of_the_recording_is_refused():
    with TestClient(app) as client:
        r = client.post("/v1/transcribe", files={"audio": ("take.wav", BytesIO(_wav(3.0)), "audio/wav")},
                        data={"start_seconds": "10", "end_seconds": "20"})
    assert r.status_code == 422
    assert "after the recording ends" in r.text
