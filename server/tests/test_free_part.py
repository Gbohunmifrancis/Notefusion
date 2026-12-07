"""``free_part.cut``: a finished sheet cut to the notes that start in its first seconds, with its own solfa lines,
staff, words and chords made from the kept notes by the engine's own renderers (never a relabelling)."""

import dataclasses
import xml.etree.ElementTree as ET

from app.pipeline import chords as chord_module
from app.pipeline import free_part, lyrics, solfa_render
from app.pipeline.transcriber import TranscribedNote, TranscriptionResult, _tied_over_bar_lines, export_musicxml

SYLLABLES = ["d", "r", "m", "f", "s", "l", "t"]


def _score_xml(notes: list[TranscribedNote]) -> str:
    from music21 import meter, note as m21note, stream

    part = stream.Part()
    part.insert(0, meter.TimeSignature("4/4"))
    for n in notes:
        part.insert(n.start_beat, m21note.Note(n.pitch_midi, quarterLength=n.dur_beats))
    return export_musicxml(_tied_over_bar_lines(part.makeMeasures()))


def _result(count: int = 88, origin: float = 2.0, beat_times: list[float] | None = None, with_words: bool = True,
            with_chords: bool = True) -> TranscriptionResult:
    """``count`` quarter notes at 60 BPM, beat b heard at ``origin`` + b seconds (a 90 s take for 88)."""
    notes = [TranscribedNote(60 + (i % 7), float(i), 1.0, i % 7 + 1, SYLLABLES[i % 7], "", 0.9) for i in range(count)]
    xml = _score_xml(notes)
    words = None
    if with_words:
        underlay = " ".join(["la-la"] * (count // 2))
        words = {"underlay": underlay,
                 "lines": [{"start": 3.0, "end": 20.0, "text": "la la", "kind": "sung"},
                           {"start": 40.0, "end": 60.0, "text": "secret words", "kind": "sung"}],
                 "unheard": [{"start": 25.0, "end": 50.0}], "source": "heard"}
        xml = lyrics.attach_to_musicxml(xml, underlay)
    spans = None
    if with_chords:
        spans = [chord_module.Chord(float(b), 4.0, 0, "maj", None, "C", "d") for b in range(0, count, 4)]
        xml = chord_module.add_harmony(xml, spans)
    return TranscriptionResult(
        key="C major", key_confidence=1.0, tempo=60, time_signature="4/4", musicxml=xml, midi_base64="bWk=",
        notes=notes, solfa_lines=solfa_render.render_lines(notes, "Doh is C", time_signature="4/4"),
        overall_confidence=0.9, beat_origin_sec=origin, beat_times_sec=beat_times, chords=spans,
        words=words, song_duration_sec=90.0)


def _heads(musicxml: str) -> list:
    root = ET.fromstring(musicxml[musicxml.index("<score-partwise"):])
    return [n for m in root.find("part").findall("measure") for n in m.findall("note")
            if n.find("rest") is None and not any(t.get("type") == "stop" for t in n.findall("tie"))]


def test_cut_keeps_only_notes_starting_before_the_cut():
    result = _result()
    part = free_part.cut(result, 30.0)
    # beat b is heard at 2 + b seconds: beats 0..27 start before 30 s
    assert [n["start_beat"] for n in part["notes"]] == [float(b) for b in range(28)]
    assert part["seconds"] == 30.0


def test_cut_reads_the_beat_map_when_there_is_one():
    # The recording's beats run at 0.5 s: beats 0..59 are heard before 30 s
    times = [0.5 * i for i in range(100)]
    result = _result(beat_times=times, origin=99.0)  # the origin must be ignored once a map is there
    part = free_part.cut(result, 30.0)
    assert len(part["notes"]) == 60


def test_cut_relabels_nothing():
    result = _result()
    part = free_part.cut(result, 30.0)
    assert part["notes"] == [dataclasses.asdict(n) for n in result.notes[:28]]


def test_cut_solfa_lines_and_staff_match_the_kept_notes():
    result = _result()
    part = free_part.cut(result, 30.0)
    kept = result.notes[:28]
    assert part["solfa_lines"] == solfa_render.render_lines(kept, "Doh is C", time_signature="4/4")
    assert part["solfa_lines"][0] == result.solfa_lines[0]
    assert len(_heads(part["musicxml"])) == len(kept)
    # a whole staff that is not the cut one would be 88
    assert len(_heads(result.musicxml)) == 88


def _bars(musicxml: str) -> list[int]:
    """Each bar's length in quarter notes, from its notes' durations."""
    root = ET.fromstring(musicxml[musicxml.index("<score-partwise"):])
    part = root.find("part")
    divisions = int(part.find("measure/attributes/divisions").text)
    return [sum(int(n.find("duration").text) for n in m.findall("note") if n.find("chord") is None) / divisions
            for m in part.findall("measure")]


def test_cut_staff_keeps_its_bars_whole_and_carries_the_words():
    part = free_part.cut(_result(), 30.0)
    assert _bars(part["musicxml"]) == [4.0] * 7  # 28 quarter notes in 4/4
    assert any(n.find("lyric") is not None for n in _heads(part["musicxml"]))
    # cut mid-bar (27 notes): the last bar is filled out with a rest, not left short
    assert _bars(free_part.cut(_result(), 28.5)["musicxml"]) == [4.0] * 7


def test_cut_staff_ends_a_note_tied_over_the_bar_line_with_its_tie():
    from music21 import meter, note as m21note, stream

    # a note that starts at beat 3 and is held two beats runs over the bar line: two heads, one note
    notes = [TranscribedNote(60, 0.0, 1.0, 1, "d", "", 1.0), TranscribedNote(62, 3.0, 2.0, 2, "r", "", 1.0),
             TranscribedNote(64, 5.0, 1.0, 3, "m", "", 1.0)]
    part = stream.Part()
    part.insert(0, meter.TimeSignature("4/4"))
    for n in notes:
        part.insert(n.start_beat, m21note.Note(n.pitch_midi, quarterLength=n.dur_beats))
    xml = export_musicxml(_tied_over_bar_lines(part.makeMeasures()))
    result = TranscriptionResult(
        key="C major", key_confidence=1.0, tempo=60, time_signature="4/4", musicxml=xml, midi_base64="",
        notes=notes, solfa_lines=solfa_render.render_lines(notes, "Doh is C"), overall_confidence=1.0, beat_origin_sec=0.0)
    cut = free_part.cut(result, 4.0)  # beats 0 and 3 start before 4 s; beat 5 does not
    assert [n["start_beat"] for n in cut["notes"]] == [0.0, 3.0]
    all_notes = [n for m in ET.fromstring(cut["musicxml"][cut["musicxml"].index("<score-partwise"):])
                 .find("part").findall("measure") for n in m.findall("note") if n.find("rest") is None]
    assert len(all_notes) == 3  # d, r, and r's tied-on half in the next bar; not m


def test_cut_words_underlay_has_one_entry_per_kept_note():
    result = _result()
    part = free_part.cut(result, 30.0)
    words = part["words"]
    assert len(lyrics.per_note_syllables(words["underlay"])) == 28
    assert lyrics.per_note_syllables(words["underlay"]) == lyrics.per_note_syllables(result.words["underlay"])[:28]
    assert [l["text"] for l in words["lines"]] == ["la la"]  # the line starting at 40 s is the paid part
    assert words["unheard"] == [{"start": 25.0, "end": 30.0}]
    assert words["source"] == "heard"


def test_cut_words_underlay_keeps_holds_and_closes_a_word_it_cuts():
    result = _result(count=8, with_chords=False)
    result.words = {"underlay": "_ a-maz_-ing grace", "lines": [], "unheard": [], "source": "heard"}
    # entries: "", _, a-, maz-, _, ing, grace  -> 7 notes (8 would need one more)
    result.notes = result.notes[:7]
    for count, expected in ((3, "_ a"), (4, "_ a-maz"), (5, "_ a-maz_"), (6, "_ a-maz_-ing"), (7, "_ a-maz_-ing grace")):
        part = free_part.cut(result, float(count) + 2.0 - 0.5)  # origin 2.0: note i heard at 2 + i
        assert part["words"]["underlay"] == expected, count


def test_cut_chords_end_at_the_cut():
    part = free_part.cut(_result(), 30.0)
    chords = part["chords"]
    assert chords[-1]["start_beat"] == 24.0 and chords[-1]["dur_beats"] == 4.0
    assert all(c["start_beat"] + c["dur_beats"] <= 28.0 + 1e-9 for c in chords)
    assert len(chords) == 7
    cut_short = free_part.cut(_result(), 27.0)  # last kept note is beat 24: its end, beat 25, is where chords stop
    assert cut_short["chords"][-1]["start_beat"] == 24.0 and cut_short["chords"][-1]["dur_beats"] == 1.0
    harmony = ET.fromstring(part["musicxml"][part["musicxml"].index("<score-partwise"):]).findall(".//harmony")
    assert len(harmony) == 7


def test_cut_of_a_take_shorter_than_the_cut_is_the_whole_take():
    result = _result(count=20, origin=0.0)
    result.song_duration_sec = 0.0
    part = free_part.cut(result, 30.0)
    assert part["hidden_seconds"] == 0
    assert len(part["notes"]) == 20
    assert part["solfa_lines"] == result.solfa_lines


def test_hidden_seconds_is_what_the_cut_leaves_out():
    part = free_part.cut(_result(), 30.0)
    assert part["hidden_seconds"] == 60.0  # a 90 s take


def test_cut_is_none_when_nothing_starts_before_it_or_there_are_no_notes():
    assert free_part.cut(_result(origin=40.0), 30.0) is None
    empty = _result(count=0, with_words=False, with_chords=False)
    empty.notes, empty.musicxml = [], "<score/>"
    assert free_part.cut(empty, 30.0) is None


def test_cut_staff_is_blank_rather_than_whole_when_the_staff_cannot_be_matched_to_the_notes():
    result = _result()
    result.notes = result.notes[:50]  # the staff has 88 heads
    assert free_part.cut(result, 30.0)["musicxml"] == ""


# ── Through the queue, the journal and the wire ─────────────────────────────────────────────────────────────


def _wait_done(client, job_id: str) -> dict:
    import time

    deadline = time.monotonic() + 10
    while time.monotonic() < deadline:
        body = client.get(f"/v1/jobs/{job_id}").json()
        if body["status"] == "done":
            return body
        time.sleep(0.05)
    raise AssertionError("job did not finish")


def test_a_submit_that_asks_for_the_free_part_gets_it_on_the_wire_and_one_that_does_not_gets_none(monkeypatch):
    from io import BytesIO

    import numpy as np
    import soundfile as sf
    from fastapi.testclient import TestClient

    from app.jobs import queue as queue_mod
    from app.main import app

    monkeypatch.setattr(queue_mod, "transcribe", lambda path, **kw: _result())
    monkeypatch.setattr(queue_mod, "_sounds_like_a_song", lambda *a: queue_mod.BAND_NONE)
    with TestClient(app) as client:
        wav = BytesIO()
        sf.write(wav, 0.1 * np.sin(np.linspace(0, 2000, 22050)), 22050, format="WAV")
        files = {"audio": ("clip.wav", BytesIO(wav.getvalue()), "audio/wav")}
        asked = client.post("/v1/transcribe", files=files, data={"free_part_seconds": "30", "priority": "locked"})
        assert asked.status_code == 202, asked.text
        part = _wait_done(client, asked.json()["jobId"])["result"]["freePart"]
        assert part["seconds"] == 30.0 and len(part["notes"]) == 28 and part["hiddenSeconds"] == 60.0
        assert part["solfaLines"][0] == "Doh is C" and part["words"]["underlay"] and part["chords"][0]["symbol"] == "C"
        plain = client.post("/v1/transcribe", files=files)
        assert "freePart" not in _wait_done(client, plain.json()["jobId"])["result"]
        for bad in ("0", "nan", "100000"):
            assert client.post("/v1/transcribe", files=files, data={"free_part_seconds": bad}).status_code == 422


def test_the_free_part_request_survives_a_restart_and_the_finished_part_is_journaled(monkeypatch, tmp_path):
    import json
    import threading

    from app.jobs import queue as queue_mod
    from app.jobs.journal import JobJournal
    from app.jobs.queue import JobQueue

    gate = threading.Event()

    def transcribe(path, **kw):
        gate.wait(5)
        return _result()

    monkeypatch.setattr(queue_mod, "transcribe", transcribe)
    monkeypatch.setattr(queue_mod, "_sounds_like_a_song", lambda *a: queue_mod.BAND_NONE)
    audio = tmp_path / "a.wav"
    audio.write_bytes(b"RIFF")
    first = JobQueue(workers=1, pro_lane_workers=0, job_dir=str(tmp_path / "journal"))
    try:
        jid = first.submit(audio, "melody", None, None, priority="locked", free_part_seconds=30.0)
        record = json.loads((tmp_path / "journal" / f"{jid}.json").read_text())
        assert record["free_part_seconds"] == 30.0 and record["priority"] == "locked"
    finally:
        gate.set()
        first.shutdown(wait=True, timeout=2)
    # a worker that went down while it ran this: the entry and its audio are what is left
    journal = JobJournal(tmp_path / "journal2")
    kept = journal.dir / "bbbb.wav"
    kept.write_bytes(b"RIFF")
    journal.write("bbbb", {**{k: v for k, v in record.items() if k != "audio"}, "id": "bbbb", "audio": str(kept), "attempts": 1})
    jid = "bbbb"
    gate.clear()
    second = JobQueue(workers=1, pro_lane_workers=0, job_dir=str(tmp_path / "journal2"))
    try:
        assert second.recover() == 1
        assert second.get(jid).free_part_seconds == 30.0
        gate.set()
        import time

        deadline = time.monotonic() + 5
        while second.get(jid).status != "done" and time.monotonic() < deadline:
            time.sleep(0.02)
        job = second.get(jid)
        assert job.status == "done" and len(job.result.free_part["notes"]) == 28
        entry = tmp_path / "journal2" / f"{jid}.json"
        deadline = time.monotonic() + 5  # the journal is written just after the status turns
        while "result" not in json.loads(entry.read_text()) and time.monotonic() < deadline:
            time.sleep(0.02)
        finished = json.loads(entry.read_text())
        assert len(finished["result"]["free_part"]["notes"]) == 28
        assert queue_mod._result_from_record(finished["result"]).free_part["seconds"] == 30.0
    finally:
        gate.set()
        second.shutdown(wait=True, timeout=2)
