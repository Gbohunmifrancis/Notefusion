"""A song's sheet from its second reading (``app.pipeline.sheetsage_sheet``): their notes and bars, our octave,
our tempo level, and the check that the line is the singer we heard.  No model is opened here."""

from __future__ import annotations

from dataclasses import replace
from types import SimpleNamespace

import numpy as np
import pytest

from app.pipeline import chords
from app.pipeline import sheetsage_sheet as fused
from app.pipeline.sheetsage import Reading
from app.pipeline.transcriber import TranscribedNote

# "Twinkle, twinkle" in C at 120: a note a beat, half a second each, the song starting two seconds in.
TUNE = (60, 60, 67, 67, 69, 69, 67, 65, 65, 64, 64, 62, 62, 60)


def _reading(pitches=TUNE, first=2.0, period=0.5, octave=12, meter="4/4", downbeat_every=4, beats=40,
             key=(0, "major")) -> Reading:
    """Their reading of the tune: a note every half second from ``first`` seconds, an octave up as they write
    it, over beats ``period`` apart."""
    times = tuple(round(i * period, 3) for i in range(beats))
    vocal = tuple((round(first + i * 0.5, 3), round(first + (i + 1) * 0.5, 3), p + octave)
                  for i, p in enumerate(pitches))
    return Reading(seconds=beats * period, key=key, key_share=1.0, beats=times,
                   downbeats=times[::downbeat_every], meter=meter, vocal=vocal, instrumental=(), chords=())


def _ours(pitches=TUNE, first=2.0, tempo=120, skip=(), **extra):
    """Our own sheet of the same tune: beat 0 at ``first`` seconds, the notes in ``skip`` missed."""
    spb = 60.0 / tempo
    notes = [TranscribedNote(pitch_midi=p, start_beat=i * 0.5 / spb, dur_beats=0.5 / spb, degree=0, solfa="",
                             octave_mark="", conf=0.9) for i, p in enumerate(pitches) if i not in skip]
    fields = dict(notes=notes, tempo=tempo, beat_origin_sec=first, beat_times_sec=None, key="C major",
                  key_confidence=0.8, overall_confidence=0.72, time_signature="4/4", chords=None,
                  key_alternatives=None, singing=None, pitch_refined=True)
    return SimpleNamespace(**{**fields, **extra})


class TestLevel:
    @pytest.mark.parametrize(("theirs", "ours", "expected"), [
        (100.0, 100.0, 1.0), (103.0, 100.0, 1.0), (143.0, 70.0, 2.0), (60.0, 121.0, 0.5),
        (150.0, 100.0, None), (0.0, 100.0, None), (100.0, 0.0, None)])
    def test_same_double_half_or_no_ratio(self, theirs, ours, expected):
        assert fused.level(theirs, ours) == expected

    def test_their_tempo_is_in_quarter_beats(self):
        assert fused.their_bpm(_reading()) == pytest.approx(120.0)
        # A beat of 6/8 is an eighth: eighths every quarter second are 120 quarter beats a minute.
        assert fused.their_bpm(_reading(period=0.25, meter="6/8")) == pytest.approx(120.0)


class TestAgreement:
    def test_the_same_tune_an_octave_apart_agrees_and_says_the_octave(self):
        found = fused.agreement(_reading().vocal, fused.our_spans(_ours()))
        assert found.share == pytest.approx(1.0)
        assert found.octaves == -1
        assert set(found.marks) == {fused.CONFIRMED}

    def test_notes_ours_missed_are_unconfirmed_not_disagreement(self):
        found = fused.agreement(_reading().vocal, fused.our_spans(_ours(skip=(3, 4, 5))))
        assert found.share == pytest.approx(1.0)
        assert found.marks[3:6] == (fused.UNCONFIRMED,) * 3 and found.marks[0] == fused.CONFIRMED

    def test_a_different_tune_disagrees(self):
        other = tuple(p + 1 if i % 2 else p + 6 for i, p in enumerate(TUNE))
        found = fused.agreement(_reading(pitches=other).vocal, fused.our_spans(_ours()))
        assert found.share < 0.2
        assert fused.DISPUTED in found.marks

    def test_our_notes_are_placed_through_the_beat_map_when_there_is_one(self):
        # A band that runs slow: beat i is at 2 + 0.55 i, not 2 + 0.5 i.
        slow = [2.0 + 0.55 * i for i in range(20)]
        spans = fused.our_spans(_ours(beat_times_sec=slow))
        assert spans[4][0] == pytest.approx(2.0 + 0.55 * 4)

    def test_nothing_to_compare_is_no_agreement(self):
        found = fused.agreement(_reading().vocal, [])
        assert found.share == 0.0 and found.seconds == 0.0 and found.octaves == 0


class TestAccepted:
    def test_taken_when_the_two_agree(self):
        assert fused.accepted(fused.Agreement(0.9, 30.0, -1, ()), 80, 70)

    def test_refused_when_they_name_different_notes(self):
        assert not fused.accepted(fused.Agreement(0.3, 30.0, 0, ()), 80, 70)

    def test_with_little_to_compare_taken_only_when_ours_is_thin(self):
        # Ours found 3 notes of a song they wrote 80 for: the sheet ours fails on.
        assert fused.accepted(fused.Agreement(0.0, 1.0, 0, ()), 80, 3)
        # Ours found 60 notes elsewhere in the song and none where theirs are: not the same line.
        assert not fused.accepted(fused.Agreement(0.0, 1.0, 0, ()), 80, 60)


class TestLine:
    def test_their_notes_on_quarter_beats_from_the_bar_of_the_first_note(self):
        their = fused.fuse(_reading(), _ours())
        assert their is not None
        # The first note is on their beat 4, a bar line: beat 0 of bar 0, no pickup.
        assert [n[0] for n in their.notes[:4]] == [0.0, 1.0, 2.0, 3.0]
        assert all(n[1] == 1.0 for n in their.notes)
        assert their.pickup == 0.0 and their.meter == "4/4" and their.bpm == pytest.approx(120.0)

    def test_the_octave_is_ours(self):
        their = fused.fuse(_reading(octave=12), _ours())
        assert [n[2] for n in their.notes] == list(TUNE)

    def test_a_tune_that_starts_on_an_upbeat_keeps_its_pickup(self):
        # First note on their beat 7, the last of a bar: three beats into bar 0.
        their = fused.fuse(_reading(first=3.5), _ours(first=3.5))
        assert their.pickup == 3.0
        assert their.notes[1][0] == 4.0

    def test_the_beat_map_says_when_each_quarter_beat_sounds(self):
        their = fused.fuse(_reading(), _ours())
        assert their.beat_times[0] == pytest.approx(2.0) and their.beat_times[4] == pytest.approx(4.0)
        assert their.beat_times[-1] >= 2.0 + len(TUNE) * 0.5

    def test_a_slow_song_they_read_at_double_time_is_written_at_ours(self):
        # They hear beats every quarter second (240) and bars of four of them; ours says 120.
        reading = _reading(period=0.25, beats=80)
        their = fused.fuse(reading, _ours())
        assert their.bpm == pytest.approx(120.0)
        assert [n[0] for n in their.notes[:3]] == [0.0, 1.0, 2.0] and their.notes[0][1] == 1.0
        assert their.beat_times[1] - their.beat_times[0] == pytest.approx(0.5)

    def test_at_another_tempo_the_bars_are_ours_too(self):
        # Ours starts its bar a second before the first note (two beats of pickup); their bar line is under it.
        ours = _ours()
        ours.beat_origin_sec = 1.0
        ours.notes = [replace(n, start_beat=n.start_beat + 2.0) for n in ours.notes]
        their = fused.fuse(_reading(period=0.25, beats=80), ours)
        assert their.pickup == 2.0 and their.beat_times[0] == pytest.approx(1.0)

    def test_a_tempo_a_little_off_ours_is_no_grid_to_write_on(self):
        # Their beats run 3% fast and drift off the song; the notes are still where they were sung.
        reading = _reading(period=0.485, beats=60)
        their = fused.fuse(reading, _ours())
        assert their.bpm == pytest.approx(120.0)
        assert [n[0] for n in their.notes] == [float(i) for i in range(len(TUNE))]

    def test_our_beat_map_places_them_when_the_band_drifts(self):
        # Ours has a beat map (a band slowing a little); their notes land on the beats it says.
        beat_map = [2.0 + 0.5 * i for i in range(20)]
        their = fused.fuse(_reading(period=0.25, beats=80), _ours(beat_times_sec=beat_map))
        assert [n[0] for n in their.notes[:3]] == [0.0, 1.0, 2.0]
        assert their.beat_times[:3] == pytest.approx((2.0, 2.5, 3.0))

    def test_a_song_they_read_at_half_time_is_written_at_ours(self):
        their = fused.fuse(_reading(period=1.0, beats=20), _ours())
        assert their.bpm == pytest.approx(120.0)
        assert [n[0] for n in their.notes[:3]] == [0.0, 1.0, 2.0]

    def test_notes_in_a_rapped_stretch_are_left_out(self):
        ours = _ours(singing={"sections": [{"start": 4.9, "end": 5.9, "kind": "rapped"}]})
        their = fused.fuse(_reading(), ours)
        assert len(their.notes) == len(TUNE) - 2  # the notes starting at 5.0 and 5.5 s

    def test_two_notes_on_one_sixteenth_keep_the_first_and_none_overlap(self):
        vocal = list(_reading().vocal)
        vocal.insert(1, (2.01, 2.3, 74))  # a grace beside the first note
        vocal[2] = (vocal[2][0], vocal[2][1] + 0.4, vocal[2][2])  # a note held into the next
        reading = Reading(**{**_reading().__dict__, "vocal": tuple(vocal)})
        their = fused.line(reading, -1, (1.0,) * len(vocal))
        starts = [n[0] for n in their.notes]
        assert starts == sorted(set(starts))
        assert all(a[0] + a[1] <= b[0] + 1e-9 for a, b in zip(their.notes, their.notes[1:]))


def _wandering(late=0.4, after=6, **kw) -> Reading:
    """Their reading with its clock ``late`` seconds slow from its note ``after`` on: notes, beats and bar
    lines alike, as SheetSage2's are on a long song."""
    true = _reading(**kw)
    turn = true.vocal[after][0] - 0.01
    slow = lambda t: t + late if t >= turn else t  # noqa: E731
    return replace(true, vocal=tuple((slow(a), slow(b), p) for a, b, p in true.vocal),
                   beats=tuple(slow(t) for t in true.beats), downbeats=tuple(slow(t) for t in true.downbeats))


class TestClock:
    def test_their_notes_are_paired_with_ours_in_order_though_they_run_late(self):
        pairs = fused.matched(_wandering().vocal, fused.our_spans(_ours()))
        assert pairs == [(i, i) for i in range(len(TUNE))]

    def test_a_note_ours_missed_is_no_pair_and_the_rest_still_are(self):
        pairs = fused.matched(_reading().vocal, fused.our_spans(_ours(skip=(4,))))
        assert [i for i, _j in pairs] == [i for i in range(len(TUNE)) if i != 4]

    def test_their_clock_is_set_right_by_ours(self):
        ours = fused.our_spans(_ours())
        right = fused.on_our_clock(_wandering(), ours)
        assert [a for a, _b, _p in right.vocal] == pytest.approx([a for a, _b, _p in ours], abs=0.03)
        # Their beats went with their notes: the ones after the turn are back on the half seconds.
        late = [t for t in right.beats if t > 6.0]
        assert all(abs(t * 2 - round(t * 2)) < 0.07 for t in late)
        assert list(right.beats) == sorted(right.beats)

    def test_a_reading_already_on_the_clock_is_not_moved(self):
        reading = _reading()
        moved = fused.on_our_clock(reading, fused.our_spans(_ours()))
        assert [a for a, _b, _p in moved.vocal] == pytest.approx([a for a, _b, _p in reading.vocal])
        assert list(moved.beats) == pytest.approx(list(reading.beats))

    def test_too_few_notes_of_ours_in_theirs_to_say_and_nothing_moves(self):
        other = tuple(p + 1 if i % 2 else p + 6 for i, p in enumerate(TUNE))
        reading = _wandering(pitches=other)
        assert fused.on_our_clock(reading, fused.our_spans(_ours())) is reading

    def test_a_wandering_reading_makes_the_sheet_a_steady_one_does(self):
        steady, wandering = fused.fuse(_reading(), _ours()), fused.fuse(_wandering(), _ours())
        assert [n[:3] for n in wandering.notes] == [n[:3] for n in steady.notes]
        assert {n[3] for n in wandering.notes} == {fused.CONFIRMED}


class TestBars:
    GRID = 2.0 + 0.5 * np.arange(40)  # our quarter beats: beat 0 at two seconds, 120 a minute

    def test_their_bar_lines_say_where_in_our_bar_the_bar_starts(self):
        # Their bar lines fall on our beats 3, 7, 11...: our own are a beat late.
        lines = [2.0 + 0.5 * (3 + 4 * k) for k in range(6)]
        assert fused.bar_phase(lines, self.GRID, 4.0, 4.0) == 3.0

    def test_bar_lines_that_agree_on_no_place_leave_the_bars_ours(self):
        lines = [2.0 + 0.5 * x for x in (0, 5, 10, 15, 21, 26)]
        assert fused.bar_phase(lines, self.GRID, 4.0, 4.0) == 0.0

    def test_too_few_bar_lines_leave_the_bars_ours(self):
        assert fused.bar_phase([3.5, 5.5], self.GRID, 4.0, 4.0) == 0.0

    def test_at_double_time_of_their_two_lines_in_our_bar_the_nearer_ours_is_taken(self):
        # Their bars are two of our beats long and start on our beats 1, 3, 5...: 1 or 3 in our bar; 1 is
        # as near our line as 3, and the first is kept; on beats 0, 2, 4... it is our own line.
        assert fused.bar_phase([2.0 + 0.5 * (1 + 2 * k) for k in range(8)], self.GRID, 2.0, 4.0) == 1.0
        assert fused.bar_phase([2.0 + 0.5 * (2 * k) for k in range(8)], self.GRID, 2.0, 4.0) == 0.0

    def test_a_pickup_ours_missed_is_theirs(self):
        # The tune starts on the last beat of their bar; ours put its bar line under the first note.
        their = fused.fuse(_reading(first=3.5), _ours(first=3.5))
        assert their.pickup == 3.0 and their.origin == pytest.approx(2.0)

    def test_a_pickup_bar_before_a_beat_map_is_counted_at_the_tempo(self):
        # Our beat map's first beat is long (a band settling in); the bar three beats before it is still
        # three beats at 120 before our beat 0, not three of that long beat.
        beat_map = [3.5, 4.1, 4.5] + [5.0 + 0.5 * i for i in range(20)]
        their = fused.fuse(_reading(first=3.5), _ours(first=3.5, beat_times_sec=beat_map))
        assert their.origin == pytest.approx(2.0) and their.beat_times[0] == pytest.approx(2.0)
        result = fused.sheet(their, _ours(first=3.5, beat_times_sec=beat_map), audio_preview=False)
        assert result.beat_origin_sec == pytest.approx(2.0) and result.pickup_beats == 3.0

    def test_the_meter_is_ours_and_bars_of_another_length_are_not_taken(self):
        # They hear the song in three; ours has it in four, and their bar lines (every three beats, from a
        # beat before ours) say nothing about bars of four.
        waltz = _reading(meter="3/4", downbeat_every=3, beats=42)
        their = fused.fuse(waltz, _ours())
        assert their.meter == "4/4" and their.pickup == 0.0


class TestFuse:
    def test_no_reading_or_no_line_keeps_ours(self):
        assert fused.fuse(None, _ours()) is None
        assert fused.fuse(_reading(pitches=TUNE[:3]), _ours()) is None

    def test_a_line_they_wrote_as_an_instruments_is_not_the_singers(self):
        # Their second line holds whatever leads the band as well; a song with no sung line of theirs stays ours.
        heard = _reading()
        assert fused.fuse(replace(heard, vocal=(), instrumental=heard.vocal), _ours()) is None

    def test_a_tempo_the_two_do_not_share_keeps_ours(self):
        assert fused.fuse(_reading(period=0.5), _ours(tempo=80, first=2.0)) is None

    def test_a_line_that_is_not_the_one_we_heard_keeps_ours(self):
        other = tuple(p + 1 if i % 2 else p + 6 for i, p in enumerate(TUNE))
        assert fused.fuse(_reading(pitches=other), _ours()) is None


class TestCompared:
    """The words for the job's log on how their line stood beside ours."""

    def test_the_share_the_seconds_and_both_note_counts_are_said(self):
        assert fused.compared(_reading(), _ours()) == (
            f"same pitch class on 100% of {fused.agreement(_reading().vocal, fused.our_spans(_ours())).seconds:.0f}s "
            f"both wrote a note; theirs {len(TUNE)} notes, ours {len(TUNE)}")

    def test_a_line_that_is_not_the_one_we_heard_says_how_little_they_agree(self):
        other = tuple(p + 1 if i % 2 else p + 6 for i, p in enumerate(TUNE))
        assert fused.compared(_reading(pitches=other), _ours()).startswith("same pitch class on 0% of ")

    def test_a_tempo_the_two_do_not_share_says_both_tempos(self):
        assert fused.compared(_reading(period=0.5), _ours(tempo=80, first=2.0)) == \
            "no tempo the two share (theirs 120 BPM, ours 80)"

    def test_a_line_too_short_to_use_says_so(self):
        assert fused.compared(_reading(pitches=TUNE[:3]), _ours()) == "their line has 3 sung notes"
        assert fused.compared(None, _ours()) == "no reading"


class TestSheet:
    def test_their_notes_in_our_key_labelled_and_engraved(self):
        ours = _ours()
        result = fused.sheet(fused.fuse(_reading(), ours), ours, audio_preview=False)
        assert [n.pitch_midi for n in result.notes] == list(TUNE)
        assert [n.solfa for n in result.notes[:6]] == ["d", "d", "s", "s", "l", "l"]
        assert result.key == "C major" and result.tempo == 120 and result.time_signature == "4/4"
        assert result.solfa_lines and "<score-partwise" in result.musicxml and result.midi_base64
        assert result.beat_origin_sec == pytest.approx(2.0) and result.beat_times_sec[1] == pytest.approx(2.5)
        assert result.audio_preview_base64 == ""

    def test_the_confidence_is_how_far_the_two_agree_weighed_as_ours_weighs_the_doh(self):
        ours = _ours(skip=(3, 4, 5))
        result = fused.sheet(fused.fuse(_reading(), ours), ours, audio_preview=False)
        assert result.notes[0].conf == fused.CONFIRMED and result.notes[3].conf == fused.UNCONFIRMED
        mean = (11 * fused.CONFIRMED + 3 * fused.UNCONFIRMED) / 14
        assert result.overall_confidence == pytest.approx(mean * (0.72 / 0.9), abs=0.002)

    def test_a_pickup_is_kept_on_the_sheet(self):
        ours = _ours(first=3.5)
        result = fused.sheet(fused.fuse(_reading(first=3.5), ours), ours, audio_preview=False)
        assert result.pickup_beats == 3.0 and result.notes[0].start_beat == 3.0

    def test_the_question_ours_asked_about_the_doh_is_still_asked(self):
        from app.pipeline.transcriber import KeyAlternative

        ours = _ours(key_confidence=0.3, key_alternatives=[KeyAlternative(key="G major", pitches=[])])
        result = fused.sheet(fused.fuse(_reading(), ours), ours, audio_preview=False)
        assert [a.key for a in result.key_alternatives] == ["G major"]
        assert result.key_alternatives[0].pitches == list(TUNE)
        assert "<score-partwise" in result.key_alternatives[0].musicxml
        assert result.key_confidence == 0.3

    def test_our_chords_move_onto_their_beats(self):
        from app.pipeline.chords import Chord

        # Ours has beat 0 at the first note (2.0 s); theirs has it there too, so a chord on our beat 4 stays.
        ours = _ours(chords=[Chord(0.0, 4.0, 0, "maj", None, "C", "d"), Chord(4.0, 4.0, 5, "maj", None, "F", "f")])
        result = fused.sheet(fused.fuse(_reading(), ours), ours, audio_preview=False)
        assert [(c.start_beat, c.dur_beats, c.symbol) for c in result.chords] == [(0.0, 4.0, "C"), (4.0, 4.0, "F")]
        assert result.chords_source == "heard"


class TestTheirChords:
    # C for the first bar, F over C for half the second, G7 to its end; then nothing they call a chord.
    CHORDS = ((2.0, 4.0, "C:maj"), (4.0, 5.0, "F:maj/5"), (5.0, 6.0, "G:7"), (6.0, 8.0, "N"))

    def _with_chords(self, **kw):
        return replace(_reading(**kw), chords=self.CHORDS)

    def test_their_chords_are_laid_on_the_sheets_beats(self):
        their = fused.fuse(self._with_chords(), _ours())
        assert their.chords == ((0.0, 4.0, 0, "maj", None), (4.0, 2.0, 5, "maj", 0), (6.0, 2.0, 7, "7", None))

    def test_the_sheet_carries_them_spelled_in_its_key(self):
        result = fused.sheet(fused.fuse(self._with_chords(), _ours()), _ours(), audio_preview=False)
        assert [(c.symbol, c.solfa, c.start_beat, c.dur_beats) for c in result.chords] == [
            ("C", "d", 0.0, 4.0), ("F/C", "f", 4.0, 2.0), ("G7", "s", 6.0, 2.0)]
        assert result.chords_source == "heard" and "<harmony" in result.musicxml

    def test_a_chord_they_repeat_bar_after_bar_is_one_chord(self):
        again = replace(_reading(), chords=((2.0, 4.0, "C:maj"), (4.0, 6.0, "C:maj"), (6.0, 8.0, "G:maj")))
        assert [c[:3] for c in fused.fuse(again, _ours()).chords] == [(0.0, 8.0, 0), (8.0, 4.0, 7)]

    def test_chords_before_the_first_bar_are_not_the_sheets(self):
        intro = replace(_reading(), chords=((0.0, 2.0, "A:min"), (2.0, 9.0, "C:maj")))
        assert [c[2] for c in fused.fuse(intro, _ours()).chords] == [0]

    def test_their_chords_go_with_their_notes_when_their_clock_is_set_right(self):
        # The change at five seconds is at 5.4 by their clock, as their notes from there are.
        late = replace(_wandering(), chords=((2.0, 5.4, "C:maj"), (5.4, 9.4, "G:maj")))
        assert [c[:3] for c in fused.fuse(late, _ours()).chords] == [(0.0, 6.0, 0), (6.0, 8.0, 7)]

    def test_with_none_of_theirs_the_chords_are_ours(self):
        ours = _ours(chords=chords.label([chords.ChordSpan(0.0, 4.0, 0, "maj")], "C", "major"))
        result = fused.sheet(fused.fuse(_reading(), ours), ours, audio_preview=False)
        assert [c.symbol for c in result.chords] == ["C"]


class TestUnchecked:
    def test_a_line_ours_was_too_thin_to_check_is_written_in_their_key(self):
        # Ours caught three notes of the fourteen, in the wrong key; theirs says C major.
        ours = _ours(skip=tuple(range(3, 14)), key="F major")
        their = fused.fuse(_reading(), ours)
        assert their is not None and their.checked is False and their.key == "C major"
        result = fused.sheet(their, ours, audio_preview=False)
        assert result.key == "C major" and result.key_alternatives is None
        assert [n.solfa for n in result.notes[:4]] == ["d", "d", "s", "s"]

    def test_a_key_that_was_given_is_kept_all_the_same(self):
        ours = _ours(skip=tuple(range(3, 14)), key="F major")
        result = fused.sheet(fused.fuse(_reading(), ours), ours, audio_preview=False, keep_key=True)
        assert result.key == "F major"

    def test_their_keys_are_named_as_ours_are(self):
        assert fused.key_name((10, "major")) == "Bb major" and fused.key_name((6, "minor")) == "F# minor"
        assert fused.key_name(None) is None


class TestAlone:
    def test_their_line_makes_a_sheet_when_ours_made_none(self):
        their = fused.alone(_reading(octave=0))
        result = fused.sheet(their, None, audio_preview=False)
        assert [n.pitch_midi for n in result.notes] == list(TUNE) and result.key == "C major"
        assert {n.conf for n in result.notes} == {fused.UNCONFIRMED}
        assert result.overall_confidence == pytest.approx(fused.UNCONFIRMED)
        assert result.chords is None and result.singing is None

    def test_a_line_in_a_lead_sheets_register_is_brought_down_an_octave(self):
        high = fused.alone(_reading(octave=12))  # middle note 77
        assert [n[2] for n in high.notes] == list(TUNE)

    def test_no_key_or_no_line_is_no_sheet(self):
        assert fused.alone(_reading(key=None)) is None
        assert fused.alone(_reading(pitches=TUNE[:3])) is None
        assert fused.alone(None) is None


class TestLead:
    """Their line as the song's sheet when the two readings disagree (``lead``): SheetSage2 reads real records
    far better than separating the voice and reading it (its paper: 83% of sung notes on RWC-Pop against 26%)."""

    OTHER = tuple(p + 1 if i % 2 else p + 6 for i, p in enumerate(TUNE))  # a line nothing like ours

    def test_their_notes_on_their_own_beats_in_their_key(self):
        their = fused.lead(_reading(pitches=self.OTHER), _ours())
        result = fused.sheet(their, _ours(), audio_preview=False)
        assert [n.pitch_midi for n in result.notes] == list(self.OTHER)
        assert result.tempo == 120 and result.time_signature == "4/4" and not their.checked
        assert result.beat_times_sec[:2] == pytest.approx([2.0, 2.5])  # from the bar of their first note

    def test_the_octave_is_the_singers_as_ours_heard_it(self):
        # They write a singer an octave up; ours heard the voice where it was, though not the same notes.
        assert [n[2] for n in fused.lead(_reading(pitches=self.OTHER, octave=12), _ours()).notes] == list(self.OTHER)
        man = tuple(p - 12 for p in TUNE)
        low = fused.lead(_reading(pitches=tuple(p - 12 for p in self.OTHER), octave=12), _ours(pitches=man))
        assert [n[2] for n in low.notes] == [p - 12 for p in self.OTHER]

    def test_with_no_notes_of_ours_the_register_is_a_lead_sheets(self):
        assert [n[2] for n in fused.lead(_reading(octave=12), _ours(pitches=())).notes] == list(TUNE)

    def test_notes_both_wrote_are_sure_and_the_rest_nearly(self):
        half = tuple(p if i < 7 else p + 6 for i, p in enumerate(TUNE))
        marks = [n[3] for n in fused.lead(_reading(pitches=half), _ours()).notes]
        assert marks[:7] == [fused.CONFIRMED] * 7 and set(marks[7:]) == {fused.UNCONFIRMED}

    def test_notes_in_a_rapped_stretch_are_left_out(self):
        rapped = _ours(singing={"sections": [{"kind": "rapped", "start": 4.9, "end": 5.9}]})
        their = fused.lead(_reading(pitches=self.OTHER), rapped)
        assert len(their.notes) == len(TUNE) - 2

    def test_no_line_or_no_key_is_no_lead(self):
        assert fused.lead(None, _ours()) is None
        assert fused.lead(_reading(pitches=TUNE[:3]), _ours()) is None
        assert fused.lead(_reading(key=None), _ours()) is None

    def test_a_key_that_was_given_is_kept(self):
        their = fused.lead(_reading(pitches=self.OTHER), _ours())
        assert fused.sheet(their, _ours(key="G major"), audio_preview=False, keep_key=True).key == "G major"


def test_a_known_word_start_cuts_their_held_note_in_two():
    # Beats at 0.5 s (120 BPM): "ye" at 1.0 s and "ye" at 1.5 s, sung as one held G from beat 2 for two beats.
    their = fused.Line(notes=((2.0, 2.0, 67, 1.0), (4.0, 1.0, 69, 0.8)), bpm=120.0, meter="4/4",
                       beat_times=tuple(0.5 * i for i in range(8)))
    split = fused.split_at_words(their, [1.0, 1.52])
    assert split.notes == ((2.0, 1.0, 67, 1.0), (3.0, 1.0, 67, 1.0), (4.0, 1.0, 69, 0.8))
    assert fused.split_at_words(their, []) is their
    # A start on a note's own beat, or under a sixteenth from either end, cuts nothing.
    assert fused.split_at_words(their, [1.0 + 0.5 * 0.0, 1.99, 2.5 - 0.05]).notes == their.notes
