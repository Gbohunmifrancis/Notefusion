"""A second reading of a song, by SheetSage2 (``NF_SHEETSAGE=1``; off by default).

SheetSage2 (Jiang et al., arXiv 2610.05336; weights ``m-a-p/SheetSage2`` on ``m-a-p/MERT-v2-FullSong``, both
CC BY-NC 4.0 and used here with the authors' written permission: ``server/THIRD_PARTY.md``) hears a whole
mix at once and writes its key, beats, bar lines, chords and melody as one sequence.  Our own engine reads a
song's voice note by note off the separated stem.  On real singers over a band the two fail in different
places (``tests/accuracy/sheetsage_songs.py``), so a song (a link, an upload with a band) is read by both, each
without the other's help, and the sheet is made of the two (``sheetsage_sheet``): its sung notes, where its
bars start and its chords, checked against our own reading and set on our clock, our beats, our octave, our
tempo and meter, and our doh.

It runs as its own program in its own virtual environment (``NF_SHEETSAGE_PYTHON``, as the page reader does:
torch and transformers never enter the worker), ``app/pipeline/sheetsage_child.py``, started once the song is
separated and heard while our own reading is made.  Never beside the separation: two models working the same
cores at once took fifteen minutes over a song either reads in one.  One runs at a time, and a sheet is held
for it only so long (``NF_SHEETSAGE_WAIT_SECONDS``; a song still waiting for its turn is not held at all); its
four gigabytes go back when it exits, and it is marked for the kernel to take first when memory runs out, as
the separation's and Whisper's children are.  Killed, late or failed, the sheet is our own, exactly as before.

It can also run on a host of its own (``NF_SHEETSAGE_URL``; ops/cloudflare/sheetsage, ``server/sheetsage/service.py``):
the worker then decodes the song as before, sends that WAV with its token cap and deadline, and reads back the
same ``.lab`` files; nothing of SheetSage2 runs or is installed here.  Unreachable, refusing, late or stopped, the
sheet is our own, as with the child.

Not for a voice alone (it was trained on songs: an 18-second hum once decoded to its 5,120-token limit, ten
minutes of work, which ``token_cap`` now stops), a choir, a page, or a visitor's preview.
"""

from __future__ import annotations

import json
import socket
import subprocess
import tempfile
import threading
import time
from collections import Counter
from dataclasses import dataclass
from http.client import HTTPConnection, HTTPException, HTTPSConnection
from pathlib import Path
from urllib.parse import urlsplit

from app.config import settings

#: A decode is stopped past this many tokens: real songs needed 10 to 14 a second (2,383 for 170 s).
TOKENS_A_SECOND = 30.0
TOKEN_FLOOR = 300
#: The child is given this long to start, load its model and hear the first window, and this much more for every
#: second of song (98 s for a 170 s song on four cores, about 50 s of it the fixed cost of one window).
TIMEOUT_BASE_SECONDS = 240.0
TIMEOUT_PER_SONG_SECOND = 1.5
#: A key that holds less of the song than this is no witness for its doh: the song changes key.
KEY_MIN_SHARE = 0.8
#: How sure a doh is reported when it is theirs, or when theirs agrees with one ours was unsure of.
KEY_CONFIDENCE = 0.85
#: What SheetSage2 hears at.
SAMPLE_RATE = 24_000

_PC = {"C": 0, "C#": 1, "Db": 1, "D": 2, "D#": 3, "Eb": 3, "E": 4, "Fb": 4, "E#": 5, "F": 5, "F#": 6, "Gb": 6,
       "G": 7, "G#": 8, "Ab": 8, "A": 9, "A#": 10, "Bb": 10, "B": 11, "Cb": 11, "B#": 0}


@dataclass(frozen=True)
class Reading:
    """What SheetSage2 wrote for one recording, times in seconds on the recording's own clock."""

    seconds: float
    #: (tonic pitch class, "major" | "minor"): of the doh the song holds longest, the key it is in longest; None when it named none.
    key: tuple[int, str] | None
    #: The share of the song that key's doh holds: 1.0 when the doh never changes.
    key_share: float
    beats: tuple[float, ...]
    downbeats: tuple[float, ...]
    #: The commonest time signature among the beats, "4/4"; None without beats.
    meter: str | None
    #: (start, end, MIDI pitch) of the sung melody, and of the instruments' lead line.
    vocal: tuple[tuple[float, float, int], ...]
    instrumental: tuple[tuple[float, float, int], ...]
    #: (start, end, label) as SheetSage2 names chords, "A:min".
    chords: tuple[tuple[float, float, str], ...]


# ── Reading its files ────────────────────────────────────────────────────────────────────────────


def _rows(path: Path) -> list[list[str]]:
    try:
        return [line.split() for line in path.read_text(encoding="utf-8").splitlines() if line.strip()]
    except OSError:
        return []


def _key_of(name: str) -> tuple[int, str] | None:
    tonic, _, mode = name.partition(":")
    mode = mode.strip().lower()
    if tonic not in _PC or mode not in ("major", "minor"):
        return None
    return _PC[tonic], mode


def _doh(key: tuple[int, str]) -> int:
    """The doh of a key: its tonic, or the relative major's for a (la-based) minor."""
    return key[0] if key[1] == "major" else (key[0] + 3) % 12


#: The bass of a slash chord, as they write it (a degree of the chord's own scale), in semitones over the root.
_BASS = {"b2": 1, "2": 2, "b3": 3, "3": 4, "4": 5, "#4": 6, "b5": 6, "5": 7, "#5": 8, "b6": 8, "6": 9, "b7": 10,
         "7": 11}


def chord_of(label: str) -> tuple[int, str, int | None] | None:
    """One of their chord labels ("Bb:maj", "G:7/b7", "F:min7") as (root pitch class, the quality as our chords
    name it, bass pitch class of a slash chord or None); None for no chord ("N") and for a label that is none."""
    root, _, rest = label.partition(":")
    if root not in _PC or not rest:
        return None
    body, _, over = rest.partition("/")
    if body.startswith("min"):
        quality = "min7" if any(d in body for d in ("7", "9", "11", "13")) else "min"
    elif body.startswith(("dim", "hdim")):
        quality = "dim"
    elif body.startswith("sus4"):
        quality = "sus4"
    elif body.startswith("maj"):
        quality = "maj7" if any(d in body for d in ("7", "9", "11", "13")) else "maj"
    elif body[:1].isdigit():
        quality = "7"
    else:
        quality = "maj"
    bass = (_PC[root] + _BASS[over]) % 12 if over in _BASS else None
    return _PC[root], quality, bass


def _spans(path: Path) -> list[tuple[float, float, str]]:
    out = []
    for row in _rows(path):
        try:
            start, end = float(row[0]), float(row[1])
        except (IndexError, ValueError):
            continue
        if len(row) >= 3 and end > start >= 0.0:
            out.append((start, end, row[2]))
    return out


def _notes(path: Path) -> tuple[tuple[float, float, int], ...]:
    out = []
    for start, end, pitch in _spans(path):
        try:
            midi = int(pitch)
        except ValueError:
            continue
        if 21 <= midi <= 108:
            out.append((start, end, midi))
    return tuple(out)


def parse(folder: Path, seconds: float) -> Reading | None:
    """The reading in a folder of SheetSage2's ``.lab`` files; None when there is no such folder.  A missing
    file is an empty part of the reading and a line that is not what it should be is left out."""
    folder = Path(folder)
    if not folder.is_dir():
        return None
    # A song that moves between a key and its relative keeps its doh, so the time is counted by doh.
    held: Counter[tuple[int, str]] = Counter()
    by_doh: Counter[int] = Counter()
    for start, end, name in _spans(folder / "key.lab"):
        if (key := _key_of(name)) is not None:
            held[key] += end - start
            by_doh[_doh(key)] += end - start
    key, share = None, 0.0
    if by_doh:
        doh, longest = by_doh.most_common(1)[0]
        key = max((k for k in held if _doh(k) == doh), key=lambda k: held[k])
        share = longest / max(seconds, sum(by_doh.values()), 1e-9)
    beats, meters = [], Counter()
    for row in _rows(folder / "beat.lab"):
        try:
            when, _number, numerator, denominator = float(row[0]), int(row[1]), int(row[2]), int(row[3])
        except (IndexError, ValueError):
            continue
        beats.append(when)
        meters[f"{numerator}/{denominator}"] += 1
    downbeats = []
    for row in _rows(folder / "downbeat.lab"):
        try:
            downbeats.append(float(row[0]))
        except (IndexError, ValueError):
            continue
    return Reading(
        seconds=float(seconds), key=key, key_share=float(share),
        beats=tuple(sorted(beats)), downbeats=tuple(sorted(downbeats)),
        meter=meters.most_common(1)[0][0] if meters else None,
        vocal=_notes(folder / "melody_vocal.lab"), instrumental=_notes(folder / "melody_instrumental.lab"),
        chords=tuple(_spans(folder / "chord.lab")))


def token_cap(seconds: float) -> int:
    """The most tokens a recording of ``seconds`` may decode to before it is called a runaway."""
    return TOKEN_FLOOR + int(max(0.0, seconds) * TOKENS_A_SECOND)


# ── Running it ───────────────────────────────────────────────────────────────────────────────────


def _remote_address():
    """Where SheetSage2's own host is (``NF_SHEETSAGE_URL`` split), when one is set with its key: an ``https``
    address, or ``http`` to this machine; None otherwise, and it runs here."""
    url, key = settings.sheetsage_url, settings.sheetsage_key
    if not url or not key:
        return None
    parts = urlsplit(url)
    if parts.hostname and (parts.scheme == "https"
                           or (parts.scheme == "http" and parts.hostname in ("localhost", "127.0.0.1"))):
        return parts
    return None


def remote() -> bool:
    """SheetSage2 is read on a host of its own, not in a child here."""
    return _remote_address() is not None


def available() -> bool:
    """Switched on, and either its own host set with its key, or its program and both models where the settings say."""
    if not settings.sheetsage:
        return False
    if remote():
        return True
    return (Path(settings.sheetsage_python).is_file()
            and (Path(settings.sheetsage_model) / "model.safetensors").is_file()
            and (Path(settings.sheetsage_base) / "model.safetensors").is_file())


def timeout_for(seconds: float) -> float:
    return TIMEOUT_BASE_SECONDS + TIMEOUT_PER_SONG_SECOND * max(0.0, seconds)


_CHILD = Path(__file__).with_name("sheetsage_child.py")
#: One SheetSage2 at a time: two would hold eight gigabytes.
_TURN = threading.Lock()


def _decode(audio_path: Path, wav: Path) -> float | None:
    """The recording as SheetSage2 takes it (24 kHz mono), decoded here under the guard every outside file is
    read under: SheetSage2 opens what it is handed with a bare ffmpeg, so it is handed only this.  Returns its
    length in seconds; None when it cannot be decoded or runs past ``NF_SHEETSAGE_MAX_SECONDS``."""
    import wave

    from app.pipeline.ffmpeg_input import INPUT_GUARD

    most = settings.sheetsage_max_seconds
    try:
        done = subprocess.run(  # noqa: S603
            ["ffmpeg", "-v", "error", "-nostdin", "-y", *INPUT_GUARD, "-i", str(audio_path), "-vn",
             "-t", f"{most + 2.0:.2f}", "-ac", "1", "-ar", str(SAMPLE_RATE), "-c:a", "pcm_s16le", str(wav)],
            capture_output=True, text=True, timeout=300, check=False)
        if done.returncode != 0:
            print(f"[notefusion] sheetsage: could not decode the recording: {done.stderr[-200:]}", flush=True)
            return None
        with wave.open(str(wav), "rb") as f:
            seconds = f.getnframes() / float(f.getframerate())
    except (OSError, EOFError, wave.Error, subprocess.TimeoutExpired) as exc:
        print(f"[notefusion] sheetsage: could not decode the recording: {exc}", flush=True)
        return None
    if seconds > most:
        print(f"[notefusion] sheetsage: a song past {most:.0f}s is left to our own reading", flush=True)
        return None
    return seconds


def read(audio_path: Path, started=None, keep: Path | None = None) -> Reading | None:
    """SheetSage2's reading of ``audio_path``, in a child process; None when the song is too long for it, or it
    fails, is killed, runs away or does not finish in ``timeout_for`` its length.  ``started`` is called with
    the child as soon as it runs, so a caller on another thread can stop it (``Listening``).  ``keep``: a folder
    its files are left in (the bench reads a song once); otherwise they go with the call."""
    from app import zygote

    with tempfile.TemporaryDirectory(prefix="nf-sheetsage-") as work:
        wav, out = Path(work) / "mix.wav", Path(keep) if keep is not None else Path(work) / "reading"
        seconds = _decode(Path(audio_path), wav)
        if seconds is None:
            return None
        if remote():
            return _read_remote(wav, seconds, out, started)
        # ``-I``: its own environment's packages only, never the worker's path or the working directory.
        cmd = [settings.sheetsage_python, "-I", str(_CHILD), settings.sheetsage_model, settings.sheetsage_base,
               str(wav), str(out), str(token_cap(seconds)), str(settings.sheetsage_threads)]
        with tempfile.TemporaryFile(mode="w+", encoding="utf-8", errors="replace") as err_file:
            try:
                proc = subprocess.Popen(cmd, stdout=subprocess.DEVNULL, stderr=err_file, text=True)  # noqa: S603
            except OSError as exc:
                print(f"[notefusion] sheetsage: could not start: {exc}", flush=True)
                return None
            zygote.oom_first(proc.pid)
            if started is not None:
                started(proc)
            try:
                returncode = proc.wait(timeout=timeout_for(seconds))
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.wait()
                print("[notefusion] sheetsage: did not finish in time", flush=True)
                return None
            err_file.seek(0)
            err = err_file.read()
        if returncode != 0:
            print(f"[notefusion] sheetsage: failed ({returncode}): {err[-300:]}", flush=True)
            return None
        return parse(out, seconds)


#: The files of a reading its host may send back (what ``parse`` reads), and the most it may send in all.
REMOTE_FILES = ("key.lab", "beat.lab", "downbeat.lab", "melody_vocal.lab", "melody_instrumental.lab", "chord.lab")
REMOTE_MOST_BYTES = 8 * 1024 * 1024


class _Asked:
    """A reading asked of SheetSage2's host, stopped from another thread as the child is (``Listening.stop``):
    ``kill`` shuts the connection, which ends the wait here and, at its next keepalive, the decode there."""

    def __init__(self, conn) -> None:
        self._conn = conn
        self.killed = False
        self.done = False

    def poll(self):
        return 0 if self.done or self.killed else None

    def kill(self) -> None:
        self.killed = True
        sock = getattr(self._conn, "sock", None)
        if sock is not None:
            try:
                sock.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass


def _read_remote(wav: Path, seconds: float, out: Path, started=None) -> Reading | None:
    """SheetSage2's reading of the decoded ``wav`` from its own host (``server/sheetsage/service.py``): sent with the
    token cap and how long it may take (``timeout_for``), its answer's files written to ``out`` and read as the
    child's are.  None when it cannot be reached, refuses, fails, answers past that time or is stopped."""
    parts = _remote_address()
    if parts is None:
        return None
    limit = timeout_for(seconds)
    ends = time.monotonic() + limit
    connection = HTTPSConnection if parts.scheme == "https" else HTTPConnection
    conn = connection(parts.hostname, parts.port, timeout=limit)
    asked = _Asked(conn)
    if started is not None:
        started(asked)
    try:
        body = wav.read_bytes()
        conn.request("POST", (parts.path or "") + "/v1/read", body=body, headers={
            "Authorization": f"Bearer {settings.sheetsage_key}", "Content-Type": "audio/wav",
            "X-Token-Cap": str(token_cap(seconds)), "X-Deadline-Seconds": f"{limit:.0f}"})
        response = conn.getresponse()
        if response.status != 200:
            print(f"[notefusion] sheetsage: its host answered {response.status}", flush=True)
            return None
        chunks, size = [], 0
        while True:
            if asked.killed:
                return None
            left = ends - time.monotonic()
            if left <= 0:
                print("[notefusion] sheetsage: its host did not finish in time", flush=True)
                return None
            if conn.sock is not None:
                conn.sock.settimeout(left)
            chunk = response.read1(65536)
            if not chunk:
                break
            size += len(chunk)
            if size > REMOTE_MOST_BYTES:
                print("[notefusion] sheetsage: its host's answer is too large", flush=True)
                return None
            chunks.append(chunk)
        answer = json.loads(b"".join(chunks) or b"{}")  # its keepalive spaces lead the JSON
    except (OSError, HTTPException, ValueError) as exc:
        if not asked.killed:
            print(f"[notefusion] sheetsage: its host could not be read: {exc!r}", flush=True)
        return None
    finally:
        asked.done = True
        conn.close()
    files = answer.get("files") if isinstance(answer, dict) else None
    if not isinstance(files, dict):
        error = answer.get("error") if isinstance(answer, dict) else None
        print(f"[notefusion] sheetsage: its host gave no reading ({str(error)[:40]})", flush=True)
        return None
    out.mkdir(parents=True, exist_ok=True)
    for name in REMOTE_FILES:
        if isinstance(text := files.get(name), str):
            (out / name).write_text(text, encoding="utf-8")
    return parse(out, seconds)


class Listening:
    """SheetSage2 hearing a mix in its child while the song is separated and its notes are read: ``reading()``
    waits for what it wrote (None when it failed or was stopped), ``stop()`` kills the child."""

    def __init__(self, audio_path: Path) -> None:
        self._lock = threading.Lock()
        self._proc = None
        self._stopped = False
        self._has_turn = False
        self._reading: Reading | None = None
        self.started_at = time.monotonic()
        self.seconds = 0.0  # how long it took, waiting for its turn included, once it has ended
        self._thread = threading.Thread(target=self._run, args=(Path(audio_path),), name="nf-sheetsage", daemon=True)
        self._thread.start()

    def _run(self, audio_path: Path) -> None:
        try:
            with _TURN:
                with self._lock:
                    self._has_turn = not self._stopped
                if self._has_turn:
                    self._reading = read(audio_path, started=self._started)
        except Exception as exc:  # noqa: BLE001 - the sheet stands without the second reading
            print(f"[notefusion] sheetsage: listening failed: {exc!r}", flush=True)
            self._reading = None
        finally:
            self.seconds = time.monotonic() - self.started_at

    def _started(self, proc) -> None:
        with self._lock:
            self._proc = proc
            stopped = self._stopped
        if stopped:
            proc.kill()

    def reading(self, wait: float | None = None) -> Reading | None:
        """What it wrote, waited for at most ``wait`` seconds (None: until it ends).  None when it failed, was
        stopped, did not finish in that time (it is then stopped), or is still waiting behind another song's:
        the sheet is not held up for a reading that has not begun."""
        with self._lock:
            queued = not self._has_turn and self._thread.is_alive()
        if queued:
            self.stop()
            return None
        self._thread.join(wait)
        if self._thread.is_alive():
            self.stop()
            return None
        return None if self._stopped else self._reading

    def stop(self) -> None:
        """Ends the listening: nothing when it has finished; else the child is killed and its reading dropped."""
        with self._lock:
            self._stopped = True
            proc = self._proc
        if proc is not None and proc.poll() is None:
            proc.kill()
