"""Pluggable monophonic vocal F0 backends (SwiftF0 ONNX with transparent pYIN fallback).

SwiftF0 (Nieradzik 2025, ~95k params, 116 KB ONNX) runs ~180x real-time on a single CPU core
via ``onnxruntime`` and outperforms pYIN substantially on noisy/reverberant singing benchmarks.
When the ``swift_f0`` package or an exported ONNX file (``NF_SWIFTF0_MODEL_PATH``) is
present and ``NF_F0_BACKEND`` is ``auto`` or ``swiftf0``, this module produces ``(f0_hz, vprob)``
aligned to ``vocal.py``'s frame grid; otherwise it returns ``None`` so ``vocal.track`` falls
back cleanly to two-pass ``librosa.pyin``.
"""

from __future__ import annotations

import logging
import threading
from math import gcd
from pathlib import Path

import numpy as np

logger = logging.getLogger(__name__)

_LOCK = threading.Lock()
_DETECTOR: object | None = None
_CHECKED = False

#: SwiftF0's native sample rate and voicing confidence threshold.
_SWIFTF0_SR = 16_000
_SWIFTF0_VOICED_CONF = 0.50


def _load_swiftf0():
    global _DETECTOR, _CHECKED
    if _CHECKED:
        return _DETECTOR
    with _LOCK:
        if _CHECKED:
            return _DETECTOR
        _CHECKED = True
        try:
            from swift_f0 import SwiftF0  # type: ignore[import-not-found]

            # spin=False avoids busy-waiting on shared CPU servers.
            _DETECTOR = SwiftF0(threads=1, spin=False)
            logger.info("F0 backend: SwiftF0 ONNX (swift_f0) loaded")
            return _DETECTOR
        except Exception:
            pass

        from app.config import settings

        model_path = settings.swiftf0_model_path
        if model_path and Path(model_path).is_file():
            try:
                import onnxruntime as ort

                opts = ort.SessionOptions()
                opts.intra_op_num_threads = 1
                opts.inter_op_num_threads = 1
                opts.add_session_config_entry("session.intra_op.allow_spinning", "0")
                _DETECTOR = ort.InferenceSession(model_path, sess_options=opts, providers=["CPUExecutionProvider"])
                logger.info("F0 backend: SwiftF0 ONNX loaded from %s", model_path)
            except Exception as exc:  # noqa: BLE001
                logger.warning("F0 backend: failed to load SwiftF0 ONNX (%s); using pYIN", exc)
                _DETECTOR = None
        return _DETECTOR


def fuse_hybrid(
    pyin_f0: np.ndarray,
    pyin_vp: np.ndarray,
    sf_f0: np.ndarray,
    sf_vp: np.ndarray,
) -> tuple[np.ndarray, np.ndarray]:
    """Fuse pYIN's crisp note boundaries with SwiftF0's octave/subharmonic accuracy.

    - Keeps pYIN's exact pitch and voicing probabilities on normal voiced frames so
      note onset/offset timing and consonant valley dips stay intact.
    - When pYIN jumps ``>= 7`` semitones (a fifth, octave or twelfth) away from a confident
      SwiftF0 frame (``sf_vp >= 0.70``) AND SwiftF0 sits at least 3 semitones closer to the
      voice's own register (the median of the frames where both agree), replaces that frame's
      pitch with SwiftF0's: an octave or subharmonic lock is repaired, while a SwiftF0 frame
      off in a bleed harmonic, further from the register than pYIN, never overwrites it.

    Measured on the song path's three test openings (``tests/test_studio_songs.py``, notes.f1):
    belmont 0.789, nativity 0.905, regent-square 0.837.  The register check is what belmont
    needs (0.684 without it); also requiring pYIN to be unsure (``vp < 0.65``) and a 10.5
    semitone jump with ``sf_vp >= 0.80`` left nativity's octave slips unrepaired (0.744).
    """
    n = min(pyin_f0.size, pyin_vp.size, sf_f0.size, sf_vp.size)
    out_f0 = np.array(pyin_f0[:n], dtype=float, copy=True)
    out_vp = np.array(pyin_vp[:n], dtype=float, copy=True)
    sf_f0 = sf_f0[:n]
    sf_vp = sf_vp[:n]

    p_voiced = np.isfinite(out_f0) & (out_f0 > 0.0)
    s_voiced = np.isfinite(sf_f0) & (sf_f0 > 0.0)
    both = p_voiced & s_voiced

    if np.any(both):
        p_midi = np.where(p_voiced, 69.0 + 12.0 * np.log2(np.where(p_voiced, out_f0 / 440.0, 1.0)), np.nan)
        s_midi = np.where(s_voiced, 69.0 + 12.0 * np.log2(np.where(s_voiced, sf_f0 / 440.0, 1.0)), np.nan)
        agree = both & (np.abs(p_midi - s_midi) < 2.0)
        med = float(np.median(p_midi[agree])) if np.any(agree) else float(np.median(p_midi[p_voiced]))
        octave_or_sub = (
            both
            & (sf_vp >= 0.70)
            & (np.abs(p_midi - s_midi) >= 7.0)
            & (np.abs(s_midi - med) + 3.0 < np.abs(p_midi - med))
        )
        out_f0[octave_or_sub] = sf_f0[octave_or_sub]
        out_vp[octave_or_sub] = np.maximum(out_vp[octave_or_sub], sf_vp[octave_or_sub])

    return out_f0, out_vp


def _to_16k(y: np.ndarray, sr: int) -> np.ndarray:
    y = np.asarray(y, dtype=np.float32)
    if sr == _SWIFTF0_SR or y.size == 0:
        return y
    from scipy.signal import resample_poly

    g = gcd(sr, _SWIFTF0_SR)
    return resample_poly(y, _SWIFTF0_SR // g, sr // g).astype(np.float32)


def track_neural(
    y: np.ndarray,
    sr: int,
    target_times: np.ndarray,
    fmin: float,
    fmax: float,
) -> tuple[np.ndarray, np.ndarray] | None:
    """Return ``(f0_hz, voiced_prob)`` aligned to ``target_times``, or ``None`` to use pYIN.  Whether to ask
    is the caller's choice (``vocal.track``: a song stem's backend or a voice alone's)."""
    det = _load_swiftf0()
    if det is None or target_times.size == 0:
        return None

    try:
        y16 = _to_16k(y, sr)
        if y16.size < 256:
            return None
        if hasattr(det, "detect"):
            res = det.detect(y16, _SWIFTF0_SR, fmin=float(fmin), fmax=float(fmax))
            src_t = np.asarray(res.timestamps, dtype=float)
            src_f0 = np.asarray(res.pitch_hz, dtype=float)
            src_vp = np.asarray(res.confidence, dtype=float)
            src_f0 = np.where((src_vp >= _SWIFTF0_VOICED_CONF) & (src_f0 >= fmin) & (src_f0 <= fmax), src_f0, np.nan)
        else:
            outputs = det.run(
                ["pitch", "confidence"],
                {
                    "audio": y16[None, :],
                    "fmin": np.asarray(fmin, dtype=np.float32),
                    "fmax": np.asarray(fmax, dtype=np.float32),
                },
            )
            src_f0 = np.asarray(outputs[0][0], dtype=float)
            src_vp = np.asarray(outputs[1][0], dtype=float)
            src_t = (np.arange(src_f0.size, dtype=float) * 256.0 + 128.0) / float(_SWIFTF0_SR)
            src_f0 = np.where((src_vp >= _SWIFTF0_VOICED_CONF) & (src_f0 >= fmin) & (src_f0 <= fmax), src_f0, np.nan)

        if src_t.size == 0:
            return None
        src_vp = np.clip(np.nan_to_num(src_vp, nan=0.0), 0.0, 1.0)
        if src_t.size == 1:
            out_f0 = np.full(target_times.size, src_f0[0], dtype=float)
            out_vp = np.full(target_times.size, src_vp[0], dtype=float)
            return out_f0, out_vp

        # Interpolate confidence linearly and log-F0 linearly between adjacent voiced
        # frames (only when both bracketing source frames are voiced and within 1.5
        # semitones; otherwise nearest-neighbour avoids smearing across note leaps).
        out_vp = np.interp(target_times, src_t, src_vp, left=0.0, right=0.0)
        hi = np.clip(np.searchsorted(src_t, target_times), 1, src_t.size - 1)
        lo = hi - 1
        f_lo, f_hi = src_f0[lo], src_f0[hi]
        dt = np.maximum(src_t[hi] - src_t[lo], 1e-9)
        alpha = np.clip((target_times - src_t[lo]) / dt, 0.0, 1.0)
        both = np.isfinite(f_lo) & np.isfinite(f_hi)
        near = both & (np.abs(np.log2(np.where(both, f_hi / np.where(both, f_lo, 1.0), 1.0))) <= 1.5 / 12.0)
        nearest = np.where(alpha <= 0.5, f_lo, f_hi)
        interp_f0 = np.where(
            near,
            np.exp((1.0 - alpha) * np.log(np.where(near, f_lo, 1.0)) + alpha * np.log(np.where(near, f_hi, 1.0))),
            nearest,
        )
        # Re-apply the voicing gate after interpolation so unvoiced gaps stay NaN.
        out_f0 = np.where((out_vp >= _SWIFTF0_VOICED_CONF) & np.isfinite(interp_f0), interp_f0, np.nan)
        return out_f0, out_vp
    except Exception as exc:  # noqa: BLE001
        logger.warning("F0 backend: SwiftF0 inference failed (%s); falling back to pYIN", exc)
        return None
