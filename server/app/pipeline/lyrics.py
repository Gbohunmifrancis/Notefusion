"""A song's words, heard on its separated vocal and laid under its notes.

Whisper (``faster-whisper``, the ``small`` model, int8 on the CPU) listens to the vocal stem in a
child process, as the separation runs, so its memory (under 1 GB) goes back when it is done. It
is told the language is English (``NF_LYRICS_LANGUAGE``): left to guess, it took a Nigerian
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


def hear(vocal_path: Path) -> list[Line]:
    """The lines Whisper hears in ``vocal_path``, in a child process; [] when it hears none or fails."""
    with tempfile.TemporaryDirectory(prefix="nf-lyrics-") as work:
        out = Path(work) / "lines.json"
        cmd = [sys.executable, "-m", "app.pipeline.lyrics", str(vocal_path), str(out)]
        try:
            done = subprocess.run(cmd, capture_output=True, timeout=CHILD_TIMEOUT_SECONDS, check=False)
        except subprocess.TimeoutExpired:
            print("[notefusion] lyrics: Whisper did not finish in time", flush=True)
            return []
        if done.returncode != 0 or not out.exists():
            print(f"[notefusion] lyrics: Whisper failed ({done.returncode}): {done.stderr.decode(errors='replace')[-300:]}",
                  flush=True)
            return []
        raw = json.loads(out.read_text(encoding="utf-8"))
    return [Line(l["start"], l["end"], tuple(Word(**w) for w in l["words"])) for l in raw]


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
    clean = re.sub(r"[^\w'’]", "", word, flags=re.UNICODE).replace("’", "'")
    if not clean:
        return []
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


def build(lines: list[Line], result, sections: list[dict] | None) -> dict | None:
    """The result's ``words``: ``lines`` with their kind, the sung words under the notes, and the sung
    stretches where no word was heard (``unheard``)."""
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
    return {"underlay": under, "lines": out_lines, "unheard": unheard}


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


def _main(argv: list[str]) -> int:
    vocal_path, out = Path(argv[0]), Path(argv[1])
    lines = _hear_here(vocal_path)
    out.write_text(json.dumps([{"start": l.start, "end": l.end, "words": [w.__dict__ for w in l.words]}
                               for l in lines]), encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(_main(sys.argv[1:]))
