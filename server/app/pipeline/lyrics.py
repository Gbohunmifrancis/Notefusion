"""A song's words, heard on its separated vocal and laid under its notes.

Whisper (``faster-whisper``, the ``small`` model, int8 on the CPU) listens to the vocal stem in a
child process (forked from ``app.zygote``, as the separation's is), so its memory (under 1 GB) goes back
when it is done; the queue starts it as soon as the stem exists and reads the notes while it listens
(``Hearing``, ``NF_LYRICS_OVERLAP``). It is told the language is English (``NF_LYRICS_LANGUAGE``): left to guess, it took a Nigerian
Pidgin hook for Yoruba and wrote nonsense; told, it wrote the English and Pidgin lines of the
Apple Music Nigeria top songs plainly (Yoruba lines come out weaker). Measured on their vocal
stems: about 5 s of one machine's four cores for 30 s of song.

What it hears is kept only where the voice is: a segment Whisper itself doubts (it thinks it
was silence, or its words are improbable, or repeat themselves as a stuck model's do) is
dropped, and so is a word over a silent stretch of the stem.

``build`` makes the result's ``words``: every line heard, sung or rapped (by
``app.pipeline.singing``'s sections), and the sung words split into syllables (``syllables``)
and laid one a note in the clients' own lyrics format (``choir.js`` ``syllabify``: ``a-maz-ing``,
``_`` holds a syllable over one more note), each word on the notes that start while it is sung.

``attach_to_musicxml`` writes those same words into the staff's MusicXML (a ``<lyric>`` under each
note's first head), so the staff, the PDF and the downloaded MusicXML carry them without the clients
rebuilding the score; a head count that does not match the notes leaves the score untouched rather
than putting a word under the wrong note. A held syllable is written once, on its first note: the
notes it holds over carry no lyric, as a hymn book prints a melisma.

Where the song's own lyrics are published (``lyrics_lookup``, LRCLIB, by the song's title and artist) and plainly
belong to what was heard, ``published_or_heard`` lays those instead, spelt as published and on the clip's clock
(``from_published``), and the result's ``words.source`` says "lrclib"; else Whisper's words stand ("heard").
"""

from __future__ import annotations

import json
import os
import re
import subprocess
import sys
import tempfile
from dataclasses import dataclass
from pathlib import Path

import numpy as np

from app.config import settings

# Whisper's own doubts, past which a segment is not kept.
MAX_NO_SPEECH = 0.6
MIN_AVG_LOGPROB = -1.0
# A word is laid on the notes that start from this long before it to just before it ends.
LEAD_SECONDS = 0.12
TAIL_SECONDS = 0.02
# A word with no note starting in it goes on an unworded note this close after it, if any.
SNAP_SECONDS = 0.35
CHILD_TIMEOUT_SECONDS = 600


@dataclass(frozen=True)
class Word:
    start: float
    end: float
    text: str
    prob: float


@dataclass(frozen=True)
class Line:
    start: float
    end: float
    words: tuple[Word, ...]


def available() -> bool:
    if not settings.lyrics:
        return False
    try:
        import faster_whisper  # noqa: F401
    except ImportError:
        return False
    return Path(settings.whisper_model).is_dir() or "/" not in settings.whisper_model


# ── Hearing the words ────────────────────────────────────────────────────────────────────────────


def hear(vocal_path: Path, threads: int | None = None, started=None) -> list[Line]:
    """The lines Whisper hears in ``vocal_path``, in a child process; [] when it hears none or fails.

    ``threads``: Whisper's CPU threads in place of ``NF_WHISPER_THREADS`` (its words are the same on any count).
    ``started``: called with the child process as soon as it runs, so a caller on another thread can stop it
    (``Hearing``).  The child is marked for the kernel to take first when memory runs out, as the separation's is:
    killed, the sheet goes without its words."""
    from app import zygote

    with tempfile.TemporaryDirectory(prefix="nf-lyrics-") as work:
        out = Path(work) / "lines.json"
        cmd = [sys.executable, "-m", "app.pipeline.lyrics", str(vocal_path), str(out)]
        env = None if threads is None else {**os.environ, "NF_WHISPER_THREADS": str(max(1, int(threads)))}
        with tempfile.TemporaryFile(mode="w+", encoding="utf-8", errors="replace") as err_file:
            try:
                proc = zygote.popen(cmd, stdout=subprocess.DEVNULL, stderr=err_file, env=env, mark_oom_first=True)
            except OSError as exc:
                print(f"[notefusion] lyrics: Whisper could not start: {exc}", flush=True)
                return []
            if started is not None:
                started(proc)
            try:
                returncode = proc.wait(timeout=CHILD_TIMEOUT_SECONDS)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.wait()
                print("[notefusion] lyrics: Whisper did not finish in time", flush=True)
                return []
            err_file.seek(0)
            err = err_file.read()
        if returncode != 0 or not out.exists():
            print(f"[notefusion] lyrics: Whisper failed ({returncode}): {err[-300:]}", flush=True)
            return []
        raw = json.loads(out.read_text(encoding="utf-8"))
    return [Line(l["start"], l["end"], tuple(Word(**w) for w in l["words"])) for l in raw]


class Hearing:
    """Whisper listening to a stem in its child while the caller reads the notes (``NF_LYRICS_OVERLAP``):
    ``lines()`` waits for what it heard, ``stop()`` kills the child and throws the hearing away."""

    def __init__(self, vocal_path: Path, threads: int | None = None) -> None:
        import threading
        import time

        self._lock = threading.Lock()
        self._proc = None
        self._stopped = False
        self._lines: list[Line] = []
        self.started_at = time.monotonic()
        self.seconds = 0.0  # how long the hearing itself took, once it has ended
        self._thread = threading.Thread(target=self._run, args=(vocal_path, threads), name="nf-lyrics", daemon=True)
        self._thread.start()

    def _run(self, vocal_path: Path, threads: int | None) -> None:
        import time

        try:
            self._lines = hear(vocal_path, threads=threads, started=self._started)
        except Exception as exc:  # noqa: BLE001 - the sheet stands without its words
            print(f"[notefusion] lyrics: hearing failed: {exc!r}", flush=True)
            self._lines = []
        finally:
            self.seconds = time.monotonic() - self.started_at

    def _started(self, proc) -> None:
        with self._lock:
            self._proc = proc
            stopped = self._stopped
        if stopped:
            proc.kill()

    def lines(self) -> list[Line]:
        self._thread.join()
        return [] if self._stopped else self._lines

    def stop(self) -> None:
        with self._lock:
            self._stopped = True
            proc = self._proc
        if proc is not None:
            proc.kill()
        self._thread.join()


# Whisper small writes no Yoruba: asked to, it wrote strings of one Sinhala or Georgian letter, and its
# language guess is no help (sung Nigerian English and Pidgin read as Yoruba on 14 of 20 previews, Davido's
# and Kidd Carder's among them, which it then wrote plainly in English).  So the words are always heard as
# English, text in another script is dropped, and a sung stretch where nothing was heard is said so
# (``unheard``): the clients tell the user those words were not caught (Yoruba, or too unclear).
UNHEARD_MIN_SECONDS = 4.0
# A model stuck in a loop repeats a segment word for word; a real chorus line seldom comes back as
# its own segment this many times running.
MAX_SAME_SEGMENTS = 4
# Whisper decodes again, warmer, when a try loops or is improbable; three tries at most, as an
# unbounded fallback took 83 s over one 30-second preview.
TEMPERATURES = (0.0, 0.2, 0.4)
# A warmer try samples, so its seed is fixed and a song is heard the same way every time; a pass that
# hears nothing is tried again with the next seed (Asake's "Forgiveness": nothing on one seed, eight lines
# on another).
SEEDS = (0, 1, 2)


def _hear_here(vocal_path: Path) -> list[Line]:
    import librosa
    from faster_whisper import WhisperModel

    audio, _ = librosa.load(str(vocal_path), sr=16_000, mono=True)
    model = WhisperModel(settings.whisper_model, device="cpu", compute_type="int8",
                         cpu_threads=settings.whisper_threads)
    for seed in SEEDS:
        lines = _decode(model, audio, seed)
        if lines:
            return lines
    return []


def _decode(model, audio: np.ndarray, seed: int) -> list[Line]:
    """One pass of Whisper with its sampling seeded, so a song is heard the same way every time."""
    import ctranslate2

    ctranslate2.set_random_seed(seed)
    segments, _info = model.transcribe(
        audio, language=settings.lyrics_language or None, beam_size=5, word_timestamps=True,
        condition_on_previous_text=False, vad_filter=False, temperature=TEMPERATURES)
    lines, same, last_text = [], 0, None
    for seg in segments:
        # Whisper's own rule: silence only when it thinks so and its words are improbable too (it
        # gives a sung line a high chance of silence: 0.74 on BNXN's "If You Like").
        if seg.no_speech_prob > MAX_NO_SPEECH and seg.avg_logprob < MIN_AVG_LOGPROB:
            continue
        if seg.avg_logprob < MIN_AVG_LOGPROB - 0.5 or not _latin(seg.text):
            continue
        text = seg.text.strip().lower()
        same = same + 1 if text == last_text else 1
        last_text = text
        words = tuple(Word(float(w.start), float(w.end), w.word.strip(), float(w.probability))
                      for w in (seg.words or []) if w.word.strip())
        if words:
            lines.append((same, text, Line(float(seg.start), float(seg.end), words)))
    # A segment repeated past MAX_SAME_SEGMENTS times running is a stuck model: the whole run goes.
    stuck = {t for n, t, _l in lines if n > MAX_SAME_SEGMENTS}
    return _where_the_voice_is([l for _n, t, l in lines if t not in stuck], audio, 16_000)


def _latin(text: str) -> bool:
    """True when every letter of ``text`` is Latin (with its accents): Whisper's Yoruba came out in other scripts."""
    import unicodedata

    return all(not c.isalpha() or "LATIN" in unicodedata.name(c, "") for c in text)


def _where_the_voice_is(lines: list[Line], audio: np.ndarray, sr: int) -> list[Line]:
    """``lines`` less the words over a silent stretch of the stem (a word Whisper made up)."""
    hop = sr // 50
    frames = np.sqrt(np.convolve(audio.astype(np.float64) ** 2, np.ones(hop) / hop, mode="same")[::hop])
    if not frames.size:
        return lines
    loud = float(np.percentile(frames, 95))
    floor = loud * 10 ** (-35 / 20)
    out = []
    for line in lines:
        kept = []
        for w in line.words:
            a, b = int(w.start * 50), max(int(w.start * 50) + 1, int(w.end * 50))
            if frames[a:b].size and float(np.max(frames[a:b])) >= floor:
                kept.append(w)
        if kept:
            out.append(Line(kept[0].start, kept[-1].end, tuple(kept)))
    return out


# ── Syllables ────────────────────────────────────────────────────────────────────────────────────

_VOWELS = "aeiouyàáèéìíòóùúẹọ"
# Pairs of letters that are one sound and never split between syllables (English and Yoruba).
_DIGRAPHS = ("th", "sh", "ch", "ph", "wh", "ck", "ng", "gb", "kp")


def syllables(word: str) -> list[str]:
    """``word`` split into sung syllables: English hyphenation (Pyphen, LibreOffice's patterns),
    never a piece without a vowel; a word of five letters or more it leaves whole is split by
    its vowels (``_by_vowels``: Yoruba and Pidgin words, Olorun, gbese, jaiye)."""
    # A letter with its tone marks (Yoruba's ọ́, Igbo's ị: a published lyric's spelling) is one: the splitting is
    # done on the plain letters and the marks go back on after.
    letters = _letters(word)
    clean = "".join(_plain(c) for c in letters)
    if not clean:
        return []
    return _marked(_plain_syllables(clean), letters)


def _letters(word: str) -> list[str]:
    """``word``'s letters, digits and apostrophes, each with the combining marks that follow it."""
    import unicodedata

    out: list[str] = []
    for c in unicodedata.normalize("NFC", word).replace("’", "'"):
        if unicodedata.combining(c):
            if out:
                out[-1] += c
        elif c.isalnum() or c in "_'":
            out.append(c)
    return out


def _plain(letter: str) -> str:
    import unicodedata

    base = unicodedata.normalize("NFD", letter)[0]
    return base if base.isalnum() or base in "_'" else letter[0]


def _marked(pieces: list[str], letters: list[str]) -> list[str]:
    out, at = [], 0
    for p in pieces:
        out.append("".join(letters[at:at + len(p)]))
        at += len(p)
    return out


def _plain_syllables(clean: str) -> list[str]:
    pieces = _hyphenator().inserted(clean).split("-") if _hyphenator() is not None else [clean]
    merged: list[str] = []
    for p in pieces:
        if merged and not any(c in _VOWELS for c in p.lower()):
            merged[-1] += p
        elif not any(c in _VOWELS for c in p.lower()) and not merged:
            merged.append(p)
        else:
            if merged and not any(c in _VOWELS for c in merged[-1].lower()):
                merged[-1] += p
            else:
                merged.append(p)
    if len(merged) == 1 and len(clean) >= 5:
        return _by_vowels(clean)
    return merged


_PYPHEN: list = []


def _hyphenator():
    if not _PYPHEN:
        try:
            import pyphen

            _PYPHEN.append(pyphen.Pyphen(lang="en_US", left=1, right=1))
        except Exception:  # noqa: BLE001 - no Pyphen: every word is split by its vowels
            _PYPHEN.append(None)
    return _PYPHEN[0]


def _by_vowels(clean: str) -> list[str]:
    """A group of vowels with the consonants before it; a run of consonants between vowels split
    before its last (two before ``l``/``r`` after a stop, or a digraph), a silent final ``e`` of an
    English word (there, phone) kept with the syllable before, but not a Yoruba one's (gbese)."""
    low = clean.lower()
    vowel = [c in _VOWELS and c != "y" for c in low]
    # "y" is a vowel after a consonant (baby, rhythm), a consonant first or between vowels (yes, jaiye).
    vowel = [v or (c == "y" and i > 0 and not vowel[i - 1]) for i, (c, v) in enumerate(zip(low, vowel))]
    groups, i = [], 0
    while i < len(low):
        if vowel[i]:
            j = i
            while j < len(low) and vowel[j]:
                j += 1
            groups.append((i, j))
            i = j
        else:
            i += 1
    if len(groups) > 1 and groups[-1] == (len(low) - 1, len(low)) and low.endswith("e") \
            and low[-2] != "y" and not (low[-2] == "l" and low[-3] not in _VOWELS) \
            and groups[-2][1] < len(low) - 1 and "gb" not in low and "kp" not in low:
        groups.pop()
    if len(groups) <= 1:
        return [clean]
    cuts = []
    for (_, end), (start, _) in zip(groups, groups[1:]):
        consonants = start - end
        if consonants <= 1:
            cuts.append(end)
        elif low[start - 2:start] in _DIGRAPHS or (low[start - 1] in "lr" and low[start - 2] in "bcdfgkpt"):
            cuts.append(start - 2)
        else:
            cuts.append(start - 1)
    pieces, last = [], 0
    for c in cuts:
        pieces.append(clean[last:c])
        last = c
    pieces.append(clean[last:])
    return [p for p in pieces if p]


# ── Laying them under the notes ──────────────────────────────────────────────────────────────────


def note_seconds(result) -> list[float]:
    """Each note's start on the clip's clock: through ``beat_times_sec`` when the result has it,
    else from ``beat_origin_sec`` and the tempo."""
    times = result.beat_times_sec
    spb = 60.0 / max(1, int(result.tempo))
    out = []
    for n in result.notes:
        b = float(n.start_beat)
        if times and len(times) >= 2:
            if b <= 0:
                out.append(times[0] + b * (times[1] - times[0]))
            elif b >= len(times) - 1:
                out.append(times[-1] + (b - len(times) + 1) * (times[-1] - times[-2]))
            else:
                k = int(b)
                out.append(times[k] + (b - k) * (times[k + 1] - times[k]))
        else:
            out.append(float(result.beat_origin_sec) + b * spb)
    return out


#: A silence this long (seconds) between two known words starts a new line.
KNOWN_LINE_GAP_SECONDS = 1.2


def _known_text(text: str, in_tag: bool) -> tuple[str, bool, bool]:
    """``text`` of a known word with any ``[Section]`` tag (which may be opened in one word and closed in a later one)
    cut out and the punctuation round it dropped: (the word, still inside a tag, a tag was met)."""
    out, tagged = [], in_tag
    for ch in text:
        if ch == "[":
            in_tag = tagged = True
        elif ch == "]":
            in_tag = False
        elif not in_tag:
            out.append(ch)
    word = "".join(out).strip()
    start, end = 0, len(word)
    while start < end and not word[start].isalpha():
        start += 1
    while end > start and not word[end - 1].isalpha():
        end -= 1
    return word[start:end], in_tag, tagged


def from_known(words: list[dict]) -> list[Line]:
    """The lines of words we already know, each with the time it was sung (``{"word", "start_ms", "end_ms"}``, the
    order sung): a new line on a gap of ``KNOWN_LINE_GAP_SECONDS`` or on a section tag; a tag (``[Verse]``) and the
    punctuation round a word are never part of one, and an entry with no letter in it is dropped."""
    lines: list[Line] = []
    current: list[Word] = []

    def close() -> None:
        nonlocal current
        if current:
            lines.append(Line(current[0].start, current[-1].end, tuple(current)))
        current = []

    in_tag = False
    for entry in words:
        text, in_tag, tagged = _known_text(str(entry["word"]), in_tag)
        if tagged:
            close()
        if not text:
            continue
        start, end = entry["start_ms"] / 1000.0, entry["end_ms"] / 1000.0
        if current and start - current[-1].end >= KNOWN_LINE_GAP_SECONDS - 1e-9:
            close()
        current.append(Word(start, end, text, 1.0))
    close()
    return lines


def underlay(note_times: list[float], words: list[Word]) -> str:
    """The sung ``words`` laid one syllable a note in start order, in the clients' format: each
    word on the notes that start while it is sung, its last syllable held (``_``) over any extra
    notes, syllables beyond its notes sung on its last; a note no word reaches holds the syllable
    before it, and notes before the first word take blank-and-hold pairs."""
    order = sorted(range(len(note_times)), key=lambda i: note_times[i])
    times = [note_times[i] for i in order]
    taken = [False] * len(times)
    owner: list[tuple[int, int] | None] = [None] * len(times)  # (word index, syllable index) or None
    sylls = [syllables(w.text) for w in words]
    for wi, w in enumerate(words):
        if not sylls[wi]:
            continue
        span = [i for i, t in enumerate(times) if not taken[i] and w.start - LEAD_SECONDS <= t < w.end - TAIL_SECONDS]
        if not span:
            after = [i for i, t in enumerate(times) if not taken[i] and w.start - LEAD_SECONDS <= t < w.end + SNAP_SECONDS]
            span = after[:1]
        if not span:
            continue
        k = len(sylls[wi])
        if len(span) < k:  # more syllables than notes: the rest join the last note's
            sylls[wi] = sylls[wi][: len(span) - 1] + ["".join(sylls[wi][len(span) - 1:])]
            k = len(span)
        for j, i in enumerate(span):
            taken[i] = True
            owner[i] = (wi, min(j, k - 1)) if j < k else (wi, -1)
    # Words as their syllables, each hold an "_" after the syllable it holds.
    laid: list[list[str]] = []
    lead = 0
    for i in range(len(times)):
        o = owner[i]
        if o is None or o[1] == -1:
            if laid:
                laid[-1][-1] += "_"
            else:
                lead += 1
            continue
        wi, si = o
        if si == 0:
            laid.append([sylls[wi][0]])
        else:
            laid[-1].append(sylls[wi][si])
    if not laid:
        return ""
    # Notes before the first word: a bare "_" is a blank and a hold (two notes); an odd one
    # over holds the first syllable a note longer (its syllable a note early, the count exact).
    if lead % 2:
        laid[0][0] += "_"
    return " ".join(["_"] * (lead // 2) + ["-".join(w) for w in laid])


def per_note_syllables(underlay: str) -> list[str]:
    """``underlay`` (``underlay``'s string) read back as one entry a note, in the clients' own
    reading of it (``choir.js`` ``syllabify``, mobile ``lib/choir.ts``): a syllable with a trailing
    ``-`` when another of its word follows, ``_`` where a syllable is held over one more note, ``""``
    where a note before the first word is blank.  The staff's lyrics are built from these, so the
    words under the staff and under the solfa are the same entries, never two layings that drift."""
    out: list[str] = []
    for word in (underlay or "").split():
        pieces = [p for p in word.split("-") if p]
        for i, piece in enumerate(pieces):
            for j, h in enumerate(piece.split("_")):
                out.append((h + "-" if i < len(pieces) - 1 else h) if j == 0 else "_")
    return out


# ── The words under the staff ────────────────────────────────────────────────────────────────────


def attach_to_musicxml(musicxml: str, underlay: str) -> str:
    """``musicxml`` with the underlay's words under its notes, one ``<lyric>`` a note's first head.

    The heads are paired with the notes the way the clients pair them (``musicxml.js``
    ``wordsFor``): in time order, skipping rests, chord tones, grace notes and the heads tied on
    from an earlier one.  A syllable's ``<syllabic>`` is ``begin`` on its word's first, ``middle``
    between, ``end`` on its last and ``single`` alone; a held syllable (``_``) and a blank (``""``)
    get no lyric, so the word is sung once and held, as a hymn book prints a melisma.  The input
    is returned unchanged when there is nothing to lay, it is not a score, the heads do not number
    the syllables, or the staff already carries words: a word under the wrong note is worse than
    no word there, and two layings under one note worse than one.
    """
    import xml.etree.ElementTree as ET

    syllables = per_note_syllables(underlay)
    if not syllables or not musicxml:
        return musicxml
    head, sep, body = musicxml.partition("<score-partwise")
    if not sep:
        return musicxml
    try:
        root = ET.fromstring(sep + body)
    except ET.ParseError:
        return musicxml
    part = root.find("part")
    if part is None:
        return musicxml
    heads: list = []
    for measure in part.findall("measure"):
        for note in measure.findall("note"):
            if note.find("rest") is not None or note.find("chord") is not None or note.find("grace") is not None:
                continue
            if any(t.get("type") == "stop" for t in note.findall("tie")):
                continue
            heads.append(note)
    if len(heads) != len(syllables):
        return musicxml
    # A staff that already carries words keeps them: laying a second set over them would put two
    # words under one note, and the first laying is the one the sheet was filed with.
    if any(note.find("lyric") is not None for note in heads):
        return musicxml
    word_open = False
    for note, entry in zip(heads, syllables):
        if not entry or entry == "_":
            word_open = False
            continue
        if entry.endswith("-"):
            text, syllabic = entry[:-1], "middle" if word_open else "begin"
            word_open = True
        else:
            text, syllabic = entry, "end" if word_open else "single"
            word_open = False
        if not text:
            continue
        lyric = ET.Element("lyric", {"number": "1"})
        ET.SubElement(lyric, "syllabic").text = syllabic
        ET.SubElement(lyric, "text").text = text
        # MusicXML's order inside a note: the lyrics after the notations, before <play> and <listen>.
        after = next((i for i, child in enumerate(note) if child.tag in ("play", "listen")), len(note))
        note.insert(after, lyric)
    return head + ET.tostring(root, encoding="unicode")


def build(lines: list[Line], result, sections: list[dict] | None, source: str = "heard") -> dict | None:
    """The result's ``words``: ``lines`` with their kind, the sung words under the notes, the sung
    stretches where no word was heard (``unheard``), and where the words came from (``source``: "heard",
    Whisper's, or "lrclib", the song's published lyrics: ``published_or_heard``)."""
    sung = [(s["start"], s["end"]) for s in (sections or []) if s["kind"] == "sung"]
    unheard = _unheard(sung, lines)
    if not lines and not unheard:
        return None

    def kind(a: float, b: float) -> str:
        rapped = sum(max(0.0, min(b, s["end"]) - max(a, s["start"])) for s in (sections or []) if s["kind"] == "rapped")
        return "rapped" if rapped > 0.5 * max(1e-6, b - a) else "sung"

    out_lines = [{"start": round(l.start, 2), "end": round(l.end, 2), "kind": kind(l.start, l.end),
                  "text": " ".join(w.text for w in l.words).strip()} for l in lines]
    sung_words = [w for l, o in zip(lines, out_lines) if o["kind"] == "sung" for w in l.words]
    under = underlay(note_seconds(result), sung_words) if result.notes and sung_words else ""
    return {"underlay": under, "lines": out_lines, "unheard": unheard, "source": source}


def _unheard(sung: list[tuple[float, float]], lines: list[Line]) -> list[dict]:
    """The stretches of ``sung`` at least ``UNHEARD_MIN_SECONDS`` long with no word heard in them."""
    words = [(w.start, w.end) for l in lines for w in l.words]
    out = []
    for a, b in sung:
        inside = sorted((max(a, ws), min(b, we)) for ws, we in words if we > a and ws < b)
        cursor = a
        for ws, we in inside + [(b, b)]:
            if ws - cursor >= UNHEARD_MIN_SECONDS:
                out.append({"start": round(cursor, 2), "end": round(ws, 2)})
            cursor = max(cursor, we)
    return out


# ── The published words, where they clearly belong to the recording ─────────────────────────────
#
# A song's published lyrics (``lyrics_lookup``: LRCLIB's, line-timed on the track's clock) are better text than
# what Whisper hears: it hears sung Pidgin weakly and writes no Yoruba.  They are taken only when they and what was
# heard plainly agree: enough of the heard words found in them, in order, at one offset into the track.  The
# published words then take the clip's clock: one matched keeps the time it was heard at, one that was not (a
# Yoruba line, a misheard word) is placed between its matched neighbours by where its line puts it.

# Taken only with at least this many heard words found among the published ones in runs of PUBLISHED_RUN or
# more running (a different song shares scattered words with any clip, you, like, dey, baby, seldom three in a
# row), each where the one offset into the track puts it...
PUBLISHED_MIN_MATCHED = 6
PUBLISHED_RUN = 3
# ...making at least this share of the different words heard.  On 19 store previews of Nigerian songs, each
# against the other 18 songs' lyrics (342 pairs), a wrong song never had more than one run of 3 (at most 0.14 of
# a clip's different words); the 15 songs whose own were taken had 6 to 69 (0.17 and up: Whisper mishears or
# misses their Yoruba and Igbo lines, which is why they are wanted).
PUBLISHED_MIN_SHARE = 0.15
# A matched pair pins its published words to the times they were heard only this near where the offset puts them
# (on those previews, words in runs of three sat within 0.7 s of it 95 times in 100, pairs within 1.6 s 90).
PAIR_DRIFT = 1.5
# A word counts towards the offset only at this length or longer (I, oh, na, go are in every song).
OFFSET_WORD_MIN_LETTERS = 3
# The offset is the one most heard words agree on, within this window (seconds).
OFFSET_WINDOW = 2.0
# A clip's own start (a linked section) is trusted within this, when the song's length matches the published one's.
PRIOR_SLACK = 3.0
# A matched word lies within this of where its line, at the offset, puts it; further is a coincidence.
MATCH_DRIFT = 5.0
# A published line's words are spread over at most this many seconds a syllable (a line before a long break
# "lasts" until the next line), and at least LINE_MIN_SECONDS.
LINE_SECONDS_PER_SYLLABLE = 0.45
LINE_MIN_SECONDS = 1.5
# Published words this far outside the clip are not looked at.
CLIP_MARGIN = 4.0
# How long a word not heard is given at most.
UNHEARD_WORD_MAX_SECONDS = 1.0
SONG_LENGTH_TOLERANCE = 3.0


@dataclass(frozen=True)
class PublishedFit:
    lines: list[Line]
    offset: float  # the clip's start on the track's clock
    matched: int
    heard: int  # the different words heard (a model stuck on "eee eee eee" heard one)
    in_runs: int  # matched words in runs of PUBLISHED_RUN or more running


@dataclass
class _PubWord:
    line: int
    text: str
    key: str
    optional: bool  # in brackets: an ad-lib or a backing vocal, kept only when heard
    est: float = 0.0  # its time on the track's clock, from its line


def _key(word: str) -> str:
    from app.pipeline.lyrics_lookup import fold

    return fold(word).replace(" ", "")


def _published_words(lrc_lines) -> list[_PubWord]:
    words: list[_PubWord] = []
    depth = 0
    for k, line in enumerate(lrc_lines):
        line_words = []
        for raw in line.text.split():
            opened = raw.count("(") + raw.count("[")
            optional = depth > 0 or opened > 0
            depth = max(0, depth + opened - raw.count(")") - raw.count("]"))
            text = raw.strip("()[]")
            if key := _key(text):
                line_words.append(_PubWord(k, text, key, optional))
        depth = 0  # a bracket never runs across lines
        counts = [max(1, len(syllables(w.text))) for w in line_words]
        total = sum(counts) or 1
        cap = max(LINE_MIN_SECONDS, LINE_SECONDS_PER_SYLLABLE * total)
        end = min(line.end, line.start + cap) if line.end is not None else line.start + cap
        done = 0
        for w, n in zip(line_words, counts):
            w.est = line.start + (end - line.start) * done / total
            done += n
        words.extend(line_words)
    return words


def _offset(pub: list[_PubWord], heard: list[Word], prior: float | None) -> float | None:
    """The track time of the clip's start that most heard words agree on (each counted once), or None."""
    at: dict[str, list[float]] = {}
    for p in pub:
        if len(p.key) >= OFFSET_WORD_MIN_LETTERS:
            at.setdefault(p.key, []).append(p.est)
    pairs = sorted((est - h.start, i) for i, h in enumerate(heard) for est in at.get(_key(h.text), ())
                   if prior is None or abs(est - h.start - prior) <= PRIOR_SLACK)
    if not pairs:
        return prior
    best, best_at, lo = 0, None, 0
    for hi in range(len(pairs)):
        while pairs[hi][0] - pairs[lo][0] > OFFSET_WINDOW:
            lo += 1
        found = len({i for _c, i in pairs[lo:hi + 1]})
        if found > best:
            best, best_at = found, float(np.median([c for c, _i in pairs[lo:hi + 1]]))
    return best_at


def from_published(heard: list[Line], lrc_lines, clip_seconds: float, clip_start: float | None = None) -> PublishedFit | None:
    """The published lines (``lyrics_lookup.LrcLine``) on the clip's clock, or None when they do not clearly belong
    to the words heard.  ``clip_start``: where the clip starts in the track, when known (a linked section of the
    song itself); else it is worked out from the words."""
    import bisect
    import difflib

    heard_words = [w for l in heard for w in l.words if _key(w.text)]
    pub = _published_words(lrc_lines)
    if len(heard_words) < PUBLISHED_MIN_MATCHED or not pub:
        return None
    offset = _offset(pub, heard_words, clip_start)
    if offset is None:
        return None
    near = [p for p in pub if -CLIP_MARGIN <= p.est - offset <= clip_seconds + CLIP_MARGIN]
    blocks = difflib.SequenceMatcher(None, [p.key for p in near], [_key(w.text) for w in heard_words],
                                     autojunk=False).get_matching_blocks()
    # Runs of matched words, each in time with the offset.
    runs: list[list[tuple[int, Word]]] = []
    for a, b, n in blocks:
        run: list[tuple[int, Word]] = []
        for d in range(n + 1):
            if d < n and abs(near[a + d].est - offset - heard_words[b + d].start) <= MATCH_DRIFT:
                run.append((a + d, heard_words[b + d]))
                continue
            if run:
                runs.append(run)
            run = []
    matched = sum(len(r) for r in runs)
    in_runs = sum(len(r) for r in runs if len(r) >= PUBLISHED_RUN)
    distinct = len({_key(w.text) for w in heard_words})
    if in_runs < PUBLISHED_MIN_MATCHED or in_runs < PUBLISHED_MIN_SHARE * distinct:
        return None
    # The offset again, from the words matched in runs alone.
    offset = float(np.median([near[j].est - w.start for r in runs if len(r) >= PUBLISHED_RUN for j, w in r]))
    # The published words are pinned to the clip's clock by the heard words matched in runs of three or more, and
    # of two that sit where the offset puts them; a word matched alone ("I", "you"), or a pair out of place (a
    # misheard "high note" read as the next line's "I know"), is as often another line's and is placed as any
    # unheard word is.
    anchors: dict[int, Word] = {j: w for r in runs if len(r) >= PUBLISHED_RUN or (
        len(r) >= 2 and all(abs(near[j].est - offset - w.start) <= PAIR_DRIFT for j, w in r)) for j, w in r}
    order = sorted(anchors)
    starts: list[float | None] = []
    for j, p in enumerate(near):
        if j in anchors:
            starts.append(anchors[j].start)
            continue
        if p.optional:
            starts.append(None)
            continue
        at = bisect.bisect(order, j)
        before = order[at - 1] if at else None
        after = order[at] if at < len(order) else None
        if before is not None and after is not None and near[after].est > near[before].est:
            t0, t1 = anchors[before].start, anchors[after].start
            e0, e1 = near[before].est, near[after].est
            starts.append(t0 + (t1 - t0) * (p.est - e0) / (e1 - e0))
        elif before is not None:
            starts.append(anchors[before].start + (p.est - near[before].est))
        elif after is not None:
            starts.append(anchors[after].start - (near[after].est - p.est))
        else:
            starts.append(p.est - offset)
    # Never before the word ahead of it.
    last = -1e9
    for j, t in enumerate(starts):
        if t is not None:
            starts[j] = last = max(t, last + 0.01)
    kept = [(j, t) for j, t in enumerate(starts) if t is not None and 0.0 <= t < clip_seconds]
    by_line: dict[int, list[Word]] = {}
    for n, (j, t) in enumerate(kept):
        following = kept[n + 1][1] if n + 1 < len(kept) else clip_seconds
        if j in anchors:
            end = min(anchors[j].end, following) if following > t else anchors[j].end
            word = Word(t, max(end, t + 0.05), near[j].text, anchors[j].prob)
        else:
            word = Word(t, max(t + 0.05, min(following, t + UNHEARD_WORD_MAX_SECONDS)), near[j].text, 0.0)
        by_line.setdefault(near[j].line, []).append(word)
    lines = [Line(ws[0].start, ws[-1].end, tuple(ws)) for _k, ws in sorted(by_line.items())]
    return PublishedFit(lines, round(offset, 2), matched, distinct, in_runs) if lines else None


def published_or_heard(heard: list[Line], song: dict | None, clip_seconds: float, log=None) -> tuple[list[Line], str]:
    """The words to lay: the song's published lyrics where they clearly belong to this recording, else ``heard``;
    and which they are ("lrclib" or "heard").  ``song``: ``title``, ``artist``, the whole track's ``duration`` and the
    clip's ``start`` in it, when known (a store preview's start is not)."""
    from app.pipeline import lyrics_lookup

    if not heard or not song or not song.get("title") or not song.get("artist"):
        return heard, "heard"
    duration = song.get("duration") or None
    published = lyrics_lookup.find(song["title"], song["artist"], duration)
    if published is None:
        return heard, "heard"
    start = song.get("start")
    trusted = (start is not None and duration and published.duration
               and abs(duration - published.duration) <= SONG_LENGTH_TOLERANCE)
    try:
        fit = from_published(heard, published.lines, clip_seconds, float(start) if trusted else None)
    except Exception as exc:  # noqa: BLE001 - what was heard stands
        if log:
            log(f"published lyrics not laid: {exc!r}")
        return heard, "heard"
    if log:
        log(f"published lyrics {'taken' if fit else 'refused'}: "
            + (f"offset={fit.offset} matched={fit.matched}/{fit.heard}" if fit else f"heard={sum(len(l.words) for l in heard)}"))
    return (fit.lines, "lrclib") if fit else (heard, "heard")


def _main(argv: list[str]) -> int:
    vocal_path, out = Path(argv[0]), Path(argv[1])
    lines = _hear_here(vocal_path)
    out.write_text(json.dumps([{"start": l.start, "end": l.end, "words": [w.__dict__ for w in l.words]}
                               for l in lines]), encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(_main(sys.argv[1:]))
