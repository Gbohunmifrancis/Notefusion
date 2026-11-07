"""The arrangements: SATB choir and easy piano, built on the engine's reading of a song.

What makes each one an arrangement and not the recording written down (ArrangeMe's terms ask for the
seller's "own creative elements"): a key and register chosen for the format, rhythms written for its
readers (``rhythm.for_print``), and, for the choir, alto, tenor and bass voiced under the tune by the
harmoniser with the words under every part and a held close; for the piano, a left hand built from the
song's own chords, a bar at a time. The admin reviews and fixes every sheet before it is uploaded.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from types import SimpleNamespace

from app.pipeline import harmony, solfa
from app.pipeline.chords import QUALITIES
from app.pipeline.solfa_render import _beats_per_bar
from app.studio import lyrics as lyric_fit
from app.studio.reading import ChordSpan, Note, Reading
from app.studio.rhythm import (CHOIR_MAJOR, CHOIR_MINOR, EASY_MAJOR, EASY_MINOR, _outside, chords_for_print,
                               for_print, octave_to, transpose_into)

FORMATS = ("satb", "easy_piano")

#: Where an easy-piano right hand and left hand stay (C4–C6; C2–G4 with the fifth above the root).
EASY_RH = (60, 84)
EASY_LH_ROOT = (43, 55)  # G2–G3: the left hand's root, its fifth up to D4

SATB_RANGES = {
    "soprano": harmony.SOPRANO_RANGE,
    "alto": harmony.ALTO_RANGE,
    "tenor": harmony.TENOR_RANGE,
    "bass": harmony.BASS_RANGE,
}


@dataclass(frozen=True)
class Event:
    pitches: tuple[int, ...]  # empty for a rest (never stored: rests are the gaps)
    start: float
    dur: float
    lyric: lyric_fit.Syllable | None = None
    fermata: bool = False


@dataclass
class Staff:
    name: str
    clef: str  # treble | treble8vb | bass
    events: list[Event]
    lyrics: bool = False


@dataclass
class Arrangement:
    format: str
    staves: list[Staff]
    group: str  # brace | bracket
    tonic_pc: int
    mode: str
    time_signature: str
    tempo: int
    pickup_beats: float
    chords: list[ChordSpan]  # shown above the first staff
    transposed_by: int
    report: dict = field(default_factory=dict)


def _quality(intervals: tuple[int, ...]) -> str:
    for name, ivs in QUALITIES.items():
        if tuple(ivs) == tuple(intervals):
            return name
    return "maj"


def _melody_spans(melody: list[Note], tonic_pc: int, mode: str, beats_per_bar: float) -> list[ChordSpan]:
    """The harmoniser's chords for a tune with no band chords to read."""
    tune = [harmony.MelodyNote(n.pitch, n.start, n.dur) for n in melody]
    return [ChordSpan(start, dur, (tonic_pc + c.root) % 12, _quality(c.intervals))
            for start, dur, c in harmony.choose_chords(tune, tonic_pc, mode, beats_per_bar)]


def _bar_segments(start: float, end: float, beats_per_bar: float, origin: float) -> list[tuple[float, float]]:
    """``start``..``end`` cut at every bar line (bars from ``origin`` every ``beats_per_bar``)."""
    out, at = [], start
    while at < end - 1e-6:
        k = int((at - origin) // beats_per_bar) + 1
        bar_end = origin + k * beats_per_bar
        stop = min(end, bar_end)
        out.append((at, stop - at))
        at = stop
    return out


def easy_piano(reading: Reading) -> Arrangement:
    bpb = _beats_per_bar(reading.time_signature)
    melody, dropped = for_print(reading.notes)
    shift = transpose_into(reading.tonic_pc, reading.mode, EASY_MAJOR, EASY_MINOR)
    tonic = (reading.tonic_pc + shift) % 12
    rh = [Note(n.pitch + shift, n.start, n.dur) for n in melody]
    octave = octave_to([n.pitch for n in rh], *EASY_RH)
    rh = [Note(n.pitch + octave, n.start, n.dur) for n in rh]

    heard = [ChordSpan(c.start_beat, c.dur_beats, (c.root + shift) % 12, c.quality, None) for c in reading.chords]
    source = "heard" if heard else "written"
    spans = chords_for_print(heard if heard else _melody_spans(rh, tonic, reading.mode, bpb), bpb)

    lh: list[Event] = []
    for span in spans:
        root = EASY_LH_ROOT[0] + (span.root - EASY_LH_ROOT[0]) % 12
        fifth = root + 7 if "dim" not in span.quality else root + 6
        for start, dur in _bar_segments(span.start_beat, span.start_beat + span.dur_beats, bpb, 0.0):
            lh.append(Event((root, fifth), start, dur))
    end = max(n.start + n.dur for n in rh)
    lh = [e for e in lh if e.start < end - 1e-6]
    lh = [Event(e.pitches, e.start, min(e.dur, end - e.start)) for e in lh]
    if lh:
        lh[-1] = Event(lh[-1].pitches, lh[-1].start, lh[-1].dur, fermata=True)
    rh_events = [Event((n.pitch,), n.start, n.dur) for n in rh]
    if rh_events:
        rh_events[-1] = Event(rh_events[-1].pitches, rh_events[-1].start, rh_events[-1].dur, fermata=True)

    staves = [Staff("Right hand", "treble", rh_events), Staff("Left hand", "bass", lh)]
    return Arrangement(
        format="easy_piano", staves=staves, group="brace", tonic_pc=tonic, mode=reading.mode,
        time_signature=reading.time_signature, tempo=reading.tempo, pickup_beats=reading.pickup_beats,
        chords=[ChordSpan(s.start_beat, s.dur_beats, s.root, s.quality) for s in spans], transposed_by=shift + octave,
        report={"dropped_notes": dropped, "chords_source": source,
                "ranges": {"Right hand": _span(rh_events), "Left hand": _span(lh)}})


def satb(reading: Reading, words: str | None = None) -> Arrangement:
    bpb = _beats_per_bar(reading.time_signature)
    melody, dropped = for_print(reading.notes)
    pitches = [n.pitch for n in melody]

    def range_cost(s: int) -> int:
        moved = [p + s for p in pitches]
        return _outside(sorted(moved), octave_to(moved, *harmony.SOPRANO_RANGE), *harmony.SOPRANO_RANGE)

    shift = transpose_into(reading.tonic_pc, reading.mode, CHOIR_MAJOR, CHOIR_MINOR, fits=range_cost)
    tonic = (reading.tonic_pc + shift) % 12
    tune = [SimpleNamespace(pitch_midi=n.pitch + shift, start_beat=n.start, dur_beats=n.dur, conf=1.0) for n in melody]
    doh = tonic if reading.mode == "major" else (tonic + 3) % 12
    ref = solfa.reference_doh([t.pitch_midi for t in tune], doh, reading.mode)
    written = harmony.harmonise(tune, tonic, reading.mode, doh, ref, time_signature=reading.time_signature,
                                tempo_bpm=reading.tempo)
    if written is None:
        raise ValueError("The tune was too short to harmonise.")

    soprano = written.parts["soprano"]
    fit = lyric_fit.fit(len(soprano), lyric_fit.parse(words))
    by_start = {round(n.start_beat, 4): fit.syllables[i] for i, n in enumerate(soprano)}

    staves: list[Staff] = []
    for name, clef in (("soprano", "treble"), ("alto", "treble"), ("tenor", "treble8vb"), ("bass", "bass")):
        notes = written.parts[name]
        events = [Event((int(n.pitch_midi),), float(n.start_beat), float(n.dur_beats),
                        lyric=by_start.get(round(n.start_beat, 4)) if words else None) for n in notes]
        if events:
            last = events[-1]
            events[-1] = Event(last.pitches, last.start, last.dur, last.lyric, fermata=True)
        staves.append(Staff(name.capitalize(), clef, events, lyrics=bool(words)))

    ranges = {st.name: _span(st.events) for st in staves}
    return Arrangement(
        format="satb", staves=staves, group="bracket", tonic_pc=tonic, mode=reading.mode,
        time_signature=reading.time_signature, tempo=reading.tempo, pickup_beats=reading.pickup_beats,
        chords=[],  # a choral score carries no chord symbols
        transposed_by=shift + int(written.extra.get("octave_shift", 0)),
        report={"dropped_notes": dropped, "ranges": ranges,
                "out_of_range": {st.name: _outside_count(st.events, SATB_RANGES[st.name.lower()]) for st in staves},
                "lyrics": {"given": bool(words), "unsung": fit.unsung, "wordless": fit.wordless,
                           "notes": len(soprano)}})


def _span(events: list[Event]) -> list[int] | None:
    pitches = [p for e in events for p in e.pitches]
    return [min(pitches), max(pitches)] if pitches else None


def _outside_count(events: list[Event], bounds: tuple[int, int]) -> int:
    return sum(1 for e in events for p in e.pitches if not bounds[0] <= p <= bounds[1])


def arrange(reading: Reading, fmt: str, words: str | None = None) -> Arrangement:
    if fmt == "satb":
        return satb(reading, words)
    if fmt == "easy_piano":
        return easy_piano(reading)
    raise ValueError(f"Unknown format {fmt!r}: one of {', '.join(FORMATS)}.")
