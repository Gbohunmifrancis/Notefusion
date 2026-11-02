"""The solfa page bench's own parts, without Claude: its pages, its scoring and its reading of a doh."""

from tests.accuracy import solfa_pages as bench


def _perfect(page):
    return {
        "notation": "solfa", "title": page.name, "doh": bench.solfa.DOH_NAMES[page.doh_pc], "beatsPerBar": page.bpb,
        "pickupBeats": page.pickup, "words": "", "unclear": "",
        "notes": [{"syllable": n.solfa, "octave": n.octave, "beats": n.dur_beats} for n in page.notes],
    }


def test_the_pages_are_the_published_tunes_written_in_curwen_and_drawn_as_a_jpeg():
    pages = bench.pages("dev", 6)
    assert len(pages) == 6 and all(p.split == "dev" for p in pages)
    assert pages == bench.pages("dev", 6)   # nothing random
    page = pages[0]
    assert all("|" in line for line in page.lines) and any(":" in line for line in page.lines)
    assert bench.draw(page)[:2] == b"\xff\xd8"


def test_a_perfect_reading_scores_full_marks_and_a_wrong_one_less():
    page = bench.pages("dev", 1)[0]
    perfect = bench.score(page, _perfect(page))
    assert all(perfect[k] == 1.0 for k in bench.MEASURES), perfect

    wrong = _perfect(page)
    wrong["notes"][0]["syllable"] = "f" if wrong["notes"][0]["syllable"] != "f" else "s"
    wrong["notes"][1]["octave"] += 1
    wrong["notes"][2]["beats"] += 1
    del wrong["notes"][3]
    marks = bench.score(page, wrong)
    assert marks["exact"] == 0.0
    assert marks["syllables_octaves"] < marks["syllables"] < 1.0
    assert marks["lengths"] < 1.0

    staff = bench.score(page, {**_perfect(page), "notation": "staff"})
    assert (staff["solfa"], staff["syllables"]) == (0.0, 0.0)


def _reading(bar, pickup, blanks):
    n = lambda syl, beats: {"syllable": syl, "octave": 0, "beats": beats}
    return {"beatsPerBar": bar, "pickupBeats": pickup,
            "notes": [n("rest", blanks), n("m", 0.5), n("f", 0.5), n("s", 1), n("d", 2), n("rest", 1)]}


def test_blank_beats_before_the_first_note_are_the_pickup_as_the_api_tidies_them():
    # The same cases as SolfaPageTests.Blank_beats_before_the_first_note_are_the_pickup_not_rests.
    for bar, pickup, blanks, expected in ((4, 0, 3, 1), (4, 3, 3, 1), (6, 0, 4, 2), (4, 0, 4, 0)):
        tidy = bench.pickup_from_blanks(_reading(bar, pickup, blanks))
        assert tidy["pickupBeats"] == expected, (bar, pickup, blanks)
        assert [x["syllable"] for x in tidy["notes"]] == ["m", "f", "s", "d"]
    kept = {"beatsPerBar": 4, "pickupBeats": 1, "notes": [{"syllable": s, "octave": 0, "beats": 1} for s in ("d", "m", "rest", "s")]}
    assert bench.pickup_from_blanks(kept) == kept


def test_a_pickup_read_as_rests_scores_as_the_api_uses_it_and_says_what_was_written():
    page = next(p for p in bench.pages("test", 30) if p.pickup == 1 and p.bpb == 4)
    reading = _perfect(page)
    reading["pickupBeats"] = 0
    reading["notes"].insert(0, {"syllable": "rest", "octave": 0, "beats": 3})
    marks = bench.score(page, reading)
    assert marks["pickup"] == 1.0 and marks["exact"] == 1.0
    assert (marks["pickup_written"], marks["rests_before_first_note"], marks["pickup_expected"]) == (0, 1, 1.0)


def test_a_doh_is_read_as_the_api_reads_it():
    assert [bench.doh_of(t) for t in ("G", "B♭", "E flat", "F♯", "Doh is D", "KEY A.", "")] == [7, 10, 3, 6, 2, 9, None]


def test_the_bench_asks_with_the_apis_own_rules_and_schema():
    assert "Curwen" in bench.PROMPT.read_text(encoding="utf-8")
    import json
    schema = json.loads(bench.SCHEMA.read_text(encoding="utf-8"))
    assert schema["additionalProperties"] is False and "notes" in schema["required"]
