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


def test_a_kept_sheet_sent_out_of_order_is_scored_in_the_order_it_sounds():
    sample = {**SAMPLE, "kept": {**SAMPLE["heard"], "notes": SAMPLE["heard"]["notes"][2:] + SAMPLE["heard"]["notes"][:2]}}
    row = score(sample, None)
    assert row["then_line"] == 1.0 and row["then_doh"] and row["then_meter"]


def test_an_owners_corrections_are_counted_never_quoted():
    from tests.accuracy.take_profile import corrections

    def sheet(key, pitches, beats=None, meter="4/4", tempo=90):
        return {"key": key, "timeSignature": meter, "tempo": tempo,
                "notes": [{"pitch": p, "startBeat": i, "beats": (beats or {}).get(i, 1)} for i, p in enumerate(pitches)]}

    # d r m f s heard; the owner took the r out, made the f a fe, held the last note and put a l after it.
    row = corrections(sheet("C major", [60, 62, 64, 65, 67]), sheet("C major", [60, 64, 66, 67, 69], beats={3: 2}, tempo=45))
    assert (row["unchanged"], row["removed"], row["added"], row["repitched"]) == (3, 1, 1, 1)
    assert row["repitched_by"] == {"1": 1} and row["relengthed"] == 1
    assert row["doh_same"] and row["meter_same"] and row["tempo_ratio"] == 0.5 and row["kept_notes"] == 5
    # Transposed for the choir and nothing else: the same line.
    moved = corrections(sheet("C major", [60, 62, 64]), sheet("D major", [62, 64, 66]))
    assert (moved["unchanged"], moved["removed"], moved["added"], moved["repitched"], moved["doh_same"]) == (3, 0, 0, 0, False)
    assert not row["kept_out_of_time"] and not row["heard_out_of_time"] and row["first_beat_moved"] == 0
    # A sheet stored out of the order it sounds in is the same sheet.
    shuffled = sheet("C major", [60, 62, 64])
    shuffled["notes"] = shuffled["notes"][1:] + shuffled["notes"][:1]
    same = corrections(sheet("C major", [60, 62, 64]), shuffled)
    assert (same["unchanged"], same["removed"], same["added"]) == (3, 0, 0)
    assert same["kept_out_of_time"] and not same["heard_out_of_time"]
    assert corrections(None, sheet("C major", [60])) == {}
