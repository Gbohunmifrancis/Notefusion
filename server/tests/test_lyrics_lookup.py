"""A song's published lyrics (app/pipeline/lyrics_lookup.py) and laying them on a clip's clock (lyrics.from_published).

No test reaches the network: LRCLIB's answers are made up here and handed in through ``lyrics_lookup._fetch``.
"""

from __future__ import annotations

import pytest

from app.pipeline import lyrics, lyrics_lookup
from app.pipeline.lyrics import Line, Word
from app.pipeline.lyrics_lookup import LrcLine


@pytest.fixture(autouse=True)
def _fresh(monkeypatch):
    monkeypatch.delenv("NF_LYRICS_LOOKUP", raising=False)
    lyrics_lookup._CACHE.clear()
    yield
    lyrics_lookup._CACHE.clear()


# ── LRC ──────────────────────────────────────────────────────────────────────────────────────────


def test_lrc_lines_end_where_the_next_begins():
    text = "[ar:Burna Boy]\n[00:05.34] Shayo oh, nah\n[00:10.88] Shayo oh, igbo-oh\n[00:14.00]\n[00:16.65] You go bow\n"
    assert lyrics_lookup.parse_lrc(text) == [
        LrcLine(5.34, 10.88, "Shayo oh, nah"),
        LrcLine(10.88, 14.0, "Shayo oh, igbo-oh"),  # the empty line ends it
        LrcLine(16.65, None, "You go bow"),
    ]


def test_a_line_with_two_stamps_is_both_and_out_of_order_stamps_are_sorted():
    text = "[01:02.5][00:30.00] Chorus line\n[00:40.000] Verse line\n[1:10:00] after"
    got = lyrics_lookup.parse_lrc(text)
    assert [(l.start, l.text) for l in got] == [(30.0, "Chorus line"), (40.0, "Verse line"), (62.5, "Chorus line"),
                                                (70.0, "after")]
    assert got[0].end == 40.0 and got[-1].end is None


# ── Names ────────────────────────────────────────────────────────────────────────────────────────


def test_a_video_title_is_read_as_artist_and_song():
    asks = lyrics_lookup.queries("Asake - Lonely At The Top (Official Video)", "AsakeVEVO")
    assert asks[0] == ("Lonely At The Top", "Asake")
    assert lyrics_lookup.queries("Last Last", "Burna Boy") == [("Last Last", "Burna Boy")]
    assert lyrics_lookup.queries("Oh My (feat. BNXN)", "Kidd Carder") == [("Oh My", "Kidd Carder")]
    assert lyrics_lookup.fold("Ọlọ́run, don’t") == "olorun dont"


def _result(track, artist, duration, synced="[00:01.00] words", **extra):
    return {"trackName": track, "artistName": artist, "duration": duration, "syncedLyrics": synced,
            "instrumental": False, **extra}


def test_the_pick_names_the_song_has_synced_words_and_the_nearest_length():
    results = [_result("Jaiye (feat. FOLA)", "Olamide", 100.0), _result("Jaiye (feat. FOLA)", "Olamide", 172.0),
               _result("Jaiye", "Someone Else", 172.0), _result("Jaiye", "Olamide", 172.0, synced=None)]
    assert lyrics_lookup.pick(results, "Jaiye", "Olamide & FOLA", 171.0)["duration"] == 172.0
    assert lyrics_lookup.pick(results, "Jaiye", "Someone Else", 172.0)["artistName"] == "Someone Else"
    assert lyrics_lookup.pick(results, "Jaiye", "Burna Boy", 172.0) is None
    assert lyrics_lookup.pick(results, "Different Song", "Olamide", 172.0) is None


# ── Lookup (network mocked) ──────────────────────────────────────────────────────────────────────


def test_find_asks_get_then_search_and_remembers_the_answer(monkeypatch):
    calls = []

    def fetch(path, params, deadline):
        calls.append((path, dict(params)))
        if path == "get":
            return None  # LRCLIB's 404
        return [_result("Last Last", "Burna Boy", 172.0, synced="[00:05.00] Shayo oh\n[00:10.00] Nothing")]

    monkeypatch.setattr(lyrics_lookup, "_fetch", fetch)
    found = lyrics_lookup.find("Last Last", "Burna Boy", 172.4)
    assert found.track == "Last Last" and [l.text for l in found.lines] == ["Shayo oh", "Nothing"]
    assert calls == [("get", {"track_name": "Last Last", "artist_name": "Burna Boy", "duration": 172}),
                     ("search", {"track_name": "Last Last", "artist_name": "Burna Boy"})]
    assert lyrics_lookup.find("Last Last", "Burna Boy", 172.4) is found
    assert len(calls) == 2  # from memory


def test_find_is_none_on_an_error_or_when_switched_off(monkeypatch):
    def broken(path, params, deadline):
        raise OSError("no network")

    monkeypatch.setattr(lyrics_lookup, "_fetch", broken)
    assert lyrics_lookup.find("Last Last", "Burna Boy") is None
    assert not lyrics_lookup._CACHE  # an error is asked again next time

    def never(path, params, deadline):
        raise AssertionError("asked while off")

    monkeypatch.setattr(lyrics_lookup, "_fetch", never)
    monkeypatch.setenv("NF_LYRICS_LOOKUP", "0")
    assert lyrics_lookup.find("Last Last", "Burna Boy") is None
    monkeypatch.delenv("NF_LYRICS_LOOKUP")
    assert lyrics_lookup.find("", "Burna Boy") is None
    assert lyrics_lookup.find("Last Last", None) is None


# ── Laying them on the clip's clock ──────────────────────────────────────────────────────────────

# A made-up song, its lines on the track's clock: two English lines, a Yoruba one Whisper cannot write, and a
# chorus that comes back.
SONG = [
    LrcLine(40.0, 44.0, "Every morning I dey pray for my people"),
    LrcLine(44.0, 48.0, "Olorun gbe mi de ibi giga"),
    LrcLine(48.0, 52.0, "Nobody fit stop the blessing coming"),
    LrcLine(52.0, 56.0, "(Oh yeah) Money dey come like river water"),
    LrcLine(56.0, 70.0, "Hold my hand make we dance tonight"),
    LrcLine(100.0, 104.0, "Every morning I dey pray for my people"),
    LrcLine(104.0, 108.0, "Hold my hand make we dance tonight"),
]


def _heard(lrc, offset, drop=(), shift=0.0):
    """What Whisper would hear of ``lrc`` from ``offset`` on: its words on the clip's clock, those in ``drop`` missed."""
    lines = []
    for line in lrc:
        words = [w for w in line.text.split() if not w.startswith("(") and not w.endswith(")")]
        step = 3.6 / len(words)
        heard = [Word(line.start - offset + shift + i * step, line.start - offset + shift + (i + 0.8) * step, w, 0.9)
                 for i, w in enumerate(words) if lyrics._key(w) not in drop]
        heard = [w for w in heard if 0 <= w.start < 30]
        if heard:
            lines.append(Line(heard[0].start, heard[-1].end, tuple(heard)))
    return lines


def _texts(fit):
    return [" ".join(w.text for w in l.words) for l in fit.lines]


def test_a_preview_finds_its_offset_and_takes_the_published_words():
    yoruba = {"olorun", "gbe", "mi", "de", "ibi", "giga"}
    heard = _heard(SONG[:5], offset=38.5, drop=yoruba)
    fit = lyrics.from_published(heard, SONG, clip_seconds=30.0)
    assert fit is not None
    assert fit.offset == pytest.approx(38.5, abs=0.3)
    assert _texts(fit) == ["Every morning I dey pray for my people", "Olorun gbe mi de ibi giga",
                           "Nobody fit stop the blessing coming", "Money dey come like river water",
                           "Hold my hand make we dance tonight"]
    # The Yoruba line Whisper missed lies between the words heard either side of it, in order.
    words = [w for l in fit.lines for w in l.words]
    assert all(a.start < b.start for a, b in zip(words, words[1:]))
    people = next(w for w in words if w.text == "people")
    nobody = next(w for w in words if w.text == "Nobody")
    olorun = [w for w in fit.lines[1].words]
    assert people.start < olorun[0].start and olorun[-1].start < nobody.start
    assert olorun[0].start == pytest.approx(44.0 - 38.5, abs=0.5)
    assert all(w.prob == 0.0 for w in olorun)


def test_words_heard_keep_their_time_and_the_published_spelling():
    heard = _heard(SONG[:5], offset=38.5)
    heard = [Line(l.start, l.end, tuple(Word(w.start, w.end, w.text.lower() + ",", w.prob) for w in l.words))
             for l in heard]
    fit = lyrics.from_published(heard, SONG, clip_seconds=30.0)
    heard_nobody = next(w for l in heard for w in l.words if w.text == "nobody,")
    taken = next(w for l in fit.lines for w in l.words if w.text == "Nobody")
    assert (taken.start, taken.end) == (heard_nobody.start, heard_nobody.end)


def test_lines_outside_the_clip_go_and_a_line_half_in_keeps_its_words_inside():
    heard = _heard(SONG[:5], offset=38.5)
    fit = lyrics.from_published(heard, SONG, clip_seconds=20.0)  # 38.5 .. 58.5 on the track's clock
    words = [w for l in fit.lines for w in l.words]
    assert all(0 <= w.start < 20.0 for w in words)
    assert "tonight" not in [w.text for w in words]  # the last line starts at 56.0 but runs past the clip
    assert _texts(fit)[-1].startswith("Hold")


def test_an_ad_lib_in_brackets_is_kept_only_when_heard():
    heard = _heard(SONG[:5], offset=38.5)
    fit = lyrics.from_published(heard, SONG, clip_seconds=30.0)
    assert "Oh" not in [w.text for l in fit.lines for w in l.words]


def test_another_songs_lyrics_are_refused():
    other = [LrcLine(10.0 + 4 * i, 14.0 + 4 * i, text) for i, text in enumerate([
        "I no go fit take your insult oh", "You go bow for the result oh", "Nothing to discuss oh",
        "Cause I dey win by default", "And without any doubt oh", "Omo me I be adult oh"])]
    heard = _heard(SONG[:5], offset=38.5)
    assert lyrics.from_published(heard, other, clip_seconds=30.0) is None


def test_too_few_words_heard_keeps_what_was_heard():
    line = _heard(SONG[:1], offset=38.5)[0]
    heard = [Line(line.start, line.end, line.words[:5])]  # under PUBLISHED_MIN_MATCHED words
    assert lyrics.from_published(heard, SONG, clip_seconds=30.0) is None


def test_words_found_only_one_by_one_are_no_match():
    # Every other word heard is one of the song's, in order and at the right time, but never three running:
    # what any Pidgin song shares with any other (I, dey, my, you).
    heard_line = _heard(SONG[:5], offset=38.5)
    words = [w if i % 2 == 0 else Word(w.start, w.end, "zz" + str(i), w.prob)
             for i, w in enumerate(x for l in heard_line for x in l.words)]
    assert lyrics.from_published([Line(words[0].start, words[-1].end, tuple(words))], SONG, clip_seconds=30.0) is None


def test_a_sections_known_start_picks_the_chorus_it_is_in():
    # The clip is the song from 98 s on; the first line comes back there, so the words alone could place it at
    # 38 s too.  The section's start says which.
    heard = _heard([SONG[5]], offset=98.0)
    assert lyrics.from_published(heard, SONG, clip_seconds=12.0).offset == pytest.approx(38.0, abs=0.5)
    fit = lyrics.from_published(heard, SONG, clip_seconds=12.0, clip_start=98.0)
    assert fit.offset == pytest.approx(98.0, abs=0.5)
    assert _texts(fit) == ["Every morning I dey pray for my people", "Hold my hand make we dance tonight"]


# ── published_or_heard ───────────────────────────────────────────────────────────────────────────


def test_a_failed_lookup_leaves_the_words_heard(monkeypatch):
    def broken(path, params, deadline):
        raise TimeoutError("lyrics lookup out of time")

    monkeypatch.setattr(lyrics_lookup, "_fetch", broken)
    heard = _heard(SONG[:5], offset=38.5)
    song = {"title": "Made Up", "artist": "Nobody", "duration": 180.0, "start": None}
    assert lyrics.published_or_heard(heard, song, 30.0) == (heard, "heard")
    assert lyrics.published_or_heard(heard, None, 30.0) == (heard, "heard")


def test_published_words_are_laid_when_the_lookup_finds_the_song(monkeypatch):
    lrc = "\n".join(f"[{int(l.start // 60):02d}:{l.start % 60:05.2f}] {l.text}" for l in SONG[:5])
    monkeypatch.setattr(lyrics_lookup, "_fetch",
                        lambda path, params, deadline: _result("Made Up", "Nobody", 180.0, synced=lrc))
    heard = _heard(SONG[:5], offset=38.5, drop={"olorun", "gbe", "mi", "de", "ibi", "giga"})
    lines, source = lyrics.published_or_heard(heard, {"title": "Made Up", "artist": "Nobody", "duration": 180.0,
                                                      "start": None}, 30.0)
    assert source == "lrclib"
    assert "Olorun gbe mi de ibi giga" in [" ".join(w.text for w in l.words) for l in lines]


def test_a_sections_start_is_trusted_only_when_the_lengths_agree(monkeypatch):
    seen = {}
    real = lyrics.from_published

    def spy(heard, lrc_lines, clip_seconds, clip_start=None):
        seen["start"] = clip_start
        return real(heard, lrc_lines, clip_seconds, clip_start)

    monkeypatch.setattr(lyrics, "from_published", spy)
    lrc = "\n".join(f"[{int(l.start // 60):02d}:{l.start % 60:05.2f}] {l.text}" for l in SONG[:5])
    monkeypatch.setattr(lyrics_lookup, "_fetch",
                        lambda path, params, deadline: _result("Made Up", "Nobody", 180.0, synced=lrc))
    heard = _heard(SONG[:5], offset=38.5)
    lyrics.published_or_heard(heard, {"title": "Made Up", "artist": "Nobody", "duration": 181.0, "start": 38.5}, 30.0)
    assert seen["start"] == 38.5
    lyrics_lookup._CACHE.clear()
    # A music video 40 s longer than the track: its intro moves the song, so the section's start says nothing.
    lyrics.published_or_heard(heard, {"title": "Made Up", "artist": "Nobody", "duration": 220.0, "start": 78.5}, 30.0)
    assert seen["start"] is None
