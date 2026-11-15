"""The engine against the recordings people gave it (Help improve NoteFusion), as it is now.

Each recording was called off or close by the person who sang it, and is kept 30 days (the API's ``EngineSample``). This
reads them through the API's keyed door (``GET /api/engine/samples``, ``X-Engine-Samples-Key``), runs today's engine on
each, and says for every one, and in all, whether it now agrees with what its owner kept (the doh, the meter, the line
of syllables) better than the engine did when they sang it. Nothing names a person; the recordings are deleted from the
runner when it ends.

    ENGINE_SAMPLES_KEY=… python -m tests.accuracy.feedback_samples --api https://api.notefusion.studio --out feedback.json

The scoring is pure (``doh_of``, ``line_agreement``, ``score``) and tested in ``tests/test_feedback_samples.py``.
"""

from __future__ import annotations

import argparse
import json
import os
import sys
import tempfile
import urllib.request
from pathlib import Path

_EXT = {"audio/mp4": ".m4a", "audio/aac": ".aac", "audio/mpeg": ".mp3", "audio/wav": ".wav", "audio/webm": ".webm",
        "audio/ogg": ".ogg", "audio/flac": ".flac"}


def doh_of(key: str | None) -> int | None:
    """The doh's pitch class of a key as the API writes it ("G major", "E minor"); None when it cannot be read."""
    if not key:
        return None
    from app.pipeline import solfa
    from app.pipeline.transcriber import _parse_key_override

    try:
        k = _parse_key_override(key)
    except ValueError:
        return None
    return solfa.doh_pitch_class(k.tonic.pitchClass, k.mode)


def _edit_distance(a: list[int], b: list[int]) -> int:
    prev = list(range(len(b) + 1))
    for i, x in enumerate(a, 1):
        cur = [i]
        for j, y in enumerate(b, 1):
            cur.append(min(prev[j] + 1, cur[j - 1] + 1, prev[j - 1] + (x != y)))
        prev = cur
    return prev[-1]


def line_agreement(pitches: list[int], doh: int | None, ref_pitches: list[int], ref_doh: int | None) -> float | None:
    """How alike two lines of syllables are, 0 to 1: each note as its scale step from its own doh (so a transposed sheet
    or a different octave reads the same), then one minus the edit distance over the longer line."""
    if doh is None or ref_doh is None or not pitches or not ref_pitches:
        return None
    a = [(p - doh) % 12 for p in pitches]
    b = [(p - ref_doh) % 12 for p in ref_pitches]
    return round(1 - _edit_distance(a, b) / max(len(a), len(b)), 3)


def in_time(sheet: dict | None) -> dict | None:
    """A sheet with its notes in the order they sound. The API has sent a kept sheet's notes in no order, which read as
    a third of the line corrected on sheets nobody had touched."""
    if not sheet:
        return sheet
    return {**sheet, "notes": sorted(sheet.get("notes") or [], key=lambda n: (n["startBeat"], n["pitch"]))}


def score(sample: dict, now: dict | None) -> dict:
    """One recording: then (what the engine wrote when it was sung) and now (today's engine) against what its owner kept.
    ``now`` is {"key", "time_signature", "pitches"} or None when today's engine failed on it."""
    heard, kept = in_time(sample.get("heard")), in_time(sample.get("kept"))
    row = {"id": sample["id"], "verdict": sample.get("verdict"), "issue": sample.get("issue"), "has_kept": kept is not None,
           "now_failed": now is None}
    if kept is None:
        # No sheet kept: only whether today's reading differs from the one called off or close.
        if now is not None and heard is not None:
            row["changed"] = (now["key"] != heard["key"] or now["time_signature"] != heard["timeSignature"]
                              or now["pitches"] != [n["pitch"] for n in heard["notes"]])
        return row
    ref_doh, ref_pitches = doh_of(kept["key"]), [n["pitch"] for n in kept["notes"]]
    for side, reading in (("then", heard and {"key": heard["key"], "time_signature": heard["timeSignature"],
                                                "pitches": [n["pitch"] for n in heard["notes"]]}), ("now", now)):
        if reading is None:
            continue
        doh = doh_of(reading["key"])
        row[f"{side}_doh"] = doh is not None and doh == ref_doh
        row[f"{side}_meter"] = reading["time_signature"] == kept["timeSignature"]
        row[f"{side}_line"] = line_agreement(reading["pitches"], doh, ref_pitches, ref_doh)
    return row


def summary(rows: list[dict]) -> dict:
    kept = [r for r in rows if r["has_kept"]]

    def share(side: str, what: str) -> float | None:
        values = [r[f"{side}_{what}"] for r in kept if r.get(f"{side}_{what}") is not None]
        if not values:
            return None
        return round(sum(float(v) for v in values) / len(values), 3)

    return {
        "recordings": len(rows),
        "with_kept_sheet": len(kept),
        "today_failed": sum(r["now_failed"] for r in rows),
        "changed_without_sheet": sum(1 for r in rows if r.get("changed")),
        **{f"{side}_{what}": share(side, what) for side in ("then", "now") for what in ("doh", "meter", "line")},
    }


def _get(url: str, key: str):
    request = urllib.request.Request(url, headers={"X-Engine-Samples-Key": key, "User-Agent": "notefusion-bench"})
    with urllib.request.urlopen(request, timeout=120) as response:
        return response.read(), response.headers.get("Content-Type", "")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--api", default=os.environ.get("API_URL", "https://api.notefusion.studio"))
    parser.add_argument("--limit", type=int, default=200)
    parser.add_argument("--out", default="feedback-samples.json")
    args = parser.parse_args(argv)
    key = os.environ.get("ENGINE_SAMPLES_KEY", "").strip()  # as the API trims its own: a pasted secret often ends in a newline
    if len(key) < 32:
        print("ENGINE_SAMPLES_KEY is not set (32+ characters): nothing to read.", file=sys.stderr)
        return 2

    from app.pipeline.transcriber import transcribe

    base = args.api.rstrip("/")
    body, _ = _get(f"{base}/api/engine/samples?limit={args.limit}", key)
    samples = json.loads(body)
    rows = []
    with tempfile.TemporaryDirectory(prefix="nf-feedback-") as folder:
        for sample in samples:
            audio, kind = _get(f"{base}/api/engine/samples/{sample['id']}/audio", key)
            path = Path(folder) / f"{sample['id']}{_EXT.get(kind.split(';')[0].strip(), '.bin')}"
            path.write_bytes(audio)
            try:
                result = transcribe(path, mode="melody")
                now = {"key": result.key, "time_signature": result.time_signature, "pitches": [n.pitch_midi for n in result.notes]}
            except Exception as exc:  # noqa: BLE001 - a recording the engine cannot read is a result too
                print(f"[feedback] {sample['id'][:8]}: {exc!r}", file=sys.stderr)
                now = None
            finally:
                path.unlink(missing_ok=True)
            rows.append(score(sample, now))
    report = {"summary": summary(rows), "recordings": rows}
    Path(args.out).write_text(json.dumps(report, indent=2))
    print(json.dumps(report["summary"], indent=2))
    step = os.environ.get("GITHUB_STEP_SUMMARY")
    if step:
        s = report["summary"]
        with open(step, "a", encoding="utf-8") as out:
            out.write("## The engine on the recordings people gave\n\n")
            out.write(f"{s['recordings']} recordings, {s['with_kept_sheet']} with the sheet their owner kept; "
                      f"{s['today_failed']} today's engine could not read.\n\n")
            out.write("| | Then | Now |\n|---|---|---|\n")
            for what, label in (("doh", "Doh as kept"), ("meter", "Meter as kept"), ("line", "Line of syllables alike")):
                out.write(f"| {label} | {s[f'then_{what}']} | {s[f'now_{what}']} |\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
