"""A song's sheet from its second reading: SheetSage2's notes and bar lines, checked and completed by our own.

On real singers over a band (``tests/accuracy/sheetsage_songs.py``) SheetSage2 names the sung notes far better
than our note-by-note reading of the separated voice does, finds more of them, and puts them in the right bars;
what it gets wrong is what ours gets right, so the sheet is made of both:

  its     which notes are sung, in what order, and where its bars begin (it finds the pickup where ours often
          does not)
  ours    the clock (its notes come in the right order, 332 of 332 on one song, but on a long song up to a
          second off the recording's time, its beats with them: ``on_our_clock`` sets both right by our note
          starts); the octave (it wrote every one of those singers an octave up); the tempo and the
          beats (it read a slow song at double time, and on others dropped or added a beat along the way, so
          that every bar after was a beat out: its notes are laid on our beats, and only where its bar lines
          fall in our bar is taken from it, ``bar_phase``); the doh and the question about it,
          the rapped stretches left out, the words, the backing, the chords
  both    the check: its line is taken only when it and our own reading name the same notes in the stretches
          both wrote (``agreement``); a line that is not the singer we heard is not used, and the sheet is our
          own as before.  How far they agree is the sheet's confidence, note by note.

Pure of any model: ``Reading`` in, our own ``TranscriptionResult`` in, a ``TranscriptionResult`` out (or None).
"""

from __future__ import annotations

import base64
import tempfile
from collections import Counter
from collections.abc import Sequence
from dataclasses import dataclass, replace
from pathlib import Path

import numpy as np

from app.config import TEMP_PREFIX, settings
from app.pipeline.sheetsage import Reading, chord_of

#: The grid: sixteenths of a quarter beat, which is SheetSage2's own.
STEP = 0.25
#: Fewer sung notes than this are no line to make a sheet of.
MIN_NOTES = 8
#: Their tempo is ours, double ours or half ours within this ratio; anything else and the two do not hear the
#: same beat, and the sheet stays ours.
LEVEL_BAND = 1.12
#: Their bar lines are taken (on our beats) when this share of them fall at one place in our bar, to the
#: eighth, and there are this many; otherwise the bars are our own.
BAR_SHARE = 0.5
BAR_MIN_LINES = 3
BAR_STEP = 0.5
#: A tempo is measured across this many beats at a time: their beat times are coarse one to the next.
TEMPO_SPAN = 16
#: The two readings are compared where both wrote a note.  Their line is taken when they name the same pitch
#: class for this share of that time ...
MIN_AGREEMENT = 0.6
#: ... over at least this many seconds; with less to compare (our own reading found little) it is taken only
#: when ours is thin beside it (``THIN_SHARE`` of its notes), which is the sheet ours fails on.
MIN_COMPARED_SECONDS = 4.0
THIN_SHARE = 0.4
#: Their clock wanders: on a long song their notes come in the right order but up to a second off the
#: recording's time after the first half minute, their beats with them.  It is set right by ours, whose note
#: starts are read off the audio: a note of theirs is one of ours when the two name the same pitch class within
#: this many seconds ...
MAX_WANDER_SECONDS = 1.5
#: ... the correction at a note is the median over this many matched notes around it (one mis-cut note of ours
#: moves nothing) ...
WANDER_SMOOTH = 9
#: ... and it is made only when this share of the shorter line is matched, and this many notes.
WANDER_MIN_MATCHED = 0.4
WANDER_MIN_NOTES = 8
#: A note's confidence: both readings name it; only theirs wrote one there; ours names another note there.
CONFIRMED, UNCONFIRMED, DISPUTED = 1.0, 0.8, 0.5


@dataclass(frozen=True)
class Agreement:
    """How their line and ours compare where both wrote a note."""

    #: Share of the compared time on which both name the same pitch class.
    share: float
    #: Seconds on which both wrote a note.
    seconds: float
    #: Whole octaves to move their line by to sit where ours is (the commonest among the agreeing notes).
    octaves: int
    #: Per note of theirs: ``CONFIRMED``, ``UNCONFIRMED`` or ``DISPUTED``.
    marks: tuple[float, ...]


@dataclass(frozen=True)
class Line:
    """Their sung line laid on quarter beats: beat 0 is the start of the bar its first note is in."""

    #: (start beat, length in beats, MIDI pitch, confidence), on the sixteenth grid, none overlapping.
    notes: tuple[tuple[float, float, int, float], ...]
    bpm: float
    meter: str
    #: The time in the recording of quarter beat i, i = 0..n past the last note's end.
    beat_times: tuple[float, ...]
    #: The key they heard, named as ours are ("Bb major"); None when they named none.
    key: str | None = None
    #: Their chords on the same beats: (start beat, length in beats, root, quality, bass or None), to the half
    #: beat, from bar 0 to the end of the last note.
    chords: tuple[tuple[float, float, int, str, int | None], ...] = ()
    #: Beat 0 on a clock that keeps ``bpm`` throughout (what a sheet's ``beat_origin_sec`` is); None when it is
    #: simply the first of ``beat_times``.
    origin: float | None = None
    #: True when the line was checked against our own reading and agreed with it; False when ours had too
    #: little to check it with (a thin sheet, or none), and the key is then theirs as well.
    checked: bool = True

    @property
    def pickup(self) -> float:
        return self.notes[0][0] if self.notes else 0.0


# ── Their beats ──────────────────────────────────────────────────────────────────────────────────


def _index_of(times, beats: np.ndarray, step: float | None = None) -> np.ndarray:
    """Seconds -> beat number (fractional), straight through each pair of beats and on past both ends: at
    ``step`` seconds a beat when given, else as the first and the last pair run (one pair of a beat map that
    is a little long or short would put a pickup bar a quarter second out)."""
    times = np.asarray(times, dtype=float)
    number = np.arange(beats.size, dtype=float)
    out = np.interp(times, beats, number)
    out = np.where(times < beats[0], (times - beats[0]) / (step or beats[1] - beats[0]), out)
    return np.where(times > beats[-1], number[-1] + (times - beats[-1]) / (step or beats[-1] - beats[-2]), out)


def _time_of(index, beats: np.ndarray, step: float | None = None) -> np.ndarray:
    index = np.asarray(index, dtype=float)
    number = np.arange(beats.size, dtype=float)
    out = np.interp(index, number, beats)
    out = np.where(index < 0, beats[0] + index * (step or beats[1] - beats[0]), out)
    return np.where(index > number[-1], beats[-1] + (index - number[-1]) * (step or beats[-1] - beats[-2]), out)


def their_bpm(reading: Reading) -> float:
    """Quarter beats a minute of their beats (a beat of x/8 is an eighth)."""
    beats = np.asarray(reading.beats, dtype=float)
    span = max(1, min(TEMPO_SPAN, beats.size - 1))
    period = float(np.median(beats[span:] - beats[:-span])) / span
    return 60.0 / period * (4.0 / _denominator(reading.meter))


def _denominator(meter: str | None) -> int:
    try:
        return int((meter or "4/4").split("/")[1])
    except (IndexError, ValueError):
        return 4


def _numerator(meter: str | None) -> int:
    try:
        return int((meter or "4/4").split("/")[0])
    except (IndexError, ValueError):
        return 4


def level(theirs: float, ours: float) -> float | None:
    """How many of their beats make one of ours: 1.0 at the same tempo, 2.0 when theirs is double (a slow song
    read at double time), 0.5 when theirs is half; None when the two are no such ratio apart."""
    if theirs <= 0.0 or ours <= 0.0:
        return None
    ratio = theirs / ours
    for factor in (1.0, 2.0, 0.5):
        if factor / LEVEL_BAND <= ratio <= factor * LEVEL_BAND:
            return factor
    return None


# ── The two readings side by side ────────────────────────────────────────────────────────────────


def our_spans(ours) -> list[tuple[float, float, int]]:
    """Our sheet's notes as (start, end, MIDI) in seconds of the recording: through its beat map when it has
    one, else at its tempo from its beat 0."""
    spb = 60.0 / float(ours.tempo)
    origin = float(ours.beat_origin_sec)
    starts = np.array([n.start_beat for n in ours.notes], dtype=float)
    ends = starts + np.array([n.dur_beats for n in ours.notes], dtype=float)
    beat_map = getattr(ours, "beat_times_sec", None)
    if beat_map and len(beat_map) >= 2:
        grid = np.asarray(beat_map, dtype=float)
        a, b = _time_of(starts, grid), _time_of(ends, grid)
    else:
        a, b = origin + starts * spb, origin + ends * spb
    return [(float(s), float(e), int(n.pitch_midi)) for s, e, n in zip(a, b, ours.notes)]


def agreement(theirs: Sequence[tuple[float, float, int]], ours: Sequence[tuple[float, float, int]]) -> Agreement:
    """Their notes against ours on the recording's clock (both (start, end, MIDI) in seconds, in time order)."""
    same = compared = 0.0
    octaves: Counter[int] = Counter()
    marks = []
    j = 0
    for start, end, pitch in theirs:
        while j < len(ours) and ours[j][1] <= start:
            j += 1
        agree = differ = 0.0
        k = j
        while k < len(ours) and ours[k][0] < end:
            overlap = min(end, ours[k][1]) - max(start, ours[k][0])
            if overlap > 0.0:
                if (ours[k][2] - pitch) % 12 == 0:
                    agree += overlap
                    octaves[(ours[k][2] - pitch) // 12] += overlap
                else:
                    differ += overlap
            k += 1
        same += agree
        compared += agree + differ
        marks.append(UNCONFIRMED if agree + differ <= 0.0 else CONFIRMED if agree >= differ else DISPUTED)
    return Agreement(share=same / compared if compared > 0.0 else 0.0, seconds=compared,
                     octaves=octaves.most_common(1)[0][0] if octaves else 0, marks=tuple(marks))


def matched(theirs: Sequence[tuple[float, float, int]], ours: Sequence[tuple[float, float, int]],
            within: float = MAX_WANDER_SECONDS) -> list[tuple[int, int]]:
    """The notes of theirs that are notes of ours, as (their index, our index), both rising: the longest run
    of pairs that name the same pitch class within ``within`` seconds of each other, nearer pairs preferred."""
    size = len(ours)
    tree: list[tuple[float, int]] = [(0.0, -1)] * (size + 1)  # prefix maximum of (weight, pair) over our notes

    def best_before(j: int) -> tuple[float, int]:
        found = (0.0, -1)
        while j > 0:
            if tree[j][0] > found[0]:
                found = tree[j]
            j -= j & -j
        return found

    def put(j: int, value: tuple[float, int]) -> None:
        j += 1
        while j <= size:
            if value[0] > tree[j][0]:
                tree[j] = value
            j += j & -j

    pairs: list[tuple[int, int, int]] = []  # (their index, our index, the pair before it)
    low = 0
    for i, (start, _end, pitch) in enumerate(theirs):
        while low < size and ours[low][0] < start - within:
            low += 1
        candidates = []
        j = low
        while j < size and ours[j][0] <= start + within:
            if (ours[j][2] - pitch) % 12 == 0:
                candidates.append(j)
            j += 1
        # Latest first, so a pair of this note is never chained to another pair of the same note.
        for j in reversed(candidates):
            weight, before = best_before(j)
            pairs.append((i, j, before))
            put(j, (weight + 1.0 - 0.5 * abs(ours[j][0] - start) / within, len(pairs) - 1))
    chain = []
    at = best_before(size)[1]
    while at >= 0:
        i, j, at = pairs[at]
        chain.append((i, j))
    return chain[::-1]


def on_our_clock(reading: Reading, ours_spans: Sequence[tuple[float, float, int]]) -> Reading:
    """``reading`` with its times set right by ours: where their notes are ours (``matched``), how far theirs
    start from ours says how far their clock is off there, and their notes, beats and bar lines are moved by
    it.  Unchanged when too few notes match to say (a line that is not the one we heard is left to fail the
    check as it is)."""
    pairs = matched(reading.vocal, ours_spans)
    if len(pairs) < max(WANDER_MIN_NOTES, WANDER_MIN_MATCHED * min(len(reading.vocal), len(ours_spans))):
        return reading
    at = np.array([reading.vocal[i][0] for i, _j in pairs])
    off = np.array([ours_spans[j][0] - reading.vocal[i][0] for i, j in pairs])
    half = WANDER_SMOOTH // 2
    smooth = np.array([np.median(off[max(0, k - half):k + half + 1]) for k in range(off.size)])
    at, keep = np.unique(at, return_index=True)
    smooth = smooth[keep]

    def moved(times) -> np.ndarray:
        times = np.asarray(times, dtype=float)
        out = times + np.interp(times, at, smooth)
        # Still in order: a correction that changes faster than the notes come would cross two of them.
        for k in range(1, out.size):
            if out[k] < out[k - 1] + 0.01:
                out[k] = out[k - 1] + 0.01
        return out

    starts = moved([n[0] for n in reading.vocal])
    ends = np.asarray([n[1] for n in reading.vocal]) + np.interp([n[1] for n in reading.vocal], at, smooth)
    vocal = tuple((float(a), float(max(b, a + 0.02)), p) for a, b, (_s, _e, p) in zip(starts, ends, reading.vocal))
    chords = tuple((float(a), float(b), label) for a, b, (_s, _e, label) in zip(
        moved([c[0] for c in reading.chords]), moved([c[1] for c in reading.chords]), reading.chords))
    return replace(reading, vocal=vocal, beats=tuple(float(t) for t in moved(reading.beats)),
                   downbeats=tuple(float(t) for t in moved(reading.downbeats)), chords=chords)


def accepted(found: Agreement, their_notes: int, our_notes: int) -> bool:
    """Whether their line is the singer we heard: the two agree where both wrote a note, or ours wrote too
    little to say and is thin beside theirs."""
    if found.seconds >= MIN_COMPARED_SECONDS:
        return found.share >= MIN_AGREEMENT
    return our_notes < THIN_SHARE * their_notes


# ── Their line on our beats ──────────────────────────────────────────────────────────────────────


def _rapped(sections: Sequence[dict] | None) -> list[tuple[float, float]]:
    return [(float(s["start"]), float(s["end"])) for s in sections or [] if s.get("kind") == "rapped"]


_MAJOR = ("C", "Db", "D", "Eb", "E", "F", "F#", "G", "Ab", "A", "Bb", "B")
_MINOR = ("C", "C#", "D", "Eb", "E", "F", "F#", "G", "G#", "A", "Bb", "B")


def key_name(key: tuple[int, str] | None) -> str | None:
    """Their key as ours are named: (10, "major") is "Bb major", (6, "minor") "F# minor"."""
    if key is None:
        return None
    return f"{(_MINOR if key[1] == 'minor' else _MAJOR)[key[0] % 12]} {key[1]}"


def line(reading: Reading, octaves: int, marks: Sequence[float], rapped: Sequence[tuple[float, float]] = (),
         checked: bool = True) -> Line | None:
    """The sung notes of ``reading`` on quarter beats of its own beats and bar lines.  ``octaves`` moves every
    pitch; ``marks`` is each note's confidence (``Agreement.marks``); notes starting in a ``rapped`` stretch
    are left out."""
    beats = np.asarray(reading.beats, dtype=float)
    if beats.size < 4 or len(reading.vocal) < MIN_NOTES:
        return None
    # Quarter beats to one of their beats.
    unit = 4.0 / _denominator(reading.meter)
    per_bar = _numerator(reading.meter) * 4.0 / _denominator(reading.meter)  # quarter beats in a written bar
    kept = [(s, e, p, m) for (s, e, p), m in zip(reading.vocal, marks)
            if not any(a <= s < b for a, b in rapped)]
    if len(kept) < MIN_NOTES:
        return None
    starts = np.round(_index_of([n[0] for n in kept], beats) * unit / STEP) * STEP
    ends = np.round(_index_of([n[1] for n in kept], beats) * unit / STEP) * STEP

    # Bar 0 starts at the last of their bar lines at or before the first note.
    downs = np.round(_index_of(reading.downbeats, beats) * unit / STEP) * STEP if reading.downbeats else np.array([0.0])
    anchor = float(downs[downs <= starts[0] + 1e-6][-1]) if np.any(downs <= starts[0] + 1e-6) else float(downs[0])
    while anchor > starts[0] + 1e-6:
        anchor -= per_bar
    while starts[0] - anchor >= per_bar - 1e-6:
        anchor += per_bar

    notes: list[tuple[float, float, int, float]] = []
    for start, end, (_s, _e, pitch, mark) in zip(starts - anchor, ends - anchor, kept):
        start = float(start)
        if notes and start <= notes[-1][0] + 1e-6:
            continue  # two notes on one sixteenth: the first is kept
        if notes and notes[-1][0] + notes[-1][1] > start:
            notes[-1] = (notes[-1][0], start - notes[-1][0], notes[-1][2], notes[-1][3])
        notes.append((start, max(STEP, float(end) - start), int(pitch) + 12 * octaves, float(mark)))
    if len(notes) < MIN_NOTES:
        return None
    last = int(np.ceil(notes[-1][0] + notes[-1][1])) + 1
    times = _time_of((anchor + np.arange(last + 1)) / unit, beats)
    return Line(notes=tuple(notes), bpm=their_bpm(reading), meter=reading.meter or "4/4",
                beat_times=tuple(round(float(t), 3) for t in times), key=key_name(reading.key), checked=checked,
                chords=_chords_of(reading, beats, unit, anchor, float(last - 1)))


def _chords_of(reading: Reading, beats: np.ndarray, unit: float, anchor: float, end: float):
    """Their chords on the line's beats, to the half beat, from bar 0 to ``end``; a chord repeated is one."""
    out: list[tuple[float, float, int, str, int | None]] = []
    for start, stop, label in reading.chords:
        chord = chord_of(label)
        if chord is None:
            continue
        a, b = (round(float(x) * unit * 2.0 - anchor * 2.0) / 2.0 for x in _index_of([start, stop], beats))
        a, b = max(a, 0.0), min(b, end)
        if b <= a:
            continue
        if out and out[-1][2:] == chord and out[-1][0] + out[-1][1] >= a - 1e-6:
            out[-1] = (out[-1][0], b - out[-1][0], *chord)
        elif not out or a >= out[-1][0] + out[-1][1] - 1e-6:
            out.append((a, b - a, *chord))
    return tuple(out)


def _our_quarters(ours, until: float) -> np.ndarray:
    """When each quarter beat of our sheet sounds (its beat map when it has one, else its tempo from its beat
    0), carried on past ``until`` seconds."""
    beat_map = getattr(ours, "beat_times_sec", None)
    if beat_map and len(beat_map) >= 2:
        grid = np.asarray(beat_map, dtype=float)
    else:
        grid = float(ours.beat_origin_sec) + 60.0 / float(ours.tempo) * np.arange(2.0)
    step = 60.0 / float(ours.tempo)
    last = int(np.ceil(float(_index_of([until], grid, step)[0]))) + 2
    return _time_of(np.arange(max(last, grid.size, 4)), grid, step)


def bar_phase(downbeats: Sequence[float], grid: np.ndarray, their_bar: float, our_bar: float,
              step: float | None = None) -> float:
    """Where in our bar (quarter beats from our own bar line, to the eighth) their bar lines fall: 0.0 when they
    fall on ours, when there are too few to say, or when they agree on no one place.  ``their_bar`` is their
    bar's length in our quarter beats: half of ``our_bar`` when they read the song at double time, and then of
    the two places in our bar the nearer our own line is taken."""
    if len(downbeats) < BAR_MIN_LINES or their_bar <= 0.0 or our_bar <= 0.0:
        return 0.0
    period = min(their_bar, our_bar)
    places = np.round((_index_of(downbeats, grid, step) % period) / BAR_STEP) * BAR_STEP % period
    place, count = Counter(float(x) for x in places).most_common(1)[0]
    if count < BAR_SHARE * len(downbeats):
        return 0.0
    choices = [place + k * period for k in range(max(1, round(our_bar / period)))]
    return min(choices, key=lambda x: min(x % our_bar, our_bar - x % our_bar)) % our_bar


def _on_our_beats(reading: Reading, grid: np.ndarray, meter: str, phase: float, step: float) -> Reading:
    """``reading`` with our beats in place of its own: the beats of ``meter`` counted off our quarter beats
    (``grid``), a bar line ``phase`` quarter beats after our own and every bar from there."""
    per_beat = 4.0 / _denominator(meter)  # quarter beats to one beat of the meter
    numerator = _numerator(meter)
    first = float(_index_of([reading.vocal[0][0]], grid, step)[0])
    last = float(_index_of([reading.vocal[-1][1]], grid, step)[0])
    bars_before = int(np.ceil(max(0.0, phase - first) / (numerator * per_beat))) + 1
    count = int(np.ceil((last - phase) / per_beat)) + numerator * (bars_before + 1) + 2
    index = phase + per_beat * (np.arange(count) - numerator * bars_before)
    times = _time_of(index, grid, step)
    return replace(reading, beats=tuple(float(t) for t in times),
                   downbeats=tuple(float(t) for t in times[::numerator]), meter=meter)


def fuse(reading: Reading | None, ours) -> Line | None:
    """Their line as the sheet's, or None to keep our own: no reading, no sung line, a tempo the two do not
    share, or a line that is not the one we heard (``accepted``).  Their notes, set on our clock, are laid on
    our beats in our meter; where the bar starts is theirs when their bar lines agree on a place in ours
    (``bar_phase``)."""
    if reading is None or len(reading.beats) < 4 or len(reading.vocal) < MIN_NOTES or not ours.notes:
        return None
    spans = our_spans(ours)
    reading = on_our_clock(reading, spans)
    factor = level(their_bpm(reading), float(ours.tempo))
    if factor is None:
        return None
    found = agreement(reading.vocal, spans)
    if not accepted(found, len(reading.vocal), len(ours.notes)):
        return None
    grid = _our_quarters(ours, reading.vocal[-1][1])
    # The meter is ours (theirs wrote a 3/4 song in 2/4; ours had every one of those songs right), and where
    # their bar lines fall is taken only when their bars are ours, or half or twice as long.
    meter = ours.time_signature or "4/4"
    our_bar = _numerator(meter) * 4.0 / _denominator(meter)
    their_bar = _numerator(reading.meter) * 4.0 / _denominator(reading.meter) / factor
    step = 60.0 / float(ours.tempo)
    same_bars = any(abs(their_bar / our_bar - ratio) < 0.01 for ratio in (0.5, 1.0, 2.0))
    phase = bar_phase(reading.downbeats, grid, their_bar, our_bar, step) if same_bars else 0.0
    sections = (getattr(ours, "singing", None) or {}).get("sections")
    made = line(_on_our_beats(reading, grid, meter, phase, step), found.octaves, found.marks,
                rapped=_rapped(sections), checked=found.seconds >= MIN_COMPARED_SECONDS)
    if made is None:
        return None
    # Bar 0 on our own steady clock: so many of our beats from our beat 0.
    bar_0 = round(float(_index_of([made.beat_times[0]], grid, step)[0]) / BAR_STEP) * BAR_STEP
    return replace(made, bpm=float(ours.tempo), origin=float(ours.beat_origin_sec) + bar_0 * step)


def compared(reading: Reading | None, ours) -> str:
    """How their line stood beside ours, in words for the job's log: the figures ``fuse`` decides on, so a day
    of real songs shows how often their line is taken and how near the others came."""
    if reading is None:
        return "no reading"
    if len(reading.beats) < 4 or len(reading.vocal) < MIN_NOTES:
        return f"their line has {len(reading.vocal)} sung notes"
    if not ours.notes:
        return "ours wrote no notes"
    spans = our_spans(ours)
    reading = on_our_clock(reading, spans)
    bpm = their_bpm(reading)
    if level(bpm, float(ours.tempo)) is None:
        return f"no tempo the two share (theirs {bpm:.0f} BPM, ours {float(ours.tempo):.0f})"
    found = agreement(reading.vocal, spans)
    return (f"same pitch class on {found.share:.0%} of {found.seconds:.0f}s both wrote a note; "
            f"theirs {len(reading.vocal)} notes, ours {len(ours.notes)}")


#: With no reading of ours to say the octave, a line whose middle note is this high is a lead sheet's
#: register (they write a tune an octave up as often as not) and is brought down one.
ALONE_HIGH_MEDIAN = 74


def alone(reading: Reading | None) -> Line | None:
    """Their line with nothing of ours to check it against: for a song our own reading could make no sheet of.
    None without a sung line, beats and a key."""
    if reading is None or reading.key is None or len(reading.beats) < 4 or len(reading.vocal) < MIN_NOTES:
        return None
    middle = float(np.median([p for _s, _e, p in reading.vocal]))
    return line(reading, -1 if middle >= ALONE_HIGH_MEDIAN else 0, (UNCONFIRMED,) * len(reading.vocal),
                checked=False)


def lead(reading: Reading | None, ours) -> Line | None:
    """Their line as the song's sheet though it is not the one ours heard (``fuse`` refused it): SheetSage2
    reads a real record far better than separating the voice and reading it (its paper: 83% of the sung notes
    of RWC-Pop's songs against 26% for Demucs and ROSVOT, our own song path's shape), so where the two
    disagree theirs is the likelier.  On their own beats, bars and key; in the singer's octave as ours heard
    it (the middles of the two lines, whole octaves), or a lead sheet's register when ours wrote nothing;
    our rapped stretches left out; a note both wrote sure (``CONFIRMED``), the rest ``UNCONFIRMED``.  None
    without a sung line, beats and a key."""
    if reading is None or reading.key is None or len(reading.beats) < 4 or len(reading.vocal) < MIN_NOTES:
        return None
    if not ours.notes:
        return alone(reading)
    spans = our_spans(ours)
    theirs = float(np.median([p for _s, _e, p in reading.vocal]))
    octaves = int(round((float(np.median([p for _s, _e, p in spans])) - theirs) / 12.0))
    marks = [CONFIRMED if mark == CONFIRMED else UNCONFIRMED for mark in agreement(reading.vocal, spans).marks]
    sections = (getattr(ours, "singing", None) or {}).get("sections")
    return line(reading, octaves, marks, rapped=_rapped(sections), checked=False)


# ── The sheet ────────────────────────────────────────────────────────────────────────────────────


def _engraved(their: Line, key_name: str):
    """(notes, solfa lines, the measured score) of ``their`` line in ``key_name``, labelled and laid out as
    every sheet is."""
    from music21 import key as m21key
    from music21 import note as m21note
    from music21 import stream

    from app.pipeline import solfa, solfa_render
    from app.pipeline.score_transcriber import _extract_part_notes_and_solfa
    from app.pipeline.transcriber import _parse_key_override

    detected: m21key.Key = _parse_key_override(key_name)
    doh_pc = solfa.doh_pitch_class(detected.tonic.pitchClass, detected.mode)
    part = stream.Stream()
    for start, length, pitch, _mark in their.notes:
        n = m21note.Note(pitch)
        n.duration.quarterLength = length
        part.insert(start, n)
    notes, _lines, score = _extract_part_notes_and_solfa(part, their.bpm, their.meter, detected, doh_pc)
    notes = [replace(n, conf=round(mark, 3)) for n, (_s, _l, _p, mark) in zip(notes, their.notes)]
    lines = solfa_render.render_lines(notes, solfa.doh_header(doh_pc), time_signature=their.meter,
                                      divisions_per_beat=solfa_render.divisions_for(notes))
    return notes, lines, score


def _chords_on(their: Line, ours):
    """Our own chords moved onto their beats (each start through the recording's clock), spelled as they were."""
    if not ours.chords:
        return None
    spb = 60.0 / float(ours.tempo)
    grid = np.asarray(their.beat_times, dtype=float)
    moved = []
    for chord in ours.chords:
        start = float(_index_of([ours.beat_origin_sec + chord.start_beat * spb], grid)[0])
        end = float(_index_of([ours.beat_origin_sec + (chord.start_beat + chord.dur_beats) * spb], grid)[0])
        start, end = round(start * 2.0) / 2.0, round(end * 2.0) / 2.0
        if end > start and start >= 0.0:
            moved.append(replace(chord, start_beat=start, dur_beats=end - start))
    return moved or None


#: The shortest part (beats, a sixteenth: their grid) a known word's start leaves either side of it when it cuts one of
#: their notes.
WORD_CUT_BEATS = 0.25


def split_at_words(their: Line, starts: Sequence[float]) -> Line:
    """``their`` with each note held across a known word's start (a written song's words, ``starts`` in seconds on the
    recording's clock) cut there into two of the same pitch, on their sixteenth grid: their reading, like ours, writes
    "ye ye" sung on one pitch as one long note when nothing in the sound dips between the two."""
    if not starts or not their.notes or len(their.beat_times) < 2:
        return their
    beats = np.asarray(their.beat_times, dtype=float)
    at = sorted({float(b) for b in np.round(_index_of(np.asarray(starts, dtype=float), beats) / WORD_CUT_BEATS)
                 * WORD_CUT_BEATS})
    out: list[tuple[float, float, int, float]] = []
    for start, length, pitch, confidence in their.notes:
        end = start + length
        cuts = [b for b in at if start + WORD_CUT_BEATS - 1e-9 <= b <= end - WORD_CUT_BEATS + 1e-9]
        bounds = [start, *cuts, end]
        out.extend((a, b - a, pitch, confidence) for a, b in zip(bounds, bounds[1:]))
    return their if len(out) == len(their.notes) else replace(their, notes=tuple(out))


def sheet(their: Line, ours=None, audio_preview: bool = True, keep_key: bool = False):
    """The song's sheet with ``their`` notes and bars.  Everything else is what our own reading (``ours``)
    settled: the key and the question about it when ours asked one, the chords, how much is sung.  A line
    that could not be checked against ours (``Line.checked`` false: ours is thin, or there is none) is written
    in their own key instead, unless the key was given (``keep_key``).  The words, the backing and the hymn
    offer are the queue's to add, as on our own sheet."""
    from app.pipeline import chords, sheetsage
    from app.pipeline.transcriber import (KeyAlternative, TranscriptionResult, _normalise_key_name,
                                          _overall_confidence, _parse_key_override, _synthesize_audio_preview,
                                          _tied_over_bar_lines, export_musicxml)

    our_key = ours is not None and (their.checked or keep_key or their.key is None)
    if not our_key and their.key is None:
        raise ValueError("a line with no key and no reading of ours to take one from")
    key = ours.key if our_key else _normalise_key_name(_parse_key_override(their.key).name)
    notes, lines, score = _engraved(their, key)
    # Their chords where they wrote any (on the band of the song bench theirs were right on 93% of the beats,
    # ours on 88%), spelled in the sheet's key as ours are; else ours.
    if their.chords:
        in_key = _parse_key_override(key)
        chord_list = chords.label([chords.ChordSpan(*c) for c in their.chords], in_key.tonic.name, in_key.mode)
    else:
        chord_list = _chords_on(their, ours) if ours is not None else None
    musicxml = chords.add_harmony(export_musicxml(_tied_over_bar_lines(score)), chord_list or [])
    with tempfile.NamedTemporaryFile(prefix=TEMP_PREFIX, suffix=".mid", delete=False) as tmp:
        midi_path = Path(tmp.name)
    try:
        score.write("midi", fp=str(midi_path))
        midi_base64 = base64.b64encode(midi_path.read_bytes()).decode("ascii")
    finally:
        midi_path.unlink(missing_ok=True)

    # The question our own reading asked about the doh is still asked: the same notes, written in each key.
    alternatives = None
    if our_key and ours.key_alternatives:
        alternatives = []
        for other in ours.key_alternatives:
            try:
                _n, _l, in_other = _engraved(their, other.key)
                alternatives.append(KeyAlternative(
                    key=other.key, pitches=[n.pitch_midi for n in notes],
                    musicxml=chords.add_harmony(export_musicxml(_tied_over_bar_lines(in_other)), chord_list or [])))
            except Exception as exc:  # noqa: BLE001 - the question is optional; the sheet is not
                print(f"[notefusion] second sheet: doh alternative {other.key} skipped: {exc!r}", flush=True)
        alternatives = alternatives or None

    # Ours weighs its notes' mean by how sure the doh is; the same weight is kept for the same doh.
    doh_weight = 1.0
    if our_key:
        ours_mean = _overall_confidence(ours.notes, None)
        doh_weight = min(1.0, float(ours.overall_confidence) / ours_mean) if ours_mean > 0.0 else 1.0
    return TranscriptionResult(
        key=key, key_confidence=ours.key_confidence if our_key else sheetsage.KEY_CONFIDENCE,
        tempo=round(their.bpm), time_signature=their.meter,
        musicxml=musicxml, midi_base64=midi_base64, notes=notes, solfa_lines=lines,
        overall_confidence=round(_overall_confidence(notes, None) * doh_weight, 3),
        audio_preview_base64=_synthesize_audio_preview(notes, round(their.bpm)) if audio_preview else "",
        pitch_refined=ours.pitch_refined if ours is not None else True,
        chromatic_spelling=settings.chromatic_spelling,
        beat_origin_sec=round(float(their.beat_times[0] if their.origin is None else their.origin), 4),
        beat_times_sec=list(their.beat_times),
        pickup_beats=their.pickup, chords=chord_list, chords_source="heard" if chord_list else None,
        key_alternatives=alternatives, singing=ours.singing if ours is not None else None)
