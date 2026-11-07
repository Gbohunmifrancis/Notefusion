"""Words under the tune, typed by the admin: one syllable to a sung note, in order.

The words are written as a lyric is entered in any notation program: spaces (or new lines) between
words, a hyphen between the syllables of one word ("Ba-by ca-lm down"), and ``_`` for a note that
holds the syllable before it (a melisma: "down _ _"). Fitting is plain and predictable on purpose:
the n-th syllable goes on the n-th note of the tune, so a slip is fixed by editing the words, and
whatever is left over on either side is counted for the checks. A lyrics engine can hand its
syllables to ``fit`` later in the same shape.
"""

from __future__ import annotations

from dataclasses import dataclass

HOLD = "_"


@dataclass(frozen=True)
class Syllable:
    text: str
    syllabic: str  # MusicXML: single | begin | middle | end


def parse(text: str | None) -> list[Syllable | None]:
    """The syllables in order; None is a note holding the syllable before it."""
    out: list[Syllable | None] = []
    for word in (text or "").split():
        if word == HOLD:
            out.append(None)
            continue
        pieces = [p for p in word.split("-") if p]
        if not pieces:
            continue
        for i, piece in enumerate(pieces):
            if len(pieces) == 1:
                kind = "single"
            elif i == 0:
                kind = "begin"
            elif i == len(pieces) - 1:
                kind = "end"
            else:
                kind = "middle"
            out.append(Syllable(piece, kind))
    return out


@dataclass(frozen=True)
class Fit:
    syllables: list[Syllable | None]  # one per note, None for a note with no new syllable
    unsung: int  # syllables left over after the last note
    wordless: int  # notes after the last syllable


def fit(note_count: int, syllables: list[Syllable | None]) -> Fit:
    placed = list(syllables[:note_count])
    wordless = note_count - len(placed)
    placed += [None] * wordless
    unsung = sum(1 for s in syllables[note_count:] if s is not None)
    return Fit(placed, unsung, wordless if syllables else 0)
