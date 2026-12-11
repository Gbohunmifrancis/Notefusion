"""SheetSage2 on a host of its own (``NF_SHEETSAGE_URL``): the worker's side (``sheetsage._read_remote``) against the
host's own program (``server/sheetsage/service.py``), run here on this machine with a stand-in for the model.
Nothing of SheetSage2 is opened: the stand-in writes the files the real one writes, or fails as it can."""

from __future__ import annotations

import importlib.util
import json
import shutil
import threading
import time
import wave
from http.server import ThreadingHTTPServer
from io import BytesIO
from pathlib import Path

import numpy as np
import pytest
import soundfile

from app.jobs import queue
from app.pipeline import sheetsage

SERVICE = Path(__file__).resolve().parents[1] / "sheetsage" / "service.py"


def _service():
    spec = importlib.util.spec_from_file_location("sheetsage_service", SERVICE)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


class StandIn:
    """In SheetSage2's place: ``how`` is ok, runaway, slow (works until it is stopped) or crash."""

    def __init__(self) -> None:
        self.how = "ok"
        self.handed: dict | None = None
        self.stopped = threading.Event()

    def transcribe(self, wav, output_dir, dtype, progress):
        with wave.open(str(wav), "rb") as f:
            self.handed = dict(rate=f.getframerate(), channels=f.getnchannels(), width=f.getsampwidth(),
                               seconds=f.getnframes() / f.getframerate())
        if self.how == "crash":
            raise RuntimeError("boom")
        if self.how == "runaway":
            progress({"stage": "decoding", "tokens": 10**6})
        if self.how == "slow":
            try:
                for _ in range(2000):
                    progress({"stage": "decoding", "tokens": 1})
                    time.sleep(0.01)
            except BaseException:
                self.stopped.set()
                raise
        out = Path(output_dir)
        out.mkdir(parents=True, exist_ok=True)
        (out / "key.lab").write_text("0.0\t10.0\tG:major\n")
        (out / "beat.lab").write_text("".join(f"{0.5 * i}\t{i % 4 + 1}\t4\t4\n" for i in range(8)))
        (out / "downbeat.lab").write_text("0.0\n2.0\n")
        (out / "melody_vocal.lab").write_text("1.0\t1.5\t67\n1.5\t2.0\t71\n")
        (out / "something_else.mid").write_text("not sent back")


@pytest.fixture
def host(monkeypatch):
    """The host's program on this machine with the stand-in loaded, and the worker pointed at it."""
    service = _service()
    model = StandIn()
    service._model = model
    service._loaded.set()
    service.KEEPALIVE_SECONDS = 0.05
    server = ThreadingHTTPServer(("127.0.0.1", 0), service.Handler)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    monkeypatch.setenv("NF_SHEETSAGE", "1")
    monkeypatch.setenv("NF_SHEETSAGE_URL", f"http://127.0.0.1:{server.server_address[1]}/")
    monkeypatch.setenv("NF_SHEETSAGE_KEY", "test-key")
    monkeypatch.setenv("NF_SHEETSAGE_PYTHON", "/nowhere/python")  # nothing of it here
    yield service, model
    server.shutdown()
    server.server_close()


@pytest.fixture
def mix(tmp_path):
    t = np.arange(3 * 44_100) / 44_100
    tone = (0.3 * np.sin(2 * np.pi * 220 * t)).astype(np.float32)
    path = tmp_path / "mix.wav"
    soundfile.write(str(path), np.stack([tone, tone], axis=1), 44_100)
    return path


class TestWhereItRuns:
    def test_a_host_with_its_key_is_enough(self, monkeypatch):
        monkeypatch.setenv("NF_SHEETSAGE", "1")
        monkeypatch.setenv("NF_SHEETSAGE_URL", "https://sheetsage.example.workers.dev")
        monkeypatch.setenv("NF_SHEETSAGE_KEY", "k")
        monkeypatch.setenv("NF_SHEETSAGE_PYTHON", "/nowhere/python")
        assert sheetsage.remote() and sheetsage.available()

    def test_still_off_unless_switched_on(self, monkeypatch):
        monkeypatch.delenv("NF_SHEETSAGE", raising=False)
        monkeypatch.setenv("NF_SHEETSAGE_URL", "https://sheetsage.example.workers.dev")
        monkeypatch.setenv("NF_SHEETSAGE_KEY", "k")
        assert sheetsage.available() is False

    @pytest.mark.parametrize("url, key", [
        ("https://sheetsage.example.workers.dev", ""),  # no key
        ("http://sheetsage.example.workers.dev", "k"),  # in the clear, off this machine
        ("ftp://sheetsage.example", "k"),
        ("", "k"),
    ])
    def test_no_host_without_a_key_or_over_plain_http(self, monkeypatch, url, key):
        monkeypatch.setenv("NF_SHEETSAGE_URL", url)
        monkeypatch.setenv("NF_SHEETSAGE_KEY", key)
        assert sheetsage.remote() is False

    def test_whisper_keeps_the_cores_a_remote_reading_does_not_use(self, monkeypatch, tmp_path):
        monkeypatch.setenv("NF_SHEETSAGE_URL", "https://sheetsage.example.workers.dev")
        monkeypatch.setenv("NF_SHEETSAGE_KEY", "k")
        monkeypatch.setenv("NF_SHEETSAGE_THREADS", "4")
        second = queue._SecondReading(job=None, mix=tmp_path / "mix.wav")
        second._listening = object()
        assert second.threads == 0


@pytest.mark.skipif(shutil.which("ffmpeg") is None, reason="ffmpeg decodes the recording for it")
class TestRemoteReading:
    def test_reads_what_its_host_wrote(self, host, mix):
        _service, model = host
        reading = sheetsage.read(mix)
        assert reading is not None
        assert reading.key == (7, "major") and reading.meter == "4/4" and len(reading.beats) == 8
        assert reading.vocal == ((1.0, 1.5, 67), (1.5, 2.0, 71))
        # The host is handed the copy the worker decoded, as SheetSage2 hears: 24 kHz, one channel, 16-bit.
        assert model.handed["rate"] == 24_000 and model.handed["channels"] == 1 and model.handed["width"] == 2
        assert model.handed["seconds"] == pytest.approx(3.0, abs=0.05)

    def test_the_files_are_kept_where_the_bench_asks(self, host, mix, tmp_path):
        assert sheetsage.read(mix, keep=tmp_path / "kept") is not None
        assert (tmp_path / "kept" / "beat.lab").is_file()
        assert not (tmp_path / "kept" / "something_else.mid").exists()  # only the files the worker reads

    @pytest.mark.parametrize("how", ["runaway", "crash"])
    def test_a_runaway_or_a_crash_is_no_reading(self, host, mix, how):
        host[1].how = how
        assert sheetsage.read(mix) is None

    def test_a_host_that_cannot_be_reached_is_no_reading(self, host, mix, monkeypatch):
        monkeypatch.setenv("NF_SHEETSAGE_URL", "http://127.0.0.1:9/")
        assert sheetsage.read(mix) is None

    def test_a_host_past_its_time_is_given_up_on(self, host, mix, monkeypatch):
        host[1].how = "slow"
        monkeypatch.setattr(sheetsage, "timeout_for", lambda seconds: 0.5)
        began = time.monotonic()
        assert sheetsage.read(mix) is None
        assert time.monotonic() - began < 10

    def test_stopping_the_listening_stops_the_decode_there(self, host, mix):
        _service, model = host
        model.how = "slow"
        listening = sheetsage.Listening(mix)
        deadline = time.monotonic() + 5
        while model.handed is None and time.monotonic() < deadline:
            time.sleep(0.02)
        listening.stop()
        assert listening.reading(wait=5) is None
        assert model.stopped.wait(5)  # the host noticed the connection go and stopped at its next keepalive


class TestService:
    def _wav(self, channels=1, rate=24_000, seconds=1.0) -> bytes:
        buffer = BytesIO()
        with wave.open(buffer, "wb") as f:
            f.setnchannels(channels)
            f.setsampwidth(2)
            f.setframerate(rate)
            f.writeframes(b"\x00\x01" * int(rate * seconds) * channels)
        return buffer.getvalue()

    def test_writes_a_fresh_wav_of_what_it_was_sent(self, tmp_path):
        service = _service()
        assert service.clean_wav(self._wav(), tmp_path / "a.wav") == pytest.approx(1.0)
        with wave.open(str(tmp_path / "a.wav"), "rb") as f:
            assert (f.getnchannels(), f.getframerate(), f.getsampwidth()) == (1, 24_000, 2)

    @pytest.mark.parametrize("body", [b"not audio", b"RIFF\x00\x00\x00\x00WAVE"])
    def test_refuses_what_is_no_wav(self, tmp_path, body):
        assert _service().clean_wav(body, tmp_path / "a.wav") is None

    def test_refuses_a_wav_not_as_the_worker_decodes(self, tmp_path):
        service = _service()
        assert service.clean_wav(self._wav(channels=2), tmp_path / "a.wav") is None
        assert service.clean_wav(self._wav(rate=44_100), tmp_path / "b.wav") is None

    def test_one_reading_at_a_time(self, host):
        import urllib.request

        service, _model = host
        port = sheetsage.settings.sheetsage_url.rsplit(":", 1)[1]
        assert service._busy.acquire(blocking=False)
        try:
            request = urllib.request.Request(f"http://127.0.0.1:{port}/v1/read", data=self._wav(), method="POST",
                                             headers={"X-Token-Cap": "300", "X-Deadline-Seconds": "5"})
            with urllib.request.urlopen(request, timeout=5) as answer:
                assert json.loads(answer.read()) == {"error": "busy"}
        finally:
            service._busy.release()
