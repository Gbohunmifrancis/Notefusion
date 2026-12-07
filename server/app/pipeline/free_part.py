"""The free part of a finished sheet: the notes that start in its first seconds, and what is made of them.

A free account is read in full (the worker's one pass) but sees only the start of its sheet until the take
is paid for.  ``cut`` makes that start from a finished ``TranscriptionResult`` without reading anything again:
the kept notes are the originals, never relabelled, and everything a client draws from them is made afresh by
the engine's own renderers, so the cut reads exactly as the whole does:

* the solfa lines by ``solfa_render.render_lines`` under the result's own header;
* the staff by cutting the finished MusicXML (words and all, as the queue attached them) after the last kept
  note and its tied-on heads, the last bar filled out with a rest so no bar is short, the chord symbols made
  afresh by ``chords.add_harmony`` from the kept chords;
* the words by laying the kept notes' entries of the underlay back as an underlay string;
* the chords clipped where the kept notes end.

A note's time in the recording is what the clients play it at (``web-site/assets/backing-clock.js``
``audioTimeOfBeat``): through ``beat_times_sec`` when there is a usable map, else ``beat_origin_sec`` and the tempo.
"""

import dataclasses
import logging
import math
import xml.etree.ElementTree as ET

from app.pipeline import chords as chord_module
from app.pipeline import lyrics, solfa_render

logger = logging.getLogger(__name__)

_EPS = 1e-6


def _beat_map(result) -> list[float] | None:
    """``beat_times_sec`` when it is usable (finite and increasing), as the clients judge it."""
    times = result.beat_times_sec
    if not times:
        return None
    if any(not isinstance(t, (int, float)) or not math.isfinite(t) for t in times):
        return None
    if any(b <= a for a, b in zip(times, times[1:])):
        return None
    return [float(t) for t in times]


def time_of_beat(result, beat: float) -> float:
    """Where notation beat ``beat`` falls in the recording, in seconds (``audioTimeOfBeat``)."""
    tempo = float(result.tempo)
    spb = 60.0 / (tempo if math.isfinite(tempo) and tempo > 0 else 120.0)
    t = _beat_map(result)
    if t is None:
        return float(result.beat_origin_sec or 0.0) + beat * spb
    if len(t) == 1:
        return t[0] + beat * spb
    last = len(t) - 1
    if beat <= 0:
        return t[0] + beat * (t[1] - t[0])
    if beat >= last:
        return t[last] + (beat - last) * (t[last] - t[last - 1])
    i = int(math.floor(beat))
    return t[i] + (beat - i) * (t[i + 1] - t[i])


def cut(result, seconds: float) -> dict | None:
    """The free part of ``result``: its notes that start before ``seconds`` of the recording, as
    ``{"seconds", "notes", "solfa_lines", "musicxml", "words", "chords", "hidden_seconds"}`` in the result's own
    shapes (``hidden_seconds``: what of the take the cut leaves out, 0 when the take is no longer than the cut).
    None when there is nothing to show: no notes, or none that start in the first ``seconds``.  A staff that
    cannot be matched to the notes is ``""``, never the whole staff."""
    notes = list(result.notes or [])
    if not notes or not result.solfa_lines:
        return None
    keep = [i for i, n in enumerate(notes) if time_of_beat(result, float(n.start_beat)) < seconds]
    if not keep:
        return None
    kept = [notes[i] for i in keep]
    end_beat = max(float(n.start_beat) + float(n.dur_beats) for n in kept)
    whole_end = max(time_of_beat(result, float(n.start_beat) + float(n.dur_beats)) for n in notes)
    length = max(float(result.song_duration_sec or 0.0), whole_end)
    kept_chords = _chords_to(result.chords, end_beat)
    return {
        "seconds": float(seconds),
        "notes": [dataclasses.asdict(n) for n in kept],
        "solfa_lines": solfa_render.render_lines(
            kept, result.solfa_lines[0], time_signature=result.time_signature,
            divisions_per_beat=solfa_render.divisions_for(notes)),
        "musicxml": _staff(result.musicxml, len(notes), keep, kept_chords),
        "words": _words(result.words, keep, seconds),
        "chords": [dataclasses.asdict(c) for c in kept_chords] if kept_chords is not None else None,
        "hidden_seconds": round(max(0.0, length - seconds), 1),
    }


# ── Chords ───────────────────────────────────────────────────────────────────────────────────────────────


def _chords_to(chords, end_beat: float):
    """The chords that start before ``end_beat``, the last ones clipped to end there; None without chords."""
    if chords is None:
        return None
    out = []
    for c in chords:
        if c.start_beat < end_beat - _EPS:
            out.append(dataclasses.replace(c, dur_beats=min(c.dur_beats, end_beat - c.start_beat)))
    return out


# ── Words ────────────────────────────────────────────────────────────────────────────────────────────────


def _words(words: dict | None, keep: list[int], seconds: float) -> dict | None:
    """The words of the kept notes: their entries of the underlay, the lines that start in the cut and the
    unheard stretches inside it."""
    if not words:
        return None
    entries = lyrics.per_note_syllables(words.get("underlay") or "")
    return {
        "underlay": _underlay_of([entries[i] for i in keep if i < len(entries)]),
        "lines": [dict(line) for line in words.get("lines") or [] if line["start"] < seconds],
        "unheard": [{**u, "end": min(u["end"], seconds)} for u in words.get("unheard") or [] if u["start"] < seconds],
        "source": words.get("source", "heard"),
    }


def _underlay_of(entries: list[str]) -> str:
    """``lyrics.per_note_syllables`` read back as an underlay string (its inverse): a held syllable's ``_`` goes
    before the ``-`` that joins it to the next one, and a word left open by the cut is closed."""
    tokens: list[str] = []
    cur: str | None = None

    def flush() -> None:
        nonlocal cur
        if cur:
            tokens.append(cur)
        cur = None

    for entry in entries:
        if entry == "":
            flush()
            cur = ""
        elif entry == "_":
            cur = cur or ""
            cur = cur[:-1] + "_-" if cur.endswith("-") else cur + "_"
        else:
            if cur is not None and not cur.endswith("-"):
                flush()
            cur = (cur or "") + entry
    if cur:
        cur = cur.rstrip("-")
    flush()
    return " ".join(tokens)


# ── The staff ────────────────────────────────────────────────────────────────────────────────────────────


def _is_head(note) -> bool:
    """A note the way ``lyrics.attach_to_musicxml`` pairs them with the result's notes: not a rest, a chord
    tone, a grace note or the head tied on from an earlier one."""
    return (note.find("rest") is None and note.find("chord") is None and note.find("grace") is None
            and not any(t.get("type") == "stop" for t in note.findall("tie")))


def _staff(musicxml: str, note_count: int, keep: list[int], chords) -> str:
    """``musicxml`` cut after its last kept note and that note's tied-on heads."""
    n = len(keep)
    head, sep, body = (musicxml or "").partition("<score-partwise")
    if not sep or keep != list(range(n)):
        return ""
    try:
        root = ET.fromstring(sep + body)
    except ET.ParseError:
        return ""
    part = root.find("part")
    if part is None or sum(1 for m in part.findall("measure") for x in m.findall("note") if _is_head(x)) != note_count:
        logger.warning("free part: the staff's heads do not number the notes; no staff is made")
        return ""

    seen, done, tied, last = 0, False, False, None
    for measure in part.findall("measure"):
        for child in list(measure):
            if child.tag == "harmony":
                measure.remove(child)  # made afresh from the kept chords below
            elif child.tag != "note":
                if done:
                    measure.remove(child)
            elif done:
                is_tie_on = (child.find("rest") is None and child.find("chord") is None
                             and any(t.get("type") == "stop" for t in child.findall("tie")))
                if is_tie_on and tied:
                    tied = any(t.get("type") == "start" for t in child.findall("tie"))
                    last = measure
                else:
                    measure.remove(child)
            else:
                if _is_head(child):
                    seen += 1
                    tied = any(t.get("type") == "start" for t in child.findall("tie"))
                    done = seen == n
                last = measure
    ended = False
    for measure in part.findall("measure"):
        if ended:
            part.remove(measure)
        elif measure is last:
            ended = True
    _fill_last_bar(part, last)
    return chord_module.add_harmony(head + ET.tostring(root, encoding="unicode"), chords or [])


def _fill_last_bar(part, last) -> None:
    """The last bar's silence after the cut, as a rest, so the bar still adds up to its time signature."""
    if last is None or last.get("implicit") == "yes":
        return
    divisions, beats, beat_type = 1, 4, 4
    for measure in part.findall("measure"):
        attrs = measure.find("attributes")
        if attrs is not None:
            if attrs.find("divisions") is not None:
                divisions = int(attrs.find("divisions").text)
            time = attrs.find("time")
            if time is not None:
                beats, beat_type = int(time.find("beats").text), int(time.find("beat-type").text)
        if measure is last:
            break
    bar = round(beats * 4 / beat_type * divisions)
    used = sum(int(x.find("duration").text) for x in last.findall("note")
               if x.find("chord") is None and x.find("duration") is not None)
    if used < bar:
        rest = ET.SubElement(last, "note")
        ET.SubElement(rest, "rest")
        ET.SubElement(rest, "duration").text = str(bar - used)
