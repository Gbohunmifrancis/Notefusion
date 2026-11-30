"""The API's tuned settings: only known names, clamped, applied to one job and no other."""

import json
import threading

from app.pipeline import transcriber, tuning


def test_clean_keeps_known_names_clamped_and_drops_the_rest():
    raw = json.dumps({"key_ask_below": 0.99, "triple_lift": 1.1, "unknown": 3, "nan": float("nan")})
    assert tuning.clean(raw) == {"key_ask_below": 0.75, "triple_lift": 1.1}
    assert tuning.clean({"key_ask_below": -1, "triple_lift": "1.3"}) == {"key_ask_below": 0.35}
    assert tuning.clean("not json") == {} and tuning.clean(None) == {} and tuning.clean([1]) == {}
    assert tuning.clean({"key_ask_below": True}) == {}


def test_a_job_reads_its_own_settings_and_the_constants_otherwise():
    assert tuning.value("key_ask_below", transcriber.KEY_ALTERNATIVES_BELOW) == 0.5
    with tuning.applied({"key_ask_below": 0.6}):
        assert tuning.value("key_ask_below", transcriber.KEY_ALTERNATIVES_BELOW) == 0.6
        assert tuning.value("triple_lift", transcriber.TRIPLE_LIFT) == 1.05
    assert tuning.value("key_ask_below", 0.5) == 0.5


def test_a_bound_job_body_runs_under_its_settings_on_another_thread():
    seen = []
    body = tuning.bound({"triple_lift": 1.3}, lambda: seen.append(tuning.value("triple_lift", 1.2)))
    t = threading.Thread(target=body)
    t.start()
    t.join()
    assert seen == [1.3]
    assert tuning.bound(None, body) is body or tuning.bound({}, body) is body


def test_the_meter_choice_follows_the_tuned_lift():
    # A waltz-like line: a held note then a short one, three beats a bar, eight bars.
    starts, durs, t = [], [], 0.0
    for _ in range(8):
        for d in (2.0, 1.0):
            starts.append(t)
            durs.append(d)
            t += d
    triple = 3.0 * transcriber._downbeat_share(starts, durs, 3)
    quadruple = 4.0 * transcriber._downbeat_share(starts, durs, 4)
    ratio = triple / quadruple
    low, high = tuning.LIMITS["triple_lift"]
    assert low < ratio, "the pattern must sit inside the tunable range"
    with tuning.applied({"triple_lift": max(low, ratio - 0.04)}):
        assert transcriber._meter_and_pickup(starts, durs, None)[0] == "3/4"
    if ratio + 0.04 <= high:
        with tuning.applied({"triple_lift": ratio + 0.04}):
            assert transcriber._meter_and_pickup(starts, durs, None)[0] == "4/4"


def test_a_submitted_job_runs_under_its_tuning_and_a_restart_keeps_it(monkeypatch, tmp_path):
    import time

    from app.jobs import queue as queue_mod
    from app.jobs.journal import JobJournal
    from app.jobs.queue import STATUS_DONE, JobQueue
    from app.pipeline.transcriber import TranscriptionResult

    seen = []

    def transcribe(path, **kwargs):
        seen.append(tuning.value("key_ask_below", 0.5))
        return TranscriptionResult(key="C", key_confidence=1.0, tempo=120, time_signature="4/4", musicxml="<score/>",
                                   midi_base64="bWk=", notes=[], solfa_lines=[], overall_confidence=1.0)

    monkeypatch.setattr(queue_mod, "transcribe", transcribe)
    monkeypatch.setattr(queue_mod, "_sounds_like_a_song", lambda *a: queue_mod.BAND_NONE)
    journal = JobJournal(tmp_path / "journal")
    audio = journal.dir / "cccc.wav"
    audio.write_bytes(b"RIFF")
    journal.write("cccc", {"id": "cccc", "kind": "upload", "created": 1.0, "attempts": 0, "priority": "normal",
                           "correlation_id": None, "callback_url": None, "audio": str(audio), "mode": "melody",
                           "key": None, "tempo": None, "time_signature": None, "song_seconds": None, "separate": False,
                           "audio_preview": False, "harmony": False, "keyboard_transpose": 0,
                           "tuning": {"key_ask_below": 0.62}})
    queue = JobQueue(workers=1, pro_lane_workers=0, job_dir=str(journal.dir))
    try:
        assert queue.recover() == 1
        clip = tmp_path / "new.wav"
        clip.write_bytes(b"RIFF")
        fresh = queue.submit(clip, mode="melody", key=None, tempo=None, tuning={"key_ask_below": 0.41})
        plain_clip = tmp_path / "plain.wav"
        plain_clip.write_bytes(b"RIFF")
        plain = queue.submit(plain_clip, mode="melody", key=None, tempo=None)
        deadline = time.monotonic() + 5
        while time.monotonic() < deadline and any(
                (queue.get(j) is None or queue.get(j).status != STATUS_DONE) for j in ("cccc", fresh, plain)):
            time.sleep(0.02)
        assert seen == [0.62, 0.41, 0.5]
    finally:
        queue.shutdown(wait=True, timeout=2)
