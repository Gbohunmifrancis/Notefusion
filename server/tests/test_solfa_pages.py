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


def test_a_doh_is_read_as_the_api_reads_it():
    assert [bench.doh_of(t) for t in ("G", "B♭", "E flat", "F♯", "Doh is D", "KEY A.", "")] == [7, 10, 3, 6, 2, 9, None]


def test_the_bench_asks_with_the_apis_own_rules_and_schema():
    assert "Curwen" in bench.PROMPT.read_text(encoding="utf-8")
    import json
    schema = json.loads(bench.SCHEMA.read_text(encoding="utf-8"))
    assert schema["additionalProperties"] is False and "notes" in schema["required"]
