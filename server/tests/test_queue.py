"""Unit tests for the in-process job queue (no heavy inference).

The queue is deliberately tested with the real ThreadPoolExecutor so we exercise
the worker boundary: status transitions, error surfacing, and the privacy
guarantee that the audio file is deleted once the job ends (TRD par. 9).
"""

import os
import shutil
import tempfile
import threading
import time
from pathlib import Path

import pytest

from app.jobs.queue import (PRIORITY_HIGH, PRIORITY_PREVIEW, STAGE_QUEUED, STAGE_TRANSCRIBING, STATUS_DONE, STATUS_FAILED,
                            STATUS_PROCESSING, JobQueue)
from app.pipeline.transcriber import LowConfidenceError, TranscribedNote, TranscriptionResult


def _result(n_notes: int = 0) -> TranscriptionResult:
    return TranscriptionResult(
        key="C", key_confidence=1.0, tempo=120, time_signature="4/4",
        musicxml="<score/>", midi_base64="bWk=",
        notes=[TranscribedNote(60, float(i), 1.0, 1, "d", "", 1.0) for i in range(n_notes)],
        solfa_lines=[], overall_confidence=1.0)


def _temp_audio() -> Path:
    with tempfile.NamedTemporaryFile(suffix=".wav", delete=False) as tmp:
        tmp.write(b"RIFF")
        return Path(tmp.name)


def _await_status(queue: JobQueue, jid: str, target: str, timeout: float = 5.0):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        job = queue.get(jid)
        if job and job.status == target:
            return job
        time.sleep(0.02)
    job = queue.get(jid)
    raise AssertionError(f"job {jid} stuck at {job and job.status!r}, wanted {target}")


def _await_deleted(path: Path, timeout: float = 2.0) -> None:
    # The worker flips job status to terminal just before the finally-block unlink,
    # so cleanup is observable a beat after the status change. Poll, don't race.
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if not path.exists():
            return
        time.sleep(0.02)
    raise AssertionError(f"{path} was not deleted (privacy guarantee, TRD par. 9)")


def _await_record(caplog, needle: str, timeout: float = 2.0):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        for record in caplog.records:
            if needle in record.getMessage():
                return record
        time.sleep(0.02)
    raise AssertionError(f"no log record containing {needle!r}; "
                         f"saw {[r.getMessage() for r in caplog.records]}")


def test_submit_returns_unique_id():
    queue = JobQueue(workers=1)
    try:
        # Job ids must be unique even when submitted back-to-back; the worker never
        # runs because the path is never read before we assert.
        path = _temp_audio()
        jid1 = queue.submit(path, mode="melody", key=None, tempo=None)
        jid2 = queue.submit(path, mode="melody", key=None, tempo=None)
        assert jid1 and jid2 and jid1 != jid2
    finally:
        queue.shutdown(wait=True)


def test_job_transitions_to_done(monkeypatch):
    monkeypatch.setattr("app.jobs.queue.transcribe",
                        lambda *a, **k: _result())
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        jid = queue.submit(audio, mode="melody", key=None, tempo=120)
        job = _await_status(queue, jid, STATUS_DONE)
        assert job.result is not None
        assert job.progress == 1.0
        # Privacy: the worker deletes the recording once the job ends (TRD par. 9).
        _await_deleted(audio)
    finally:
        queue.shutdown(wait=True)


def test_failed_job_surfaces_generic_error(monkeypatch):
    def _boom(*a, **k):
        raise RuntimeError("boom")

    monkeypatch.setattr("app.jobs.queue.transcribe", _boom)
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        jid = queue.submit(audio, mode="melody", key=None, tempo=None)
        job = _await_status(queue, jid, STATUS_FAILED)
        # The exception text stays in the log; the client gets a generic message.
        assert "boom" not in job.error
        assert "unexpected error" in job.error.lower()
        _await_deleted(audio)  # still cleaned up on failure
    finally:
        queue.shutdown(wait=True)


def test_low_confidence_error_is_surfaced_verbatim(monkeypatch):
    def _low(*a, **k):
        raise LowConfidenceError("No confident notes detected in the recording.")

    monkeypatch.setattr("app.jobs.queue.transcribe", _low)
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        jid = queue.submit(audio, mode="melody", key=None, tempo=None)
        job = _await_status(queue, jid, STATUS_FAILED)
        # LowConfidence is an expected, honest outcome - surfaced without the
        # "Transcription failed:" wrapper the generic branch adds.
        assert job.error == "No confident notes detected in the recording."
    finally:
        queue.shutdown(wait=True)


def test_get_unknown_job_returns_none():
    queue = JobQueue(workers=1)
    try:
        assert queue.get("does-not-exist") is None
    finally:
        queue.shutdown(wait=True)


def test_terminal_log_lines_carry_the_job_and_correlation_ids(monkeypatch, caplog):
    """A failure has to be findable, which means the traceback and both ids in the log.

    These lines used to be bare `print` calls, so the only record of a crashed job was
    its exception type with no stack and nothing tying it to the request that caused it.
    """
    def _boom(*a, **k):
        raise RuntimeError("boom")

    monkeypatch.setattr("app.jobs.queue.transcribe", _boom)
    queue = JobQueue(workers=1)
    try:
        with caplog.at_level("INFO", logger="app.jobs.queue"):
            jid = queue.submit(_temp_audio(), mode="melody", key=None, tempo=None,
                               correlation_id="req-42")
            _await_status(queue, jid, STATUS_FAILED)
            # The status flips just before the log call, so the record lands a beat
            # later on a pool thread. Poll for it inside at_level, not after.
            failure = _await_record(caplog, "EXCEPTION")

        text = failure.getMessage()
        assert jid[:8] in text
        assert "correlationId=req-42" in text
        assert failure.exc_info is not None, "logger.exception, so the traceback is kept"
    finally:
        queue.shutdown(wait=True)


def test_expired_jobs_are_purged(monkeypatch):
    monkeypatch.setattr("app.jobs.queue.transcribe", lambda *a, **k: _result())
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        jid = queue.submit(audio, mode="melody", key=None, tempo=None)
        # Let the job finish under the normal TTL first: with a 0.0 TTL from the
        # start, the purge-on-get() inside _await_status would race the worker and
        # could evict the job before we ever observe "done" (flaky on slow CI).
        _await_status(queue, jid, STATUS_DONE)
        # Now expire the job unconditionally. A negative TTL is deliberate: the purge
        # test is `now - finished_at > ttl`, and with ttl == 0.0 a coarse monotonic
        # clock (Windows resolution is ~15 ms) can read the same tick as finished_at,
        # making the delta exactly 0.0 — not > 0.0 — so the job survives. A negative
        # TTL means "already expired" and purges deterministically on the next get().
        monkeypatch.setattr("app.jobs.queue.settings.job_ttl_seconds", -1.0)
        assert queue.get(jid) is None
    finally:
        queue.shutdown(wait=True)


def test_pro_lane_runs_while_the_general_worker_is_busy(monkeypatch):
    """The Pro lane's promise: a high-priority job starts at once even when the only
    general worker is in the middle of a long normal job. Before the lane had its own
    worker the high job sorted to the front of the queue and then waited for the running
    job anyway, which for a linked song in vocal separation was minutes."""
    import threading
    release = threading.Event()

    def slow_or_quick(audio_path, **kwargs):
        if "slow" in audio_path.name:
            release.wait(5.0)
        return _result()

    monkeypatch.setattr("app.jobs.queue.transcribe", slow_or_quick)
    queue = JobQueue(workers=1, pro_lane_workers=1)
    try:
        with tempfile.NamedTemporaryFile(suffix="-slow.wav", delete=False) as tmp:
            tmp.write(b"RIFF")
            slow = Path(tmp.name)
        slow_id = queue.submit(slow, mode="melody", key=None, tempo=120)
        _await_status(queue, slow_id, STATUS_PROCESSING)

        # A normal job queued behind the slow one must still wait: the lane is for Pro.
        waiting_id = queue.submit(_temp_audio(), mode="melody", key=None, tempo=120)
        pro_id = queue.submit(_temp_audio(), mode="melody", key=None, tempo=120, priority=PRIORITY_HIGH)
        _await_status(queue, pro_id, STATUS_DONE)
        assert queue.get(waiting_id).status != STATUS_DONE
        assert queue.get(slow_id).status == STATUS_PROCESSING

        release.set()
        _await_status(queue, slow_id, STATUS_DONE)
        _await_status(queue, waiting_id, STATUS_DONE)
    finally:
        release.set()
        queue.shutdown(wait=True, timeout=5.0)


def test_a_promoted_job_leaves_the_queue_by_the_pro_lane(monkeypatch):
    """A rewarded ad buys a free job waiting in line the fast lane: promoted, it is taken by the Pro
    lane's worker while the general worker is still busy, and jumps the normal jobs queued before it."""
    import threading
    release = threading.Event()

    def slow_or_quick(audio_path, **kwargs):
        if "slow" in audio_path.name:
            release.wait(5.0)
        return _result()

    monkeypatch.setattr("app.jobs.queue.transcribe", slow_or_quick)
    queue = JobQueue(workers=1, pro_lane_workers=1)
    try:
        with tempfile.NamedTemporaryFile(suffix="-slow.wav", delete=False) as tmp:
            tmp.write(b"RIFF")
            slow = Path(tmp.name)
        slow_id = queue.submit(slow, mode="melody", key=None, tempo=120)
        _await_status(queue, slow_id, STATUS_PROCESSING)

        ahead_id = queue.submit(_temp_audio(), mode="melody", key=None, tempo=120)
        free_id = queue.submit(_temp_audio(), mode="melody", key=None, tempo=120)
        assert queue.queue_position(free_id) == 1

        assert queue.promote(free_id) is True
        assert queue.get(free_id).priority == PRIORITY_HIGH
        _await_status(queue, free_id, STATUS_DONE)
        assert queue.get(ahead_id).status != STATUS_DONE
        assert queue.promote(free_id) is False  # it has run: nothing left to move

        release.set()
        _await_status(queue, ahead_id, STATUS_DONE)
    finally:
        release.set()
        queue.shutdown(wait=True, timeout=5.0)


def test_only_a_waiting_job_not_already_in_the_fast_lane_is_promoted(monkeypatch):
    release = threading.Event()

    def slow(audio_path, **kwargs):
        release.wait(5.0)
        return _result()

    monkeypatch.setattr("app.jobs.queue.transcribe", slow)
    queue = JobQueue(workers=1)
    try:
        running = queue.submit(_temp_audio(), mode="melody", key=None, tempo=120)
        _await_status(queue, running, STATUS_PROCESSING)
        pro = queue.submit(_temp_audio(), mode="melody", key=None, tempo=120, priority=PRIORITY_HIGH)
        assert queue.promote(running) is False  # already started
        assert queue.promote(pro) is False  # already in the fast lane
        assert queue.promote("no-such-job") is False
    finally:
        release.set()
        queue.shutdown(wait=True, timeout=5.0)


def test_backing_is_encoded_as_mp3_when_ffmpeg_is_present(tmp_path):
    """The instrumental goes to the client as a small mono MP3; without ffmpeg it is simply
    absent (an empty string), never an error."""
    import shutil
    import base64

    import numpy as np
    import soundfile as sf

    from app.jobs.queue import _encode_backing

    wav = tmp_path / "backing.wav"
    t = np.arange(22_050) / 22_050
    sf.write(str(wav), (0.3 * np.sin(2 * np.pi * 110 * t)).astype(np.float32), 22_050)
    encoded = _encode_backing(wav)
    if shutil.which("ffmpeg"):
        raw = base64.b64decode(encoded)
        assert raw[:3] == b"ID3" or raw[0] == 0xFF, "not an MP3 stream"
        assert len(raw) < wav.stat().st_size / 4
    else:
        assert encoded == ""
    assert _encode_backing(tmp_path / "missing.wav") == ""


@pytest.mark.skipif(not shutil.which("ffmpeg"), reason="ffmpeg is not installed")
def test_the_backing_mp3_starts_where_the_instrumental_does(tmp_path):
    """The notes are placed on the instrumental's own clock, so its MP3 must decode with no lead-in.
    An MP3 encoder leads with 1105 samples of its own (50 ms at 22.05 kHz) and says so in the
    Xing/LAME header, which ffmpeg writes only to a file it can seek: piped, the clicks below
    decoded 52 ms late; written to a file, where they are."""
    import base64
    import subprocess

    import numpy as np
    import soundfile as sf

    from app.jobs.queue import _encode_backing

    sr, clicks = 44_100, (1.0, 2.0, 3.0)
    y = np.zeros(4 * sr, dtype=np.float32)
    for at in clicks:
        y[int(at * sr): int(at * sr) + 9] = 0.9  # a 0.2 ms click
    wav = tmp_path / "backing.wav"
    sf.write(str(wav), np.stack([y, y]).T, sr)
    mp3 = tmp_path / "out.mp3"
    mp3.write_bytes(base64.b64decode(_encode_backing(wav)))
    pcm = subprocess.run(["ffmpeg", "-v", "error", "-i", str(mp3), "-f", "f32le", "-ac", "1", "-ar", "22050", "pipe:1"],
                         capture_output=True, check=True).stdout
    x = np.frombuffer(pcm, dtype=np.float32)
    assert len(x) / 22_050 == pytest.approx(4.0, abs=0.03)
    for at in clicks:
        lo = int((at - 0.2) * 22_050)
        heard = (lo + int(np.argmax(np.abs(x[lo: lo + int(0.4 * 22_050)])))) / 22_050
        assert heard == pytest.approx(at, abs=0.003)
    assert not list(tmp_path.glob("*-backing.mp3")), "the encoder's file is not left behind"


def test_a_separated_song_keeps_its_beat_map_only_beside_its_backing(monkeypatch):
    """``beat_times_sec`` is for playing the sheet over the backing: a separated song whose backing
    was encoded keeps it; one whose backing could not be, or a song read from the mixture, has
    none to play over and sends none."""
    def run(voice_db: float, backing: str):
        _fake_separation(monkeypatch, peaks=0.0, voice_db=voice_db)
        monkeypatch.setattr("app.jobs.queue._encode_backing", lambda path: backing)

        def transcribe(path, **kw):
            result = _result(8)
            result.beat_times_sec = [0.5, 1.0, 1.5]  # whatever the transcriber says, the queue decides
            return result

        monkeypatch.setattr("app.jobs.queue.transcribe", transcribe)
        queue = JobQueue(workers=1)
        try:
            job = _await_status(queue, queue.submit(_temp_audio(), mode="melody", key=None, tempo=None, separate=True),
                                STATUS_DONE)
            return job.result
        finally:
            queue.shutdown(wait=True)

    kept = run(-3.0, "QUJD")
    assert kept.separated and kept.beat_times_sec == [0.5, 1.0, 1.5]
    assert run(-3.0, "").beat_times_sec is None
    mixture = run(-40.0, "QUJD")
    assert not mixture.separated and mixture.beat_times_sec is None


def _fake_separation(monkeypatch, peaks: float, voice_db: float, rest_db: float = 0.0) -> list:
    """Stand-ins for the MDX model: a band check that reads ``peaks`` and a separation
    whose vocal stem holds ``voice_db`` of the mix and its backing ``rest_db``.  Returns the transcribe() calls."""
    import numpy as np
    import soundfile as sf

    from app.pipeline import separate

    calls = []

    def fake_separate_file(wav, out, progress=lambda f: None, backing_path=None):
        t = np.arange(22_050) / 22_050
        tone = np.sin(2 * np.pi * 220 * t).astype(np.float32)
        sf.write(str(out), tone * 10.0 ** (voice_db / 20.0), 22_050)
        sf.write(str(backing_path), tone * 10.0 ** (rest_db / 20.0), 22_050)
        return out

    monkeypatch.setattr(separate, "available", lambda: True)
    monkeypatch.setattr(separate, "accompaniment", lambda path: peaks)
    monkeypatch.setattr(separate, "separate_file", fake_separate_file)
    monkeypatch.setattr("app.jobs.queue._encode_backing", lambda path: "")
    monkeypatch.setattr("app.jobs.queue.transcribe",
                        lambda path, **kw: calls.append((Path(path).name, kw.get("tempo_source"))) or _result(8))
    return calls


@pytest.mark.parametrize("peaks, isolated", [(7.5, True), (2.0, False)])
def test_a_melody_upload_with_a_band_is_isolated_without_being_asked(monkeypatch, peaks, isolated):
    """separate=false, but the accompaniment check hears a band: the vocal is isolated and
    the beat read from the mix, exactly as for separate=true.  A solo voice is left alone."""
    calls = _fake_separation(monkeypatch, peaks=peaks, voice_db=-3.0)
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        job = _await_status(queue, queue.submit(audio, mode="melody", key=None, tempo=None), STATUS_DONE)
        if isolated:
            assert calls == [("vocals.wav", audio)]
            assert job.result.separated is True
        else:
            assert calls == [(audio.name, None)]
            assert job.result.separated is False
    finally:
        queue.shutdown(wait=True)


@pytest.mark.parametrize("rest_db, isolated", [(-3.0, True), (-20.0, False)])
def test_a_take_the_band_check_is_unsure_of_is_separated_and_its_backing_decides(monkeypatch, rest_db, isolated):
    """Peaks just under the line: a song caught off a phone's speaker reads 5.0 to 5.1, and one that read 4.7 came
    back as a sheet of nothing.  Such a take is separated all the same.  A band leaves a loud backing and the vocal
    stem is read, as for any song; a voice alone leaves next to none, and is then read exactly as it always was."""
    calls = _fake_separation(monkeypatch, peaks=4.5, voice_db=0.0, rest_db=rest_db)
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        job = _await_status(queue, queue.submit(audio, mode="melody", key=None, tempo=None), STATUS_DONE)
        if isolated:
            assert calls == [("vocals.wav", audio)]
            assert job.result.separated is True
        else:
            assert calls == [(audio.name, None)]
            assert job.result.separated is False and not job.result.backing_audio_base64
        assert job.progress == 1.0
    finally:
        queue.shutdown(wait=True)


def test_a_song_asked_to_be_isolated_is_never_second_guessed_by_its_backing(monkeypatch):
    """separate=true (or a link): the person said it is a song, however quiet its band."""
    calls = _fake_separation(monkeypatch, peaks=4.5, voice_db=0.0, rest_db=-20.0)
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        job = _await_status(queue, queue.submit(audio, mode="melody", key=None, tempo=None, separate=True), STATUS_DONE)
        assert calls == [("vocals.wav", audio)] and job.result.separated is True
    finally:
        queue.shutdown(wait=True)


def test_the_backing_share_tells_a_band_from_a_voice_alone(tmp_path):
    import numpy as np
    import soundfile as sf

    from app.pipeline import separate

    tone = np.sin(2 * np.pi * 220 * np.arange(22_050) / 22_050).astype(np.float32)
    sf.write(str(tmp_path / "v.wav"), tone, 22_050)
    sf.write(str(tmp_path / "band.wav"), tone * 0.7, 22_050)
    sf.write(str(tmp_path / "hiss.wav"), tone * 0.03, 22_050)
    assert separate.backing_share_db(tmp_path / "v.wav", tmp_path / "band.wav") > separate.BAND_MIN_BACKING_DB
    assert separate.backing_share_db(tmp_path / "v.wav", tmp_path / "hiss.wav") < separate.BAND_MIN_BACKING_DB
    assert separate.ACCOMPANIMENT_UNSURE_PEAKS < separate.ACCOMPANIMENT_MIN_PEAKS


def test_only_melody_mode_is_isolated_on_its_own(monkeypatch):
    calls = _fake_separation(monkeypatch, peaks=9.0, voice_db=-3.0)
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        _await_status(queue, queue.submit(audio, mode="poly", key=None, tempo=None), STATUS_DONE)
        assert calls == [(audio.name, None)]
    finally:
        queue.shutdown(wait=True)


@pytest.mark.parametrize("mode", ["poly", "chords"])
def test_a_song_in_polyphonic_or_chords_mode_is_read_whole_never_its_vocal_stem(monkeypatch, mode):
    """A linked song or a song upload in an instrument mode: the saxophone or the piano is in the backing, so the
    vocal stem would keep only the singer (and only where they sing). The mixture is read, and nothing is isolated."""
    _fake_separation(monkeypatch, peaks=9.0, voice_db=-3.0)
    from app.pipeline import separate

    monkeypatch.setattr(separate, "separate_file", lambda *a, **k: pytest.fail("the vocals were isolated"))
    seen = []
    monkeypatch.setattr("app.jobs.queue.transcribe", lambda path, **kw: seen.append((Path(path).name, kw["mode"])) or _result(8))
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        job = _await_status(queue, queue.submit(audio, mode=mode, key=None, tempo=None, separate=True), STATUS_DONE)
        assert seen == [(audio.name, mode)]
        assert job.result.separated is False and job.result.read_as_chords is False
    finally:
        queue.shutdown(wait=True)


def test_an_instruments_lead_line_is_read_off_the_lead_stem_with_the_band_under_it(monkeypatch):
    """A sax intro, a guitar solo: the separation lifts a lead instrument out with the voices (a real tenor sax over a
    real live band: notes.f1 0.36 off the lead stem, 0.06 off the instrumental), so its line is read off that stem as a
    song's voice is, the beat from the mix, the instrumental kept to play under the sheet; no words are heard."""
    _fake_separation(monkeypatch, peaks=1.0, voice_db=-3.0)
    monkeypatch.setattr("app.jobs.queue._encode_backing", lambda path: "QkFORA==" if Path(path).name == "backing.wav" else "")
    monkeypatch.setattr("app.jobs.queue._hear_words", lambda *a: pytest.fail("words were heard"))
    seen = []
    result = _result(8)
    result.singing, result.beat_times_sec = {"score": 90}, [0.5, 1.0]
    monkeypatch.setattr("app.jobs.queue.transcribe", lambda path, **kw: seen.append(
        (Path(path).name, kw["mode"], kw.get("tempo_source") is not None, Path(kw["chord_source"]).name,
         kw.get("lead_instrument"))) or result)
    queue = JobQueue(workers=1)
    try:
        job = _await_status(queue, queue.submit(_temp_audio(), mode="melody", key=None, tempo=None, instruments=True),
                            STATUS_DONE)
        # read as a lead instrument: none of the singer's own steps (band gate, rap masking, slides, dropped low notes)
        assert seen == [("vocals.wav", "melody", True, "backing.wav", True)]
        assert job.result.instruments is True and job.result.singing is None
        assert job.result.backing_audio_base64 == "QkFORA==" and job.result.beat_times_sec == [0.5, 1.0]
    finally:
        queue.shutdown(wait=True)


def test_a_tagged_song_upload_looks_its_published_words_up_by_its_tags(monkeypatch):
    """A song file that says what it is (its title and artist tags): its words are looked up by them, the file's own
    length the song's and its start the song's start; the source of the words goes on the result."""
    from app.pipeline import lyrics

    _fake_separation(monkeypatch, peaks=9.0, voice_db=-3.0)
    heard = [lyrics.Line(0.1, 0.5, (lyrics.Word(0.1, 0.5, "baby", 0.9),))]
    asked = []
    monkeypatch.setattr(lyrics, "available", lambda: True)
    monkeypatch.setattr(lyrics, "hear", lambda path, **kw: heard)
    monkeypatch.setattr(lyrics, "published_or_heard",
                        lambda lines, song, clip, log=None: asked.append((lines, song, round(clip, 2))) or (lines, "lrclib"))
    queue = JobQueue(workers=1)
    try:
        job = _await_status(queue, queue.submit(_temp_audio(), mode="melody", key=None, tempo=None, separate=True,
                                                file_tags={"title": "Last Last", "artist": "Burna Boy"}), STATUS_DONE)
        assert asked == [(heard, {"title": "Last Last", "artist": "Burna Boy", "duration": 1.0, "start": 0.0}, 1.0)]
        assert job.result.words["source"] == "lrclib"
    finally:
        queue.shutdown(wait=True)


_STAFF = ('<?xml version="1.0" encoding="UTF-8"?>\n<score-partwise version="4.0"><part id="P1"><measure number="1">'
          + "".join(f"<note><pitch><step>{s}</step><octave>4</octave></pitch><duration>1</duration></note>" for s in "CDE")
          + "</measure></part></score-partwise>")


def _words_heard(monkeypatch, underlay: str):
    """``_hear_words`` with Whisper, the lookup and the words' laying faked: the underlay is ``underlay``."""
    from app.jobs import queue as queue_module
    from app.pipeline import lyrics

    heard = [lyrics.Line(0.0, 3.0, (lyrics.Word(0.0, 3.0, "hallelujah", 0.9),))]
    monkeypatch.setattr(lyrics, "available", lambda: True)
    monkeypatch.setattr(lyrics, "hear", lambda path, **kw: heard)
    monkeypatch.setattr(lyrics, "published_or_heard", lambda lines, song, clip, log=None: (lines, "heard"))
    monkeypatch.setattr(lyrics, "build", lambda lines, result, sections, source="heard": {
        "underlay": underlay, "lines": [{"start": 0.0, "end": 3.0, "kind": "sung", "text": "hallelujah"}],
        "unheard": [], "source": source})
    monkeypatch.setattr(queue_module, "_seconds_of", lambda path: 3.0)


def _sheet_with_alternatives():
    from app.pipeline.transcriber import KeyAlternative

    result = _result(3)
    result.musicxml = _STAFF
    result.key_alternatives = [KeyAlternative("F", [60, 62, 64], _STAFF.replace("<step>C", "<step>F")),
                               KeyAlternative("G", [60, 62, 64], _STAFF.replace("<step>C", "<step>G"))]
    return result


def _staff_words(xml: str) -> list[str]:
    import xml.etree.ElementTree as ET

    root = ET.fromstring("<score-partwise" + xml.partition("<score-partwise")[2])
    return [lyric.findtext("text") for lyric in root.iter("lyric")]


def test_heard_words_go_under_the_staff_and_every_other_doh_s_staff(monkeypatch, tmp_path):
    from app.jobs.queue import Job, _hear_words

    _words_heard(monkeypatch, "hal-le-lu")
    result = _sheet_with_alternatives()
    _hear_words(Job(id="words"), tmp_path / "vocals.wav", result)

    assert result.words["underlay"] == "hal-le-lu"
    assert _staff_words(result.musicxml) == ["hal", "le", "lu"]
    assert [_staff_words(alt.musicxml) for alt in result.key_alternatives] == [["hal", "le", "lu"]] * 2
    assert "<step>F" in result.key_alternatives[0].musicxml  # each keeps its own engraving


def test_words_that_fail_on_one_staff_go_under_none_of_them(monkeypatch, tmp_path):
    from app.jobs.queue import Job, _hear_words
    from app.pipeline import lyrics

    _words_heard(monkeypatch, "hal-le-lu")
    real = lyrics.attach_to_musicxml

    def attach(musicxml, underlay):
        if "<step>G" in musicxml:
            raise ValueError("an engraving the words could not be laid in")
        return real(musicxml, underlay)

    monkeypatch.setattr(lyrics, "attach_to_musicxml", attach)
    result = _sheet_with_alternatives()
    alternatives = [alt.musicxml for alt in result.key_alternatives]
    _hear_words(Job(id="words"), tmp_path / "vocals.wav", result)

    assert result.musicxml == _STAFF
    assert [alt.musicxml for alt in result.key_alternatives] == alternatives
    assert result.words["underlay"] == "hal-le-lu"  # the words are still the sheet's, under the solfa


def test_a_links_words_are_looked_up_by_its_song_and_a_previews_start_is_not_known():
    from app.jobs.queue import Job, _song_for_words

    job = Job(id="j")
    job.source = {"title": "Lonely At The Top", "artist": "Asake", "duration_seconds": 158.0, "start_seconds": 42.0}
    assert _song_for_words(job, 30.0) == {"title": "Lonely At The Top", "artist": "Asake", "duration": 158.0, "start": 42.0}
    job.source = {"title": "Lonely At The Top", "artist": "Asake", "duration_seconds": 158.0, "start_seconds": None}
    assert _song_for_words(job, 158.0)["start"] == 0.0  # the whole song
    job.source = {**job.source, "preview": True}
    assert _song_for_words(job, 30.0)["start"] is None  # the store's 30 seconds, from somewhere in the song
    assert _song_for_words(Job(id="k"), 30.0) is None  # an untagged upload: nothing to look up


def test_an_instrument_the_separation_left_in_the_band_is_read_as_the_mixes_lead_line(monkeypatch):
    """A trumpet or clarinet goes out with the band: the stem holds nothing, and the mixture is read for its strongest
    line (``lead_from_mix``), not the mixture's own melody read, which wrote nothing of it."""
    _fake_separation(monkeypatch, peaks=1.0, voice_db=-60.0)
    seen = []
    monkeypatch.setattr("app.jobs.queue.transcribe", lambda path, **kw: seen.append(
        (Path(path).name, kw.get("lead_instrument"), kw.get("lead_from_mix"))) or _result(8))
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        _await_status(queue, queue.submit(audio, mode="melody", key=None, tempo=None, instruments=True), STATUS_DONE)
        _await_status(queue, queue.submit(_temp_audio(), mode="melody", key=None, tempo=None), STATUS_DONE)
        assert seen[0] == (audio.name, False, True)
        assert not seen[1][2]  # a song's mixture read is as it was
    finally:
        queue.shutdown(wait=True)


def test_an_instruments_chords_are_read_off_the_band_and_every_note_off_the_mixture(monkeypatch):
    from app.pipeline import separate

    calls = _fake_separation(monkeypatch, peaks=1.0, voice_db=-3.0)
    monkeypatch.setattr("app.jobs.queue._encode_backing", lambda path: "QkFORA==" if Path(path).name == "backing.wav" else "")
    separated = []
    real = separate.separate_file
    monkeypatch.setattr(separate, "separate_file", lambda *a, **k: separated.append(1) or real(*a, **k))
    seen = []
    monkeypatch.setattr("app.jobs.queue.transcribe", lambda path, **kw: seen.append(
        (Path(path).name, kw["mode"], kw.get("backing_clock"))) or _result(8))
    queue = JobQueue(workers=1)
    try:
        chords = _await_status(queue, queue.submit(_temp_audio(), mode="chords", key=None, tempo=None, instruments=True),
                               STATUS_DONE)
        assert seen[-1] == ("backing.wav", "chords", True) and chords.result.backing_audio_base64 == "QkFORA=="
        audio = _temp_audio()
        poly = _await_status(queue, queue.submit(audio, mode="poly", key=None, tempo=None, instruments=True), STATUS_DONE)
        assert seen[-1] == (audio.name, "poly", False) and len(separated) == 1  # nothing separated for every note
        assert chords.result.instruments is True and poly.result.instruments is True
    finally:
        queue.shutdown(wait=True)


def test_asked_for_the_instruments_with_no_separation_the_mixture_is_read(monkeypatch):
    from app.pipeline import separate

    _fake_separation(monkeypatch, peaks=1.0, voice_db=-3.0)
    monkeypatch.setattr(separate, "available", lambda: False)
    seen = []
    monkeypatch.setattr("app.jobs.queue.transcribe", lambda path, **kw: seen.append(Path(path).name) or _result(8))
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        job = _await_status(queue, queue.submit(audio, mode="melody", key=None, tempo=None, instruments=True), STATUS_DONE)
        assert seen == [audio.name] and job.result.instruments is True
    finally:
        queue.shutdown(wait=True)


def test_a_band_with_no_voice_in_it_is_transcribed_as_the_mixture(monkeypatch):
    """An instrumental upload reads as accompanied too, but its vocal stem comes back empty;
    the tune is then in the mixture, so that is what gets transcribed."""
    calls = _fake_separation(monkeypatch, peaks=7.5, voice_db=-40.0)
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        job = _await_status(queue, queue.submit(audio, mode="melody", key=None, tempo=None), STATUS_DONE)
        assert calls == [(audio.name, None)]
        assert job.result.separated is False
    finally:
        queue.shutdown(wait=True)


@pytest.mark.parametrize("flag, voice_db, modes", [
    (True, -40.0, ["chords"]),            # no voice: the mixture is read as chords
    (True, -3.0, ["melody"]),             # a voice: the stem is read as a melody, as ever
    (False, -40.0, ["melody"]),           # not asked: the mixture is read as a melody, as ever
])
def test_a_listen_take_with_no_voice_in_it_is_read_as_chords(monkeypatch, flag, voice_db, modes):
    """Listen from anywhere sends its takes as a melody with no_voice_as_chords: music caught with no idea what it
    is. A take whose vocal stem holds no voice (an instrument playing chords) is read in chords mode, where a melody
    read is only the top note of each chord; one with a voice in it is read as before."""
    _fake_separation(monkeypatch, peaks=7.5, voice_db=voice_db)
    seen = []
    monkeypatch.setattr("app.jobs.queue.transcribe", lambda path, **kw: seen.append(kw["mode"]) or _result(8))
    queue = JobQueue(workers=1)
    try:
        job = _await_status(queue, queue.submit(_temp_audio(), mode="melody", key=None, tempo=None,
                                                no_voice_as_chords=flag), STATUS_DONE)
        assert seen == modes
        assert job.result.read_as_chords is (modes == ["chords"])
    finally:
        queue.shutdown(wait=True)


def test_a_listen_take_whose_stem_gives_no_tune_compares_against_the_mixture_as_chords(monkeypatch):
    """A strummed chord the separator took for a voice gives the stem a note or two; the mixture read alongside it is
    then read as chords, and kept when it has more."""
    _fake_separation(monkeypatch, peaks=7.5, voice_db=-3.0)
    seen = []

    def fake_transcribe(path, **kw):
        seen.append((Path(path).name, kw["mode"]))
        return _result(1 if Path(path).name == "vocals.wav" else 12)

    monkeypatch.setattr("app.jobs.queue.transcribe", fake_transcribe)
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        job = _await_status(queue, queue.submit(audio, mode="melody", key=None, tempo=None,
                                                no_voice_as_chords=True), STATUS_DONE)
        assert seen == [("vocals.wav", "melody"), (audio.name, "chords")]
        assert job.result.read_as_chords is True
        assert len(job.result.notes) == 12
    finally:
        queue.shutdown(wait=True)


def test_a_chords_reading_is_never_offered_a_hymn(monkeypatch):
    """The hymnbook version keeps the tune's own beats, which chords mode does not; as for a chords upload, no offer."""
    _fake_separation(monkeypatch, peaks=7.5, voice_db=-40.0)
    offered = []
    monkeypatch.setenv("NF_HYMN_MATCH", "1")
    import app.pipeline.hymn_match as hm
    monkeypatch.setattr(hm, "offer", lambda result: offered.append(result) or None)
    queue = JobQueue(workers=1)
    try:
        _await_status(queue, queue.submit(_temp_audio(), mode="melody", key=None, tempo=None,
                                          no_voice_as_chords=True), STATUS_DONE)
        assert offered == []
    finally:
        queue.shutdown(wait=True)


@pytest.mark.parametrize("voice_db, isolated", [(-3.0, True), (-40.0, False)])
def test_an_explicit_song_upload_keeps_its_stem_only_when_a_voice_is_in_it(monkeypatch, voice_db, isolated):
    """separate=true ("a song with instruments") on instruments recorded alone: the stem is
    empty and used to come back as one or two notes, so the mixture is transcribed instead."""
    calls = _fake_separation(monkeypatch, peaks=0.0, voice_db=voice_db)
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        job = _await_status(queue, queue.submit(audio, mode="melody", key=None, tempo=None, separate=True),
                            STATUS_DONE)
        assert calls == ([("vocals.wav", audio)] if isolated else [(audio.name, None)])
        assert job.result.separated is isolated
    finally:
        queue.shutdown(wait=True)


@pytest.mark.parametrize("voice_db, fast", [(-3.0, True), (-40.0, False)])
def test_the_pro_lane_keeps_the_mixture_guard_when_the_mixture_is_transcribed(monkeypatch, voice_db, fast):
    """The fast lane skips Basic Pitch and with it the melody floor; on a mixture with chords
    in it that wrote the bass line, so a mixture is always read on the normal lane."""
    _fake_separation(monkeypatch, peaks=7.5, voice_db=voice_db)
    seen = []
    monkeypatch.setattr("app.jobs.queue.transcribe", lambda path, **kw: seen.append(kw["fast"]) or _result(8))
    queue = JobQueue(workers=1)
    try:
        _await_status(queue, queue.submit(_temp_audio(), mode="melody", key=None, tempo=None,
                                          priority=PRIORITY_HIGH), STATUS_DONE)
        assert seen == [fast]
    finally:
        queue.shutdown(wait=True)


def test_a_minute_long_take_whose_stem_holds_a_few_notes_gives_way_to_the_mixture(monkeypatch, tmp_path):
    """An orchestra caught by Listen from anywhere: the separator takes a flute or the strings for a voice, the stem keeps
    11 notes in a minute and the bleed gate silences the rest. One per three seconds is the floor, so the mixture (read as
    chords for a Listen take) is read as well and kept for having far more."""
    import numpy as np
    import soundfile as sf

    _fake_separation(monkeypatch, peaks=8.5, voice_db=-3.0)
    seen = []

    def fake_transcribe(path, **kw):
        seen.append((Path(path).name, kw["mode"]))
        return _result(11 if Path(path).name == "vocals.wav" else 270)

    monkeypatch.setattr("app.jobs.queue.transcribe", fake_transcribe)
    take = tmp_path / "orchestra.wav"
    sf.write(str(take), np.zeros(22_050 * 60, dtype=np.float32), 22_050)
    queue = JobQueue(workers=1)
    try:
        job = _await_status(queue, queue.submit(take, mode="melody", key=None, tempo=None, no_voice_as_chords=True), STATUS_DONE)
        assert seen == [("vocals.wav", "melody"), ("orchestra.wav", "chords")]
        assert len(job.result.notes) == 270 and job.result.read_as_chords is True and job.result.separated is False
    finally:
        queue.shutdown(wait=True)


@pytest.mark.parametrize("stem_notes, mix_notes, kept", [(1, 14, "mix"), (1, 0, "stem"), (8, 14, "stem")])
def test_a_stem_with_no_tune_in_it_gives_way_to_the_mixture(monkeypatch, stem_notes, mix_notes, kept):
    """A strummed chord the separator took for a voice passes the voice check, and the stem
    then gives a note or two: the mixture is read as well and the sheet with more notes kept."""
    _fake_separation(monkeypatch, peaks=7.5, voice_db=-3.0)
    calls = []

    def fake_transcribe(path, **kw):
        calls.append(Path(path).name)
        n = stem_notes if Path(path).name == "vocals.wav" else mix_notes
        if n == 0:
            raise LowConfidenceError("nothing")
        return _result(n)

    monkeypatch.setattr("app.jobs.queue.transcribe", fake_transcribe)
    queue = JobQueue(workers=1)
    try:
        audio = _temp_audio()
        job = _await_status(queue, queue.submit(audio, mode="melody", key=None, tempo=None, separate=True),
                            STATUS_DONE)
        assert calls == (["vocals.wav"] if stem_notes >= 4 else ["vocals.wav", audio.name])
        assert job.result.separated is (kept == "stem")
        assert len(job.result.notes) == (stem_notes if kept == "stem" else mix_notes)
    finally:
        queue.shutdown(wait=True)


def test_the_accompaniment_check_tells_a_band_from_a_voice(tmp_path):
    """The real check on two synthetic clips: a hummed line (one harmonic series) and the
    same line over a bass and a sustained triad."""
    import numpy as np
    import soundfile as sf

    from app.pipeline import separate

    sr = 22_050
    t = np.arange(int(4.0 * sr)) / sr

    def tone(f0, n: int = 8) -> np.ndarray:
        phase = 2 * np.pi * np.cumsum(np.broadcast_to(f0, t.shape)) / sr
        return sum(np.sin(k * phase) / k for k in range(1, n + 1))

    voice = tone(261.6 * (1 + 0.004 * np.sin(2 * np.pi * 5.5 * t)))
    band = voice + 0.8 * tone(65.4) + 0.5 * (tone(196.0) + tone(246.9) + tone(293.7))
    sf.write(tmp_path / "voice.wav", 0.2 * voice / np.max(np.abs(voice)), sr)
    sf.write(tmp_path / "band.wav", 0.2 * band / np.max(np.abs(band)), sr)
    assert not separate.has_accompaniment(tmp_path / "voice.wav")
    assert separate.has_accompaniment(tmp_path / "band.wav")


def test_a_waiting_job_says_so_and_knows_its_place_in_line(monkeypatch):
    """One worker, three jobs: the first runs, the others wait as ``queued`` with their place
    counted from the heap, and a Pro job that jumps the line moves the others back."""
    gate = threading.Event()

    def _slow(*a, **k):
        gate.wait(10)
        return _result()

    monkeypatch.setattr("app.jobs.queue.transcribe", _slow)
    queue = JobQueue(workers=1)
    try:
        first = queue.submit(_temp_audio(), mode="melody", key=None, tempo=None)
        _await_status(queue, first, STATUS_PROCESSING)
        second = queue.submit(_temp_audio(), mode="melody", key=None, tempo=None)
        third = queue.submit(_temp_audio(), mode="melody", key=None, tempo=None)
        assert queue.get(first).stage == STAGE_TRANSCRIBING and queue.queue_position(first) is None
        assert queue.get(second).stage == STAGE_QUEUED and queue.queue_position(second) == 0
        assert queue.get(third).stage == STAGE_QUEUED and queue.queue_position(third) == 1
        pro = queue.submit(_temp_audio(), mode="melody", key=None, tempo=None, priority=PRIORITY_HIGH)
        assert queue.queue_position(pro) == 0
        assert queue.queue_position(second) == 1 and queue.queue_position(third) == 2
        assert queue.queue_position("nosuchjob") is None
        gate.set()
        for jid in (first, pro, second, third):
            job = _await_status(queue, jid, STATUS_DONE)
            assert job.stage is None and queue.queue_position(jid) is None
    finally:
        gate.set()
        queue.shutdown(wait=True)


def test_a_visitors_preview_waits_behind_every_accounts_job(monkeypatch):
    """Submitted first, a preview still starts after the free account's job and the Pro one that came
    after it: a wave of visitors never makes a signed-in user wait."""
    gate = threading.Event()
    started: list[str] = []

    def work(audio_path, **_kw):
        started.append(audio_path.name.split("-")[-1].split(".")[0])
        if started == ["running"]:
            gate.wait(5.0)
        return _result()

    def audio(name: str) -> Path:
        fd, path = tempfile.mkstemp(prefix="nf_queue_", suffix=f"-{name}.wav")
        os.close(fd)
        return Path(path)

    monkeypatch.setattr("app.jobs.queue.transcribe", work)
    queue = JobQueue(workers=1, pro_lane_workers=0)
    try:
        first = queue.submit(audio("running"), mode="melody", key=None, tempo=None)
        _await_status(queue, first, STATUS_PROCESSING)
        preview = queue.submit(audio("preview"), mode="melody", key=None, tempo=None, priority=PRIORITY_PREVIEW)
        free = queue.submit(audio("free"), mode="melody", key=None, tempo=None)
        pro = queue.submit(audio("pro"), mode="melody", key=None, tempo=None, priority=PRIORITY_HIGH)
        # The visitor is told its place: both accounts' jobs are ahead of it.
        assert (queue.queue_position(pro), queue.queue_position(free), queue.queue_position(preview)) == (0, 1, 2)
        gate.set()
        for jid in (pro, free, preview):
            _await_status(queue, jid, STATUS_DONE)
        assert started == ["running", "pro", "free", "preview"]
    finally:
        gate.set()
        queue.shutdown(wait=True)


@pytest.mark.parametrize("priority, rank", [(PRIORITY_HIGH, 0), ("normal", 1), ("locked", 2), ("preview", 3), ("studio", 4)])
def test_a_song_waits_for_the_separation_in_its_own_lane(monkeypatch, priority, rank):
    from app.pipeline import separate

    seen = []
    monkeypatch.setattr(separate, "available", lambda: True)

    def killed(wav, out, progress=lambda f: None, backing_path=None):
        seen.append(separate._rank.get())
        raise MemoryError("vocal separation ran out of memory")  # the kernel took the child

    monkeypatch.setattr(separate, "separate_file", killed)
    monkeypatch.setattr("app.jobs.queue.transcribe", lambda path, **kw: _result())
    queue = JobQueue(workers=1)
    try:
        jid = queue.submit(_temp_audio(), mode="melody", key=None, tempo=None, separate=True, priority=priority)
        job = _await_status(queue, jid, STATUS_DONE)
        assert seen == [rank] and job.result.separated is False  # and the worker read the mixture
        assert separate._rank.get() == separate.RANK_NORMAL
    finally:
        queue.shutdown(wait=True)


def test_the_last_log_line_of_a_job_says_where_its_time_went(monkeypatch, caplog):
    from app.pipeline import separate

    monkeypatch.setattr(separate, "available", lambda: True)
    monkeypatch.setattr(separate, "accompaniment", lambda path: 0.0)

    def fake_separate_file(wav, out, progress=lambda f: None, backing_path=None):
        raise separate.SeparationFailed("no stem")

    def fake_transcribe(path, **kw):
        for mark in (0.05, 0.15, 0.45, 0.55, 0.65, 0.80, 0.95, 1.0):
            kw["progress"](mark)
        return _result()

    monkeypatch.setattr(separate, "separate_file", fake_separate_file)
    monkeypatch.setattr("app.jobs.queue.transcribe", fake_transcribe)
    queue = JobQueue(workers=1)
    try:
        with caplog.at_level("INFO", logger="app.jobs.queue"):
            jid = queue.submit(_temp_audio(), mode="melody", key=None, tempo=None, separate=True,
                               correlation_id="req-7")
            job = _await_status(queue, jid, STATUS_DONE)
            done = _await_record(caplog, "DONE")
        names = [part.split("=")[0] for part in done.getMessage().split() if part.endswith("s") and "=" in part]
        assert names == ["wait", "band_check", "separation", "decode", "pitch_notes", "tempo_key", "harmony_engrave",
                         "total"]
        assert done.getMessage().endswith("correlationId=req-7") and job.progress == 1.0
    finally:
        queue.shutdown(wait=True)


def test_a_separation_that_could_not_deliver_falls_back_to_the_mixture(monkeypatch, caplog):
    """The child process died or gave up: the job still finishes, read from the mix, and says so."""
    import logging

    from app.pipeline import separate

    calls = []
    monkeypatch.setattr(separate, "available", lambda: True)
    monkeypatch.setattr(separate, "accompaniment", lambda path: 0.0)

    def gives_up(wav, out, progress=lambda f: None, backing_path=None):
        raise separate.SeparationFailed("vocal separation gave up after 2700s")

    monkeypatch.setattr(separate, "separate_file", gives_up)
    monkeypatch.setattr("app.jobs.queue.transcribe",
                        lambda path, **kw: calls.append(Path(path).name) or _result())
    queue = JobQueue(workers=1)
    try:
        with caplog.at_level(logging.WARNING):
            jid = queue.submit(_temp_audio(), mode="melody", key=None, tempo=None, separate=True)
            job = _await_status(queue, jid, STATUS_DONE)
        assert job.result is not None and job.result.separated is False
        assert calls and not calls[0].startswith("vocals")
        assert any("gave up" in r.getMessage() and "transcribing the mixture" in r.getMessage() for r in caplog.records)
    finally:
        queue.shutdown(wait=True)


# ── Words heard beside the notes (NF_LYRICS_OVERLAP) ──────────────────────────────────────────────


def _overlap_lyrics(monkeypatch, events: list, hear=None):
    """Whisper as a stand-in: available, on a machine of four CPUs, its hearing logged in ``events``."""
    from app.pipeline import lyrics

    heard = [lyrics.Line(0.1, 0.5, (lyrics.Word(0.1, 0.5, "baby", 0.9),))]

    def fake_hear(path, threads=None, started=None):
        events.append(("hear", Path(path).name, threads))
        if hear is not None:
            return hear(path)
        return heard

    monkeypatch.setattr(lyrics, "available", lambda: True)
    monkeypatch.setattr(lyrics, "hear", fake_hear)
    monkeypatch.setattr("app.cpus.available", lambda: 4)
    return heard


def test_the_words_are_heard_while_the_notes_are_read(monkeypatch):
    """The words need only the stem: Whisper starts on it before the notes are read, with the CPUs the reading
    leaves, and its words are laid under the notes once both are in, exactly as they were after them."""
    import threading

    _fake_separation(monkeypatch, peaks=9.0, voice_db=-3.0)
    events: list = []
    began = threading.Event()

    def hear(path):
        began.set()
        return heard

    heard = _overlap_lyrics(monkeypatch, events, hear)
    monkeypatch.setenv("NF_WHISPER_THREADS", "4")

    def fake_transcribe(path, **kw):
        assert began.wait(5), "Whisper had not started when the notes were read"
        events.append(("transcribe", Path(path).name))
        return _result(8)

    monkeypatch.setattr("app.jobs.queue.transcribe", fake_transcribe)
    queue = JobQueue(workers=1)
    try:
        job = _await_status(queue, queue.submit(_temp_audio(), mode="melody", key=None, tempo=None, separate=True),
                            STATUS_DONE)
        assert events == [("hear", "vocals.wav", 3), ("transcribe", "vocals.wav")]
        assert job.result.words["lines"][0]["text"] == "baby" and job.result.words["source"] == "heard"
        assert "lyrics" in job.timings
    finally:
        queue.shutdown(wait=True)


def test_the_words_of_the_overlap_are_the_words_of_the_old_order(monkeypatch):
    """The same stem, the same notes: the words laid are the same whether Whisper listened beside the notes or after."""
    results = {}
    for overlap in ("1", "0"):
        _fake_separation(monkeypatch, peaks=9.0, voice_db=-3.0)
        events: list = []
        _overlap_lyrics(monkeypatch, events)
        monkeypatch.setenv("NF_LYRICS_OVERLAP", overlap)
        queue = JobQueue(workers=1)
        try:
            job = _await_status(queue, queue.submit(_temp_audio(), mode="melody", key=None, tempo=None, separate=True),
                                STATUS_DONE)
            results[overlap] = (job.result.words, events)
        finally:
            queue.shutdown(wait=True)
    assert results["1"][0] == results["0"][0] and results["1"][0] is not None
    assert results["1"][1] == [("hear", "vocals.wav", 3)] and results["0"][1] == [("hear", "vocals.wav", None)]


def test_a_stem_given_up_for_the_mixture_has_its_hearing_stopped_and_dropped(monkeypatch):
    """Too few notes from the stem and more from the mixture: the mixture's sheet is kept, and as in the old order it
    has no words; the hearing started beside the stem is stopped and what it heard thrown away."""
    from app.pipeline import lyrics

    _fake_separation(monkeypatch, peaks=9.0, voice_db=-3.0)
    events: list = []
    _overlap_lyrics(monkeypatch, events)
    stopped = []
    real_stop = lyrics.Hearing.stop
    monkeypatch.setattr(lyrics.Hearing, "stop", lambda self: stopped.append(True) or real_stop(self))
    monkeypatch.setattr("app.jobs.queue.transcribe",
                        lambda path, **kw: _result(1 if Path(path).name == "vocals.wav" else 20))
    queue = JobQueue(workers=1)
    try:
        job = _await_status(queue, queue.submit(_temp_audio(), mode="melody", key=None, tempo=None, separate=True),
                            STATUS_DONE)
        assert job.result.separated is False and job.result.words is None and len(job.result.notes) == 20
        assert stopped and "lyrics" not in job.timings
    finally:
        queue.shutdown(wait=True)


def test_a_hearing_that_fails_leaves_the_sheet_without_words(monkeypatch):
    _fake_separation(monkeypatch, peaks=9.0, voice_db=-3.0)

    def broken(path):
        raise RuntimeError("Whisper fell over")

    _overlap_lyrics(monkeypatch, [], broken)
    queue = JobQueue(workers=1)
    try:
        job = _await_status(queue, queue.submit(_temp_audio(), mode="melody", key=None, tempo=None, separate=True),
                            STATUS_DONE)
        assert job.result.separated is True and job.result.words is None and len(job.result.notes) == 8
    finally:
        queue.shutdown(wait=True)


def test_one_cpu_hears_the_words_after_the_notes(monkeypatch):
    """With one CPU the reading would only wait on Whisper: the words are heard after the notes, as before."""
    _fake_separation(monkeypatch, peaks=9.0, voice_db=-3.0)
    events: list = []
    _overlap_lyrics(monkeypatch, events)
    monkeypatch.setattr("app.cpus.available", lambda: 1)
    monkeypatch.setattr("app.jobs.queue.transcribe",
                        lambda path, **kw: events.append(("transcribe", Path(path).name)) or _result(8))
    queue = JobQueue(workers=1)
    try:
        job = _await_status(queue, queue.submit(_temp_audio(), mode="melody", key=None, tempo=None, separate=True),
                            STATUS_DONE)
        assert events == [("transcribe", "vocals.wav"), ("hear", "vocals.wav", None)]
        assert job.result.words is not None
    finally:
        queue.shutdown(wait=True)


def test_a_hearing_stopped_before_its_child_starts_kills_it_at_once(tmp_path, monkeypatch):
    """``Hearing.stop`` racing the child's start: the child it is handed afterwards is killed on the spot."""
    import threading

    from app.pipeline import lyrics

    gate = threading.Event()
    killed = []

    class Proc:
        def kill(self):
            killed.append(True)

    def fake_hear(path, threads=None, started=None):
        gate.wait(5)
        started(Proc())
        return [lyrics.Line(0.0, 1.0, (lyrics.Word(0.0, 1.0, "late", 0.9),))]

    monkeypatch.setattr(lyrics, "hear", fake_hear)
    hearing = lyrics.Hearing(tmp_path / "v.wav", threads=2)
    threading.Timer(0.1, gate.set).start()
    hearing.stop()
    assert killed == [True] and hearing.lines() == []
