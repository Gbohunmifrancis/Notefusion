"""The repeats measure (``python -m tests.accuracy.repeats``) counts what it says: a note sung
again on one pitch is kept when two notes of the sheet cover the two, merged when one does."""

from tests.accuracy import repeats


def _ref(*notes: tuple[int, float, float]) -> list[dict]:
    return [{"pitch": p, "on": on, "off": off, "art": "stop", "group": False} for p, on, off in notes]


def _trace(notes: list[tuple[float, float, float]], ref: list[dict]) -> dict:
    return {"name": "song", "ref": ref, "ref_tempo": 120, "stages": {"clean": notes}, "notes": notes, "final": notes,
            "slots": None, "spans": {"segments": [], "joined": [], "clean": []}, "contour": None}


def test_a_repeat_is_kept_merged_or_missing_by_the_notes_that_cover_it():
    ref = _ref((60, 0.0, 0.5), (60, 0.5, 1.0), (62, 1.0, 1.5), (62, 1.5, 2.0), (64, 2.0, 2.5), (64, 2.5, 3.0))
    sheet = [(0.0, 0.48, 60.0), (0.52, 1.0, 60.0),  # two notes for the first pair
             (1.0, 2.0, 62.0),                       # one long note for the second
             (2.0, 2.5, 64.0)]                       # and the last note of the third never written
    rows = repeats.repeats(_trace(sheet, ref))
    assert [r["final"] for r in rows] == ["kept", "merged", "missing"]
    assert rows[1]["lost_at"] == "segmenter"
    assert repeats.summary(rows) == {"repeats": 3, "kept": 1, "merged": 1, "missing": 1, "merged_share": 0.3333,
                                     "lost_at": {"segmenter": 1}, "segmenter_why": {}}


def test_a_note_is_covered_only_by_a_note_over_half_of_it():
    notes = [(0.0, 0.2, 60.0), (0.9, 2.0, 60.0)]
    assert repeats._covering(notes, 0.0, 0.3) == 0
    assert repeats._covering(notes, 0.5, 1.5) == 1
    assert repeats._covering(notes, 0.1, 0.9) is None  # an eighth of it under the first note, none under the second


def test_two_notes_folded_onto_one_slot_are_a_repeat_lost_at_the_slot():
    ref = _ref((60, 0.0, 0.25), (60, 0.25, 0.5))
    notes = [(0.0, 0.25, 60.0), (0.25, 0.5, 60.0)]
    trace = _trace(notes, ref)
    trace["slots"] = {"step": 0.5, "before": [(0.0, 0.0, 0.5, 60), (0.4, 0.0, 0.5, 60)], "alive": [True, False],
                      "after": [0.0, None]}
    (row,) = repeats.repeats(trace)
    assert (row["engine"], row["final"], row["lost_at"], row["same_slot"]) == ("kept", "merged", "slot", True)
