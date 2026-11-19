"""Our own Tonic Solfa page reader (app/pipeline/solfa_page.py): Curwen read into notes, the lines of a page sorted, and,
with the line model installed, a drawn page read end to end and through ``POST /v1/solfa/read``."""

from __future__ import annotations

import numpy as np
import pytest
from fastapi.testclient import TestClient
from PIL import Image, ImageDraw, ImageFont

from app.config import settings
from app.pipeline import solfa_page
from app.pipeline.solfa_page import Line, is_music, key_of, parse, systems

needs_model = pytest.mark.skipif(not solfa_page.LineReader.available(), reason="the line model is not installed")


def _notes(read):
    return [(n["syllable"], n["octave"], n["beats"]) for n in read.notes]


def test_beats_halves_quarters_and_held_notes():
    read = parse(["| d : r . m : f : - | s,l . t : d¹ : - : - |"])
    assert _notes(read) == [("d", 0, 1), ("r", 0, 0.5), ("m", 0, 0.5), ("f", 0, 2), ("s", 0, 0.25), ("l", 0, 0.25),
                            ("t", 0, 0.5), ("d", 1, 3)]
    assert (read.beats_per_bar, read.pickup, read.unread, read.odd_bars) == (4, 0.0, 0, 0)


def test_a_blank_beat_is_a_rest_and_a_blank_later_in_a_beat_holds():
    # ``d . ,r`` is a dotted half and a quarter: the empty quarter holds the d.
    read = parse(["| d : : m . ,f : s |"])
    assert _notes(read) == [("d", 0, 1), ("rest", 0, 1), ("m", 0, 0.75), ("f", 0, 0.25), ("s", 0, 1)]


def test_octave_marks_below_and_above():
    read = parse(["| s₁ : l₁ : t₂ : d² |"])
    assert _notes(read) == [("s", -1, 1), ("l", -1, 1), ("t", -2, 1), ("d", 2, 1)]


def test_a_short_first_bar_is_the_pickup_and_the_pulse_is_the_commonest_bar():
    read = parse(["| s₁ | d : - : m . r | d : m : r . d |", "| d : - : l₁ | s₁ : - : - |"])
    assert (read.beats_per_bar, read.pickup) == (3, 1.0)
    # A full-width first bar's blanks come back as rests; the API tidies them into the pickup.
    blank = parse(["|   :   : s₁ | d : - : m |"])
    assert blank.notes[0] == {"syllable": "rest", "octave": 0, "beats": 2.0}


def test_stacked_notes_keep_the_first_and_unreadable_ones_are_counted():
    read = parse(["| d+m : x : r |"])
    assert _notes(read) == [("d", 0, 1), ("rest", 0, 1), ("r", 0, 1)]
    assert read.unread == 1


def test_lines_are_sorted_into_music_keys_and_words():
    assert is_music("| d : r . m : f : - |")
    assert is_music("| s₁ : - | d : r |")
    assert is_music("| d : - : - : - |")
    assert not is_music(" :f- - \" - :  - -  - : - - - |")
    assert not is_music("O God, our help in ages past,")
    assert not is_music("8.6.8.6.")
    assert key_of("Doh is G") == "G"
    assert key_of("KEY E♭.") == "Eb"
    assert key_of("Key F♯ 3/4") == "F#"
    assert key_of("Doh = Bb") == "Bb"
    assert key_of("Our God, our help") is None


def test_parts_whose_bar_lines_stand_together_are_one_system():
    def line(top, bars):
        text = "|" + "|".join(" d : r " for _ in bars[1:]) + "|"
        xs = []
        bar_xs = iter(bars)
        for ch in text:
            xs.append(next(bar_xs) if ch == "|" else 0.0)
        return Line(top, top + 40, 0, 1700, text=text, xs=xs)

    soprano, alto = line(100, [100, 500, 900, 1300]), line(150, [102, 498, 905, 1297])
    soprano2, alto2 = line(300, [100, 620, 1100, 1500]), line(350, [98, 622, 1103, 1499])
    groups = systems([soprano, alto, soprano2, alto2], 1700)
    assert [len(g) for g in groups] == [2, 2]
    assert [g[0] for g in groups] == [soprano, soprano2]
    # Evenly spaced lines are all the tune's, though their bar lines stand together; so is a line far below the rest.
    evenly = [line(100 + 90 * i, [100, 500, 900, 1300]) for i in range(4)]
    assert [len(g) for g in systems(evenly, 1700)] == [1, 1, 1, 1]
    stray = evenly + [line(900, [100, 500, 900, 1300])]
    assert [len(g) for g in systems(stray, 1700)] == [1, 1, 1, 1, 1]


def test_a_page_of_lines_is_cut_into_its_lines_with_octave_marks_kept_on_theirs():
    page = Image.new("L", (1700, 700), 255)
    d = ImageDraw.Draw(page)
    font = ImageFont.truetype("/usr/share/fonts/truetype/dejavu/DejaVuSerif.ttf", 44)
    for y, text in ((100, "AMAZING GRACE"), (230, "| d : r . m : f |"), (360, "| s₁ : - : l₁ |"), (490, "Amazing grace")):
        d.text((120, y), text, font=font, fill=0)
    gray = np.asarray(page)
    lines = solfa_page.find_lines(solfa_page.ink_of(gray))
    assert len(lines) == 4
    assert all(ln.height < 90 for ln in lines)


def _drawn_page() -> bytes:
    from tests.accuracy import solfa_pages

    page = next(p for p in solfa_pages.pages(split="test", limit=8) if p.look == "scan")
    return solfa_pages.draw(page), page


@needs_model
def test_a_drawn_page_is_read_end_to_end(tmp_path):
    from tests.accuracy import solfa_pages

    data, page = _drawn_page()
    path = tmp_path / "page.jpg"
    path.write_bytes(data)
    read = solfa_page.read_page(path)
    marks = solfa_pages.score(page, read)
    assert read["notation"] == "solfa"
    assert marks["doh"] == 1.0 and marks["bar"] == 1.0
    assert marks["syllables_octaves"] >= 0.9
    assert 0 < read["confidence"] <= 1


@needs_model
def test_the_endpoint_reads_a_page(monkeypatch):
    from app.main import app

    monkeypatch.setattr(settings, "pipeline_warmup", False)
    data, _ = _drawn_page()
    with TestClient(app) as client:
        answer = client.post("/v1/solfa/read", files={"page": ("page.jpg", data, "image/jpeg")},
                             headers={"X-Api-Key": settings.api_key or ""})
    assert answer.status_code == 200
    body = answer.json()
    assert body["notation"] == "solfa" and body["notes"] and "confidence" in body


def test_the_endpoint_refuses_what_is_no_page(monkeypatch):
    from app.main import app

    monkeypatch.setattr(settings, "pipeline_warmup", False)
    with TestClient(app) as client:
        answer = client.post("/v1/solfa/read", files={"page": ("notes.txt", b"hello", "text/plain")},
                             headers={"X-Api-Key": settings.api_key or ""})
    assert answer.status_code == 415


def test_a_blank_page_is_no_music(tmp_path):
    path = tmp_path / "blank.png"
    Image.new("L", (1200, 1600), 250).save(path)

    class NoReader:
        def read(self, crop):
            return "", 0.0, []

    read = solfa_page.read_page(path, reader=NoReader())
    assert read["notation"] == "none" and read["notes"] == []
