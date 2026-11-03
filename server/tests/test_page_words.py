"""The words printed on a page name the hymn among those sung to the matched tune (Tesseract's reading faked here)."""

import shutil

import pytest

from app.pipeline import hymn_match as hm
from app.pipeline.page_words import pick_by_title, pick_hymn, read_words, words_of


def test_a_word_split_into_syllables_under_the_notes_is_one_word_again():
    assert {"amazing", "grace", "sweet", "sound"} <= words_of("A - maz - ing grace! how sweet the sound")
    assert "amazing" in words_of("A-maz-ing")
    assert "the" not in words_of("the Lord of all")  # the common words say nothing about which hymn


def test_a_page_names_its_hymn_among_every_hymn_sung_to_the_tune():
    every = hm.default_index().settings["caithness"]
    target = next(s for s in every if s.slug == "o-for-a-closer-walk-with-god")
    # As Tesseract reads a photographed page: the title, then the verse in syllables between the staves, a few misread.
    page = ("O for a Closer Walk with God\n\nO for a clos - er walk with God, A calm and heav'n- ly frame,\n"
            "A light to shine up - on the road That leads me to the Lamb! 6 } 2\n")
    pick = pick_hymn(page, every)
    assert pick is not None and pick.slug == target.slug


def test_a_page_without_words_or_with_words_we_do_not_hold_picks_nothing():
    every = hm.default_index().settings["caithness"]
    assert pick_hymn("", every) is None
    assert pick_hymn("Allegro moderato  Op. 12  mf  Piano", every) is None
    assert pick_hymn("Twinkle twinkle little star how I wonder what you are", every) is None


def test_an_offer_for_a_photographed_page_names_the_hymn_its_words_print():
    from types import SimpleNamespace

    tune = hm.default_index().entries[[e.slug for e in hm.default_index().entries].index("tune-caithness")]
    notes = [SimpleNamespace(pitch_midi=p, start_beat=s, dur_beats=d) for p, s, d in tune.notes]
    page = ("O for a Closer Walk with God\nO for a clos - er walk with God, A calm and heav'n- ly frame,\n"
            "A light to shine up - on the road That leads me to the Lamb!")
    found = hm.offer(SimpleNamespace(notes=notes, tempo=90, key=None), page_words=page)
    assert found["chosen"] == "o-for-a-closer-walk-with-god"
    assert found["settings"][0]["slug"] == "o-for-a-closer-walk-with-god"
    assert "chosen" not in hm.offer(SimpleNamespace(notes=notes, tempo=90, key=None))


def test_a_title_alone_names_the_hymn_when_one_and_only_one_fits():
    every = hm.default_index().settings["caithness"]
    # A linked song's messy title, with no verse: the title's own words are all there, in any order and dressing.
    pick = pick_by_title("Hymn 112 | O For A Closer Walk With God – St Paul's Choir Lagos\nSt Paul's Choir", every)
    assert pick is not None and pick.slug == "o-for-a-closer-walk-with-god"
    # Nothing that names one of them, or a word too few to tell them apart.
    assert pick_by_title("Sunday service live stream", every) is None
    assert pick_by_title("", every) is None


def test_two_titles_that_fit_alike_name_neither():
    from types import SimpleNamespace as H

    hymns = [H(slug="a", title="Holy Ground", lyrics=""), H(slug="b", title="Ground Holy", lyrics=""),
             H(slug="c", title="Holy", lyrics="")]
    assert pick_by_title("Holy Ground (live)", hymns) is None
    # The longer title wins over one it contains.
    hymns = [H(slug="a", title="Rock of Ages, Cleft for Me", lyrics=""), H(slug="b", title="Rock of Ages", lyrics="")]
    assert pick_by_title("Rock of Ages, Cleft for Me - Hymn", hymns).slug == "a"


def test_an_offer_for_a_linked_song_names_the_hymn_its_title_names():
    from types import SimpleNamespace

    from app.jobs.queue import _link_words

    tune = hm.default_index().entries[[e.slug for e in hm.default_index().entries].index("tune-caithness")]
    notes = [SimpleNamespace(pitch_midi=p, start_beat=s, dur_beats=d) for p, s, d in tune.notes]
    words = _link_words({"title": "O For A Closer Walk With God (Hymn)", "artist": "St Paul's Choir"})
    found = hm.offer(SimpleNamespace(notes=notes, tempo=90, key=None), page_words=words)
    assert found["chosen"] == "o-for-a-closer-walk-with-god"
    # A store's 30-second preview stood in for the song: its title is no witness for what was heard.
    assert _link_words({"title": "O For A Closer Walk With God", "preview": True}) == ""
    assert _link_words(None) == ""


def test_no_reader_on_the_machine_reads_nothing(tmp_path, monkeypatch):
    monkeypatch.setenv("NF_OCR_BIN", str(tmp_path / "missing-tesseract"))
    assert read_words([tmp_path / "page.png"]) == ""


@pytest.mark.skipif(shutil.which("tesseract") is None, reason="Tesseract is not installed here")
def test_tesseract_reads_a_title_off_a_page(tmp_path):
    from PIL import Image, ImageDraw, ImageFont

    img = Image.new("L", (1200, 300), 255)
    ImageDraw.Draw(img).text((40, 100), "O for a Closer Walk with God", fill=0, font=ImageFont.load_default(size=56))
    img.save(tmp_path / "page.png")
    assert "closer" in words_of(read_words([tmp_path / "page.png"]))


def test_the_first_pages_and_their_easier_copies_are_read(tmp_path, monkeypatch):
    # A stand-in Tesseract that prints the name of the picture it was given.
    fake = tmp_path / "tesseract"
    fake.write_text("#!/bin/sh\necho \"read $(basename \"$1\")\"\n")
    fake.chmod(0o755)
    monkeypatch.setenv("NF_OCR_BIN", str(fake))
    pages = [tmp_path / f"p{n}.png" for n in range(4)]
    text = read_words(pages, also=[tmp_path / "p0-even.png"])
    assert text.split("\n") == ["read p0.png", "", "read p1.png", "", "read p0-even.png", ""]
