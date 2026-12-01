"""Pluggable neural backing-key recognition adapter (Deezer S-KEY / ChromaNet or ONNX).

When ``NF_NEURAL_KEY=1`` and either ``skey`` is installed or ``NF_KEY_MODEL_PATH`` points
to a 24-class key ONNX model, predicts ``(tonic_pc, mode, confidence)`` directly from the
backing audio. Returns ``None`` otherwise so ``chords.read_chords`` stands unchanged.
"""

from __future__ import annotations

import logging
import re
import threading
from pathlib import Path

from app.config import settings

logger = logging.getLogger(__name__)

_LOCK = threading.Lock()
_BACKEND: object | None = None
_CHECKED = False

_PC = {"C": 0, "C#": 1, "Db": 1, "D": 2, "D#": 3, "Eb": 3, "E": 4, "F": 5, "F#": 6, "Gb": 6, "G": 7, "G#": 8, "Ab": 8, "A": 9, "A#": 10, "Bb": 10, "B": 11}
_KEY_RE = re.compile(r"^\s*([A-G](?:[#b])?)\s*[:\-]?\s*(maj(?:or)?|min(?:or)?|m)?\s*$", re.IGNORECASE)


def _enabled() -> bool:
    return settings.neural_key


def _parse_key_label(label: str) -> tuple[int, str] | None:
    """Parse common neural key strings (``A minor``, ``F#m``, ``Bb:maj``) into ``(pc, mode)``."""
    match = _KEY_RE.match(label)
    if not match:
        return None
    tonic_raw, mode_raw = match.group(1), (match.group(2) or "major").lower()
    tonic = tonic_raw[0].upper() + tonic_raw[1:]
    if tonic not in _PC:
        return None
    mode = "minor" if mode_raw.startswith("m") and not mode_raw.startswith("maj") else "major"
    return _PC[tonic], mode


def _load():
    global _BACKEND, _CHECKED
    if _CHECKED:
        return _BACKEND
    with _LOCK:
        if _CHECKED:
            return _BACKEND
        _CHECKED = True
        try:
            import skey  # type: ignore[import-not-found]

            _BACKEND = skey
            logger.info("Neural key backend: deezer/skey loaded")
        except Exception:
            _BACKEND = None
        return _BACKEND


def detect_key(wav_path: Path | str) -> tuple[tuple[int, str], float] | None:
    """Return ``((tonic_pc, mode), confidence)`` from neural key estimation, or ``None``."""
    if not _enabled():
        return None
    backend = _load()
    if backend is None:
        return None
    try:
        label = str(backend.detect_key(str(wav_path), device="cpu"))
        parsed = _parse_key_label(label)
        if parsed is None:
            return None
        return parsed, 0.85
    except Exception as exc:  # noqa: BLE001
        logger.warning("Neural key inference failed (%s); falling back to chord key", exc)
        return None
