"""NoteFusion's own reader of a page of Tonic Solfa (a photo, a scan or a PDF), in place of asking Claude.

It answers what the API's ``ISolfaPageReader`` answers (``solfa-reader.schema.json``): whether the page is solfa, staff
or neither, its title, its doh, the bar's length and pickup, the tune's notes, the first verse and what it could not
read, with a ``confidence`` the API uses to decide whether to trust it.

1. The page: a PDF's first page drawn by ``pdftoppm``; a photo turned upright, made about ``WORK_WIDTH`` wide, its
   lighting evened out (each pixel against the paper's own brightness around it) and straightened (the small turn that
   makes the rows of print sharpest).
2. Its lines of print: the rows where ink is, a row too thin to be a line of print on its own (octave marks, dots)
   joined to its neighbour. Five long rules close together are a staff.
3. Each line read by the line model (``tools/solfa_ocr``: a CNN and two LSTM layers trained on printed solfa, verse
   and headings, run with onnxruntime), each character with its place and certainty.
4. The lines sorted: a line with bar lines and beats is music; "Doh is G", "KEY E♭." is the key; the largest line of
   words above the music is the title; words below it are the verse. Several lines of music whose bar lines stand
   one above another are the parts of one system: the top one is the tune.
5. The music read into notes as Curwen wrote them (``|`` bars, ``:`` beats, ``.`` halves, ``,`` quarters, ``-`` held,
   a blank beat a rest), its pulse the commonest bar's.
"""

from __future__ import annotations

import json
import logging
import re
import subprocess
import tempfile
import threading
from collections import Counter
from dataclasses import dataclass, field
from pathlib import Path

import numpy as np

logger = logging.getLogger(__name__)

MODEL_DIR = Path(__file__).resolve().parent.parent / "data" / "solfa_ocr"
#: The page's width once read (pixels): a line of print is then 40 to 90 pixels high.
WORK_WIDTH = 1700
#: Turns tried when straightening (degrees either way).
MAX_TURN = 6.0
PDF_DPI = 200
PAGE_TIMEOUT_SECONDS = 60
#: Below this the API asks Claude (when it is set up) rather than take our reading.
SURE = 0.8
#: Space kept above and below a line's ink when it is cut out (a share of its height): a line of music has its octave
#: marks in its ink already; a line of words (a title in capitals above all) wants more, or it is read larger than
#: the model ever saw print.
MUSIC_PAD = 0.3
WORDS_PAD = 0.6

SYLLABLES = ("de", "ra", "re", "ma", "fe", "sa", "se", "la", "le", "ta", "d", "r", "m", "f", "s", "l", "t")
_TOKEN = re.compile(r"^(de|ra|re|ma|fe|sa|se|la|le|ta|d|r|m|f|s|l|t)([¹²₁₂']*)$")
_KEY = re.compile(r"\b(?:doh|key)\b\s*(?:is|=|:)?\s*([A-Ga-g])\s*([♭♯#b]?)", re.IGNORECASE)


@dataclass
class Line:
    top: int
    bottom: int
    left: int
    right: int
    text: str = ""
    sure: float = 0.0
    #: Each character's place across the page (pixels, the work width).
    xs: list[float] = field(default_factory=list)

    @property
    def height(self) -> int:
        return self.bottom - self.top

    def bars(self) -> list[float]:
        return [x for ch, x in zip(self.text, self.xs) if ch == "|"]


# ── The page ────────────────────────────────────────────────────────────────────────────────────────────────────


#: Maximum decoded pixel count accepted from an uploaded photo/scan (guards against image bombs).
MAX_IMAGE_PIXELS = 36_000_000


def load(path: Path) -> np.ndarray:
    """The page as grey pixels (0 ink, 255 paper): a PDF's first page drawn, a photo turned as its camera saw it."""
    from PIL import Image, ImageOps

    if path.suffix.lower() == ".pdf":
        with tempfile.TemporaryDirectory(prefix="nf-solfa-") as work:
            prefix = Path(work) / "page"
            subprocess.run(["pdftoppm", "-r", str(PDF_DPI), "-png", "-f", "1", "-l", "1", str(path), str(prefix)],
                           capture_output=True, timeout=PAGE_TIMEOUT_SECONDS, check=False)
            drawn = sorted(Path(work).glob("page*.png"))
            if not drawn:
                raise ValueError("the PDF could not be drawn")
            with Image.open(drawn[0]) as opened:
                if opened.width * opened.height > MAX_IMAGE_PIXELS:
                    raise ValueError("the drawn page exceeds the pixel limit")
                img = opened.convert("L")
                img.load()
    else:
        with Image.open(path) as opened:
            if opened.width * opened.height > MAX_IMAGE_PIXELS:
                raise ValueError("the page exceeds the pixel limit")
            img = ImageOps.exif_transpose(opened).convert("L")
    scale = WORK_WIDTH / img.width
    img = img.resize((WORK_WIDTH, max(1, round(img.height * scale))), Image.LANCZOS)
    return np.asarray(img, dtype=np.uint8)


def even_light(gray: np.ndarray) -> np.ndarray:
    """Each pixel against the paper's brightness around it, so a shadow or light falling off is paper-white again."""
    from PIL import Image
    from scipy import ndimage

    h, w = gray.shape
    small = np.asarray(Image.fromarray(gray).resize((max(1, w // 8), max(1, h // 8)), Image.BILINEAR), np.float32)
    paper = ndimage.gaussian_filter(ndimage.maximum_filter(small, size=9), 3)
    paper = np.asarray(Image.fromarray(paper).resize((w, h), Image.BILINEAR), np.float32)
    return np.clip(gray.astype(np.float32) / np.maximum(paper, 1.0) * 255.0, 0, 255).astype(np.uint8)


def ink_of(gray: np.ndarray) -> np.ndarray:
    """Where the ink is (Otsu's threshold on an evened page, never above 200 so a blank page stays blank), less
    whatever dark touches the picture's edge: the table or the background a photo shows around the page (print
    never runs off it)."""
    return _off_the_edge(_threshold(gray))


def _off_the_edge(ink: np.ndarray) -> np.ndarray:
    from scipy import ndimage

    labels, n = ndimage.label(ink)
    if n == 0:
        return ink
    edge = np.unique(np.concatenate([labels[0], labels[-1], labels[:, 0], labels[:, -1]]))
    edge = edge[edge != 0]
    return ink & ~np.isin(labels, edge) if len(edge) else ink


def _threshold(gray: np.ndarray) -> np.ndarray:
    hist = np.bincount(gray.ravel(), minlength=256).astype(np.float64)
    total, levels = hist.sum(), np.arange(256)
    w0 = np.cumsum(hist)
    m0 = np.cumsum(hist * levels)
    w1 = total - w0
    between = (m0[-1] * w0 / total - m0) ** 2 / np.maximum(w0 * w1, 1)
    threshold = min(int(np.argmax(between)), 200)
    return gray < threshold


def straighten(gray: np.ndarray, ink: np.ndarray) -> tuple[np.ndarray, np.ndarray, float]:
    """The page turned by the angle that makes its rows of print sharpest (the variance of ink per row)."""
    from PIL import Image

    small = Image.fromarray((ink * 255).astype(np.uint8)).resize((ink.shape[1] // 3, ink.shape[0] // 3), Image.BILINEAR)

    def sharpness(angle: float) -> float:
        rows = np.asarray(small.rotate(angle, resample=Image.BILINEAR), np.float32).sum(axis=1)
        return float(np.var(rows))

    coarse = max(np.arange(-MAX_TURN, MAX_TURN + 0.01, 0.5), key=sharpness)
    best = max(np.arange(coarse - 0.5, coarse + 0.51, 0.1), key=sharpness)
    if abs(best) < 0.05:
        return gray, ink, 0.0
    turned = np.asarray(Image.fromarray(gray).rotate(best, resample=Image.BICUBIC, fillcolor=255), np.uint8)
    return turned, ink_of(turned), float(best)


def staff_rules(ink: np.ndarray) -> int:
    """How many staves the page has: groups of five long rules, evenly spaced and close together."""
    from scipy import ndimage

    h, w = ink.shape
    # A rule is a row whose ink runs on unbroken for a third of the page (text never does).
    long_rows = []
    for y in range(h):
        row = ink[y]
        if row.sum() < w * 0.3:
            continue
        runs = np.diff(np.flatnonzero(np.diff(np.r_[0, row.astype(np.int8), 0])))[::2]
        if len(runs) and runs.max() >= w * 0.3:
            long_rows.append(y)
    if not long_rows:
        return 0
    labels, n = ndimage.label(np.isin(np.arange(h), long_rows))
    centres = [float(np.mean(np.flatnonzero(labels == k + 1))) for k in range(n)]
    staves, i = 0, 0
    while i + 4 < len(centres):
        gaps = np.diff(centres[i : i + 5])
        if gaps.max() < 40 and gaps.max() - gaps.min() <= max(3.0, gaps.mean() * 0.35):
            staves += 1
            i += 5
        else:
            i += 1
    return staves


def find_lines(ink: np.ndarray) -> list[Line]:
    """The page's lines of print, top to bottom: the bands of rows with ink, a band too thin to be print on its own
    (a row of octave marks or dots) joined to the nearer of its neighbours."""
    from scipy import ndimage

    h, w = ink.shape
    # Specks and the page's edge are not print.
    opened = ndimage.binary_opening(ink, structure=np.ones((2, 2)))
    rows = opened.sum(axis=1).astype(np.float32)
    rows = np.convolve(rows, np.ones(3) / 3, mode="same")
    on = rows > max(2.0, w * 0.004)
    bands: list[list[int]] = []
    y = 0
    while y < h:
        if on[y]:
            start = y
            while y < h and on[y]:
                y += 1
            bands.append([start, y])
        y += 1
    if not bands:
        return []
    typical = float(np.median([b - a for a, b in bands]))
    merged: list[list[int]] = []
    for band in bands:
        if merged and (band[1] - band[0] < typical * 0.45 or merged[-1][1] - merged[-1][0] < typical * 0.45):
            gap = band[0] - merged[-1][1]
            if gap < typical * 0.6:
                merged[-1][1] = band[1]
                continue
        merged.append(band)
    lines = []
    for top, bottom in merged:
        if bottom - top < max(8, typical * 0.35):
            continue
        cols = np.flatnonzero(opened[top:bottom].any(axis=0))
        if len(cols) == 0:
            continue
        lines.append(Line(top=top, bottom=bottom, left=int(cols[0]), right=int(cols[-1]) + 1))
    return lines


# ── Reading a line ───────────────────────────────────────────────────────────────────────────────────────────────


class LineReader:
    """The line model (``line_reader.onnx`` and its ``alphabet.json``), loaded once."""

    _lock = threading.Lock()
    _shared: "LineReader | None" = None

    def __init__(self, model_dir: Path = MODEL_DIR):
        import onnxruntime as ort

        meta = json.loads((model_dir / "alphabet.json").read_text(encoding="utf-8"))
        self.alphabet: str = meta["alphabet"]
        self.height: int = int(meta["height"])
        self.stride: int = int(meta["stride"])
        options = ort.SessionOptions()
        options.intra_op_num_threads = 2
        self.session = ort.InferenceSession(str(model_dir / "line_reader.onnx"), options,
                                            providers=["CPUExecutionProvider"])

    @classmethod
    def shared(cls) -> "LineReader":
        with cls._lock:
            if cls._shared is None:
                cls._shared = cls()
            return cls._shared

    @staticmethod
    def available(model_dir: Path = MODEL_DIR) -> bool:
        return (model_dir / "line_reader.onnx").is_file() and (model_dir / "alphabet.json").is_file()

    def prepare(self, crop: np.ndarray) -> np.ndarray:
        from PIL import Image

        h, w = crop.shape
        width = max(self.height // 2, int(round(w * self.height / h)))
        width = (width + self.stride - 1) // self.stride * self.stride
        g = np.asarray(Image.fromarray(crop).resize((width, self.height), Image.BILINEAR), np.float32)
        lo, hi = np.percentile(g, 2), np.percentile(g, 98)
        return np.clip((hi - g) / max(hi - lo, 16.0), 0.0, 1.0)

    def read(self, crop: np.ndarray) -> tuple[str, float, list[float]]:
        """The line's text, how sure the model is of it (its least sure character's probability, softened by the
        mean), and each character's place across the crop as a fraction of its width."""
        x = self.prepare(crop)[None, None]
        log_probs = self.session.run(None, {"image": x})[0][0]
        probs = np.exp(log_probs)
        best = probs.argmax(-1)
        steps = len(best)
        text, sures, xs, prev, start = [], [], [], 0, 0
        for t, k in enumerate(best):
            if k != prev:
                if prev != 0:
                    sures.append(float(probs[start:t, prev].max()))
                if k != 0:
                    text.append(self.alphabet[k - 1])
                    xs.append((t + 0.5) / steps)
                start = t
            prev = k
        if prev != 0:
            sures.append(float(probs[start:, prev].max()))
        if not sures:
            return "", 0.0, []
        sure = 0.5 * min(sures) + 0.5 * float(np.mean(sures))
        return "".join(text), sure, xs


def read_lines(gray: np.ndarray, lines: list[Line], reader: LineReader) -> None:
    """Each line read as music first; one that is not music is read again with the room a line of words wants."""
    for line in lines:
        _read(gray, line, reader, MUSIC_PAD)
        if not is_music(line.text):
            first = (line.text, line.sure, line.xs)
            _read(gray, line, reader, WORDS_PAD)
            if is_music(line.text):  # a line of words read with more room is still words
                line.text, line.sure, line.xs = first


def _read(gray: np.ndarray, line: Line, reader: LineReader, pad: float) -> None:
    h, w = gray.shape
    pad_y = int(line.height * pad) + 2
    pad_x = int(line.height * 0.3) + 2
    top, bottom = max(0, line.top - pad_y), min(h, line.bottom + pad_y)
    left, right = max(0, line.left - pad_x), min(w, line.right + pad_x)
    text, sure, xs = reader.read(gray[top:bottom, left:right])
    line.text, line.sure = text, sure
    line.xs = [left + x * (right - left) for x in xs]


# ── The lines sorted ─────────────────────────────────────────────────────────────────────────────────────────────


def is_music(text: str) -> bool:
    """A line of Curwen: bar lines or beats, and most of its words syllables."""
    if text.count("|") + text.count(":") < 2:
        return False
    tokens = [t for t in re.split(r"[|:.,\s+]+", text) if t]
    notes = sum(1 for t in tokens if _TOKEN.match(t))
    music = notes + sum(1 for t in tokens if t == "-")
    return notes >= 1 and music >= 0.7 * len(tokens)


def key_of(text: str) -> str | None:
    m = _KEY.search(text)
    if not m:
        return None
    accidental = {"♭": "b", "b": "b", "♯": "#", "#": "#"}.get(m.group(2), "")
    return m.group(1).upper() + accidental


def systems(music: list[Line], width: int) -> list[list[Line]]:
    """Lines of music grouped into systems, as parts are printed: a line set closer under the line before than the
    page's lines of music are set apart (the gap between systems), whose bar lines stand under that line's (the same
    number, three or more, each within 2% of the page's width), is one more part of its system. A page whose lines are
    evenly spaced has no systems: every line is the tune's."""
    groups: list[list[Line]] = [[line] for line in music[:1]]
    gaps = [b.top - a.bottom for a, b in zip(music, music[1:])]
    if not gaps:
        return groups
    # Systems show as gaps between lines of music larger than the gaps inside them; a large gap only before the
    # first line or after the last (a line read wrongly as music, far from the rest) shows none.
    inner = gaps[1:-1]
    small, large = min(gaps), max(inner) if inner else 0
    if large < small * 1.5 + 4:
        return [[line] for line in music]
    between = (small + large) / 2
    for gap, line in zip(gaps, music[1:]):
        above = groups[-1][-1]
        a, b = above.bars(), line.bars()
        if (gap < between and len(a) >= 3 and len(a) == len(b)
                and all(abs(x - y) < width * 0.02 for x, y in zip(a, b))):
            groups[-1].append(line)
        else:
            groups.append([line])
    return groups


# ── Curwen into notes ────────────────────────────────────────────────────────────────────────────────────────────


@dataclass
class Notes:
    notes: list[dict]
    beats_per_bar: int
    pickup: float
    #: Tokens that are no syllable, held note or rest.
    unread: int
    #: Full bars whose beats are not the bar's.
    odd_bars: int
    bars: int


def _octave(marks: str) -> int:
    return (marks.count("¹") + 2 * marks.count("²") + marks.count("'")
            - marks.count("₁") - 2 * marks.count("₂"))


def parse(lines: list[str]) -> Notes:
    """The tune's notes from its lines of Curwen, in order. A blank beat (or the blank half or quarter that opens a
    beat) is a rest, and a blank later in a beat holds what came before it, as the hymn books leave a held part of a
    beat empty; ``-`` holds; stacked notes (``d+m``) are the top one's line, the first written."""
    bars: list[str] = []
    for text in lines:
        inner = text.strip().strip("|")
        bars += [b for b in inner.split("|") if b.strip()]

    events: list[list] = []  # [syllable, octave, beats]
    unread = 0
    beat_counts = []
    for bar in bars:
        beats = bar.split(":")
        beat_counts.append(len(beats))
        for beat in beats:
            halves = beat.split(".")[:2]
            for h_i, half in enumerate(halves):
                quarters = half.split(",")[:2]
                for q_i, cell in enumerate(quarters):
                    length = 1.0 / len(halves) / len(quarters)
                    token = cell.strip().split("+")[0]
                    opens_beat = h_i == 0 and q_i == 0
                    if token == "-" or (token == "" and not opens_beat):
                        if events:
                            events[-1][2] += length
                        else:
                            events.append(["rest", 0, length])
                        continue
                    if token == "":
                        events.append(["rest", 0, length])
                        continue
                    m = _TOKEN.match(token)
                    if not m:
                        unread += 1
                        events.append(["rest", 0, length])
                        continue
                    events.append([m.group(1), _octave(m.group(2)), length])

    # Rests next to each other are one rest.
    notes: list[dict] = []
    for syl, octave, beats in events:
        if syl == "rest" and notes and notes[-1]["syllable"] == "rest":
            notes[-1]["beats"] += beats
        else:
            notes.append({"syllable": syl, "octave": int(octave), "beats": beats})
    for n in notes:
        n["beats"] = round(n["beats"] * 4) / 4 or 0.25

    inner = beat_counts[1:-1] or beat_counts
    beats_per_bar = Counter(inner).most_common(1)[0][0] if inner else 4
    odd = sum(1 for c in inner if c != beats_per_bar)
    pickup = float(beat_counts[0]) if beat_counts and 0 < beat_counts[0] < beats_per_bar else 0.0
    return Notes(notes, beats_per_bar, pickup, unread, odd, len(bars))


# ── The page read ────────────────────────────────────────────────────────────────────────────────────────────────


def read_page(path: Path, reader: LineReader | None = None) -> dict:
    """The page read as ``solfa-reader.schema.json`` says, with ``confidence`` (0 to 1) beside it."""
    gray = load(path)
    gray = even_light(gray)
    ink = ink_of(gray)
    gray, ink, turn = straighten(gray, ink)
    lines = find_lines(ink)
    staves = staff_rules(ink)
    reader = reader or LineReader.shared()
    read_lines(gray, lines, reader)

    music = [ln for ln in lines if is_music(ln.text)]
    blank = {"notation": "none", "title": "", "doh": "", "beatsPerBar": 4, "pickupBeats": 0, "notes": [],
             "words": "", "unclear": "", "confidence": 0.0}
    if not music:
        if staves >= 1:
            return blank | {"notation": "staff", "title": _title(lines, None), "words": _words(lines, None),
                            "confidence": 0.9}
        return blank | {"unclear": "No lines of solfa were found on the page.", "confidence": 0.9 if not lines else 0.5}

    groups = systems(music, gray.shape[1])
    tune = [g[0] for g in groups]
    parsed = parse([ln.text for ln in tune])
    doh = next((k for ln in lines if (k := key_of(ln.text))), "")
    first_music = music[0]

    problems = []
    if not doh:
        problems.append("the key (no \"Doh is …\" line was found)")
    if parsed.unread:
        problems.append(f"{parsed.unread} note{'s' if parsed.unread != 1 else ''} that could not be read")
    if parsed.odd_bars:
        problems.append(f"{parsed.odd_bars} bar{'s' if parsed.odd_bars != 1 else ''} whose beats do not add up")
    unsure = [i + 1 for i, ln in enumerate(tune) if ln.sure < 0.6]
    if unsure:
        problems.append("line" + ("s " if len(unsure) > 1 else " ") + ", ".join(map(str, unsure)) + " of the music, "
                        "which is faint or blurred")

    sure = float(np.mean([ln.sure for ln in tune]))
    shape = 1.0 - min(1.0, (parsed.unread + parsed.odd_bars) / max(1, parsed.bars))
    confidence = round(sure * shape * (1.0 if doh else 0.8), 3)
    logger.info("solfa_page lines=%d music=%d systems=%d bars=%d unread=%d odd=%d turn=%.1f sure=%.2f confidence=%.2f",
                len(lines), len(music), len(groups), parsed.bars, parsed.unread, parsed.odd_bars, turn, sure, confidence)
    return {
        "notation": "solfa",
        "title": _title(lines, first_music),
        "doh": doh,
        "beatsPerBar": int(parsed.beats_per_bar),
        "pickupBeats": parsed.pickup,
        "notes": parsed.notes,
        "words": _words(lines, first_music),
        "unclear": ("Could not read for certain: " + "; ".join(problems) + ".") if problems else "",
        "confidence": confidence,
    }


def _plain(line: Line) -> bool:
    return not is_music(line.text) and key_of(line.text) is None and len(line.text.strip()) >= 2


def _title(lines: list[Line], first_music: Line | None) -> str:
    """The largest line of words above the music (the first line of words when there is none)."""
    above = [ln for ln in lines if _plain(ln) and (first_music is None or ln.bottom <= first_music.top)]
    if not above:
        return ""
    best = max(above[:3], key=lambda ln: ln.height)
    return best.text.strip().rstrip(".")


def _words(lines: list[Line], first_music: Line | None) -> str:
    """The verse: the lines of words below the music starts, in order (a leading verse number dropped)."""
    if first_music is None:
        return ""
    below = [ln.text.strip() for ln in lines if _plain(ln) and ln.top >= first_music.top]
    text = " ".join(below)
    return re.sub(r"^\d+\.\s*", "", text)[:2000]
