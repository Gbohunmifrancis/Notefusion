"""A song's words laid under its notes (app/pipeline/lyrics.py)."""

from __future__ import annotations

from dataclasses import dataclass

import numpy as np

from app.pipeline import lyrics
from app.pipeline.lyrics import Line, Word


def clients_syllabify(text: str) -> list[str]:
    """web-site/assets/choir.js ``syllabify`` (and mobile lib/choir.ts): what the clients make of
    the underlay, one entry a note."""
    out: list[str] = []
    for word in text.split():
        pieces = [p for p in word.split("-") if p]
        for i, piece in enumerate(pieces):
            for j, h in enumerate(piece.split("_")):
                out.append((h + "-" if i < len(pieces) - 1 else h) if j == 0 else "_")
    return out


def test_syllables_english_pidgin_and_yoruba():
    cases = {"Father": "Fa-ther", "somewhere": "some-where", "forgiveness": "for-give-ness",
             "beautiful": "beau-ti-ful", "love": "love", "smile": "smile", "table": "ta-ble",
             "wahala": "wa-ha-la", "Olorun": "O-lo-run", "gbese": "gbe-se", "jaiye": "jai-ye",
             "baby": "ba-by", "don't,": "don't"}
    assert {w: "-".join(lyrics.syllables(w)) for w in cases} == cases
    assert lyrics.syllables("...") == []


def test_syllables_keep_a_published_lyrics_tone_marks():
    # A song's published Yoruba (lyrics_lookup) is spelt with its tones; the split is the plain letters', the marks kept.
    cases = {"Ọlọ́run": "Ọ-lọ́-run", "kẹ́": "kẹ́", "Èèyàn": "Èè-yàn", "ṣebadi": "ṣe-ba-di", "d'áyé": "d'á-yé"}
    assert {w: "-".join(lyrics.syllables(w)) for w in cases} == cases


def test_each_word_lies_on_the_notes_sung_while_it_is():
    notes = [1.0, 1.4, 1.8, 2.2, 3.0, 3.5]
    words = [Word(0.95, 1.7, "Father", 0.9), Word(1.75, 2.5, "forgive", 0.9), Word(2.95, 3.9, "me", 0.9)]
    under = lyrics.underlay(notes, words)
    assert clients_syllabify(under) == ["Fa-", "ther", "for-", "give", "me", "_"]


def test_the_underlay_has_one_entry_a_note_however_the_words_fall():
    rng = np.random.default_rng(7)
    vocab = ["love", "forgiveness", "Olorun", "baby", "I", "wahala", "somewhere", "go"]
    for trial in range(200):
        notes = sorted(rng.uniform(0, 20, rng.integers(1, 60)).tolist())
        t, words = rng.uniform(-1, 3), []
        while t < 21:
            d = rng.uniform(0.1, 1.2)
            words.append(Word(t, t + d, str(rng.choice(vocab)), 0.9))
            t += d + rng.uniform(0, 0.8)
        under = lyrics.underlay(notes, words)
        if under:
            assert len(clients_syllabify(under)) == len(notes), (trial, under)


def test_notes_before_the_first_word_take_blanks_and_holds():
    for lead in (1, 2, 3):
        notes = [0.2 * i for i in range(lead)] + [5.0, 5.5]
        under = lyrics.underlay(notes, [Word(4.95, 5.9, "baby", 0.9)])
        got = clients_syllabify(under)
        assert len(got) == lead + 2
        assert got[-2:] in (["ba-", "by"], ["_", "by"])


@dataclass
class _Note:
    start_beat: float


@dataclass
class _Result:
    notes: list
    tempo: int = 120
    beat_origin_sec: float = 0.0
    beat_times_sec: list | None = None


def test_build_marks_rapped_lines_and_lays_only_the_sung_words():
    result = _Result(notes=[_Note(2.0), _Note(3.0), _Note(14.0)])  # 1.0 s, 1.5 s, 7.0 s at 120 bpm
    lines = [Line(0.9, 1.9, (Word(0.9, 1.7, "baby", 0.9),)),
             Line(3.0, 5.0, (Word(3.0, 4.0, "money", 0.9), Word(4.0, 5.0, "dey", 0.9))),
             Line(6.9, 7.5, (Word(6.9, 7.5, "go", 0.9),))]
    out = lyrics.build(lines, result, [{"start": 2.5, "end": 6.0, "kind": "rapped"}])
    assert [l["kind"] for l in out["lines"]] == ["sung", "rapped", "sung"]
    assert out["lines"][1]["text"] == "money dey"
    assert clients_syllabify(out["underlay"]) == ["ba-", "by", "go"]


def test_note_seconds_follow_the_beat_map():
    result = _Result(notes=[_Note(0.0), _Note(1.5), _Note(4.0)], beat_times_sec=[1.0, 1.5, 2.0, 2.6])
    assert lyrics.note_seconds(result) == [1.0, 1.75, 3.2]


def test_words_over_silence_are_dropped():
    sr = 16_000
    audio = np.zeros(sr * 4, dtype=np.float32)
    audio[: sr * 2] = 0.3 * np.sin(np.linspace(0, 2 * np.pi * 440 * 2, sr * 2))
    lines = [Line(0.5, 3.5, (Word(0.5, 1.0, "sung", 0.9), Word(3.0, 3.5, "made-up", 0.4)))]
    kept = lyrics._where_the_voice_is(lines, audio, sr)
    assert [w.text for w in kept[0].words] == ["sung"]


def test_a_sung_stretch_with_no_word_heard_is_said_so():
    lines = [Line(2.0, 3.0, (Word(2.0, 3.0, "baby", 0.9),)), Line(12.0, 13.0, (Word(12.0, 13.0, "go", 0.9),))]
    result = _Result(notes=[_Note(4.0)])
    out = lyrics.build(lines, result, [{"start": 0.0, "end": 14.0, "kind": "sung"}, {"start": 14.0, "end": 20.0, "kind": "rapped"}])
    assert out["unheard"] == [{"start": 3.0, "end": 12.0}]
    # Nothing heard at all over a sung song: the whole of it is unheard, and there are still lyrics to say so.
    assert lyrics.build([], result, [{"start": 0.0, "end": 9.0, "kind": "sung"}]) == {
        "underlay": "", "lines": [], "unheard": [{"start": 0.0, "end": 9.0}], "source": "heard"}


def test_text_in_another_script_is_not_latin():
    assert lyrics._latin("Forgiveness, Ọlọ́run, wahala!")
    assert not lyrics._latin("වවවවව")
