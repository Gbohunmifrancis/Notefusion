"""SheetSage2 as a service, for a host of its own (``NF_SHEETSAGE_URL`` on the worker; ops/cloudflare/sheetsage).

The worker hands it the 24 kHz mono WAV it decoded itself (``app/pipeline/sheetsage.py``) and reads back the
``.lab`` files ``sheetsage_child.py`` would have left on disk, so the reading is the same wherever it is made.
Only the Python standard library besides SheetSage2's own environment, so this file is the whole service:

    POST /v1/read   body: the WAV; headers X-Token-Cap (a runaway's limit) and X-Deadline-Seconds (when to give up)
    GET  /health    200 as soon as the server listens; the model is loaded beside it, and a read waits for it

The answer to a read is 200 at once and its body is spaces, one every ``KEEPALIVE_SECONDS`` while the model works
(a reply silent for minutes can be cut by a proxy on the way), then one JSON object: ``{"files": {name: text}}``,
or ``{"error": "runaway" | "busy" | "bad_audio" | "too_long" | "deadline" | "failed"}``.  JSON allows the leading
spaces.  A client that goes away is noticed at the next space, and the decode is stopped there.

It is reached only through the Worker in front of it, which checks the key; the container takes no traffic of its
own.  The WAV is opened with Python's ``wave`` and written afresh before SheetSage2 (which opens what it is given
with a bare ffmpeg) sees it, so ffmpeg only ever reads a plain PCM file this program wrote.
"""

from __future__ import annotations

import json
import os
import sys
import tempfile
import threading
import time
import wave
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from io import BytesIO
from pathlib import Path

PORT = int(os.getenv("PORT", "8080"))
MODEL = os.getenv("SHEETSAGE_MODEL", "/app/models/sheetsage2")
BASE = os.getenv("SHEETSAGE_BASE", "/app/models/mert-v2-fullsong")
THREADS = max(1, int(os.getenv("SHEETSAGE_THREADS", "4")))
#: What SheetSage2 hears at, and the longest song it is handed (the worker's NF_SHEETSAGE_MAX_SECONDS, and a little).
SAMPLE_RATE = 24_000
MOST_SECONDS = float(os.getenv("SHEETSAGE_MAX_SECONDS", "430"))
#: 430 s of 16-bit mono at 24 kHz, and the header.
MOST_BYTES = int(MOST_SECONDS * SAMPLE_RATE * 2) + 4096
KEEPALIVE_SECONDS = 10.0
#: The files the worker reads (``sheetsage.parse``); nothing else SheetSage2 writes is sent back.
FILES = ("key.lab", "beat.lab", "downbeat.lab", "melody_vocal.lab", "melody_instrumental.lab", "chord.lab")

_model = None
_model_error: str | None = None
_loaded = threading.Event()
#: One reading at a time: a second is told "busy" rather than queued behind four cores already at work.
_busy = threading.Lock()


def _load() -> None:
    global _model, _model_error
    try:
        os.environ.setdefault("HF_HUB_OFFLINE", "1")
        os.environ.setdefault("TRANSFORMERS_OFFLINE", "1")
        import torch
        from transformers import AutoModel

        torch.set_num_threads(THREADS)
        _model = AutoModel.from_pretrained(MODEL, trust_remote_code=True, base_model_path=BASE,
                                           local_files_only=True).eval()
    except Exception as exc:  # noqa: BLE001 - said on every read and in the log
        _model_error = repr(exc)
        print(f"sheetsage: the model did not load: {exc!r}", file=sys.stderr, flush=True)
    finally:
        _loaded.set()


def clean_wav(body: bytes, into: Path) -> float | None:
    """The body as a fresh 16-bit mono 24 kHz WAV at ``into``, and its length; None when it is not one."""
    try:
        with wave.open(BytesIO(body), "rb") as f:
            if (f.getnchannels(), f.getsampwidth(), f.getframerate(), f.getcomptype()) != (1, 2, SAMPLE_RATE, "NONE"):
                return None
            frames = f.readframes(f.getnframes())
    except (wave.Error, EOFError):
        return None
    if not frames:
        return None
    with wave.open(str(into), "wb") as out:
        out.setnchannels(1)
        out.setsampwidth(2)
        out.setframerate(SAMPLE_RATE)
        out.writeframes(frames)
    return len(frames) / 2 / SAMPLE_RATE


class _Stop(RuntimeError):
    pass


def transcribe(model, wav: Path, out: Path, cap: int, should_stop) -> str | None:
    """SheetSage2 on one WAV, as ``sheetsage_child.py`` runs it; the error's name, or None when it finished."""
    state = {"why": None}

    def progress(info: dict) -> None:
        if info.get("stage") == "decoding" and info.get("tokens", 0) > cap:
            state["why"] = "runaway"
            raise _Stop
        if (why := should_stop()) is not None:
            state["why"] = why
            raise _Stop

    try:
        model.transcribe(wav, output_dir=out, dtype="fp32", progress=progress)
    except _Stop:
        return state["why"]
    return None


def files_in(out: Path) -> dict[str, str]:
    found = {}
    for name in FILES:
        path = out / name
        if path.is_file():
            found[name] = path.read_text(encoding="utf-8", errors="replace")
    return found


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    server_version = "sheetsage"
    sys_version = ""

    def log_message(self, fmt, *args):  # one line a request, no addresses
        print(f"sheetsage: {fmt % args}", file=sys.stderr, flush=True)

    def _plain(self, status: int, text: str) -> None:
        body = text.encode()
        self.send_response(status)
        self.send_header("Content-Type", "text/plain")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        if self.path == "/health":
            self._plain(200, "ok")
        else:
            self._plain(404, "not found")

    def do_POST(self):
        if self.path != "/v1/read":
            self._plain(404, "not found")
            return
        try:
            length = int(self.headers.get("Content-Length", ""))
            cap = int(self.headers.get("X-Token-Cap", ""))
            deadline = time.monotonic() + float(self.headers.get("X-Deadline-Seconds", "600"))
        except ValueError:
            self._plain(400, "Content-Length, X-Token-Cap and X-Deadline-Seconds are numbers")
            return
        if length <= 0 or length > MOST_BYTES:
            self._plain(413, "too long")
            return
        body = self.rfile.read(length)

        # From here the answer is 200 and the outcome is in the JSON at its end.
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Cache-Control", "no-store")
        self.send_header("Connection", "close")  # the body ends when the connection does
        self.end_headers()
        gone = threading.Event()
        last = [time.monotonic()]

        def keepalive() -> None:
            if gone.is_set() or time.monotonic() - last[0] < KEEPALIVE_SECONDS:
                return
            last[0] = time.monotonic()
            try:
                self.wfile.write(b" ")
                self.wfile.flush()
            except OSError:
                gone.set()

        def should_stop() -> str | None:
            keepalive()
            if gone.is_set():
                return "gone"
            return "deadline" if time.monotonic() > deadline else None

        answer = self._read(body, cap, should_stop, keepalive)
        if not gone.is_set():
            try:
                self.wfile.write(json.dumps(answer).encode())
                self.wfile.flush()
            except OSError:
                pass
        self.close_connection = True

    def _read(self, body: bytes, cap: int, should_stop, keepalive) -> dict:
        if not _busy.acquire(blocking=False):
            return {"error": "busy"}
        try:
            while not _loaded.wait(1.0):
                keepalive()
            if _model is None:
                return {"error": "failed", "detail": _model_error or "no model"}
            with tempfile.TemporaryDirectory(prefix="sheetsage-") as work:
                wav, out = Path(work) / "mix.wav", Path(work) / "reading"
                seconds = clean_wav(body, wav)
                if seconds is None:
                    return {"error": "bad_audio"}
                if seconds > MOST_SECONDS:
                    return {"error": "too_long"}
                started = time.monotonic()
                why = transcribe(_model, wav, out, cap, should_stop)
                if why is not None:
                    return {"error": why}
                print(f"sheetsage: read {seconds:.0f}s in {time.monotonic() - started:.0f}s", file=sys.stderr, flush=True)
                return {"files": files_in(out)}
        except Exception as exc:  # noqa: BLE001 - the worker's sheet stands without it
            print(f"sheetsage: failed: {exc!r}", file=sys.stderr, flush=True)
            return {"error": "failed"}
        finally:
            _busy.release()


def main() -> None:
    threading.Thread(target=_load, name="load", daemon=True).start()
    server = ThreadingHTTPServer(("0.0.0.0", PORT), Handler)  # noqa: S104 - only the Worker reaches it
    print(f"sheetsage: listening on {PORT}", file=sys.stderr, flush=True)
    server.serve_forever()


if __name__ == "__main__":
    main()
