"""The Christmas carol pack's parts (web-site/hymns/carol-parts.json) are the engine's own harmonisation of the pack."""

import json

from tools import carol_parts


def _committed() -> dict:
    return json.loads(carol_parts.OUT.read_text(encoding="utf-8"))


def test_committed_parts_are_what_the_harmoniser_writes_today():
    # Rebuild after the hymn pack or harmony.py changes: python -m tools.carol_parts
    pack = json.loads(carol_parts.PACK.read_text(encoding="utf-8"))
    assert carol_parts.render(carol_parts.build(pack)) == carol_parts.OUT.read_text(encoding="utf-8")


def test_every_christmas_hymn_in_the_pack_has_four_parts_in_singable_ranges():
    pack = json.loads(carol_parts.PACK.read_text(encoding="utf-8"))
    christmas = {h["slug"] for h in pack["hymns"] if "Christmas" in (h.get("occasions") or [])}
    # The site's Christmas tune pages by name, and the Christmas pieces the pack does not already hold as hymns.
    christmas |= carol_parts.TUNES | {p["slug"] for p in carol_parts._pieces({h["slug"] for h in pack["hymns"]})}
    data = _committed()
    assert {c["slug"] for c in data["carols"]} == christmas
    assert data["count"] == len(christmas) >= 20
    ranges = {"soprano": (55, 81), "alto": (50, 76), "tenor": (45, 69), "bass": (36, 62)}
    for carol in data["carols"]:
        for voice, (lo, hi) in ranges.items():
            notes = carol["parts"][voice]
            assert notes, (carol["slug"], voice)
            assert all(lo <= p <= hi for p, _s, _d in notes), (carol["slug"], voice)
            assert all(d > 0 for _p, _s, d in notes), (carol["slug"], voice)
        # The tenor never goes under the bass where they sound together (a unison is a hymn book's too).
        low = {s: p for p, s, _d in carol["parts"]["bass"]}
        assert all(p >= low.get(s, -1) for p, s, _d in carol["parts"]["tenor"]), carol["slug"]
