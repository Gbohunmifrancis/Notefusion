"""The second reading of a song (``app.pipeline.sheetsage``): what is taken from SheetSage2's files, how a
runaway decode is told, how its child is run and stopped. No model is opened here: the child is a stand-in."""

from __future__ import annotations

import shutil
import sys
import threading
from pathlib import Path

import numpy as np
import pytest
import soundfile

from app.pipeline import sheetsage


def _folder(tmp_path: Path, **files: str) -> Path:
    folder = tmp_path / "reading"
    folder.mkdir()
    for name, text in files.items():
        (folder / f"{name}.lab").write_text(text, encoding="utf-8")
    return folder


SONG = dict(
    key="0.0\t120.0\tA:minor\n120.0\t170.0\tC:major\n",
    beat="0.5\t1\t4\t4\n1.0\t2\t4\t4\n1.5\t3\t4\t4\n2.0\t4\t4\t4\n2.5\t1\t4\t4\n3.0\t2\t4\t4\n",
    downbeat="0.5\n2.5\n",
    melody_vocal="1.0\t1.5\t69\n1.5\t2.0\t72\n",
    melody_instrumental="0.5\t1.0\t57\n",
    chord="0.5\t2.5\tA:min\n2.5\t4.5\tF:maj\n",
)


class TestParse:
    def test_a_song_that_moves_to_its_relative_key_keeps_its_doh(self, tmp_path):
        # A minor then C major: one doh (C) throughout, named by the key held longer.
        reading = sheetsage.parse(_folder(tmp_path, **SONG), seconds=170.0)
        assert reading.key == (9, "minor")
        assert reading.key_share == pytest.approx(1.0)

    def test_the_share_is_of_the_doh_held_longest(self, tmp_path):
        reading = sheetsage.parse(_folder(tmp_path, key="0\t120\tG:major\n120\t170\tA:major\n"), seconds=170.0)
        assert reading.key == (7, "major")
        assert reading.key_share == pytest.approx(120.0 / 170.0)

    def test_reads_beats_downbeats_and_the_commonest_meter(self, tmp_path):
        reading = sheetsage.parse(_folder(tmp_path, **SONG), seconds=170.0)
        assert reading.beats == (0.5, 1.0, 1.5, 2.0, 2.5, 3.0)
        assert reading.downbeats == (0.5, 2.5)
        assert reading.meter == "4/4"

    def test_reads_both_melodies_and_the_chords(self, tmp_path):
        reading = sheetsage.parse(_folder(tmp_path, **SONG), seconds=170.0)
        assert reading.vocal == ((1.0, 1.5, 69), (1.5, 2.0, 72))
        assert reading.instrumental == ((0.5, 1.0, 57),)
        assert reading.chords == ((0.5, 2.5, "A:min"), (2.5, 4.5, "F:maj"))

    def test_a_flat_key_and_a_sharp_key_are_pitch_classes(self, tmp_path):
        flat = sheetsage.parse(_folder(tmp_path, key="0\t10\tBb:major\n"), seconds=10.0)
        assert flat.key == (10, "major")
        (tmp_path / "sharp").mkdir()
        sharp = sheetsage.parse(_folder(tmp_path / "sharp", key="0\t10\tF#:minor\n"), seconds=10.0)
        assert sharp.key == (6, "minor")

    def test_missing_files_and_broken_lines_are_left_out_not_fatal(self, tmp_path):
        reading = sheetsage.parse(_folder(tmp_path, beat="0.5\t1\t4\t4\nnot a line\n1.0\tx\t4\t4\n",
                                          melody_vocal="1.0\t0.5\t60\n2.0\t2.5\t200\n3.0\t3.5\t64\n"), seconds=5.0)
        assert reading.key is None and reading.key_share == 0.0
        assert reading.beats == (0.5,)
        # A note that ends before it starts, or is off the piano, is not a note.
        assert reading.vocal == ((3.0, 3.5, 64),)
        assert reading.downbeats == () and reading.chords == ()

    def test_an_unknown_key_name_is_no_key(self, tmp_path):
        assert sheetsage.parse(_folder(tmp_path, key="0\t10\tN\n"), seconds=10.0).key is None

    def test_no_folder_is_no_reading(self, tmp_path):
        assert sheetsage.parse(tmp_path / "nothing", seconds=10.0) is None


class TestChordOf:
    @pytest.mark.parametrize("label, expected", [
        ("Bb:maj", (10, "maj", None)), ("A:min", (9, "min", None)), ("G:7", (7, "7", None)),
        ("C:maj7", (0, "maj7", None)), ("D:min7", (2, "min7", None)), ("E:maj6", (4, "maj", None)),
        ("B:dim", (11, "dim", None)), ("B:hdim7", (11, "dim", None)), ("D:sus4", (2, "sus4", None)),
        ("A:9", (9, "7", None)),
        # A slash chord's bass is a degree over the root: C over its fifth is C/G, G7 over its seventh G7/F.
        ("C:maj/5", (0, "maj", 7)), ("G:7/b7", (7, "7", 5)), ("F:maj/3", (5, "maj", 9)),
    ])
    def test_their_labels_as_our_chords(self, label, expected):
        assert sheetsage.chord_of(label) == expected

    @pytest.mark.parametrize("label", ["N", "X", "", "H:maj", "C"])
    def test_no_chord_and_nonsense_are_none(self, label):
        assert sheetsage.chord_of(label) is None


class TestTokenCap:
    def test_grows_with_the_clip_and_has_a_floor(self):
        assert sheetsage.token_cap(0.0) == sheetsage.TOKEN_FLOOR
        assert sheetsage.token_cap(170.0) == sheetsage.TOKEN_FLOOR + int(170.0 * sheetsage.TOKENS_A_SECOND)

    def test_holds_what_real_songs_needed(self):
        # Measured: 2,383 tokens for a 170 s song, 129 for a 9 s hum, 359 for a 33 s one.
        assert sheetsage.token_cap(169.9) > 2383 and sheetsage.token_cap(9.1) > 129 and sheetsage.token_cap(33.2) > 359

    def test_stops_a_runaway(self):
        # An 18 s hum once decoded to the model's 5,120-token limit, ten minutes of work.
        assert sheetsage.token_cap(18.5) < 5120 / 4


class TestAvailable:
    def test_off_unless_switched_on(self, monkeypatch):
        monkeypatch.delenv("NF_SHEETSAGE", raising=False)
        assert sheetsage.available() is False

    def test_on_but_no_model_is_not_available(self, monkeypatch, tmp_path):
        monkeypatch.setenv("NF_SHEETSAGE", "1")
        monkeypatch.setenv("NF_SHEETSAGE_MODEL", str(tmp_path / "missing"))
        assert sheetsage.available() is False


class TestListening:
    def _reading(self, tmp_path):
        return sheetsage.parse(_folder(tmp_path, **SONG), seconds=170.0)

    def test_gives_what_the_child_wrote(self, tmp_path, monkeypatch):
        reading = self._reading(tmp_path)
        monkeypatch.setattr(sheetsage, "read", lambda path, started=None: reading)
        listening = sheetsage.Listening(tmp_path / "mix.wav")
        assert listening.reading() is reading
        listening.stop()  # nothing to stop once it has ended

    def test_a_failed_child_is_no_reading(self, tmp_path, monkeypatch):
        def boom(path, started=None):
            raise RuntimeError("no model")

        monkeypatch.setattr(sheetsage, "read", boom)
        assert sheetsage.Listening(tmp_path / "mix.wav").reading() is None

    def test_stop_kills_the_child_and_drops_the_reading(self, tmp_path, monkeypatch):
        reading, running, killed = self._reading(tmp_path), threading.Event(), threading.Event()

        class Child:
            def poll(self):
                return 0 if killed.is_set() else None

            def kill(self):
                killed.set()

        def read(path, started=None):
            started(Child())
            running.set()
            killed.wait(5)
            return reading

        monkeypatch.setattr(sheetsage, "read", read)
        listening = sheetsage.Listening(tmp_path / "mix.wav")
        assert running.wait(5)
        listening.stop()
        assert killed.is_set() and listening.reading() is None

    def test_one_at_a_time_and_a_song_still_in_line_when_asked_goes_without(self, tmp_path, monkeypatch):
        reading, release, calls = self._reading(tmp_path), threading.Event(), []

        def read(path, started=None):
            calls.append(path.name)
            release.wait(5)
            return reading

        monkeypatch.setattr(sheetsage, "read", read)
        first = sheetsage.Listening(tmp_path / "first.wav")
        while not calls:
            pass
        second = sheetsage.Listening(tmp_path / "second.wav")
        assert second.reading() is None  # still behind the first: not waited for
        release.set()
        assert first.reading() is reading
        second._thread.join(5)
        assert calls == ["first.wav"]  # and it never started

    def test_a_sheet_is_held_only_so_long(self, tmp_path, monkeypatch):
        release = threading.Event()

        def read(path, started=None):
            release.wait(5)
            return self._reading(tmp_path)

        monkeypatch.setattr(sheetsage, "read", read)
        listening = sheetsage.Listening(tmp_path / "mix.wav")
        assert listening.reading(wait=0.05) is None  # not done in time: dropped
        release.set()
        listening._thread.join(5)
        assert listening.reading() is None  # and it stays dropped


# A stand-in for SheetSage2's program: it is run the way the real one is, says what it was handed, and writes
# the files the real one writes (or fails the way it can).
_STAND_IN = r"""
import json, sys, time, wave
from pathlib import Path
model, base, wav, out, cap, threads = sys.argv[1:7]
how = Path(model, "how").read_text() if Path(model, "how").exists() else "ok"
if how == "slow":
    time.sleep(30)
if how == "runaway":
    sys.exit(3)
if how == "crash":
    raise SystemExit("boom")
with wave.open(wav, "rb") as f:
    heard = dict(rate=f.getframerate(), channels=f.getnchannels(), seconds=f.getnframes() / f.getframerate())
out = Path(out); out.mkdir(parents=True, exist_ok=True)
Path(model, "handed.json").write_text(json.dumps(dict(heard, wav=wav, cap=int(cap), threads=int(threads), base=base,
                                                      isolated=bool(sys.flags.isolated))))
(out / "key.lab").write_text("0.0\t10.0\tG:major\n")
(out / "beat.lab").write_text("".join(f"{0.5 * i}\t{i % 4 + 1}\t4\t4\n" for i in range(8)))
(out / "downbeat.lab").write_text("0.0\n2.0\n")
(out / "melody_vocal.lab").write_text("1.0\t1.5\t67\n1.5\t2.0\t71\n")
"""


@pytest.mark.skipif(shutil.which("ffmpeg") is None, reason="ffmpeg decodes the recording for it")
class TestRead:
    @pytest.fixture
    def song(self, tmp_path, monkeypatch):
        """A three-second stereo recording at 44.1 kHz, and the stand-in in SheetSage2's place."""
        child = tmp_path / "child.py"
        child.write_text(_STAND_IN, encoding="utf-8")
        model = tmp_path / "model"
        model.mkdir()
        monkeypatch.setattr(sheetsage, "_CHILD", child)
        monkeypatch.setenv("NF_SHEETSAGE_PYTHON", sys.executable)
        monkeypatch.setenv("NF_SHEETSAGE_MODEL", str(model))
        monkeypatch.setenv("NF_SHEETSAGE_BASE", str(tmp_path / "base"))
        monkeypatch.setenv("NF_SHEETSAGE_THREADS", "3")
        t = np.arange(3 * 44_100) / 44_100
        tone = (0.3 * np.sin(2 * np.pi * 220 * t)).astype(np.float32)
        mix = tmp_path / "mix.wav"
        soundfile.write(str(mix), np.stack([tone, tone], axis=1), 44_100)
        return mix, model

    def test_reads_what_the_child_wrote_and_leaves_nothing_behind(self, song):
        import json

        mix, model = song
        reading = sheetsage.read(mix)
        assert reading.key == (7, "major") and reading.meter == "4/4"
        assert len(reading.beats) == 8 and reading.vocal == ((1.0, 1.5, 67), (1.5, 2.0, 71))
        assert reading.seconds == pytest.approx(3.0, abs=0.05)
        handed = json.loads((model / "handed.json").read_text())
        # Never the recording itself: a copy the worker decoded, as SheetSage2 hears (24 kHz, one channel).
        assert handed["wav"] != str(mix) and handed["rate"] == 24_000 and handed["channels"] == 1
        assert handed["cap"] == sheetsage.token_cap(reading.seconds) and handed["threads"] == 3
        assert handed["isolated"] is True
        assert not Path(handed["wav"]).exists()  # its working folder went with the call

    def test_the_files_are_kept_where_the_bench_asks(self, song, tmp_path):
        mix, _model = song
        assert sheetsage.read(mix, keep=tmp_path / "kept") is not None
        assert (tmp_path / "kept" / "beat.lab").is_file()

    @pytest.mark.parametrize("how", ["runaway", "crash"])
    def test_a_runaway_or_a_crash_is_no_reading(self, song, how):
        mix, model = song
        (model / "how").write_text(how)
        assert sheetsage.read(mix) is None

    def test_a_child_that_does_not_finish_in_time_is_killed(self, song, monkeypatch):
        mix, model = song
        (model / "how").write_text("slow")
        monkeypatch.setattr(sheetsage, "timeout_for", lambda seconds: 0.5)
        started = []
        assert sheetsage.read(mix, started=started.append) is None
        assert started[0].poll() is not None  # not left running

    def test_a_song_past_its_limit_is_never_handed_over(self, song, monkeypatch):
        mix, model = song
        monkeypatch.setattr(type(sheetsage.settings), "sheetsage_max_seconds", property(lambda self: 2.0))
        assert sheetsage.read(mix) is None
        assert not (model / "handed.json").exists()

    def test_a_file_that_is_no_recording_is_no_reading(self, song, tmp_path):
        _mix, model = song
        junk = tmp_path / "junk.wav"
        junk.write_bytes(b"not audio at all")
        assert sheetsage.read(junk) is None and not (model / "handed.json").exists()

    def test_a_program_that_is_not_there_is_no_reading(self, song, monkeypatch):
        mix, _model = song
        monkeypatch.setenv("NF_SHEETSAGE_PYTHON", "/nowhere/python")
        assert sheetsage.read(mix) is None
