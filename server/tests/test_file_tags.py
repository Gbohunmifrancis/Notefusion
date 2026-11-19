"""An uploaded file's own title and artist tags, which name its filed sheet."""

import shutil
import subprocess

import pytest

from app.pipeline import file_tags

pytestmark = pytest.mark.skipif(not shutil.which("ffmpeg") or not shutil.which("ffprobe"), reason="needs ffmpeg")


def _tone(path, *metadata):
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-f", "lavfi", "-i", "sine=frequency=440:duration=1",
                    *[a for m in metadata for a in ("-metadata", m)], str(path)], check=True)
    return path


def test_an_mp3_names_its_song_and_artist(tmp_path):
    song = _tone(tmp_path / "x.mp3", "title=Last Last", "artist=Burna Boy")
    assert file_tags.read(song) == {"title": "Last Last", "artist": "Burna Boy"}


def test_an_m4a_names_itself_too(tmp_path):
    song = _tone(tmp_path / "x.m4a", "title=Lonely At The Top")
    assert file_tags.read(song) == {"title": "Lonely At The Top"}


def test_a_file_with_no_tags_or_none_readable_names_nothing(tmp_path):
    assert file_tags.read(_tone(tmp_path / "x.wav")) is None
    junk = tmp_path / "junk.mp3"
    junk.write_bytes(b"not audio at all")
    assert file_tags.read(junk) is None


def test_tags_are_tidied_and_kept_short(tmp_path):
    song = _tone(tmp_path / "x.mp3", "title=  Calm   Down\t", "artist=" + "R" * 300)
    tags = file_tags.read(song)
    assert tags["title"] == "Calm Down"
    assert len(tags["artist"]) == file_tags.MAX_LENGTH
