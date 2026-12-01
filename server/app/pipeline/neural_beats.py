"""Pluggable neural beat & downbeat tracker adapter (CP-JKU Beat This!).

When ``NF_BEAT_THIS=1`` and ``beat_this`` is installed, predicts exact beat and downbeat
timestamps directly from the full audio mix without DBN meter constraints, supporting
4/4, 3/4, 6/8, 12/8, syncopation, and pickups. Returns ``None`` otherwise so the
existing librosa + ``downbeats.py`` path runs unchanged.
"""

from __future__ import annotations

import logging
import os
import threading
from pathlib import Path

import numpy as np

logger = logging.getLogger(__name__)

_LOCK = threading.Lock()
_TRACKER: object | None = None
_CHECKED = False


def _enabled() -> bool:
    return os.getenv("NF_BEAT_THIS", "0").strip().lower() not in ("0", "false", "no")


def _load():
    global _TRACKER, _CHECKED
    if _CHECKED:
        return _TRACKER
    with _LOCK:
        if _CHECKED:
            return _TRACKER
        _CHECKED = True
        try:
            from beat_this.inference import File2Beats  # type: ignore[import-not-found]

            _TRACKER = File2Beats(checkpoint_path="final0", device="cpu", dbn=False)
            logger.info("Neural beat tracker: CP-JKU Beat This! loaded")
        except Exception:
            _TRACKER = None
        return _TRACKER


def track_beats_and_downbeats(wav_path: Path | str) -> tuple[np.ndarray, np.ndarray] | None:
    """Return ``(beats_sec, downbeats_sec)`` from Beat This!, or ``None``."""
    if not _enabled():
        return None
    tracker = _load()
    if tracker is None:
        return None
    try:
        beats, downbeats = tracker(str(wav_path))
        return np.asarray(beats, dtype=float), np.asarray(downbeats, dtype=float)
    except Exception as exc:  # noqa: BLE001
        logger.warning("Beat This! inference failed (%s); falling back to librosa/downbeats", exc)
        return None
