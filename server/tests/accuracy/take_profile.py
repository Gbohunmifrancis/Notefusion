"""What the recordings people called off or close sound like, and which way the queue read them.

    ENGINE_SAMPLES_KEY=… python -m tests.accuracy.take_profile --api https://api.notefusion.studio --limit 40

The feedback bench (``feedback_samples``) scores today's engine against the sheet an owner kept; this one looks at the
recordings themselves, to say where a bad sheet began: how the take was made (a Listen from anywhere take is 22.05 kHz
mono AAC, ``modules/notefusion-listen``), how loud, clipped, band-limited and noisy it is, whether the queue would hear
a band in it (``separate.accompaniment``), how much voice its stem holds, and which reading it would be given
(``listen_takes.read_take``, the queue's own road).  Only numbers leave the runner: no audio, name, title or words.
"""

from __future__ import annotations

import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

import numpy as np

from tests.accuracy.feedback_samples import _EXT, _get


def container(path: Path) -> dict:
    """Sample rate, channels, codec, bit rate and length as ffprobe reads them."""
    probe = shutil.which("ffprobe")
    if not probe:
        return {}
    out = subprocess.run([probe, "-v", "error", "-select_streams", "a:0", "-show_entries",
                          "stream=codec_name,sample_rate,channels,bit_rate:format=duration,bit_rate", "-of", "json",
                          str(path)], capture_output=True, text=True, check=False).stdout
    try:
        data = json.loads(out)
        stream, fmt = (data.get("streams") or [{}])[0], data.get("format") or {}
        return {"codec": stream.get("codec_name"), "rate": int(stream.get("sample_rate") or 0),
                "channels": int(stream.get("channels") or 0),
                "kbps": round(int(stream.get("bit_rate") or fmt.get("bit_rate") or 0) / 1000),
                "seconds": round(float(fmt.get("duration") or 0.0), 1)}
    except (ValueError, TypeError):
        return {}


def sound(path: Path) -> dict:
    """Level, clipping, the noise under the music and where the spectrum lives."""
    import librosa

    y, sr = librosa.load(str(path), sr=22_050, mono=True)
    if y.size < sr:
        return {}
    peak = float(np.max(np.abs(y)))
    rms = librosa.feature.rms(y=y, frame_length=2048, hop_length=512)[0]
    loud, quiet = float(np.percentile(rms, 95)), float(np.percentile(rms, 10))
    spec = np.abs(librosa.stft(y, n_fft=2048, hop_length=512)) ** 2
    freqs = librosa.fft_frequencies(sr=sr, n_fft=2048)
    power = spec.mean(axis=1)
    total = float(power.sum()) or 1e-12
    cum = np.cumsum(power) / total
    db = 10.0 * np.log10(np.maximum(power / power.max(), 1e-12))
    over = np.flatnonzero(db > -50.0)
    return {
        "peak_db": round(20.0 * np.log10(max(peak, 1e-9)), 1),
        "loud_db": round(20.0 * np.log10(max(loud, 1e-9)), 1),
        "clipped": round(float(np.mean(np.abs(y) > 0.98 * peak)) if peak > 0.5 else 0.0, 4),
        "range_db": round(20.0 * np.log10(max(loud, 1e-9) / max(quiet, 1e-9)), 1),
        "under_200hz": round(float(power[freqs < 200.0].sum()) / total, 3),
        "under_500hz": round(float(power[freqs < 500.0].sum()) / total, 3),
        "rolloff_hz": int(freqs[int(np.searchsorted(cum, 0.85))]),
        "top_hz": int(freqs[over[-1]]) if over.size else 0,
    }


def profile(path: Path, work: Path) -> dict:
    from app.pipeline import separate
    from tests.accuracy import listen_takes

    row = {**container(path), **sound(path)}
    row["listen_like"] = row.get("rate") == 22_050 and row.get("channels") == 1 and row.get("codec") == "aac"
    try:
        result, trail = listen_takes.read_take(path, work)
        row.update(trail)
        row.update(notes=len(result.notes), key_confidence=round(float(result.key_confidence), 2),
                   tempo=int(result.tempo), meter=result.time_signature,
                   notes_per_min=round(len(result.notes) / max(1.0, row.get("seconds", 60.0)) * 60.0, 1))
    except Exception as exc:  # noqa: BLE001 - a take the engine cannot read is a datum
        row["failed"] = type(exc).__name__
    row["model"] = separate.available()
    return row


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--api", default=os.environ.get("API_URL", "https://api.notefusion.studio"))
    parser.add_argument("--limit", type=int, default=40)
    parser.add_argument("--out", default="take-profile.json")
    args = parser.parse_args(argv)
    key = os.environ.get("ENGINE_SAMPLES_KEY", "").strip()  # as the API trims its own: a pasted secret often ends in a newline
    if len(key) < 32:
        print("ENGINE_SAMPLES_KEY is not set (32+ characters): nothing to read.", file=sys.stderr)
        return 2
    base = args.api.rstrip("/")
    samples = json.loads(_get(f"{base}/api/engine/samples?limit={args.limit}", key)[0])
    rows = []
    with tempfile.TemporaryDirectory(prefix="nf-profile-") as folder:
        for i, sample in enumerate(samples):
            audio, kind = _get(f"{base}/api/engine/samples/{sample['id']}/audio", key)
            path = Path(folder) / f"take{i}{_EXT.get(kind.split(';')[0].strip(), '.bin')}"
            path.write_bytes(audio)
            row = {"n": i, "verdict": sample.get("verdict"), "issue": sample.get("issue"),
                   "heard_notes": len((sample.get("heard") or {}).get("notes") or []),
                   "edited": sample.get("kept") is not None and sample.get("kept") != sample.get("heard")}
            try:
                row.update(profile(path, Path(folder) / f"work{i}"))
            finally:
                path.unlink(missing_ok=True)
                shutil.rmtree(Path(folder) / f"work{i}", ignore_errors=True)
            rows.append(row)
            print("TAKE " + json.dumps(row, sort_keys=True), flush=True)
    Path(args.out).write_text(json.dumps(rows, indent=1))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
