"""What a song's second reading (SheetSage2, ``app.pipeline.sheetsage``) adds to the song path, on the song benches.

    python -m tests.accuracy.sheetsage_songs --set csd --split test --readings ~/.cache/notefusion/sheetsage
    python -m tests.accuracy.sheetsage_songs --set afro --readings ~/.cache/notefusion/sheetsage --out report.json

Three sheets of every song, each scored by the song bench's own scorer (``studio_songs.score``):

  ours      the song path as it is, no second reading
  fused     the sheet a job gets with it: SheetSage2's line checked against ours and given our octave, tempo
            level and doh (``sheetsage_sheet.fuse``), or ours again where its line was not taken
  theirs    SheetSage2's line alone (``sheetsage_sheet.alone``), as it stands in when ours makes no sheet

``--readings`` is a folder of SheetSage2's files, one folder a song by its case name; a song with none there is
read now when SheetSage2 is installed (``NF_SHEETSAGE=1`` and its settings) and its files kept, else left out.
The two never run at once (on shared cores each starves the other).  ``--only theirs`` scores SheetSage2 alone
(no engine run, no separation model needed).

Not in pytest: it needs the weights (CC BY-NC 4.0, used with permission; never committed) and minutes a song.
"""

from __future__ import annotations

import argparse
import json
import time
from collections import Counter
from pathlib import Path

from tests.accuracy import studio_songs as ss

COLUMNS = ("notes.f1", "notes.precision", "notes.recall", "key.doh", "solfa.read_error_rate",
           "seq.syllable_error_rate", "solfa.octave_error_rate", "tempo.level_right", "meter.exact", "pickup.exact",
           "bars.in_right_bar", "bars.placed_exact", "rhythm.dur_exact")
ARMS = ("ours", "fused", "theirs")


def reading_of(case, mix: Path, readings: Path):
    from app.pipeline import sheetsage

    folder = readings / case.name
    if not (folder / "beat.lab").is_file():
        if (folder / "RUNAWAY").exists() or not sheetsage.available():
            return None
        sheetsage.read(mix, keep=folder)
    import soundfile

    return sheetsage.parse(folder, float(soundfile.info(str(mix)).duration))


def run_case(case, data: Path, readings: Path, arms: tuple[str, ...]) -> dict:
    from app.pipeline import sheetsage_sheet

    mix = ss.ensure_rendered(data, case)
    reading = reading_of(case, mix, readings)
    row: dict = {"name": case.name, "split": case.split, "key": case.key, "meter": case.time_signature,
                 "tempo": case.tempo_bpm, "reading": reading is not None, "arms": {}}
    if reading is not None:
        row["their_key"], row["their_meter"] = sheetsage_sheet.key_name(reading.key), reading.meter
        row["their_bpm"] = round(sheetsage_sheet.their_bpm(reading), 1) if len(reading.beats) >= 2 else None
    sheets = {}
    if "theirs" in arms:
        their = sheetsage_sheet.alone(reading)
        sheets["theirs"] = sheetsage_sheet.sheet(their, None, audio_preview=False) if their is not None else None
    if "ours" in arms or "fused" in arms:
        mix, vocals, backing = ss.ensure_stems(data, case, "auto")
        started = time.time()
        try:
            ours, _read = ss.transcribe_song(mix, vocals, backing)
        except Exception as exc:  # noqa: BLE001 - a failed case is a datum
            ours = None
            row["arms"]["ours"] = {"error": f"{type(exc).__name__}: {exc}"}
        row["seconds"] = round(time.time() - started, 1)
        if "ours" in arms:
            sheets["ours"] = ours
        if "fused" in arms and ours is not None:
            their = sheetsage_sheet.fuse(reading, ours)
            row["fused_from"] = "ours" if their is None else "theirs"
            if reading is not None and ours.notes:
                found = sheetsage_sheet.agreement(reading.vocal, sheetsage_sheet.our_spans(ours))
                row["agreement"], row["octaves"] = round(found.share, 3), found.octaves
            sheets["fused"] = ours if their is None else sheetsage_sheet.sheet(their, ours, audio_preview=False)
    for arm, sheet in sheets.items():
        if sheet is None:
            continue
        scored = {k: float(v) for k, v in ss.score(case, sheet).items() if isinstance(v, (bool, int, float))}
        scored["asked"] = float(bool(getattr(sheet, "key_alternatives", None)))
        scored["est_key"], scored["est_meter"], scored["est_tempo"] = sheet.key, sheet.time_signature, round(float(sheet.tempo), 1)
        row["arms"][arm] = scored
    return row


def summary(rows: list[dict]) -> dict:
    """Means per arm over the songs every scored arm has (so the arms are compared on the same songs)."""
    arms = [a for a in ARMS if any(a in r["arms"] and "error" not in r["arms"][a] for r in rows)]
    shared = [r for r in rows if all(a in r["arms"] and "error" not in r["arms"][a] for a in arms)]
    out: dict = {"songs": len(shared), "arms": {}}
    for arm in arms:
        out["arms"][arm] = {c: round(sum(r["arms"][arm].get(c, 0.0) for r in shared) / max(1, len(shared)), 3)
                            for c in (*COLUMNS, "asked")}
    return out


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--set", default="csd", choices=("csd", "hymns", "afro"), dest="song_set")
    parser.add_argument("--split", default="", choices=("", "dev", "test"))
    parser.add_argument("--filter", default="")
    parser.add_argument("--readings", type=Path, default=Path.home() / ".cache" / "notefusion" / "sheetsage")
    parser.add_argument("--data", type=Path, default=ss.DEFAULT_DATA)
    parser.add_argument("--only", default="", choices=("", *ARMS))
    parser.add_argument("--out", type=Path)
    args = parser.parse_args()
    arms = (args.only,) if args.only else ARMS
    rows = []
    for case in ss.select(split=args.split, name_filter=args.filter, sets=(args.song_set,), data=args.data):
        row = run_case(case, args.data, args.readings, arms)
        rows.append(row)
        cells = "  ".join(
            f"{arm}: " + (r["error"] if "error" in r else
                          f"{r['est_key']} {r['est_meter']} f1 {r['notes.f1']:.2f} doh {int(r['key.doh'])} "
                          f"bars {r['bars.in_right_bar']:.2f}{' asked' if r['asked'] else ''}")
            for arm, r in row["arms"].items())
        print(f"{case.name} [{case.key} {case.time_signature} {case.tempo_bpm}]  {cells}", flush=True)
    report = summary(rows)
    print(f"\n{report['songs']} songs with every arm")
    for column in (*COLUMNS, "asked"):
        print(f"  {column:26s}" + "".join(f"  {arm} {report['arms'][arm][column]:.3f}" for arm in report["arms"]))
    took = Counter(r.get("fused_from") for r in rows if r.get("fused_from"))
    if took:
        print(f"  the fused sheet is their line on {took['theirs']} songs and our own on {took['ours']}")
    if args.out:
        args.out.write_text(json.dumps({"summary": report, "songs": rows}, indent=1) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
