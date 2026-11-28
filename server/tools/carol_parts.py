"""The Christmas carol pack's four parts: soprano, alto, tenor and bass under every carol in the hymn pack.

Run from ``server/`` with ``python -m tools.carol_parts`` after the site's hymn pack changes. It reads
``web-site/hymns/pack.json`` (built by ``tools/blog``), takes every entry whose occasions include Christmas, and writes
the parts the engine's own harmoniser gives it (``transcriber.harmonise_sheet``, what ``POST /v1/harmonise`` runs) to
``src/NoteFusion.Application/Carols/carol-parts.json``, embedded in the API, which hands the parts only to an account
with the pack (``Carols/CarolCatalogue.cs``): they are what the pack sells, so they are never a public file. The tunes
are public domain and the harmonisation is NoteFusion's. ``tests/test_carol_parts.py`` fails while the committed file
differs from what this writes.

Each part is ``[[pitch_midi, start_beat, dur_beats], …]`` in the pack's key; the clients label it in solfa and move it
into the choir's key themselves.
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
PACK = ROOT / "web-site" / "hymns" / "pack.json"
OUT = ROOT / "src" / "NoteFusion.Application" / "Carols" / "carol-parts.json"
VOICES = ("soprano", "alto", "tenor", "bass")
FORMAT = 1


def _notes(raw) -> list[dict]:
    rows = json.loads(raw) if isinstance(raw, str) else raw
    return [{"pitch_midi": int(p), "start_beat": float(s), "dur_beats": float(d)} for p, s, d in rows]


def _beat(x: float) -> float:
    """A beat as the JSON keeps it: whole numbers without a point, the rest to four places."""
    r = round(float(x), 4)
    return int(r) if r == int(r) else r


def build(pack: dict) -> dict:
    from app.pipeline.transcriber import harmonise_sheet

    carols = []
    for hymn in pack["hymns"]:
        if "Christmas" not in (hymn.get("occasions") or []):
            continue
        parts, _xml = harmonise_sheet(hymn["key"], int(hymn.get("tempo") or 100), hymn.get("time") or "4/4", _notes(hymn["notes"]))
        if not parts:
            continue
        carols.append({
            "slug": hymn["slug"],
            "title": hymn["title"],
            "firstLine": hymn.get("firstLine", ""),
            "key": hymn["key"],
            "time": hymn.get("time") or "4/4",
            "tempo": int(hymn.get("tempo") or 100),
            "pickup": hymn.get("pickup") or 0,
            "credit": hymn.get("credit", ""),
            "url": hymn.get("url", ""),
            # The tune's words, one syllable a note ("Si-lent night,_ …"), and every verse: the pack's printed sheet.
            "words": hymn.get("words", ""),
            "verses": [v.get("lines", []) for v in (hymn.get("verses") or [])],
            "parts": {
                v: [[n["pitch_midi"], _beat(n["start_beat"]), _beat(n["dur_beats"])] for n in parts[v]["notes"]]
                for v in VOICES
            },
        })
    carols.sort(key=lambda c: c["title"].lower())
    return {"format": FORMAT, "packVersion": pack.get("version"), "count": len(carols), "carols": carols}


def render(data: dict) -> str:
    return json.dumps(data, ensure_ascii=False, separators=(",", ":")) + "\n"


def main() -> int:
    data = build(json.loads(PACK.read_text(encoding="utf-8")))
    OUT.write_text(render(data), encoding="utf-8")
    print(f"Wrote {data['count']} carols to {OUT.relative_to(ROOT)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
