"""What the recordings people called off or close sound like, and which way the queue read them.

    ENGINE_SAMPLES_KEY=… python -m tests.accuracy.take_profile --api https://api.notefusion.studio --limit 40

The feedback bench (``feedback_samples``) scores today's engine against the sheet an owner kept; this one looks at the
recordings themselves, to say where a bad sheet began: how the take was made (a Listen from anywhere take is 22.05 kHz
mono AAC, ``modules/notefusion-listen``), how loud, clipped, band-limited and noisy it is, whether the queue would hear
a band in it (``separate.accompaniment``), how much voice its stem holds, and which reading it would be given
(``listen_takes.read_take``, the queue's own road), what its owner then changed on the sheet (``corrections``: counts
only) and how near each road, the voice alone and the song's, comes to the sheet they kept (``both_ways``).  Only
numbers leave the runner: no audio, name, title, words or tune.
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

from tests.accuracy.feedback_samples import _EXT, _get, doh_of, line_agreement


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
        "heard_seconds": round(y.size / sr, 1),  # a browser's webm carries no length of its own
        "peak_db": round(20.0 * np.log10(max(peak, 1e-9)), 1),
        "loud_db": round(20.0 * np.log10(max(loud, 1e-9)), 1),
        "clipped": round(float(np.mean(np.abs(y) > 0.98 * peak)) if peak > 0.5 else 0.0, 4),
        "range_db": round(20.0 * np.log10(max(loud, 1e-9) / max(quiet, 1e-9)), 1),
        "under_200hz": round(float(power[freqs < 200.0].sum()) / total, 3),
        "under_500hz": round(float(power[freqs < 500.0].sum()) / total, 3),
        "rolloff_hz": int(freqs[int(np.searchsorted(cum, 0.85))]),
        "top_hz": int(freqs[over[-1]]) if over.size else 0,
    }


def _in_time(sheet: dict) -> dict:
    return {**sheet, "notes": sorted(sheet.get("notes") or [], key=lambda n: (n["startBeat"], n["pitch"]))}


def _steps(sheet: dict) -> list[int] | None:
    doh = doh_of(sheet.get("key"))
    return None if doh is None else [(n["pitch"] - doh) % 12 for n in sheet.get("notes") or []]


def corrections(heard: dict | None, kept: dict | None) -> dict:
    """What an owner changed on the sheet they were given, as counts: the doh, the bar, the tempo, and, with each line
    read as scale steps from its own doh (so a transposed sheet reads the same), the notes they took out, put in and
    re-pitched (by how many semitones), and how many of the notes left alone were given another length."""
    if not heard or not kept:
        return {}
    as_stored = (_steps(heard), _steps(kept))
    heard, kept = _in_time(heard), _in_time(kept)
    a, b = _steps(heard), _steps(kept)
    row = {"kept_notes": len(kept.get("notes") or []), "doh_same": doh_of(heard.get("key")) == doh_of(kept.get("key")),
           # The two are stored apart, and not always in the order they sound: a line is read in time order.
           "stored_out_of_time": as_stored != (a, b),
           "first_beat_moved": round(kept["notes"][0]["startBeat"] - heard["notes"][0]["startBeat"], 2)
           if heard.get("notes") and kept.get("notes") else None,
           "meter_same": heard.get("timeSignature") == kept.get("timeSignature"),
           "tempo_ratio": round((kept.get("tempo") or 0) / max(1, heard.get("tempo") or 0), 2)}
    if a is None or b is None:
        return row
    cost = [[0] * (len(b) + 1) for _ in range(len(a) + 1)]
    for i in range(len(a) + 1):
        cost[i][0] = i
    for j in range(len(b) + 1):
        cost[0][j] = j
    for i in range(1, len(a) + 1):
        for j in range(1, len(b) + 1):
            cost[i][j] = min(cost[i - 1][j] + 1, cost[i][j - 1] + 1, cost[i - 1][j - 1] + (a[i - 1] != b[j - 1]))
    i, j, same, removed, added, lengths, moved = len(a), len(b), 0, 0, 0, 0, {}
    while i or j:
        if i and j and cost[i][j] == cost[i - 1][j - 1] + (a[i - 1] != b[j - 1]):
            if a[i - 1] == b[j - 1]:
                same += 1
                lengths += abs(heard["notes"][i - 1]["beats"] - kept["notes"][j - 1]["beats"]) > 1e-6
            else:
                by = (b[j - 1] - a[i - 1] + 6) % 12 - 6
                moved[str(by)] = moved.get(str(by), 0) + 1
            i, j = i - 1, j - 1
        elif i and cost[i][j] == cost[i - 1][j] + 1:
            removed, i = removed + 1, i - 1
        else:
            added, j = added + 1, j - 1
    row.update(unchanged=same, removed=removed, added=added, repitched=sum(moved.values()), repitched_by=moved,
               relengthed=int(lengths))
    return row


def _against(result, kept: dict | None) -> dict:
    row = {"notes": len(result.notes), "tempo": int(result.tempo), "meter": result.time_signature,
           "key_confidence": round(float(result.key_confidence), 2)}
    if kept:
        kept = _in_time(kept)
        doh, ref = doh_of(result.key), doh_of(kept.get("key"))
        row.update(doh=doh is not None and doh == ref, meter_same=result.time_signature == kept.get("timeSignature"),
                   line=line_agreement([n.pitch_midi for n in result.notes], doh,
                                       [n["pitch"] for n in kept.get("notes") or []], ref))
    return row


def both_ways(path: Path, work: Path, kept: dict | None) -> dict:
    """The take read as a voice alone and as a song (separated, the stem read on the take's own clock), whichever the
    queue chose, each against the kept sheet; and how loud the separated backing is beside the take, which is what
    tells a band from a voice when the band check is unsure."""
    import librosa

    from app.pipeline import separate
    from app.pipeline.transcriber import transcribe

    row: dict = {}
    try:
        row["solo"] = _against(transcribe(path, mode="melody", audio_preview=False), kept)
    except Exception as exc:  # noqa: BLE001
        row["solo"] = {"failed": type(exc).__name__}
    if not separate.available():
        return row
    try:
        work.mkdir(parents=True, exist_ok=True)
        vocals, backing = work / "vocals.wav", work / "backing.wav"
        if not backing.exists():
            separate.separate_file(path, vocals, backing_path=backing)
        row["share_db"] = round(float(separate.voice_share_db(vocals, backing)), 1)
        b, _ = librosa.load(str(backing), sr=22_050, mono=True)
        m, _ = librosa.load(str(path), sr=22_050, mono=True)
        n = min(b.size, m.size)
        row["backing_db"] = round(10.0 * np.log10(max(1e-12, float(np.mean(b[:n] ** 2)))
                                                  / max(1e-12, float(np.mean(m[:n] ** 2)))), 1)
        row["song"] = _against(transcribe(vocals, mode="melody", tempo_source=path, chord_source=backing,
                                          audio_preview=False), kept)
    except Exception as exc:  # noqa: BLE001
        row["song"] = {"failed": type(exc).__name__}
    return row


def profile(path: Path, work: Path, kept: dict | None = None) -> dict:
    from app.pipeline import separate
    from tests.accuracy import listen_takes

    row = {**container(path), **sound(path)}
    row["seconds"] = row.get("seconds") or row.get("heard_seconds", 0.0)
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
    row.update(both_ways(path, work, kept))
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
                   "edited": sample.get("kept") is not None and sample.get("kept") != sample.get("heard"),
                   "corrections": corrections(sample.get("heard"), sample.get("kept"))}
            try:
                row.update(profile(path, Path(folder) / f"work{i}", sample.get("kept")))
            finally:
                path.unlink(missing_ok=True)
                shutil.rmtree(Path(folder) / f"work{i}", ignore_errors=True)
            rows.append(row)
            print("TAKE " + json.dumps(row, sort_keys=True), flush=True)
    Path(args.out).write_text(json.dumps(rows, indent=1))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
