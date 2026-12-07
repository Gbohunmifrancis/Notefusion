"""Where the accidentals on a sung take's sheet came from, on the recordings people called off or close.

    ENGINE_SAMPLES_KEY=… python -m tests.accuracy.take_accidentals --api https://api.notefusion.studio --limit 40

For each kept recording (``feedback_samples`` reads the same ones): how many notes of the sheet the engine wrote then,
of the sheet its owner kept and of the sheet today's engine writes sit outside the doh's scale, and on which steps
(``chromatic``); the scale fit behind today's sheet (tuning, root, how sure, the other roots it nearly chose) with, for
each note it wrote as an accidental, how long it was, how near the written pitch and how steady (``fit``); how many
notes would fall outside the scale on each of the twelve dohs (``outside_by_root``), which says whether another doh
would have read the same notes plain; and what the playback has to play (``sound``: register, pace, shortest note).
Only numbers leave the runner: no audio, name, title, words or tune.
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import tempfile
from collections import Counter
from pathlib import Path

from tests.accuracy.feedback_samples import _EXT, _get, doh_of, in_time

MAJOR = frozenset({0, 2, 4, 5, 7, 9, 11})


def chromatic(sheet: dict | None) -> dict:
    """A sheet's notes outside its doh's scale: how many, and how many on each step (semitones above the doh)."""
    if not sheet:
        return {}
    doh, notes = doh_of(sheet.get("key")), sheet.get("notes") or []
    if doh is None:
        return {"key": sheet.get("key"), "notes": len(notes)}
    steps = Counter((n["pitch"] - doh) % 12 for n in notes)
    outside = {str(s): c for s, c in sorted(steps.items()) if s not in MAJOR}
    return {"key": sheet.get("key"), "notes": len(notes), "chromatic": sum(outside.values()), "steps": outside}


def outside_by_root(pitches: list[int]) -> list[int]:
    """For each of the twelve dohs, how many of these notes are outside its major scale."""
    return [sum((p - root) % 12 not in MAJOR for p in pitches) for root in range(12)]


def sound(sheet: dict | None) -> dict:
    """What a player has to play: the register, the pace and the shortest note."""
    notes = (in_time(sheet) or {}).get("notes") or []
    if not notes:
        return {}
    pitches = sorted(n["pitch"] for n in notes)
    beat = 60.0 / max(1, sheet.get("tempo") or 100)
    seconds = [n["beats"] * beat for n in notes]
    span = (max(n["startBeat"] + n["beats"] for n in notes) - min(n["startBeat"] for n in notes)) * beat
    return {"low": pitches[0], "middle": pitches[len(pitches) // 2], "high": pitches[-1],
            "notes_per_sec": round(len(notes) / max(0.1, span), 2), "shortest_sec": round(min(seconds), 2),
            "under_quarter_sec": sum(s < 0.25 for s in seconds),
            "leaps_over_octave": sum(abs(b["pitch"] - a["pitch"]) > 12 for a, b in zip(notes, notes[1:]))}


def fit(path: Path) -> dict:
    """The voice engine's own reading of the take: the scale fit and every note it wrote as an accidental."""
    import librosa

    from app.pipeline import vocal

    y, sr = librosa.load(str(path), sr=vocal.SAMPLE_RATE, mono=True)
    found = vocal.analyse(y, sr)
    row: dict = {"notes": len(found.notes), "tuning_cents": round(found.tuning_cents),
                 "drift_cents_per_min": round(found.drift_cents_per_min)}
    if found.scale_fit is None:
        return row
    f = found.scale_fit
    root, n = f.root, max(1, len(found.notes))
    row.update(root=root, confidence=round(f.confidence, 2), cost_margin=round(f.cost_margin, 3),
               readings=f.readings, alternatives=list(f.alternatives),
               key_signature=vocal._KEY_SIGNATURE_ACCIDENTALS[root],
               outside_by_root=outside_by_root([v.pitch for v in found.notes]),
               # The same count had every note been written as its nearest semitone: what the fit's writing took out.
               nearest_outside_by_root=outside_by_root([int(round(v.midi)) for v in found.notes]),
               accidentals=[{"step": (v.pitch - root) % 12, "sec": round(v.end - v.start, 2),
                             "cents_off": round((v.midi - v.pitch) * 100), "stability": round(v.stability, 2),
                             "at": round(i / n, 2)}
                            for i, v in enumerate(found.notes) if (v.pitch - root) % 12 not in MAJOR])
    return row


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--api", default=os.environ.get("API_URL", "https://api.notefusion.studio"))
    parser.add_argument("--limit", type=int, default=40)
    parser.add_argument("--out", default="take-accidentals.json")
    args = parser.parse_args(argv)
    key = os.environ.get("ENGINE_SAMPLES_KEY", "").strip()  # as the API trims its own: a pasted secret often ends in a newline
    if len(key) < 32:
        print("ENGINE_SAMPLES_KEY is not set (32+ characters): nothing to read.", file=sys.stderr)
        return 2
    from app.pipeline.transcriber import transcribe

    base = args.api.rstrip("/")
    samples = json.loads(_get(f"{base}/api/engine/samples?limit={args.limit}", key)[0])
    rows = []
    with tempfile.TemporaryDirectory(prefix="nf-accidentals-") as folder:
        for i, sample in enumerate(samples):
            audio, kind = _get(f"{base}/api/engine/samples/{sample['id']}/audio", key)
            path = Path(folder) / f"take{i}{_EXT.get(kind.split(';')[0].strip(), '.bin')}"
            path.write_bytes(audio)
            row = {"n": i, "created": sample.get("createdAtUtc"), "verdict": sample.get("verdict"),
                   "issue": sample.get("issue"), "then": chromatic(sample.get("heard")),
                   "kept": chromatic(sample.get("kept")), "sound": sound(sample.get("heard"))}
            try:
                result = transcribe(path, mode="melody", audio_preview=False)
                now = {"key": result.key, "tempo": int(result.tempo),
                       "notes": [{"pitch": n.pitch_midi, "startBeat": n.start_beat, "beats": n.dur_beats}
                                 for n in result.notes]}
                row["now"] = {**chromatic(now), "key_confidence": round(float(result.key_confidence), 2),
                              "asked": bool(getattr(result, "key_alternatives", None))}
                row["sound_now"] = sound(now)
                row["fit"] = fit(path)
            except Exception as exc:  # noqa: BLE001 - a take the engine cannot read is a datum
                row["failed"] = type(exc).__name__
            finally:
                path.unlink(missing_ok=True)
            rows.append(row)
            print("TAKE " + json.dumps(row, sort_keys=True), flush=True)
    Path(args.out).write_text(json.dumps(rows, indent=1))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
