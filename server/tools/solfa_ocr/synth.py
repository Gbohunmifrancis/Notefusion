"""Training lines for NoteFusion's own Tonic Solfa page reader (app/pipeline/solfa_page.py).

Each sample is one printed line, as the page reader cuts it from a photo, and its text:

* Curwen lines (``|`` bars, ``:`` beats, ``.`` and ``,`` halves and quarters, ``-`` held, blanks for rests, octave marks
  printed small: ``s₁``, ``d¹``) of the published hymn tunes of the *dev* half only (the bench reports the held-out
  *test* half, so the reader is never examined on a tune it learnt from), moved to every doh, and of random tunes on
  the same grammar, so nothing is learnt by heart;
* the lines a solfa page carries beside its music: the title, the key line ("Doh is G", "KEY E♭."), and the verse;
* drawn in the fonts a Linux machine has (serif, sans, condensed), at many sizes and spacings, then damaged as a scan
  or a phone photo is: turned a little, blurred, lit unevenly, noisy, made small and saved as a JPEG.

    python -m tools.solfa_ocr.synth --count 40 --out /tmp/lines      # look at a few
"""

from __future__ import annotations

import argparse
import io
import math
import random
import re
import unicodedata
from dataclasses import dataclass
from functools import lru_cache
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

#: The line image's height the model reads (app/pipeline/solfa_page.py LINE_HEIGHT).
HEIGHT = 48

#: Every character the model can write; a line's text is folded onto these (``fold``). Index 0 is CTC's blank.
ALPHABET = (
    " abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"
    ".,:;|-'\"!?()&/♭♯#¹²₁₂"
)

_UP = {1: "¹", 2: "²"}
_DOWN = {1: "₁", 2: "₂"}
_FOLD = {"’": "'", "‘": "'", "“": '"', "”": '"', "—": "-", "–": "-", "…": "...", " ": " "}

FONT_DIRS = ("/usr/share/fonts/truetype",)
#: Fonts a hymn book is set in or near: book serifs first, then plain sans and condensed faces.
FONT_NAMES = (
    "DejaVuSerif.ttf", "DejaVuSerif-Bold.ttf", "DejaVuSerifCondensed.ttf", "DejaVuSans.ttf", "DejaVuSansCondensed.ttf",
    "LiberationSerif-Regular.ttf", "LiberationSerif-Bold.ttf", "LiberationSans-Regular.ttf", "LiberationSans-Bold.ttf",
    "LiberationSansNarrow-Regular.ttf", "LiberationMono-Regular.ttf", "FreeSerif.ttf", "FreeSerifBold.ttf", "FreeSans.ttf",
    "Caladea-Regular.ttf", "Carlito-Regular.ttf", "NotoSerif-Regular.ttf", "NotoSans-Regular.ttf",
)


def fold(text: str) -> str:
    """``text`` written in ``ALPHABET`` alone: curly quotes and dashes made plain, accents dropped, the rest left out."""
    out = []
    for ch in str(text):
        ch = _FOLD.get(ch, ch)
        if ch not in ALPHABET:
            ch = unicodedata.normalize("NFKD", ch)
            ch = "".join(c for c in ch if c in ALPHABET)
        out.append(ch)
    return re.sub(r" {2,}", " ", "".join(out)).strip()


@lru_cache(maxsize=None)
def fonts(chars: str = "dmrfstl|:.,-'") -> tuple[str, ...]:
    """The font files present that draw every one of ``chars`` (octave marks are drawn apart, ``_draw_runs``)."""
    found = []
    for name in FONT_NAMES:
        for d in FONT_DIRS:
            hit = next(Path(d).rglob(name), None)
            if hit and _draws(str(hit), chars):
                found.append(str(hit))
                break
    if not found:
        raise RuntimeError(f"no font found that draws {chars!r}")
    return tuple(found)


def _draws(path: str, chars: str) -> bool:
    """True when the font has a glyph of its own for each character (not the box it draws for a missing one)."""
    try:
        f = ImageFont.truetype(path, 40)
    except OSError:
        return False

    def ink(ch: str) -> bytes:
        img = Image.new("L", (80, 80), 0)
        ImageDraw.Draw(img).text((10, 10), ch, font=f, fill=255)
        return img.tobytes()

    missing = ink("\uffff")
    return all(ink(ch) != missing and any(ink(ch)) for ch in chars)


# ── The words of a line ─────────────────────────────────────────────────────────────────────────────────────────────


@dataclass(frozen=True)
class _Note:
    start_beat: float
    dur_beats: float
    solfa: str
    octave_mark: str


_DOH_NAMES = ("C", "D♭", "D", "E♭", "E", "F", "F♯", "G", "A♭", "A", "B♭", "B")
_SCALE = (0, 2, 4, 5, 7, 9, 11)


def key_line(rng: random.Random) -> str:
    """A page's key line, as hymn books print it."""
    doh = rng.choice(_DOH_NAMES)
    if rng.random() < 0.2:
        doh = doh.replace("♭", "b").replace("♯", "#")
    form = rng.choice(("Doh is {}", "Doh is {}.", "KEY {}.", "Key {}", "Key {}.", "KEY {}", "Doh = {}", "Key {}. {}"))
    meter = rng.choice(("4/4", "3/4", "2/4", "6/8", "3/2"))
    return form.format(doh, meter) if form.count("{}") == 2 else form.format(doh)


def _mark(octave: int) -> str:
    return _UP.get(octave, "") if octave > 0 else _DOWN.get(-octave, "")


def tune_lines(slug_tunes: list, rng: random.Random) -> list[str]:
    """Curwen lines of one published tune (a dev-half tune), at its own bar length and a random number of bars a line."""
    from app.pipeline import solfa, solfa_render

    slug, tune, melody = rng.choice(slug_tunes)
    tonic, mode = _key(tune["key"])
    doh_pc = solfa.doh_pitch_class(tonic, mode)
    pitches = [n.pitch_midi for n in melody.notes]
    ref = solfa.reference_doh(pitches, doh_pc, mode)
    flags = solfa.ascending_flags(pitches, doh_pc)
    notes = []
    for n, up in zip(melody.notes, flags):
        syl, mark, _ = solfa.syllable(n.pitch_midi, doh_pc, ref, up)
        notes.append(_Note(n.start_beat, n.dur_beats, syl, _mark(mark.count("'") - mark.count(","))))
    bars = rng.choice((2, 3, 4, 4, 5))
    return solfa_render.render_curwen_lines(notes, "", tune["time"], bars_per_line=bars)[1:]


def random_lines(rng: random.Random) -> list[str]:
    """Curwen lines of a random tune on the same grammar: steps and leaps in the scale, now and then a chromatic, a
    rest, a held note, halves and (on some lines) quarters, in 2, 3 or 4 beats a bar."""
    from app.pipeline import solfa, solfa_render

    beats_per_bar = rng.choice((2, 3, 4, 4))
    quarters = rng.random() < 0.25
    lengths = (0.25, 0.5, 0.75, 1, 1.5, 2) if quarters else (0.5, 1, 1, 1, 1.5, 2, 3)
    total = beats_per_bar * rng.choice((2, 3, 4, 4, 5))
    doh_pc = rng.randrange(12)
    degree, octave_shift, t, pitches, timing = rng.randrange(7), 0, 0.0, [], []
    while t < total - 1e-9:
        dur = min(rng.choice(lengths), total - t)
        step = rng.choice((-2, -1, -1, 1, 1, 2, 0, 3, -3, 4, -4))
        degree += step
        while degree < -5:
            degree += 7
        while degree > 11:
            degree -= 7
        semis = _SCALE[degree % 7] + 12 * (degree // 7)
        if rng.random() < 0.08:
            semis += rng.choice((-1, 1))
        if rng.random() < 0.06:
            t += dur
            continue  # a rest: the cell left empty
        pitches.append(60 + doh_pc + semis + octave_shift)
        timing.append((t, dur))
        t += dur
    if not pitches:
        return []
    ref = solfa.reference_doh(pitches, doh_pc, "major")
    flags = solfa.ascending_flags(pitches, doh_pc)
    notes = []
    for p, (start, dur), up in zip(pitches, timing, flags):
        syl, mark, _ = solfa.syllable(p, doh_pc, ref, up)
        notes.append(_Note(start, dur, syl, _mark(mark.count("'") - mark.count(","))))
    time_sig = {2: "2/4", 3: "3/4", 4: "4/4"}[beats_per_bar]
    return solfa_render.render_curwen_lines(notes, "", time_sig, bars_per_line=rng.choice((2, 3, 4)))[1:]


def _key(text: str) -> tuple[int, str]:
    letters = {"C": 0, "D": 2, "E": 4, "F": 5, "G": 7, "A": 9, "B": 11}
    m = re.fullmatch(r"\s*([A-G])(#|b)?\s+(major|minor)\s*", text)
    if not m:
        return 0, "major"
    pc = letters[m.group(1)] + (1 if m.group(2) == "#" else -1 if m.group(2) == "b" else 0)
    return pc % 12, m.group(3)


@lru_cache(maxsize=1)
def corpus() -> tuple[list, list[str], list[str]]:
    """(dev tunes, titles, verse lines): only the dev half's tunes; titles and words from every hymn page (words are
    no tune's notes, and the bench scores notes)."""
    import json

    from tests.accuracy.hymn_corpus import HYMNS_DIR, load_tunes, split_of

    tunes = [(slug, tune, melody) for slug, tune, melody, _ in load_tunes() if split_of(slug) == "dev"]
    titles, verses = [], []
    for f in sorted(Path(HYMNS_DIR).glob("*.json")):
        h = json.loads(f.read_text(encoding="utf-8"))
        if h.get("title"):
            titles.append(fold(h["title"]))
        text = h.get("underlay") or h.get("firstVerse") or ""
        text = re.sub(r"[-_]", "", str(text))
        words = fold(text).split()
        for i in range(0, len(words), 9):
            line = " ".join(words[i : i + rng_len(i)])
            if line:
                verses.append(line)
    return tunes, titles, verses


def rng_len(i: int) -> int:
    return 6 + (i // 9) % 5


def made_up_name(rng: random.Random) -> str:
    """One to four made-up words in a tune name's letters (vowels and consonants in turn)."""
    vowels, consonants = "aeiouy", "bcdfghjklmnprstvwz"
    words = []
    for _ in range(rng.choice((1, 1, 2, 3, 4))):
        n, start = rng.randint(3, 10), rng.random() < 0.5
        words.append("".join(rng.choice(vowels if (i % 2 == 0) == start else consonants) for i in range(n)).capitalize())
    return " ".join(words)


def text_sample(rng: random.Random) -> str:
    """One line's text: mostly music, then key lines, titles and verse lines."""
    tunes, titles, verses = corpus()
    r = rng.random()
    if r < 0.52:
        lines = tune_lines(tunes, rng) if rng.random() < 0.6 else random_lines(rng)
        return fold(rng.choice(lines)) if lines else key_line(rng)
    if r < 0.66:
        return fold(key_line(rng))
    if r < 0.86:
        # Hymn books head a tune with its name in capitals: the dev half's tune names, hymn titles, and made-up
        # words of the same letters (so a name never seen is read letter by letter).
        pick = rng.random()
        title = (fold(rng.choice(tunes)[1].get("name") or "") if pick < 0.4 else rng.choice(titles) if pick < 0.8
                 else made_up_name(rng))
        return (title.upper() if rng.random() < 0.7 else title) or made_up_name(rng)
    verse = rng.choice(verses)
    return (f"{rng.randint(1, 6)}. " + verse) if rng.random() < 0.3 else verse


# ── Drawing a line, then damaging it ────────────────────────────────────────────────────────────────────────────────


_MARKS = {"¹": (1, 1), "²": (1, 2), "₁": (-1, 1), "₂": (-1, 2)}


def _runs(text: str) -> list[tuple[str, tuple[int, int] | None]]:
    """``text`` cut into plain runs and octave marks ((direction, count))."""
    out: list[tuple[str, tuple[int, int] | None]] = []
    for ch in text:
        if ch in _MARKS:
            out.append((ch, _MARKS[ch]))
        elif out and out[-1][1] is None:
            out[-1] = (out[-1][0] + ch, None)
        else:
            out.append((ch, None))
    return out


def draw_line(text: str, rng: random.Random) -> np.ndarray:
    """``text`` printed and photographed: a grey image ``HEIGHT`` high, ink dark on light, uint8. Octave marks are
    drawn as hymn books print them, in one of their styles for the whole line: a small raised or lowered figure, or a
    short stroke above or below (two for the second octave)."""
    pool = fonts("♭♯") if any(c in text for c in "♭♯") else fonts()
    font_path = rng.choice(pool)
    size = rng.randint(30, 56)
    font = ImageFont.truetype(font_path, size)
    mark_font = ImageFont.truetype(font_path, max(10, int(size * rng.uniform(0.45, 0.62))))
    style = rng.choice(("figure", "figure", "stroke"))
    # Hymn books space solfa out; some set it tight.
    spaced = re.sub(r" ", " " * rng.choice((1, 1, 2)), text) if "|" in text else text
    runs = _runs(spaced)
    asc, desc = font.getmetrics()
    pad_x, pad_y = rng.randint(4, 30), rng.randint(int(size * 0.3), int(size * 0.7))
    width = 2 * pad_x + int(sum(font.getlength(r) if m is None else size * 0.35 for r, m in runs)) + 4
    height = asc + desc + 2 * pad_y
    paper = rng.randint(200, 255)
    img = Image.new("L", (max(8, width), height), paper)
    ink = rng.randint(0, 70)
    d = ImageDraw.Draw(img)
    x, base = float(pad_x), pad_y + asc
    x_height = font.getbbox("x")[1]  # top of a lower-case letter, from the ascender line
    for run, mark in runs:
        if mark is None:
            d.text((x, base), run, font=font, fill=ink, anchor="ls")
            x += font.getlength(run)
            continue
        up, count = mark
        if style == "figure":
            y = base - (asc - x_height) - size * 0.05 if up > 0 else base + size * 0.18
            d.text((x + 1, y), str(count), font=mark_font, fill=ink, anchor="ls" if up < 0 else "lb")
            x += mark_font.getlength(str(count)) + 2
        else:
            stroke_w = max(1, size // 18)
            for k in range(count):
                sx = x - size * 0.22 - k * size * 0.14
                if up > 0:
                    y0 = base - (asc - x_height) - size * 0.38
                    d.line((sx + size * 0.06, y0, sx, y0 + size * 0.2), fill=ink, width=stroke_w)
                else:
                    y0 = base + size * 0.08
                    d.line((sx + size * 0.04, y0, sx - size * 0.02, y0 + size * 0.2), fill=ink, width=stroke_w)
            x += size * 0.05
    if rng.random() < 0.5:  # a little turned
        img = img.rotate(rng.uniform(-1.2, 1.2), resample=Image.BILINEAR, expand=False, fillcolor=paper)
    if rng.random() < 0.6:  # out of focus
        img = img.filter(ImageFilter.GaussianBlur(rng.uniform(0.3, 1.6)))
    arr = np.asarray(img, dtype=np.float32)
    if rng.random() < 0.5:  # light falling off across the line
        ramp = np.linspace(1.0, rng.uniform(0.55, 1.0), arr.shape[1], dtype=np.float32)
        arr = arr * (ramp if rng.random() < 0.5 else ramp[::-1])[None, :]
    if rng.random() < 0.6:  # sensor noise
        arr = arr + np.random.default_rng(rng.randrange(1 << 30)).normal(0, rng.uniform(2, 14), arr.shape)
    img = Image.fromarray(np.clip(arr, 0, 255).astype(np.uint8))
    if rng.random() < 0.5:  # small, then enlarged again: a far photo
        f = rng.uniform(0.35, 0.8)
        small = img.resize((max(8, int(img.width * f)), max(8, int(img.height * f))), Image.BILINEAR)
        img = small.resize(img.size, Image.BILINEAR)
    if rng.random() < 0.6:  # saved as a JPEG
        buf = io.BytesIO()
        img.save(buf, "JPEG", quality=rng.randint(35, 92))
        img = Image.open(io.BytesIO(buf.getvalue())).convert("L")
    return to_line(np.asarray(img))


def to_line(gray: np.ndarray) -> np.ndarray:
    """A grey line image scaled to ``HEIGHT``, its width in proportion (the page reader does the same to a cut line)."""
    h, w = gray.shape
    width = max(HEIGHT // 2, int(round(w * HEIGHT / h)))
    return np.asarray(Image.fromarray(gray).resize((width, HEIGHT), Image.BILINEAR), dtype=np.uint8)


def sample(rng: random.Random) -> tuple[np.ndarray, str]:
    text = ""
    while not text:
        # Folded last: upper-casing a folded title can bring back a letter the model cannot write ("µ" to "Μ").
        text = fold(text_sample(rng))
    return draw_line(text, rng), text


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--count", type=int, default=20)
    ap.add_argument("--out", type=Path, required=True)
    ap.add_argument("--seed", type=int, default=1)
    args = ap.parse_args(argv)
    args.out.mkdir(parents=True, exist_ok=True)
    rng = random.Random(args.seed)
    for i in range(args.count):
        img, text = sample(rng)
        Image.fromarray(img).save(args.out / f"{i:04d}.png")
        (args.out / f"{i:04d}.txt").write_text(text, encoding="utf-8")
    print(f"{args.count} lines in {args.out}; fonts: {len(fonts())}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
