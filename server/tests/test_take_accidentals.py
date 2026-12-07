"""The pure parts of the accidentals trace (``tests.accuracy.take_accidentals``)."""

from tests.accuracy import take_accidentals as trace


def _sheet(key, pitches, tempo=120, beats=1.0):
    return {"key": key, "tempo": tempo,
            "notes": [{"pitch": p, "startBeat": i * beats, "beats": beats} for i, p in enumerate(pitches)]}


def test_notes_outside_the_dohs_scale_are_counted_by_step():
    # In G: g a b c are plain; f natural is ta (step 10) and c sharp fe (step 6), whatever the octave.
    row = trace.chromatic(_sheet("G major", [67, 69, 71, 72, 65, 77, 73]))
    assert row == {"key": "G major", "notes": 7, "chromatic": 3, "steps": {"6": 1, "10": 2}}


def test_a_minor_keys_scale_is_its_la_based_dohs():
    # E minor reads from the doh G: its own notes are plain, and the raised seventh (d sharp) is se, step 8.
    row = trace.chromatic(_sheet("E minor", [64, 66, 67, 69, 71, 72, 74, 75]))
    assert row["chromatic"] == 1 and row["steps"] == {"8": 1}


def test_a_sheet_with_no_readable_key_or_none_says_what_it_can():
    assert trace.chromatic(None) == {}
    assert trace.chromatic(_sheet("?", [60, 61])) == {"key": "?", "notes": 2}


def test_every_doh_is_asked_how_many_notes_it_leaves_outside():
    counts = trace.outside_by_root([60, 62, 64, 65, 67, 69, 71])  # the scale of C
    assert counts[0] == 0 and counts[7] == 1 and counts[5] == 1 and counts[6] == 5


def test_the_sound_is_the_register_the_pace_and_the_shortest_note():
    row = trace.sound(_sheet("C major", [48, 50, 52, 65], tempo=120, beats=0.25))
    assert row["low"] == 48 and row["high"] == 65 and row["middle"] == 52
    assert row["shortest_sec"] == 0.12 and row["under_quarter_sec"] == 4 and row["notes_per_sec"] == 8.0
    assert row["leaps_over_octave"] == 1
    assert trace.sound(None) == {}
