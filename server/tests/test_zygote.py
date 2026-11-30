"""The per-job children forked from a pre-imported zygote (app/zygote.py), and the old way when it cannot serve."""

import json
import os
import subprocess
import sys
import tempfile
import time
from pathlib import Path

import numpy as np
import pytest
import soundfile as sf

from app import zygote

pytestmark = pytest.mark.skipif(not Path("/proc/self/task").is_dir(), reason="Linux only")

ROOT = Path(__file__).resolve().parents[1]


def _probe(out: Path, *extra: str) -> list[str]:
    return [sys.executable, "-u", "-m", "tests.zygote_probe", str(out), *extra]


@pytest.fixture(autouse=True)
def _fresh(monkeypatch):
    monkeypatch.setenv("NF_CHILD_ZYGOTE", "1")
    zygote.shutdown()
    monkeypatch.setattr(zygote, "_FAILED_AT", None)
    yield
    zygote.shutdown()


def test_a_module_child_is_forked_from_the_zygote_as_python_m_would_run_it(tmp_path, monkeypatch):
    monkeypatch.setenv("NF_PROBE", "seen")
    monkeypatch.setenv("OMP_NUM_THREADS", "2")
    out = tmp_path / "seen.json"
    with tempfile.TemporaryFile(mode="w+") as err:
        proc = zygote.popen(_probe(out), cwd=str(ROOT), stdout=subprocess.PIPE, stderr=err, mark_oom_first=True)
        lines = [line.strip() for line in proc.stdout]
        assert proc.wait() == 0
    assert isinstance(proc, zygote.ZygoteChild)
    assert lines == ["progress 0.5", "progress 1.0"]
    seen = json.loads(out.read_text())
    assert seen["argv"] == [str(out)] and seen["cwd"] == str(ROOT) and seen["name"] == "__main__"
    assert seen["env"] == "seen" and seen["oom"] == "1000"
    # The pools a fresh interpreter would have sized from OMP_NUM_THREADS, not the zygote's one thread.
    assert all(n == 2 for _api, n in seen["pools"]), seen["pools"]


def test_the_zygote_has_one_thread_and_no_model(tmp_path):
    zygote.popen(_probe(tmp_path / "x.json"), cwd=str(ROOT), stdout=subprocess.DEVNULL).wait()
    server = zygote._ZYGOTE
    assert server is not None and server.alive()
    pid = server._proc.pid
    assert len(os.listdir(f"/proc/{pid}/task")) == 1
    maps = Path(f"/proc/{pid}/maps").read_text()
    assert ".onnx" not in maps and "model.bin" not in maps


def test_thread_counts_follow_the_environment_a_fresh_interpreter_would_read():
    cpus = len(os.sched_getaffinity(0))
    assert zygote._thread_counts({}) == (cpus, cpus)
    assert zygote._thread_counts({"OMP_NUM_THREADS": "2"}) == (2, 2)
    assert zygote._thread_counts({"OMP_NUM_THREADS": "2", "OPENBLAS_NUM_THREADS": "3"}) == (3, 2)
    assert zygote._thread_counts({"OMP_NUM_THREADS": "x"}) == (None, None)


def test_a_failing_child_keeps_its_exit_code_and_last_words(tmp_path):
    with tempfile.TemporaryFile(mode="w+") as err:
        proc = zygote.popen(_probe(tmp_path / "x.json", "fail"), cwd=str(ROOT), stdout=subprocess.DEVNULL, stderr=err)
        assert proc.wait() == 3
        err.seek(0)
        assert "failed on purpose" in err.read()


def test_a_killed_child_reads_as_the_kernels_kill_and_wait_can_time_out(tmp_path):
    proc = zygote.popen(_probe(tmp_path / "x.json", "sleep"), cwd=str(ROOT), stdout=subprocess.DEVNULL)
    with pytest.raises(subprocess.TimeoutExpired):
        proc.wait(timeout=0.2)
    assert proc.poll() is None
    proc.kill()
    assert proc.wait(5) == -9 and proc.returncode == -9
    proc.kill()  # a second kill of a child that is gone does nothing


def test_a_zygote_that_will_not_start_falls_back_to_a_fresh_interpreter(tmp_path, monkeypatch, caplog):
    def broken():
        raise RuntimeError("no zygote today")

    monkeypatch.setattr(zygote, "_Zygote", broken)
    out = tmp_path / "x.json"
    for _ in range(2):
        proc = zygote.popen(_probe(out), cwd=str(ROOT), stdout=subprocess.DEVNULL, mark_oom_first=True)
        assert isinstance(proc, subprocess.Popen) and proc.wait() == 0
    assert json.loads(out.read_text())["name"] == "__main__"
    assert sum("did not start" in r.message for r in caplog.records) == 1  # said once


def test_a_zygote_that_died_is_replaced_or_passed_by(tmp_path):
    zygote.popen(_probe(tmp_path / "a.json"), cwd=str(ROOT), stdout=subprocess.DEVNULL).wait()
    first = zygote._ZYGOTE
    first._proc.kill()
    first._proc.wait()
    proc = zygote.popen(_probe(tmp_path / "b.json"), cwd=str(ROOT), stdout=subprocess.DEVNULL)
    assert proc.wait() == 0 and (tmp_path / "b.json").is_file()
    assert zygote._ZYGOTE is not first


def test_a_zygote_that_stops_answering_mid_request_sends_the_child_the_old_way(tmp_path, monkeypatch, caplog):
    zygote.popen(_probe(tmp_path / "a.json"), cwd=str(ROOT), stdout=subprocess.DEVNULL).wait()

    def refuse(*a, **k):
        raise zygote._Unavailable("socket broke")

    monkeypatch.setattr(zygote._ZYGOTE, "spawn", refuse)
    proc = zygote.popen(_probe(tmp_path / "b.json"), cwd=str(ROOT), stdout=subprocess.DEVNULL)
    assert isinstance(proc, subprocess.Popen) and proc.wait() == 0
    assert any("stopped serving" in r.message for r in caplog.records)


def test_switched_off_every_child_starts_the_old_way(tmp_path, monkeypatch):
    monkeypatch.setenv("NF_CHILD_ZYGOTE", "0")
    proc = zygote.popen(_probe(tmp_path / "x.json"), cwd=str(ROOT), stdout=subprocess.DEVNULL)
    assert isinstance(proc, subprocess.Popen) and proc.wait() == 0 and zygote._ZYGOTE is None


def test_only_this_interpreters_python_m_is_forked():
    assert zygote._as_module([sys.executable, "-u", "-m", "a.b", "x"]) == ("a.b", ["x"], True)
    assert zygote._as_module([sys.executable, "-m", "a.b"]) == ("a.b", [], False)
    assert zygote._as_module([sys.executable, "-c", "print(1)"]) is None
    assert zygote._as_module(["/bin/echo", "-m", "x"]) is None


@pytest.mark.skipif(not Path(os.getenv("NF_MDX_MODEL_PATH", "/app/models/UVR-MDX-NET-Voc_FT.onnx")).is_file(),
                    reason="the separation model is not on this machine")
def test_the_separation_forked_from_the_zygote_writes_the_same_stems(tmp_path, monkeypatch):
    from app.pipeline import separate

    sr = separate.SAMPLE_RATE
    t = np.arange(int(sr * 7)) / sr
    voice = 0.3 * np.sin(2 * np.pi * 330 * t * (1 + 0.01 * np.sin(2 * np.pi * 5 * t)))
    band = 0.2 * np.sign(np.sin(2 * np.pi * 110 * t))
    sf.write(str(tmp_path / "in.wav"), (voice + band).astype(np.float32), sr)
    monkeypatch.setattr(separate, "IN_PROCESS", False)
    stems = {}
    for way in ("1", "0"):
        monkeypatch.setenv("NF_CHILD_ZYGOTE", way)
        separate.separate_file(tmp_path / "in.wav", tmp_path / f"v{way}.wav", backing_path=tmp_path / f"b{way}.wav")
        stems[way] = ((tmp_path / f"v{way}.wav").read_bytes(), (tmp_path / f"b{way}.wav").read_bytes())
    assert zygote._ZYGOTE is not None  # the first one was forked
    assert stems["1"] == stems["0"]


def test_a_child_can_be_killed_while_another_thread_waits_on_it(tmp_path):
    """The separation's timer and ``lyrics.Hearing.stop`` kill a child whose caller is blocked in ``wait``."""
    import threading

    proc = zygote.popen(_probe(tmp_path / "x.json", "sleep"), cwd=str(ROOT), stdout=subprocess.DEVNULL)
    codes = []
    waiter = threading.Thread(target=lambda: codes.append(proc.wait()))
    waiter.start()
    time.sleep(0.3)
    started = time.monotonic()
    proc.kill()
    waiter.join(10)
    assert codes == [-9] and time.monotonic() - started < 5
