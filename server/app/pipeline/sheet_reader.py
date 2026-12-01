"""A photo or PDF of printed music, read into a melody score the score path writes in solfa.

The reading is homr's (https://github.com/liebharc/homr, AGPL-3.0): installed unmodified in a
virtual environment of its own (``NF_OMR_BIN``, the image's ``/opt/homr``) and run as its own
program, one page at a time, never imported here.  A PDF's first ``MAX_PAGES`` pages are drawn
to images by poppler's ``pdftoppm`` first.

Two things are done to what homr writes before the tune is taken from it:

* the page's key signature is kept through it.  homr reads the first system's key signature
  and often none on the systems after it, which turned every flat of a hymn in E flat into a
  natural from its second line on; a hymn rarely changes key, so a later "no key signature"
  is taken as the first one again (a real change to another key is kept);
* the tune is the top note of the top staff at each moment: a hymn book prints soprano and
  alto on that staff, homr reads them as chords, and the score path reads single notes only;
* a top staff that began in the treble clef and is later read in the bass clef has lost its tune:
  homr, on a crowded page (a songbook's piano part, words between the staves), sometimes drops a
  system's treble staff and reports the bass under it as staff 1, and those chords are left out
  rather than read as the tune.

A page that yields almost nothing (a hand's shadow, light falling off across a photo) is read once
more with its lighting evened out (``_even_light``), and the better of the two readings is kept.

The words printed on the first pages (its title, the verse under the staves) are read too
(``page_words.read_words``) and left beside the score as ``PAGE_WORDS``: homr reads no words, and they name the
hymn when the notes only name its tune.

Measured on hymn pages engraved and photographed for the test (99% of syllables right) and on
real scans of an 1870 hymn book (89% of syllables, 71% of note lengths). How well a page was read is told by the
reading itself (``PageRead``, chiefly its bars adding up), and the sheet says it (``page_confidence``): a page read
poorly keeps the clients' ask to check the notes.
"""

from __future__ import annotations

import json
import logging
import os
import subprocess
from dataclasses import asdict, dataclass
from pathlib import Path

from music21 import clef as m21clef, converter, key as m21key, meter, note as m21note, stream

from app.pipeline.transcriber import LowConfidenceError

logger = logging.getLogger(__name__)

IMAGE_SUFFIXES = {".jpg", ".jpeg", ".png", ".webp"}
PDF_SUFFIXES = {".pdf"}
SHEET_SUFFIXES = IMAGE_SUFFIXES | PDF_SUFFIXES

#: Pages of a PDF read at most (about ten seconds each).
MAX_PAGES = 4
#: The resolution a PDF page is drawn at: a hymn book's staff is then about as tall as a phone photo's.
PDF_DPI = 200
#: The longest one page may take.
PAGE_TIMEOUT_SECONDS = 120
#: A page read as fewer notes than this is read again with its lighting evened out.
FEW_NOTES = 16
#: ... and a page photographed smaller than this (its longest side, pixels) is read a third time, enlarged twice,
ENLARGE_BELOW = 2400
#: ... looking again until it reads this many notes (a small photo's first reading often keeps a few staves only).
SMALL_PAGE_NOTES = 32
#: Another look replaces the reading so far only with this many times its notes: a few more notes read off a copy
#: are as often worse notes as more of the tune.
CLEARLY_MORE = 1.25
#: The file beside the score that holds the words printed on the page.
PAGE_WORDS = "page-words.txt"
#: The file beside the score that says how the tune was read (a ``PageRead``).
PAGE_READ = "page-read.json"
#: A page reading with nothing to tell how well it went (a solfa page Claude read): the clients' "Some notes may need a
#: check" (between their 0.5 and 0.75, web-site/assets/confidence.js and mobile lib/confidence.ts). A page homr read
#: says how sure it is instead (``page_confidence``).
READ_CONFIDENCE = 0.7

NO_MUSIC = ("We couldn't find printed music in that picture. Take the photo straight on, with the whole "
            "page flat and in good light, or upload the PDF.")
UNREADABLE = "That file couldn't be opened as a picture or a PDF. Try a JPEG or PNG photo, or the PDF itself."

_SHARPS = "FCGDAEB"
_FLATS = "BEADGCF"


def _homr() -> str:
    return os.getenv("NF_OMR_BIN", "homr")


#: Maximum decoded pixel count allowed per page image (guards against decompression bombs).
MAX_IMAGE_PIXELS = 36_000_000


def _ensure_image_within_bounds(page: Path) -> None:
    """Rejects images whose header dimensions exceed MAX_IMAGE_PIXELS before decoding pixels."""
    from PIL import Image

    try:
        with Image.open(page) as opened:
            if opened.width * opened.height > MAX_IMAGE_PIXELS:
                raise LowConfidenceError(UNREADABLE)
    except LowConfidenceError:
        raise
    except Exception:  # noqa: BLE001 - corrupt headers are left for the reader/test path
        return


def _pages(path: Path, work: Path) -> list[Path]:
    """The pages to read: the picture itself, or a PDF's first pages drawn as PNGs."""
    if path.suffix.lower() in IMAGE_SUFFIXES:
        _ensure_image_within_bounds(path)
        return [path]
    prefix = work / "page"
    try:
        done = subprocess.run(["pdftoppm", "-r", str(PDF_DPI), "-png", "-f", "1", "-l", str(MAX_PAGES), str(path), str(prefix)],
                              capture_output=True, timeout=PAGE_TIMEOUT_SECONDS)
    except (OSError, subprocess.TimeoutExpired) as exc:  # no poppler on this machine, or a PDF that never ends
        logger.error("pdftoppm could not run: %s: %s", type(exc).__name__, exc)
        raise LowConfidenceError(UNREADABLE) from exc
    pages = sorted(work.glob("page*.png"))
    if done.returncode != 0 or not pages:
        logger.warning("pdftoppm could not draw the PDF (exit %d): %s", done.returncode, done.stderr[-300:])
        raise LowConfidenceError(UNREADABLE)
    for page in pages:
        _ensure_image_within_bounds(page)
    return pages


def _read_page(page: Path) -> str | None:
    """homr's MusicXML for one page, or None when it found no music on it."""
    try:
        done = subprocess.run([_homr(), page.name], cwd=str(page.parent), capture_output=True, text=True,
                              timeout=PAGE_TIMEOUT_SECONDS)
    except subprocess.TimeoutExpired:
        logger.warning("homr took longer than %ds on a page", PAGE_TIMEOUT_SECONDS)
        return None
    except OSError as exc:  # homr is not installed where NF_OMR_BIN says
        logger.error("homr could not run (%s): %s", _homr(), exc)
        return None
    out = page.with_suffix(".musicxml")
    if done.returncode != 0 or not out.exists():
        logger.info("homr read no music (exit %d): %s", done.returncode, (done.stderr or "")[-300:])
        return None
    return out.read_text(encoding="utf-8")


def keep_key_signature(xml: str) -> str:
    """The first key signature kept where homr later writes none (see the module's note): each later ``<fifths>0``
    becomes the first, and the notes under it with no accidental of their own get its sharps or flats."""
    import xml.etree.ElementTree as et

    import defusedxml.ElementTree as defused

    root = defused.fromstring(xml.encode("utf-8"))
    first = next((int(f.text) for f in root.iter("fifths") if (f.text or "").strip().lstrip("-").isdigit()), 0)
    if first == 0:
        return xml
    letters = _SHARPS[:first] if first > 0 else _FLATS[:-first]
    alter = 1 if first > 0 else -1
    dropped = False
    for measure in root.iter("measure"):
        for fifths in measure.iter("fifths"):
            value = int(fifths.text or 0)
            dropped = value == 0
            if dropped:
                fifths.text = str(first)
        if not dropped:
            continue
        for n in measure.iter("note"):
            pitch = n.find("pitch")
            if pitch is None or n.find("accidental") is not None or pitch.find("alter") is not None:
                continue
            step = pitch.find("step")
            if step is not None and step.text in letters:
                el = et.Element("alter")
                el.text = str(alter)
                pitch.insert(1, el)
    return et.tostring(root, encoding="unicode")


@dataclass
class _Reading:
    """One page's tune as read (``line``: the top staff's top note at each moment, None for a rest), its key and time
    signatures, and what tells how well it was read (``PageRead``). Unpacks as ``(line, sharps, time_signature)``."""

    line: list[tuple[int | None, float]]
    sharps: int = 0
    time_signature: str | None = None
    keys_dropped: int = 0
    clef_lost: int = 0
    bars: int = 0
    bars_full: int = 0
    #: The page needed another look (its lighting evened, or enlarged) and that look's reading was kept.
    relooked: bool = False
    #: The notes a page of its size should read (``FEW_NOTES``, or ``SMALL_PAGE_NOTES`` for a small photo).
    enough: int = FEW_NOTES

    def __iter__(self):
        return iter((self.line, self.sharps, self.time_signature))


def _tune(xml: str) -> tuple[list[tuple[int | None, float]], int, str | None]:
    """The top staff's top note at each moment (None for a rest), its key signature and its time signature."""
    return tuple(_reading(xml))


def _reading(xml: str, keys_dropped: int = 0) -> _Reading:
    """``_tune``'s reading with the signs of how well homr read it: the notes left out for a lost tune staff, and how
    many of the inner bars (the first and last may be part bars) add up to the time signature."""
    score = converter.parseData(xml, format="musicxml")
    staves = score.parts
    if not staves:
        return _Reading([])
    top = staves[0].flatten()
    ks = next(iter(top.getElementsByClass(m21key.KeySignature)), None)
    ts = next(iter(top.getElementsByClass(meter.TimeSignature)), None)
    clefs = list(top.getElementsByClass(m21clef.Clef))
    treble = bool(clefs) and isinstance(clefs[0], m21clef.TrebleClef)
    by_onset: dict[float, list] = {}
    lost = 0
    for el in top.notesAndRests:
        if treble and isinstance(el.getContextByClass(m21clef.Clef), m21clef.BassClef):
            lost += not el.isRest
            continue  # the tune's staff lost: its bass reported in its place (see the module's note)
        by_onset.setdefault(round(float(el.offset), 4), []).append(el)
    line: list[tuple[int | None, float]] = []
    for onset in sorted(by_onset):
        sounding = [el for el in by_onset[onset] if not el.isRest]
        if sounding:
            best = max(sounding, key=lambda el: max(p.midi for p in el.pitches))
            line.append((max(p.midi for p in best.pitches), float(best.quarterLength)))
        else:
            line.append((None, float(by_onset[onset][0].quarterLength)))
    inner = list(staves[0].getElementsByClass(stream.Measure))[1:-1]
    full = 0
    for m in inner:
        try:
            full += abs(float(m.duration.quarterLength) - float(m.barDuration.quarterLength)) < 0.01
        except Exception:  # noqa: BLE001 - a bar music21 cannot measure is not a full one
            pass
    return _Reading(line, ks.sharps if ks is not None else 0, ts.ratioString if ts is not None else None,
                    keys_dropped=keys_dropped, clef_lost=lost, bars=len(inner), bars_full=full)


def _keys_dropped(xml: str) -> int:
    """How many times homr wrote no key signature after the page's first one had sharps or flats (see the module's
    note): each is a system read without its key, put right by ``keep_key_signature`` but a sign of a poor reading."""
    import defusedxml.ElementTree as defused

    values = [int(f.text) for f in defused.fromstring(xml.encode("utf-8")).iter("fifths")
              if (f.text or "").strip().lstrip("-").isdigit()]
    return sum(1 for v in values[1:] if v == 0) if values and values[0] != 0 else 0


def _even_light(page: Path, work: Path, enlarge: int = 1) -> Path:
    """The page with its lighting evened out: each pixel divided by the paper's own brightness around it
    (the print closed over at an eighth of the size), so a shadow or light falling off is paper-white again;
    ``enlarge`` times as large (Lanczos) for a page photographed small."""
    import numpy as np
    from PIL import Image, ImageOps
    from scipy import ndimage

    with Image.open(page) as opened:
        if opened.width * opened.height > MAX_IMAGE_PIXELS:
            raise ValueError("image exceeds pixel limit")
        img = ImageOps.exif_transpose(opened).convert("L")
    small = img.resize((max(1, img.width // 8), max(1, img.height // 8)), Image.BILINEAR)
    paper = ndimage.gaussian_filter(ndimage.maximum_filter(np.asarray(small, dtype=np.float32), size=9), 3)
    paper = np.asarray(Image.fromarray(paper).resize(img.size, Image.BILINEAR), dtype=np.float32)
    even = np.clip(np.asarray(img, dtype=np.float32) / np.maximum(paper, 1.0) * 255.0, 0, 255)
    out = work / (f"{page.stem}-even.png" if enlarge == 1 else f"{page.stem}-even-x{enlarge}.png")
    picture = Image.fromarray(even.astype(np.uint8))
    if enlarge != 1:
        picture = picture.resize((picture.width * enlarge, picture.height * enlarge), Image.LANCZOS)
    picture.save(out)
    return out


def _page_tune(page: Path, number: int, work: Path) -> _Reading | None:
    """One page's tune, its key signature and its time signature (None when no music was read on it)."""
    def reading(image: Path) -> _Reading | None:
        xml = _read_page(image)
        if xml is None:
            return None
        try:
            return _reading(keep_key_signature(xml), _keys_dropped(xml))
        except Exception as exc:  # noqa: BLE001 - one unreadable page leaves the others
            logger.warning("homr's page %d could not be parsed: %s: %s", number + 1, type(exc).__name__, exc)
            return None

    def notes(r) -> int:
        return 0 if r is None else sum(1 for midi, _ in r.line if midi is not None)

    small = _longest_side(page) < ENLARGE_BELOW
    enough = SMALL_PAGE_NOTES if small else FEW_NOTES
    best = reading(page)
    if best is not None:
        best.enough = enough
    if notes(best) >= enough:
        return best
    looks = [1, 2] if small else [1]  # a page photographed small: its staves too thin for homr until enlarged
    for enlarge in looks:
        try:
            again = reading(_even_light(page, work, enlarge))
        except Exception as exc:  # noqa: BLE001 - another look is a bonus; the reading so far stands
            logger.warning("page %d could not be evened out: %s: %s", number + 1, type(exc).__name__, exc)
            return best
        if notes(again) > notes(best) and notes(again) >= CLEARLY_MORE * notes(best):
            best = again
            best.enough, best.relooked = enough, True
        if notes(best) >= enough:
            break
    return best


def _longest_side(page: Path) -> int:
    """The page's longest side in pixels (a page whose size cannot be read is taken as large: no enlarged look)."""
    from PIL import Image

    try:
        with Image.open(page) as img:
            return max(img.size)
    except Exception:  # noqa: BLE001 - only decides whether to look once more
        return ENLARGE_BELOW


@dataclass
class PageRead:
    """How the tune was read off the page(s), for ``page_confidence``: written beside the score as ``PAGE_READ``."""

    notes: int = 0            # the tune's notes read
    enough: int = FEW_NOTES   # the notes pages of their size should read (summed over the pages with music)
    relooked: bool = False    # a page needed its lighting evened or enlarging before it read
    time_found: bool = False  # a time signature was read
    keys_dropped: int = 0     # systems homr read without the page's key signature
    clef_lost: int = 0        # notes left out because the tune's staff was lost to the bass under it
    bars: int = 0             # inner bars of the tune's staff (the first and last of a page may be part bars)
    bars_full: int = 0        # ... of which add up to the time signature
    in_key: float = 1.0       # share of the tune's notes in the key signature's scale


def _in_key(line: list[tuple[int | None, float]], sharps: int) -> float:
    """The share of the tune's notes that are in the major scale of ``sharps`` (a hymn's tune rarely leaves it; a
    misread note or key signature does)."""
    tonic = (7 * sharps) % 12
    scale = {(tonic + d) % 12 for d in (0, 2, 4, 5, 7, 9, 11)}
    pitched = [m for m, _ in line if m is not None]
    return sum(1 for m in pitched if m % 12 in scale) / len(pitched) if pitched else 0.0


def read_sheet(path: Path, work: Path) -> Path:
    """The tune of the printed music in ``path`` (a photo or a PDF) as a MusicXML file in ``work``, with how it was read
    beside it (``PAGE_READ``, a ``PageRead``) and the page's words (``PAGE_WORDS``).

    Raises ``LowConfidenceError`` with a plain sentence when no music can be read from it.
    """
    line: list[tuple[int | None, float]] = []
    sharps, time_signature = 0, None
    read = PageRead(enough=0)
    pages = _pages(path, work)
    for number, page in enumerate(pages):
        got = _page_tune(page, number, work)
        if got is None:
            continue
        if not line:
            sharps, time_signature = got.sharps, got.time_signature
        line += got.line
        read.enough += got.enough
        read.relooked |= got.relooked
        read.keys_dropped += got.keys_dropped
        read.clef_lost += got.clef_lost
        read.bars += got.bars
        read.bars_full += got.bars_full
    while line and line[0][0] is None:
        line.pop(0)
    if sum(1 for midi, _ in line if midi is not None) < 4:
        raise LowConfidenceError(NO_MUSIC)
    read.notes = sum(1 for midi, _ in line if midi is not None)
    read.time_found = time_signature is not None
    read.in_key = round(_in_key(line, sharps), 3)
    (work / PAGE_READ).write_text(json.dumps(asdict(read)), encoding="utf-8")
    from app.pipeline.page_words import WORD_PAGES, read_words

    # The evened copy of a page read poorly is read too: a title in shadow or blur comes back on it.
    evened = [work / f"{page.stem}-even.png" for page in pages[:WORD_PAGES]]
    try:
        words = read_words(pages, also=[p for p in evened if p.exists()])
    except Exception as exc:  # noqa: BLE001 - the words name a hymn; the tune is the sheet, and it stands without them
        logger.warning("the page's words could not be read: %s: %s", type(exc).__name__, exc)
        words = ""
    (work / PAGE_WORDS).write_text(words, encoding="utf-8")

    part = stream.Part()
    part.append(m21key.KeySignature(sharps))
    part.append(meter.TimeSignature(time_signature or "4/4"))
    for midi, length in line:
        part.append(m21note.Rest(quarterLength=length) if midi is None else m21note.Note(midi, quarterLength=length))
    out = work / "sheet.musicxml"
    stream.Score([part]).write("musicxml", fp=str(out))
    return out


def page_read(work: Path) -> PageRead | None:
    """The ``PageRead`` ``read_sheet`` left in ``work`` (None when there is none)."""
    try:
        return PageRead(**json.loads((work / PAGE_READ).read_text(encoding="utf-8")))
    except (OSError, ValueError, TypeError):
        return None



# ── How sure a page's reading is ───────────────────────────────────────────────
# Weighed on the bench (tests/accuracy/sheet_pages.py: pages whose notes are known, engraved and photographed, read
# as a job reads them), so that a higher confidence is a more accurate page and a poor one stays under the clients'
# "clear" (0.75): those keep asking for a check of the notes.

#: A reading with fewer inner bars than this says too little about its bars to judge them.
BARS_TO_JUDGE = 2
#: The weight of the bars that add up: a page whose bars all fail keeps ``1 - BARS_WEIGHT`` of its confidence.
BARS_WEIGHT = 0.8
#: The weight of the notes in the key signature's scale.
KEY_WEIGHT = 1.0
#: What a page loses that needed another look (evened or enlarged) before it read.
RELOOKED = 0.7
#: ... per system read without its key signature (put right, but a sign of a poor reading), at most ``KEYS_DROPPED_MOST``.
KEY_DROPPED = 0.95
KEYS_DROPPED_MOST = 5
#: ... when the tune's staff was lost on a system and its bass left out.
CLEF_LOST = 0.8
#: ... when no time signature was read.
NO_TIME = 0.9
#: A hymn or piece recognised in the notes vouches for some of them (a page read with half its lengths wrong is
#: recognised all the same): it closes this share of the gap to 1, times the match's confidence.
MATCH_LIFT = 0.3
#: The most a page read can say: never the exact 1.0 of a notation file (on the bench the pages of the top band were
#: 99.2% right with their lengths on average, the worst 85%).
READ_MOST = 0.98


def reading_confidence(read: PageRead) -> float:
    """How sure homr's reading of the page is, from the reading alone (0 to 1)."""
    sure = min(1.0, read.notes / max(1, read.enough)) ** 0.5  # half the notes a page should hold: 0.71
    if read.bars >= BARS_TO_JUDGE:
        sure *= 1.0 - BARS_WEIGHT * (1.0 - read.bars_full / read.bars)
    sure *= 1.0 - KEY_WEIGHT * (1.0 - read.in_key)
    if read.relooked:
        sure *= RELOOKED
    sure *= KEY_DROPPED ** min(read.keys_dropped, KEYS_DROPPED_MOST)
    if read.clef_lost:
        sure *= CLEF_LOST
    if not read.time_found:
        sure *= NO_TIME
    return sure


def page_confidence(read: PageRead | None, hymn: dict | None = None, reader: float | None = None) -> float:
    """The sheet's confidence for music read off a page (0 to 1), in place of a flat figure.

    ``read`` is how homr read a photo or PDF of staff notation (``PageRead``); ``reader`` how sure the API's reader of a
    page of tonic solfa was (its own ``confidence``), for a page that came as a score. Either may be missing: with
    neither, ``READ_CONFIDENCE``. ``hymn`` is the job's ``hymn_match``: a tune recognised in the notes vouches for them.
    """
    if read is not None:
        sure = reading_confidence(read)
    elif reader is not None:
        sure = float(reader)
    else:
        sure = READ_CONFIDENCE
    if hymn and hymn.get("kind") == "score":
        sure += (1.0 - sure) * MATCH_LIFT * min(1.0, max(0.0, float(hymn.get("confidence") or 0.0)))
    return round(min(READ_MOST, max(0.0, sure)), 3)
