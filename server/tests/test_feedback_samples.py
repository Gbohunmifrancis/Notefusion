"""The feedback bench's scoring (tests/accuracy/feedback_samples.py): pure, no network, no engine."""

from tests.accuracy.feedback_samples import doh_of, line_agreement, score, summary

SAMPLE = {
    "id": "s1", "verdict": 1, "issue": "key",
    "heard": {"key": "C major", "timeSignature": "4/4", "tempo": 90,
              "notes": [{"pitch": p, "startBeat": i, "beats": 1} for i, p in enumerate([67, 69, 71, 72])]},
    "kept": {"key": "G major", "timeSignature": "3/4", "tempo": 90,
             "notes": [{"pitch": p, "startBeat": i, "beats": 1} for i, p in enumerate([67, 69, 71, 72])]},
}


def test_the_doh_is_read_as_the_api_writes_keys():
    assert doh_of("G major") == 7
    assert doh_of("E minor") == 7  # la-based: doh is G
    assert doh_of("Bb major") == 10
    assert doh_of("nonsense") is None and doh_of(None) is None


def test_lines_are_compared_as_syllables_whatever_the_key_or_octave():
    assert line_agreement([60, 62, 64], 0, [67, 69, 71], 7) == 1.0  # d r m in C and in G
    assert line_agreement([60, 62, 64], 0, [60, 62, 65], 0) == round(1 - 1 / 3, 3)
    assert line_agreement([], 0, [60], 0) is None


def test_then_and_now_are_scored_against_what_the_owner_kept():
    now = {"key": "G major", "time_signature": "3/4", "pitches": [67, 69, 71, 72]}
    row = score(SAMPLE, now)
    assert (row["then_doh"], row["now_doh"]) == (False, True)
    assert (row["then_meter"], row["now_meter"]) == (False, True)
    assert row["now_line"] == 1.0
    s = summary([row, score(SAMPLE, None)])
    assert (s["recordings"], s["today_failed"], s["then_doh"], s["now_doh"]) == (2, 1, 0.0, 1.0)


def test_without_a_kept_sheet_only_a_change_is_told():
    sample = {**SAMPLE, "kept": None}
    assert score(sample, {"key": "C major", "time_signature": "4/4", "pitches": [67, 69, 71, 72]})["changed"] is False
    assert score(sample, {"key": "G major", "time_signature": "4/4", "pitches": [67, 69, 71, 72]})["changed"] is True
