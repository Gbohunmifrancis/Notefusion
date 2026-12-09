"""The queue and a song's second reading (``app.pipeline.sheetsage``): which jobs get one, when it is stopped,
and when its line is the sheet.  SheetSage2 itself is faked: no model is opened here."""

from __future__ import annotations

from pathlib import Path

import pytest

from app.jobs.queue import PRIORITY_PREVIEW, STATUS_DONE, STATUS_FAILED, JobQueue
from app.pipeline import sheetsage
from app.pipeline.sheetsage import Reading
from app.pipeline.transcriber import LowConfidenceError, TranscribedNote, TranscriptionResult
from tests.test_queue import _await_status, _fake_separation, _temp_audio

# Our own reading: twelve notes a beat apart at 120, beat 0 at one second; the tune goes up a scale and back.
PITCHES = (60, 62, 64, 65, 67, 69, 67, 65, 64, 62, 60, 62)


def _ours(pitches=PITCHES, **fields) -> TranscriptionResult:
    return TranscriptionResult(
        key="C major", key_confidence=0.9, tempo=120, time_signature="4/4", musicxml="<score/>", midi_base64="bWk=",
        notes=[TranscribedNote(p, float(i), 1.0, 1, "d", "", 0.9) for i, p in enumerate(pitches)],
        solfa_lines=[], overall_confidence=0.8, beat_origin_sec=1.0, **fields)


def _their_reading(pitches=PITCHES, extra=((7.0, 7.5, 76),)) -> Reading:
    """Their reading of the same song: the same notes an octave up, and one more ours missed."""
    beats = tuple(1.0 + 0.5 * i for i in range(-2, 30))
    vocal = tuple((1.0 + 0.5 * i, 1.5 + 0.5 * i, p + 12) for i, p in enumerate(pitches)) + tuple(extra)
    return Reading(seconds=20.0, key=(0, "major"), key_share=1.0, beats=beats, downbeats=beats[2::4], meter="4/4",
                   vocal=vocal, instrumental=(), chords=())


class _Listening:
    """Stands in for ``sheetsage.Listening``: remembers what it was started on and whether it was stopped."""

    started: list = []
    stopped: list = []
    waits: list = []
    answer: Reading | None = None

    def __init__(self, path):
        self.seconds = 1.0
        type(self).started.append(Path(path))

    def reading(self, wait=None):
        type(self).waits.append(wait)
        return type(self).answer

    def stop(self):
        type(self).stopped.append(True)


@pytest.fixture
def second(monkeypatch):
    _Listening.started, _Listening.stopped, _Listening.waits, _Listening.answer = [], [], [], _their_reading()
    monkeypatch.setattr(sheetsage, "available", lambda: True)
    monkeypatch.setattr(sheetsage, "Listening", _Listening)
    return _Listening


def _run(monkeypatch, transcribe=None, wanted=STATUS_DONE, **submit):
    _fake_separation(monkeypatch, peaks=submit.pop("peaks", 0.0), voice_db=-3.0, rest_db=submit.pop("rest_db", 0.0))
    monkeypatch.setattr("app.jobs.queue.transcribe", transcribe or (lambda path, **kw: _ours()))
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        options = {"mode": "melody", "key": None, "tempo": None, "separate": True, "audio_preview": False, **submit}
        return audio, _await_status(queue, queue.submit(audio, **options), wanted)
    finally:
        queue.shutdown(wait=True)


def test_a_song_is_heard_off_its_mix_and_the_listening_is_stopped_when_the_job_ends(monkeypatch, second):
    audio, _job = _run(monkeypatch)
    assert second.started == [audio] and second.stopped == [True]


def test_it_starts_only_once_the_song_is_separated(monkeypatch, second):
    from app.pipeline import separate

    seen = []

    def separating(*args, **kwargs):
        seen.append(list(second.started))  # what had started when the separation ran
        return real(*args, **kwargs)

    _fake_separation(monkeypatch, peaks=0.0, voice_db=-3.0, rest_db=0.0)
    real = separate.separate_file
    monkeypatch.setattr(separate, "separate_file", separating)
    monkeypatch.setattr("app.jobs.queue.transcribe", lambda path, **kw: _ours())
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        _await_status(queue, queue.submit(audio, mode="melody", key=None, tempo=None, separate=True,
                                          audio_preview=False), STATUS_DONE)
    finally:
        queue.shutdown(wait=True)
    assert seen == [[]] and second.started == [audio]


def test_the_finished_sheet_is_held_for_it_only_as_long_as_the_setting_says(monkeypatch, second):
    monkeypatch.setenv("NF_SHEETSAGE_WAIT_SECONDS", "45")
    _run(monkeypatch)
    assert second.waits == [45.0]


def test_a_song_with_no_voice_in_its_stem_gets_no_second_reading(monkeypatch, second):
    _fake_separation(monkeypatch, peaks=0.0, voice_db=-40.0, rest_db=0.0)
    monkeypatch.setattr("app.jobs.queue.transcribe", lambda path, **kw: _ours())
    queue = JobQueue(workers=1)
    try:
        job = _await_status(queue, queue.submit(_temp_audio(), mode="melody", key=None, tempo=None, separate=True,
                                                audio_preview=False), STATUS_DONE)
    finally:
        queue.shutdown(wait=True)
    assert second.started == [] and job.result.separated is False


def test_whisper_leaves_the_second_reading_its_cores(monkeypatch, second):
    from app import cpus
    from app.pipeline import lyrics

    asked = []

    class Hearing:
        seconds = 0.0

        def __init__(self, path, threads):
            asked.append(threads)

        def lines(self):
            return []

        def stop(self):
            pass

    monkeypatch.setattr(cpus, "available", lambda: 8)
    monkeypatch.setattr(lyrics, "available", lambda: True)
    monkeypatch.setattr(lyrics, "Hearing", Hearing)
    monkeypatch.setenv("NF_SHEETSAGE_THREADS", "4")
    monkeypatch.setenv("NF_WHISPER_THREADS", "6")
    _run(monkeypatch)
    assert asked == [3]  # eight, less one for our reading, less its four


def test_its_line_checked_against_ours_is_the_sheet_in_our_octave_and_key(monkeypatch, second):
    _audio, job = _run(monkeypatch)
    result = job.result
    # Their thirteen notes (ours had twelve), an octave down where ours heard them.
    assert [n.pitch_midi for n in result.notes] == [*PITCHES, 64]
    assert result.key == "C major" and result.tempo == 120 and result.separated is True
    assert [n.solfa for n in result.notes[:3]] == ["d", "r", "m"]
    assert result.notes[0].conf == 1.0 and result.notes[-1].conf == 0.8  # the one only they wrote


OTHER = tuple(p + (6 if i % 2 else 1) for i, p in enumerate(PITCHES))  # a line nothing like ours


def test_a_line_that_is_not_the_singer_we_heard_still_leads_the_sheet(monkeypatch, second):
    # The two disagree: theirs is taken all the same (SheetSage2 reads a real record far better than
    # separating the voice and reading it), in the singer's octave as ours heard it.
    second.answer = _their_reading(pitches=OTHER, extra=())
    _audio, job = _run(monkeypatch)
    assert [n.pitch_midi for n in job.result.notes] == list(OTHER) and job.result.musicxml != "<score/>"


def test_with_the_lead_switched_off_a_line_that_disagrees_leaves_the_sheet_ours(monkeypatch, second):
    monkeypatch.setenv("NF_SHEETSAGE_LEAD", "0")
    second.answer = _their_reading(pitches=OTHER, extra=())
    _audio, job = _run(monkeypatch)
    assert [n.pitch_midi for n in job.result.notes] == list(PITCHES) and job.result.musicxml == "<score/>"


def test_the_log_says_how_far_the_two_readings_agreed(monkeypatch, second, caplog):
    with caplog.at_level("INFO", logger="app.jobs.queue"):
        _run(monkeypatch)
        second.answer = _their_reading(pitches=tuple(p + (6 if i % 2 else 1) for i, p in enumerate(PITCHES)), extra=())
        _run(monkeypatch)
    said = [r.getMessage() for r in caplog.records if "second reading's line" in r.getMessage()]
    assert len(said) == 2
    assert "the sheet is the second reading's line" in said[0] and "same pitch class on 100% of " in said[0]
    assert "leads (same pitch class on 0% of " in said[1]


def test_no_second_reading_leaves_the_sheet_ours(monkeypatch, second):
    second.answer = None
    _audio, job = _run(monkeypatch)
    assert job.result.musicxml == "<score/>" and second.stopped == [True]


def test_when_ours_can_make_no_sheet_of_the_song_their_line_stands_in(monkeypatch, second):
    def low(path, **kw):
        raise LowConfidenceError("nothing clear enough")

    _audio, job = _run(monkeypatch, transcribe=low)
    assert len(job.result.notes) == 13 and job.result.key == "C major"
    assert {n.conf for n in job.result.notes} == {0.8}


def test_when_neither_reading_makes_a_sheet_the_job_fails_as_it_did(monkeypatch, second):
    second.answer = None

    def low(path, **kw):
        raise LowConfidenceError("nothing clear enough")

    _audio, job = _run(monkeypatch, transcribe=low, wanted=STATUS_FAILED)
    assert "nothing clear enough" in job.error


@pytest.mark.parametrize("submit", [{"tempo": 96}, {"keyboard_transpose": -2}, {"time_signature": "3/4"}])
def test_a_sheet_asked_for_in_a_way_only_ours_writes_stays_ours(monkeypatch, second, submit):
    _audio, job = _run(monkeypatch, **submit)
    assert job.result.musicxml == "<score/>"


def test_a_sheet_with_parts_takes_the_second_line_and_its_parts_are_written_under_that_line(monkeypatch, second):
    # A written song asks for four parts. Its tune is the second reading's line all the same, and the parts written
    # under our own line are replaced by parts under the one the sheet ends with (their extra note included).
    stale = {"soprano": {"notes": [], "solfa_lines": []}}
    _audio, job = _run(monkeypatch, transcribe=lambda path, **kw: _ours(parts=stale, parts_source="written"),
                       harmony=True)
    result = job.result
    assert [n.pitch_midi for n in result.notes] == [*PITCHES, 64]
    assert result.parts is not stale and result.parts_source == "written"
    assert set(result.parts) == {"soprano", "alto", "tenor", "bass"}
    assert len(result.parts["soprano"]["notes"]) == len(result.notes)
    assert result.parts_musicxml


def test_a_sheet_with_parts_whose_second_line_is_not_used_keeps_its_own_parts(monkeypatch, second):
    second.answer = None
    kept = {"soprano": {"notes": [], "solfa_lines": []}}
    _audio, job = _run(monkeypatch, transcribe=lambda path, **kw: _ours(parts=kept, parts_source="written"),
                       harmony=True)
    assert job.result.parts is kept


def test_a_key_that_was_given_is_kept(monkeypatch, second):
    def in_the_given_key(path, **kw):
        result = _ours()
        result.key = kw["key_override"]
        return result

    _audio, job = _run(monkeypatch, transcribe=in_the_given_key, key="G major")
    assert len(job.result.notes) == 13 and job.result.key == "G major"  # their line, labelled in the key given
    assert [n.solfa for n in job.result.notes[:3]] == ["f", "s", "l"]


@pytest.mark.parametrize("submit", [{"priority": PRIORITY_PREVIEW}, {"mode": "poly"}, {"mode": "chords"}])
def test_a_visitors_preview_and_the_every_note_modes_get_no_second_reading(monkeypatch, second, submit):
    _run(monkeypatch, **submit)
    assert second.started == []


def test_off_or_not_installed_no_second_reading_is_started(monkeypatch, second):
    monkeypatch.setattr(sheetsage, "available", lambda: False)
    _audio, job = _run(monkeypatch)
    assert second.started == [] and job.result.musicxml == "<score/>"


def test_a_take_that_turns_out_to_be_a_voice_alone_never_starts_one(monkeypatch, second):
    # The band check is unsure (peaks 4.5) and the backing holds no band: read as the voice alone it always was.
    _audio, job = _run(monkeypatch, peaks=4.5, rest_db=-20.0, separate=False)
    assert second.started == [] and job.result.separated is False


def test_a_take_the_band_check_was_unsure_of_starts_one_once_a_band_is_found(monkeypatch, second):
    audio, job = _run(monkeypatch, peaks=4.5, rest_db=-3.0, separate=False)
    assert second.started == [audio] and job.result.separated is True
