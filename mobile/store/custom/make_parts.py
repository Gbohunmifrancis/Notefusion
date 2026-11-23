"""The four parts the custom listings' screenshots show, written by the engine's own harmoniser.

Run from ``server/`` (it imports the worker's pipeline) after the site's hymn pack changes:

    python ../mobile/store/custom/make_parts.py

It writes ``mobile/store/custom/parts.json``: soprano, alto, tenor and bass under each hymn in ``SLUGS``, exactly as
``POST /v1/harmonise`` (``transcriber.harmonise_sheet``) gives them for the pack's tune, so a screenshot's Parts panel is
what the app shows for that hymn. ``render.mjs`` refuses a file made from another pack version.
"""

from __future__ import annotations

import json
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
PACK = ROOT / "web-site" / "hymns" / "pack.json"
OUT = HERE / "parts.json"
SLUGS = ("amazing-grace", "thine-be-the-glory")
VOICES = ("soprano", "alto", "tenor", "bass")


def _beat(x: float) -> float | int:
    r = round(float(x), 4)
    return int(r) if r == int(r) else r


def main() -> int:
    sys.path.insert(0, str(ROOT / "server"))
    from app.pipeline.transcriber import harmonise_sheet

    pack = json.loads(PACK.read_text(encoding="utf-8"))
    hymns = {h["slug"]: h for h in pack["hymns"]}
    out = {"packVersion": pack.get("version"), "hymns": {}}
    for slug in SLUGS:
        h = hymns[slug]
        rows = json.loads(h["notes"]) if isinstance(h["notes"], str) else h["notes"]
        notes = [{"pitch_midi": int(p), "start_beat": float(s), "dur_beats": float(d)} for p, s, d in rows]
        parts, _xml = harmonise_sheet(h["key"], int(h.get("tempo") or 100), h.get("time") or "4/4", notes)
        if not parts:
            raise SystemExit(f"the harmoniser wrote no parts for {slug}")
        out["hymns"][slug] = {
            v: [[n["pitch_midi"], _beat(n["start_beat"]), _beat(n["dur_beats"])] for n in parts[v]["notes"]] for v in VOICES
        }
    OUT.write_text(json.dumps(out, separators=(",", ":")) + "\n", encoding="utf-8")
    print(f"Wrote {len(out['hymns'])} hymns' parts to {OUT.relative_to(ROOT)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
