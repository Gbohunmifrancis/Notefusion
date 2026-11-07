"""Rhythm written for the people who will read it, and the key and register a format wants.

The engine writes what was sung, on sixteenths when the singer pushed between eighths. A sheet for
sale is read by an easy-piano student or a school choir, so the studio writes the same line on the
format's grid: starts and ends on eighths, nothing shorter than an eighth, small gaps inside a phrase
closed (a breath, not a rest to count), and a note that would vanish on the grid dropped rather than
squeezed. Only the studio's copy changes; the reading itself is kept as the engine wrote it.
"""

from __future__ import annotations

from app.studio.reading import ChordSpan, Note

#: Eighths: the finest an easy piano part or a choir part is written on here.
PRINT_GRID = 0.5


def _snap(value: float, grid: float) -> float:
    return round(value / grid) * grid


def for_print(notes: list[Note], grid: float = PRINT_GRID, close_gaps: float = PRINT_GRID) -> tuple[list[Note], int]:
    """The line on ``grid``, one note at a time (the top note where two start together), and how many
    notes were too short to keep."""
    snapped: list[Note] = []
    for n in sorted(notes, key=lambda n: (n.start, -n.pitch)):
        start = _snap(n.start, grid)
        end = max(_snap(n.start + n.dur, grid), start + grid)
        if snapped and abs(snapped[-1].start - start) < 1e-6:
            continue  # two notes on one grid point: the first (the higher) stays
        snapped.append(Note(n.pitch, start, end - start))
    out: list[Note] = []
    for i, n in enumerate(snapped):
        nxt = snapped[i + 1].start if i + 1 < len(snapped) else None
        end = n.start + n.dur
        if nxt is not None:
            if end > nxt:
                end = nxt
            elif 0 < nxt - end <= close_gaps + 1e-6:
                end = nxt  # a breath inside the phrase, not a rest to count
        if end - n.start < grid - 1e-6:
            continue
        out.append(Note(n.pitch, n.start, round(end - n.start, 4)))
    return out, len(notes) - len(out)


def chords_for_print(chords: list[ChordSpan], beats_per_bar: float, shortest: float = 1.0) -> list[ChordSpan]:
    """Chord changes on whole beats, none shorter than ``shortest`` (folded into the one before),
    the same chord twice in a row joined."""
    out: list[ChordSpan] = []
    for c in sorted(chords, key=lambda c: c.start_beat):
        start = _snap(c.start_beat, 1.0)
        end = max(_snap(c.start_beat + c.dur_beats, 1.0), start + 1.0)
        if out and start < out[-1].start_beat + out[-1].dur_beats:
            start = out[-1].start_beat + out[-1].dur_beats
        if end <= start:
            continue
        span = ChordSpan(start, end - start, c.root, c.quality, c.bass)
        if out and (out[-1].root, out[-1].quality, out[-1].bass) == (span.root, span.quality, span.bass) \
                and abs(out[-1].start_beat + out[-1].dur_beats - start) < 1e-6:
            prev = out.pop()
            span = ChordSpan(prev.start_beat, end - prev.start_beat, prev.root, prev.quality, prev.bass)
        elif span.dur_beats < shortest and out:
            prev = out.pop()
            span = ChordSpan(prev.start_beat, end - prev.start_beat, prev.root, prev.quality, prev.bass)
        out.append(span)
    return out


# ── Keys ──────────────────────────────────────────────────────────────────────

#: Tonics an easy piano book prints in: none or one sharp or flat.
EASY_MAJOR = (0, 7, 5)  # C, G, F
EASY_MINOR = (9, 4, 2)  # A, E, D
#: Tonics a choir sheet may use: up to three sharps or flats.
CHOIR_MAJOR = (0, 7, 2, 9, 5, 10, 3)  # C G D A F Bb Eb
CHOIR_MINOR = (9, 4, 11, 6, 2, 7, 0)  # A E B F# D G C


def transpose_into(tonic_pc: int, mode: str, allowed_major: tuple[int, ...], allowed_minor: tuple[int, ...],
                   fits=None) -> int:
    """The smallest shift (−6..+6 semitones) that puts the tonic on an allowed key; ``fits(shift)``,
    when given, is a cost the shift must keep low first (a voice's range)."""
    allowed = allowed_minor if mode == "minor" else allowed_major
    options = [s for s in range(-6, 7) if (tonic_pc + s) % 12 in allowed]
    return min(options, key=lambda s: ((fits(s) if fits else 0), abs(s), allowed.index((tonic_pc + s) % 12)))


def octave_to(pitches: list[int], low: int, high: int) -> int:
    """Whole octaves that sit ``pitches`` best inside ``low``..``high`` (their middle nearest its middle)."""
    if not pitches:
        return 0
    ordered = sorted(pitches)
    middle = ordered[len(ordered) // 2]
    target = (low + high) / 2
    best = min(range(-4, 5), key=lambda k: (_outside(ordered, 12 * k, low, high), abs(middle + 12 * k - target)))
    return 12 * best


def _outside(ordered: list[int], shift: int, low: int, high: int) -> int:
    return max(0, low - (ordered[0] + shift)) + max(0, (ordered[-1] + shift) - high)
