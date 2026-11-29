"""The Christmas carol pack's four parts: soprano, alto, tenor and bass under every carol in the hymn pack.

Run from ``server/`` with ``python -m tools.carol_parts`` after the site's hymn pack or pieces change. It reads
``web-site/hymns/pack.json`` (built by ``tools/blog``), takes every entry whose occasions include Christmas, then every
Christmas carol among ``content/pieces`` (category "carol") that the pack does not already hold, and writes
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
PIECES = ROOT / "content" / "pieces"
# Pieces the pack already holds as hymns (the same tune, words and all): never a second time.
PIECES_HELD = {"silent-night", "see-amid-the-winter-s-snow", "in-the-bleak-midwinter", "god-rest-you-merry-gentlemen",
               "quem-pastores-laudavere"}
# The site's Christmas tune pages (no words of their own): in the pack by name, as the Christmas page lists hymns only.
TUNES = {"tune-in-dulci-jubilo", "tune-noel", "tune-christmas-dawn", "tune-virgin-most-pure", "tune-das-neugeborne-kindelein",
         "tune-bethlehem-fink"}
_STEP = {"C": 0, "D": 2, "E": 4, "F": 5, "G": 7, "A": 9, "B": 11}
OUT = ROOT / "src" / "NoteFusion.Application" / "Carols" / "carol-parts.json"
VOICES = ("soprano", "alto", "tenor", "bass")
FORMAT = 1


def _notes(raw) -> list[dict]:
    rows = json.loads(raw) if isinstance(raw, str) else raw
    return [{"pitch_midi": int(p), "start_beat": float(s), "dur_beats": float(d)} for p, s, d in rows]


def _midi(name: str) -> int:
    """"G4", "F#4", "Bb3" → MIDI."""
    letter, rest = name[0], name[1:]
    shift = 0
    while rest and rest[0] in "#b":
        shift += 1 if rest[0] == "#" else -1
        rest = rest[1:]
    return 12 * (int(rest) + 1) + _STEP[letter] + shift


def piece_notes(text: str, pickup: float = 0) -> list[list[float]]:
    """A piece's "G4:1 r:.5 …" as [[pitch, start, dur], …], the first full bar at beat ``pickup``, rests left out."""
    rows, t = [], 0.0
    for tok in text.split():
        name, dur = tok.split(":")
        if name != "r":
            rows.append([_midi(name), t, float(dur)])
        t += float(dur)
    return rows


def _pieces(held: set[str]) -> list[dict]:
    """The Christmas pieces as pack entries: their tune, and their words for the sheet when the file carries them."""
    out = []
    for f in sorted(PIECES.glob("*.json")):
        p = json.loads(f.read_text(encoding="utf-8"))
        slug = f.stem
        if p.get("category") != "carol" or slug in PIECES_HELD or slug in held:
            continue
        verses = p.get("verses") or []
        out.append({
            "slug": slug, "title": p["title"], "firstLine": (verses[0][0] if verses else ""),
            "key": p["key"], "time": p["time"], "tempo": int(p.get("tempo") or 100), "pickup": p.get("pickup") or 0,
            "credit": p.get("credit") or (f"{p['composer']} ({p['origin']}); public domain."),
            "url": p.get("url", ""), "notes": piece_notes(p["notes"], p.get("pickup") or 0),
            "words": "", "verses": [{"lines": v} for v in verses], "occasions": ["Christmas"],
        })
    return out


def _beat(x: float) -> float:
    """A beat as the JSON keeps it: whole numbers without a point, the rest to four places."""
    r = round(float(x), 4)
    return int(r) if r == int(r) else r


def build(pack: dict) -> dict:
    from app.pipeline.transcriber import harmonise_sheet

    carols = []
    held = {h["slug"] for h in pack["hymns"]}
    for hymn in list(pack["hymns"]) + _pieces(held):
        if "Christmas" not in (hymn.get("occasions") or []) and hymn["slug"] not in TUNES:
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
                # A voice's note of no length (under a triplet, which the harmoniser's grid cannot split) is left out:
                # the voice holds its note through, as a hymn book prints it.
                v: [[n["pitch_midi"], _beat(n["start_beat"]), _beat(n["dur_beats"])] for n in parts[v]["notes"] if _beat(n["dur_beats"]) > 0]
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
