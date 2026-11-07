"""Does the sheet meet ArrangeMe's rules? Checked on the PDF itself, then on the music.

Each check is ``{"id", "ok", "level", "label", "detail"}``: ``level`` "must" for ArrangeMe's own
requirements (help.arrangeme.com: PDF guidelines, credits and copyright), "should" for what makes a
sheet sell and read well (ranges, words placed, rhythm kept). The console shows them as one list and
the admin decides; nothing is uploaded from here.
"""

from __future__ import annotations

import io
import re

from app.studio.arrange import Arrangement
from app.studio.engrave import PAGE_H, PAGE_W, WATERMARK_STRIP, Credits

MAX_BYTES = 15 * 1024 * 1024


def _check(cid: str, ok: bool, level: str, label: str, detail: str = "") -> dict:
    return {"id": cid, "ok": bool(ok), "level": level, "label": label, "detail": detail}


def _letters(s: str) -> str:
    return re.sub(r"[^0-9a-z]", "", s.lower())


def _fonts_embedded(reader) -> tuple[bool, list[str]]:
    missing: list[str] = []
    for page in reader.pages:
        fonts = (page.get("/Resources") or {}).get("/Font") or {}
        for ref in fonts.values():
            font = ref.get_object()
            descriptors = [font.get("/FontDescriptor")]
            for d in font.get("/DescendantFonts") or []:
                descriptors.append(d.get_object().get("/FontDescriptor"))
            embedded = False
            for desc in descriptors:
                if desc is None:
                    continue
                desc = desc.get_object()
                if any(k in desc for k in ("/FontFile", "/FontFile2", "/FontFile3")):
                    embedded = True
            if font.get("/Subtype") == "/Type3":
                embedded = True  # drawn glyphs, nothing to embed
            if not embedded:
                missing.append(str(font.get("/BaseFont", "?")))
    return not missing, missing


def _text_in_strip(reader) -> int:
    """Text drawn in the bottom 3/8 inch of any page (the receipt watermark's strip)."""
    count = 0
    for page in reader.pages:
        def visit(text, cm, tm, _font, _size):
            nonlocal count
            y = tm[5] * cm[3] + cm[5] if cm else tm[5]
            if text.strip() and y < WATERMARK_STRIP:
                count += 1
        page.extract_text(visitor_text=visit)
    return count


def pdf_checks(pdf: bytes, credits: Credits) -> list[dict]:
    from pypdf import PdfReader

    out: list[dict] = []
    reader = PdfReader(io.BytesIO(pdf))
    sizes = {(round(float(p.mediabox.width)), round(float(p.mediabox.height))) for p in reader.pages}
    out.append(_check("letter_portrait", sizes == {(round(PAGE_W), round(PAGE_H))}, "must",
                      "US Letter, portrait, on every page", f"{len(reader.pages)} pages"))
    out.append(_check("size", len(pdf) < MAX_BYTES, "must", "Under 15 MB", f"{len(pdf) / 1024:.0f} KB"))
    out.append(_check("unencrypted", not reader.is_encrypted, "must", "No password or encryption"))
    embedded, missing = _fonts_embedded(reader)
    out.append(_check("fonts", embedded, "must", "Standard fonts, embedded", ", ".join(missing)))
    first = _letters(reader.pages[0].extract_text() or "")
    notice = _letters(credits.copyright)
    out.append(_check("copyright_first_page", bool(notice) and notice in first, "must",
                      "Copyright notice at the bottom of the first page, word for word",
                      "" if notice else "No copyright notice given"))
    strip = _text_in_strip(reader)
    out.append(_check("watermark_strip", strip == 0, "must", "Bottom 3/8 inch left clear for the watermark",
                      f"{strip} text items in it" if strip else ""))
    out.append(_check("credits", all([credits.title.strip(), credits.writers.strip(), credits.arranger.strip()]),
                      "must", "Title, writer credits and arranger filled in"))
    return out


def music_checks(arr: Arrangement) -> list[dict]:
    out: list[dict] = []
    report = arr.report
    dropped = int(report.get("dropped_notes", 0))
    out.append(_check("rhythm", dropped <= 3, "should", "Rhythm written on eighths without losing notes",
                      f"{dropped} very short notes left out" if dropped else ""))
    accidentals = abs(_sharps(arr.tonic_pc, arr.mode))
    limit = 1 if arr.format == "easy_piano" else 3
    out.append(_check("key", accidentals <= limit, "should", f"Key signature of at most {limit} sharps or flats",
                      f"{accidentals} in the key chosen"))
    if arr.format == "satb":
        outside = report.get("out_of_range", {})
        bad = {name: n for name, n in outside.items() if n}
        out.append(_check("ranges", not bad, "should", "Every voice inside its range",
                          ", ".join(f"{name}: {n} notes outside" for name, n in bad.items())))
        words = report.get("lyrics", {})
        if not words.get("given"):
            out.append(_check("lyrics", False, "should", "Words under the parts", "No words typed yet"))
        else:
            ok = words.get("unsung", 0) == 0 and words.get("wordless", 0) == 0
            detail = []
            if words.get("unsung"):
                detail.append(f"{words['unsung']} syllables left over")
            if words.get("wordless"):
                detail.append(f"{words['wordless']} notes with no syllable")
            out.append(_check("lyrics", ok, "should", "One syllable for every sung note",
                              "; ".join(detail) + (f" ({words.get('notes')} notes in the tune)" if detail else "")))
    else:
        rh = (report.get("ranges") or {}).get("Right hand")
        ok = rh is None or (60 <= rh[0] and rh[1] <= 84)
        out.append(_check("ranges", ok, "should", "Right hand between middle C and two octaves above",
                          "" if rh is None else f"{_name(rh[0])}–{_name(rh[1])}"))
    return out


def _sharps(tonic_pc: int, mode: str) -> int:
    from app.pipeline.transcriber import _key_from_identity

    return _key_from_identity(tonic_pc, mode).sharps


def _name(midi: int) -> str:
    names = ["C", "C#", "D", "Eb", "E", "F", "F#", "G", "Ab", "A", "Bb", "B"]
    return f"{names[midi % 12]}{midi // 12 - 1}"
