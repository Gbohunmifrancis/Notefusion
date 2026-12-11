"""Words we already know (a written song, sung by a model that reports each word's time): the worker lays them
under the notes without Whisper or LRCLIB (``lyrics.from_known``, the submit's ``known_words``)."""
from __future__ import annotations

import json
from dataclasses import dataclass
from io import BytesIO

import numpy as np
import pytest

from app.pipeline import lyrics
from tests.test_lyrics import clients_syllabify


def w(word, a, b):
    return {"word": word, "start_ms": a, "end_ms": b}


def texts(lines):
    return [" ".join(x.text for x in l.words) for l in lines]


def test_gaps_of_1_2_seconds_or_more_start_a_new_line():
    lines = lyrics.from_known([w("Love", 0, 400), w("is", 450, 700), w("here", 800, 1200),
                               w("Sing", 2400, 2800), w("on", 2900, 3300)])
    assert texts(lines) == ["Love is here", "Sing on"]  # 1200 ms gap exactly
    assert (lines[0].start, lines[0].end) == (0.0, 1.2)
    assert lines[1].words[0].start == 2.4
    # a gap just under it stays one line
    assert len(lyrics.from_known([w("a", 0, 400), w("b", 1599, 1900)])) == 1


def test_section_tags_and_punctuation_never_become_words():
    lines = lyrics.from_known([w("[Verse]", 0, 10), w("Love,", 500, 900), w("is", 950, 1100),
                               w("[Chorus]", 1150, 1160), w("here!", 1200, 1500), w("[Verse", 1600, 1610),
                               w("2]", 1620, 1630), w("Sing", 1700, 2000), w("--", 2050, 2100), w("don't", 2100, 2400)])
    flat = [x.text for l in lines for x in l.words]
    assert flat == ["Love", "is", "here", "Sing", "don't"]
    assert all("[" not in t and "]" not in t for t in flat)
    # a tag ends the line it follows
    assert texts(lines) == ["Love is", "here", "Sing don't"]


def test_empty_and_junk_entries_give_no_lines():
    assert lyrics.from_known([]) == []
    assert lyrics.from_known([w("[Intro]", 0, 100), w("...", 200, 300)]) == []


@dataclass
class _Note:
    start_beat: float


@dataclass
class _Result:
    notes: list
    tempo: int = 120
    beat_origin_sec: float = 0.0
    beat_times_sec: list | None = None


def test_build_on_known_lines_has_one_underlay_entry_a_note():
    lines = lyrics.from_known([w("[Verse]", 0, 10), w("Father", 950, 1700), w("forgive", 1750, 2500), w("me", 2950, 3900)])
    result = _Result(notes=[_Note(b) for b in (2.0, 2.8, 3.6, 4.4, 6.0, 7.0)])  # seconds = beat / 2
    out = lyrics.build(lines, result, None, source="written")
    assert out["source"] == "written"
    assert clients_syllabify(out["underlay"]) == ["Fa-", "ther", "for-", "give", "me", "_"]
    assert len(clients_syllabify(out["underlay"])) == len(result.notes)


# ── the submit ────────────────────────────────────────────────────────────────────────────────────


def _post(client, known_words):
    import soundfile as sf

    wav = BytesIO()
    sf.write(wav, 0.1 * np.sin(np.linspace(0, 2000, 22050)), 22050, format="WAV")
    files = {"audio": ("clip.wav", BytesIO(wav.getvalue()), "audio/wav")}
    data = {} if known_words is None else {"known_words": known_words}
    return client.post("/v1/transcribe", files=files, data=data)


def test_the_route_refuses_bad_known_words_with_422_and_passes_good_ones_on(monkeypatch):
    from fastapi.testclient import TestClient

    from app.jobs import queue as queue_mod
    from app.main import app

    seen = []

    def fake_submit(self, audio_path, *a, **kw):
        seen.append(kw.get("known_words"))
        audio_path.unlink(missing_ok=True)
        return "job-1"

    monkeypatch.setattr(queue_mod.JobQueue, "submit", fake_submit)
    too_many = json.dumps([w("la", i, i + 1) for i in range(2001)])
    bad = ["{not json", "{}", json.dumps(["la"]), json.dumps([{"word": "la"}]),
           json.dumps([{"word": 5, "start_ms": 0, "end_ms": 1}]),
           json.dumps([{"word": "la", "start_ms": "0", "end_ms": 1}]),
           json.dumps([w("la", 500, 100)]), too_many]
    with TestClient(app) as client:
        for payload in bad:
            assert _post(client, payload).status_code == 422, payload[:40]
        assert seen == []
        good = [w("la", 0, 300)] * 2000
        assert _post(client, json.dumps(good)).status_code == 202
        assert _post(client, "[]").status_code == 202
        assert _post(client, None).status_code == 202
    assert seen == [good, None, None]


def test_known_words_are_journaled_and_restored(monkeypatch, tmp_path):
    import threading

    from app.jobs import queue as queue_mod
    from app.jobs.journal import JobJournal
    from app.jobs.queue import JobQueue

    gate = threading.Event()
    monkeypatch.setattr(queue_mod, "transcribe", lambda path, **kw: gate.wait(5))
    monkeypatch.setattr(queue_mod, "_sounds_like_a_song", lambda *a: queue_mod.BAND_NONE)
    words = [w("la", 0, 300)]
    audio = tmp_path / "a.wav"
    audio.write_bytes(b"RIFF")
    first = JobQueue(workers=1, pro_lane_workers=0, job_dir=str(tmp_path / "journal"))
    try:
        jid = first.submit(audio, "melody", None, None, known_words=words)
        record = json.loads((tmp_path / "journal" / f"{jid}.json").read_text())
        assert record["known_words"] == words
        assert first.get(jid).known_words == words
    finally:
        gate.set()
        first.shutdown(wait=True, timeout=2)
    journal = JobJournal(tmp_path / "journal2")
    kept = journal.dir / "bbbb.wav"
    kept.write_bytes(b"RIFF")
    journal.write("bbbb", {**{k: v for k, v in record.items() if k != "audio"}, "id": "bbbb", "audio": str(kept), "attempts": 1})
    gate.clear()
    second = JobQueue(workers=1, pro_lane_workers=0, job_dir=str(tmp_path / "journal2"))
    try:
        assert second.recover() == 1
        assert second.get("bbbb").known_words == words
    finally:
        gate.set()
        second.shutdown(wait=True, timeout=2)


def test_a_voice_alone_job_with_known_words_still_says_written(monkeypatch, tmp_path):
    import time

    from app.jobs import queue as queue_mod
    from app.jobs.queue import JobQueue
    from tests.test_free_part import _result

    base = _result(with_words=False)
    monkeypatch.setattr(queue_mod, "transcribe", lambda path, **kw: _result(with_words=False))
    monkeypatch.setattr(queue_mod, "_sounds_like_a_song", lambda *a: queue_mod.BAND_NONE)
    monkeypatch.setattr(lyrics, "hear", lambda *a, **k: (_ for _ in ()).throw(AssertionError("Whisper")))
    audio = tmp_path / "a.wav"
    audio.write_bytes(b"RIFF")
    q = JobQueue(workers=1, pro_lane_workers=0)
    try:
        jid = q.submit(audio, "melody", None, None, known_words=[w("Father", 0, 700), w("forgive", 800, 1500)])
        deadline = time.monotonic() + 5
        while q.get(jid).status != "done" and time.monotonic() < deadline:
            time.sleep(0.02)
        job = q.get(jid)
        assert job.status == "done", job.error
        assert not job.result.separated
        assert job.result.words["source"] == "written"
        assert [l["text"] for l in job.result.words["lines"]] == ["Father forgive"]
    finally:
        q.shutdown(wait=True, timeout=2)


def test_a_written_song_is_read_with_its_word_starts_and_another_job_without(monkeypatch, tmp_path):
    # The note segmenter is told when each word starts, so "ye ye" held on one pitch is two notes, not one long one.
    import time

    from app.jobs import queue as queue_mod
    from app.jobs.queue import JobQueue
    from app.pipeline import vocal
    from tests.test_free_part import _result

    seen = []

    def transcribe(path, **kw):
        seen.append(vocal._word_starts.get())
        return _result(with_words=False)

    monkeypatch.setattr(queue_mod, "transcribe", transcribe)
    monkeypatch.setattr(queue_mod, "_sounds_like_a_song", lambda *a: queue_mod.BAND_NONE)
    monkeypatch.setattr(lyrics, "available", lambda: False)
    audio = tmp_path / "a.wav"
    audio.write_bytes(b"RIFF")
    q = JobQueue(workers=1, pro_lane_workers=0)
    try:
        jobs = [q.submit(audio, "melody", None, None,
                         known_words=[w("[Chorus]", 0, 10), w("ye", 500, 800), w("ye,", 800, 1300)]),
                q.submit(audio, "melody", None, None)]
        deadline = time.monotonic() + 5
        while any(q.get(j).status != "done" for j in jobs) and time.monotonic() < deadline:
            time.sleep(0.02)
        assert all(q.get(j).status == "done" for j in jobs)
    finally:
        q.shutdown(wait=True, timeout=2)
    assert seen == [(0.5, 0.8), ()]
    assert vocal._word_starts.get() == ()


def test_known_words_skip_whisper_and_lrclib_and_say_written(monkeypatch):
    from app.jobs import queue as queue_mod
    from app.jobs.queue import Job

    def forbidden(*a, **k):
        raise AssertionError("Whisper or LRCLIB was asked")

    monkeypatch.setattr(queue_mod, "_start_hearing", forbidden)
    monkeypatch.setattr(lyrics, "hear", forbidden)
    monkeypatch.setattr(lyrics, "published_or_heard", forbidden)
    monkeypatch.setattr(lyrics, "available", lambda: False)  # Whisper is not even installed
    job = Job(id="abcdef123456")
    job.known_words = [w("Father", 950, 1700), w("forgive", 1750, 2500), w("me", 2950, 3900)]
    result = _Result(notes=[_Note(b) for b in (2.0, 2.8, 3.6, 4.4, 6.0, 7.0)])
    result.singing = None
    result.musicxml = None
    result.key_alternatives = None
    queue_mod._hear_words(job, None, result)
    assert result.words["source"] == "written"
    assert clients_syllabify(result.words["underlay"]) == ["Fa-", "ther", "for-", "give", "me", "_"]


def test_a_songs_heard_words_are_offered_to_the_notes_unless_switched_off(monkeypatch):
    from app.jobs import queue as queue_mod

    class Hearing:
        def lines(self):
            return [lyrics.Line(0.5, 1.3, (lyrics.Word(0.5, 0.8, "ye", 0.9), lyrics.Word(0.8, 1.3, "ye", 0.9)))]

    monkeypatch.setenv("NF_SONG_HEARD_CUTS", "1")
    assert queue_mod._heard_starts(None) is None
    assert queue_mod._heard_starts(Hearing())() == [0.5, 0.8]
    monkeypatch.setenv("NF_SONG_HEARD_CUTS", "0")
    assert queue_mod._heard_starts(Hearing()) is None
