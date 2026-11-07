"""The arrangement as MusicXML and as an engraved US Letter PDF ready for ArrangeMe.

The PDF follows ArrangeMe's PDF guidelines (help.arrangeme.com, "General PDF guidelines"): US Letter
portrait throughout, standard fonts (Liberation Serif, metric-compatible with Times, embedded), no
password or encryption, the copyright notice exactly as given at the bottom of the first page of music,
and the bottom 3/8 inch left clear for the store's receipt watermark. Verovio (LGPL-3.0) engraves the
music; the title block, the credits, the running heads and the footer are drawn here, so their wording
is exactly what the admin pasted from the song's catalogue entry.
"""

from __future__ import annotations

import html
import io
import os
from dataclasses import dataclass

from app.pipeline import chords as chord_names
from app.pipeline.solfa_render import _beats_per_bar
from app.studio.arrange import Arrangement, Event

# Page, in points (1/72 inch): US Letter.
PAGE_W, PAGE_H = 612.0, 792.0
#: ArrangeMe's receipt watermark: the bottom 3/8 inch stays empty on every page.
WATERMARK_STRIP = 27.0
FOOTER_SIZE = 7.0
FOOTER_LEADING = 8.6
FONT = "Liberation Serif, Times New Roman, Times, serif"
#: The title block, credits and footer, as ArrangeMe's own layout guide sets them: a plain sans.
SANS = "Liberation Sans, Arial, Helvetica, sans-serif"

# Verovio works in tenths of a millimetre: Letter is 215.9 × 279.4 mm.
_VRV_W, _VRV_H = 2159, 2794
_MARGIN_TOP = 420  # 42 mm: the title block on page 1, the running head after it
_MARGIN_BOTTOM = 300  # 30 mm: the copyright footer and the watermark strip
_MARGIN_SIDE = 150



@dataclass(frozen=True)
class Credits:
    title: str
    writers: str  # the credit line exactly as it is to print ("Words and Music by …")
    copyright: str  # the catalogue's copyright notice, word for word
    arranger: str = "NoteFusion Editions"
    artist: str = ""
    subtitle: str = ""


# ── MusicXML ──────────────────────────────────────────────────────────────────

_SPLITS = (4.0, 3.0, 2.0, 1.5, 1.0, 0.75, 0.5, 0.25)


def _pieces(length: float) -> list[float]:
    """``length`` beats as written durations, longest first (tied together)."""
    out, left = [], round(length, 4)
    while left > 1e-6:
        piece = next((d for d in _SPLITS if d <= left + 1e-6), left)
        out.append(piece)
        left = round(left - piece, 4)
    return out


def _bars(arr: Arrangement, end: float) -> list[tuple[float, float]]:
    """Each bar as (start, length) in score beats; a pickup bar first when the tune starts on an upbeat."""
    bpb = _beats_per_bar(arr.time_signature)
    bars, at = [], 0.0
    pickup = bpb - arr.pickup_beats if 0 < arr.pickup_beats < bpb else 0.0
    if pickup:
        bars.append((0.0, pickup))
        at = pickup
    while at < end - 1e-6:
        bars.append((at, bpb))
        at += bpb
    return bars or [(0.0, bpb)]


def _offset(arr: Arrangement) -> float:
    """Beats the reading's clock runs ahead of the score's (the empty beats before a pickup)."""
    bpb = _beats_per_bar(arr.time_signature)
    return arr.pickup_beats if 0 < arr.pickup_beats < bpb else 0.0


def to_musicxml(arr: Arrangement, credits: Credits) -> str:
    from music21 import (bar, chord as m21chord, clef, expressions, key as m21key, layout, metadata, meter, note,
                         pitch as m21pitch, stream, tie)
    from music21.musicxml.m21ToXml import GeneralObjectExporter

    from app.pipeline.transcriber import _key_from_identity, _key_spelling

    k = _key_from_identity(arr.tonic_pc, arr.mode)
    spelling = _key_spelling(k)
    shift = _offset(arr)
    end = max((e.start + e.dur - shift for st in arr.staves for e in st.events), default=1.0)
    bars = _bars(arr, end)

    def spelled(midi: int):
        p = m21pitch.Pitch(spelling[midi % 12])
        p.octave = 4
        p.octave += (midi - p.midi) // 12
        return p

    score = stream.Score()
    score.metadata = metadata.Metadata()
    score.metadata.title = credits.title
    score.metadata.composer = credits.writers
    score.metadata.addContributor(metadata.Contributor(role="arranger", name=credits.arranger))
    parts = []
    clefs = {"treble": clef.TrebleClef, "treble8vb": clef.Treble8vbClef, "bass": clef.BassClef}
    for si, st in enumerate(arr.staves):
        part = stream.Part()
        part.partName = st.name if arr.group == "bracket" else ("Piano" if si == 0 else "")
        events = sorted((Event(e.pitches, e.start - shift, e.dur, e.lyric, e.fermata) for e in st.events),
                        key=lambda e: e.start)
        for bi, (bar_start, bar_len) in enumerate(bars):
            m = stream.Measure(number=bi if bars[0][1] < _beats_per_bar(arr.time_signature) else bi + 1)
            if bi == 0:
                m.append(clefs[st.clef]())
                m.append(m21key.KeySignature(k.sharps))
                m.append(meter.TimeSignature(arr.time_signature))
                if bar_len < _beats_per_bar(arr.time_signature):
                    m.paddingLeft = _beats_per_bar(arr.time_signature) - bar_len
            at = bar_start
            bar_end = bar_start + bar_len
            for e in events:
                s, f = max(e.start, bar_start), min(e.start + e.dur, bar_end)
                if f <= s + 1e-6:
                    continue
                if s > at + 1e-6:
                    for d in _pieces(s - at):
                        m.append(note.Rest(quarterLength=d))
                pieces = _pieces(f - s)
                for pi, d in enumerate(pieces):
                    if len(e.pitches) == 1:
                        n = note.Note(spelled(e.pitches[0]), quarterLength=d)
                    else:
                        n = m21chord.Chord([spelled(p) for p in e.pitches], quarterLength=d)
                    first = abs(s + sum(pieces[:pi]) - e.start) < 1e-6
                    last = abs(s + sum(pieces[:pi + 1]) - (e.start + e.dur)) < 1e-6
                    if not (first and last):
                        n.tie = tie.Tie("start" if first else "stop" if last else "continue")
                    if first and e.lyric is not None:
                        n.lyrics.append(note.Lyric(text=e.lyric.text, syllabic=e.lyric.syllabic))
                    if last and e.fermata:
                        n.expressions.append(expressions.Fermata())
                    m.append(n)
                at = f
            if at < bar_end - 1e-6:
                for d in _pieces(bar_end - at):
                    m.append(note.Rest(quarterLength=d))
            if bi == len(bars) - 1:
                m.rightBarline = bar.Barline("final")
            part.append(m)
        parts.append(part)
        score.insert(0, part)
    score.insert(0, layout.StaffGroup(parts, symbol=arr.group, barTogether=arr.group == "brace"))
    xml = GeneralObjectExporter(score).parse().decode("utf-8")
    # A pickup bar is "implicit": not counted as bar 1 by the engraver or by MuseScore.
    xml = xml.replace('<measure implicit="no" number="0">', '<measure implicit="yes" number="0">')
    if arr.chords:
        tonic = chord_names.tonic_name(arr.tonic_pc, arr.mode)
        spans = [chord_names.ChordSpan(max(0.0, c.start_beat - shift), c.dur_beats, c.root, c.quality, c.bass)
                 for c in arr.chords if c.start_beat + c.dur_beats - shift > 0]
        xml = chord_names.add_harmony(xml, chord_names.label(spans, tonic, arr.mode))
    return xml


# ── PDF ───────────────────────────────────────────────────────────────────────


# Liberation Sans is metric-compatible with Arial/Helvetica: these are its advance widths (per 1000 units of the em) for
# the characters a title, a credit or a copyright notice uses, so a line's width is measured, not guessed.
_SANS_WIDTHS = {
    **{c: 556 for c in "0123456789#$_?"}, " ": 278, "!": 278, '"': 355, "%": 889, "&": 667, "'": 191, "(": 333,
    ")": 333, "*": 389, "+": 584, ",": 278, "-": 333, ".": 278, "/": 278, ":": 278, ";": 278, "<": 584, "=": 584,
    ">": 584, "@": 1015, "[": 278, "\\": 278, "]": 278, "^": 469, "`": 333, "{": 334, "|": 260, "}": 334, "~": 584,
    "\u00a9": 737, "\u2013": 556, "\u2014": 1000, "\u2019": 222, "\u201c": 333, "\u201d": 333,
    "A": 667, "B": 667, "C": 722, "D": 722, "E": 667, "F": 611, "G": 778, "H": 722, "I": 278, "J": 500, "K": 667,
    "L": 556, "M": 833, "N": 722, "O": 778, "P": 667, "Q": 778, "R": 722, "S": 667, "T": 611, "U": 722, "V": 667,
    "W": 944, "X": 667, "Y": 667, "Z": 611,
    "a": 556, "b": 556, "c": 500, "d": 556, "e": 556, "f": 278, "g": 556, "h": 556, "i": 222, "j": 222, "k": 500,
    "l": 222, "m": 833, "n": 556, "o": 556, "p": 556, "q": 556, "r": 333, "s": 500, "t": 278, "u": 556, "v": 500,
    "w": 722, "x": 500, "y": 500, "z": 500,
}


def _width(text: str, size: float, bold: bool = False) -> float:
    """``text``'s width in points set in the sans at ``size`` (bold runs about 8% wider); an unlisted letter (an accented
    one) counts as a wide one, so a line can only come out narrower than measured."""
    units = sum(_SANS_WIDTHS.get(c, 722) for c in text)
    return units * size / 1000 * (1.08 if bold else 1.0)


def _wrap(text: str, size: float, width: float) -> list[str]:
    """Lines of ``text`` no wider than ``width`` points, broken between words (a word longer than the line stands alone)."""
    lines: list[str] = []
    for para in (text or "").splitlines():
        line = ""
        for w in para.split():
            candidate = f"{line} {w}".strip()
            if line and _width(candidate, size) > width:
                lines.append(line)
                line = w
            else:
                line = candidate
        if line:
            lines.append(line)
    return lines


def _text(x: float, y: float, s: str, size: float, anchor: str = "start", weight: str = "normal",
          style: str = "normal", family: str = SANS) -> str:
    return (f'<text x="{x:.1f}" y="{y:.1f}" font-family="{family}" font-size="{size}" font-weight="{weight}" '
            f'font-style="{style}" text-anchor="{anchor}" fill="#000">{html.escape(s)}</text>')


#: Credit lines that begin with how the writers wrote the song keep those words on a line of their own.
_CREDIT_LEADS = ("words and music by", "music and lyrics by", "words by", "music by", "lyrics by", "by")


def _credit_lines(writers: str, size: float, width: float) -> list[str]:
    """The song credit as ArrangeMe's layout guide sets it: "Words and Music by" on its own line, the names in
    capitals under it ("GUY BERRYMAN, JON BUCKLAND, …"), right-aligned. Only the case changes, never the words."""
    text = " ".join(writers.split())
    lead = next((l for l in _CREDIT_LEADS if text.lower().startswith(l + " ")), None)

    def names(t: str) -> str:
        return t.upper().replace(" AND ", " and ")  # "WILL CHAMPION and CHRIS MARTIN", as the guide prints it

    if lead is None:
        return _wrap(names(text), size, width)
    return [text[: len(lead)], *_wrap(names(text[len(lead):].strip()), size, width)]


#: The song credit drops to this size past ``CREDIT_SMALL_AFTER`` lines (a song with many writers).
CREDIT_SIZE, CREDIT_SMALL, CREDIT_SMALL_AFTER = 9.0, 8.0, 4
_HEAD_TOP = 92.0  # where the credit columns begin
_GAP_BEFORE_MUSIC = 14.0  # between the head's last line and the music


def _title_block(arr: Arrangement, credits: Credits) -> tuple[list[str], float]:
    """Page 1's head, laid out as ArrangeMe's own guide shows it: the title in capitals in the middle, a show credit
    under it when there is one, the arranger credit top-left and the song credit top-right, with the tempo under the
    arranger. Every line is measured, so nothing overlaps whatever the credit's length: the song credit takes all the
    width the arranger's column leaves, at a smaller size when it runs long. Returns the elements and where the head
    ends (points from the top), which is where the music may begin."""
    title = credits.title.upper()
    size = 26.0
    while size > 14 and _width(title, size, bold=True) > PAGE_W - 84:
        size -= 1
    out = [_text(PAGE_W / 2, 58, title, size, "middle", "bold")]
    top = _HEAD_TOP
    if credits.subtitle:
        out.append(_text(PAGE_W / 2, 76, credits.subtitle, 11, "middle", "bold"))
    left_width = max(_width("Arranged by", 9), _width(credits.arranger, 9))
    out.append(_text(42, top, "Arranged by", 9))
    out.append(_text(42, top + 11, credits.arranger, 9))
    tempo_y = top + 28
    out.append(f'<text x="42" y="{tempo_y:.1f}" font-family="{FONT}" font-size="9" font-weight="bold" fill="#000">'
               f'<tspan font-family="DejaVu Sans" font-weight="normal">\u2669</tspan> = {arr.tempo}</text>')

    column = PAGE_W - 42 - (42 + left_width + 24)  # right of the arranger's column, with a gutter
    size, leading = CREDIT_SIZE, 11.0
    lines = _credit_lines(credits.writers, size, column)
    if len(lines) > CREDIT_SMALL_AFTER:
        size, leading = CREDIT_SMALL, 9.6
        lines = _credit_lines(credits.writers, size, column)
    y = top
    for line in lines:
        out.append(_text(PAGE_W - 42, y, line, size, "end"))
        y += leading
    bottom = max(tempo_y, y - leading)  # the baseline of the head's lowest line
    return out, bottom + _GAP_BEFORE_MUSIC


def _footer(credits: Credits) -> tuple[list[str], float]:
    """The copyright notice centred at the foot of page 1, its last line just above the watermark strip. Returns the
    elements and where the notice begins (points from the top), above which the music must end."""
    lines = _wrap(credits.copyright, FOOTER_SIZE, PAGE_W - 120)
    first = PAGE_H - WATERMARK_STRIP - 8 - FOOTER_LEADING * (len(lines) - 1)
    out, y = [], first
    for line in lines:
        out.append(_text(PAGE_W / 2, y, line, FOOTER_SIZE, "middle"))
        y += FOOTER_LEADING
    return out, first - FOOTER_SIZE


def margins_for(arr: Arrangement, credits: Credits) -> tuple[int, int]:
    """Verovio's top and bottom margins (tenths of a millimetre) that clear page 1's head and copyright notice: the
    usual ones, more when a long credit or notice needs them. Verovio has one margin for every page, so a long head
    leaves the same room at the top of the pages after it."""
    _head, head_end = _title_block(arr, credits)
    _foot, foot_start = _footer(credits)
    tenths = 254 / 72  # one point in tenths of a millimetre
    top = max(_MARGIN_TOP, int(head_end * tenths + 0.5))
    bottom = max(_MARGIN_BOTTOM, int((PAGE_H - foot_start + 10) * tenths + 0.5))
    return top, bottom


#: The largest margin Verovio takes (tenths of a millimetre); a taller head moves the whole engraved page down instead.
_VRV_MARGIN_MAX = 500


def _page_svg(music_svg: str, extra: list[str], drop: float = 0.0) -> str:
    """One page: the engraved music (``drop`` points down from the top, its page that much shorter) and ``extra`` drawn
    over it in page points."""
    import re

    body = re.sub(r"^<\?xml[^>]*>\s*", "", music_svg)
    body = re.sub(r'<svg width="[^"]*" height="[^"]*"',
                  f'<svg x="0" y="{drop:.2f}" width="{PAGE_W}" height="{PAGE_H - drop:.2f}"', body, count=1)
    return (f'<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" '
            f'width="{PAGE_W}pt" height="{PAGE_H}pt" viewBox="0 0 {PAGE_W} {PAGE_H}">'
            f'<rect width="{PAGE_W}" height="{PAGE_H}" fill="#fff"/>{body}{"".join(extra)}</svg>')


def render_pdf(musicxml: str, arr: Arrangement, credits: Credits) -> tuple[bytes, int]:
    """The PDF and its page count."""
    import cairosvg
    import verovio
    from pypdf import PdfReader, PdfWriter

    top, bottom = margins_for(arr, credits)
    bottom = min(bottom, _VRV_MARGIN_MAX)
    # Past Verovio's largest margin the engraved page is made shorter by the rest and drawn that much lower.
    shift = max(0, top - _VRV_MARGIN_MAX)
    top -= shift
    drop = shift * 72 / 254
    tk = verovio.toolkit()
    # Its fonts sit beside the package; said outright, as a server's working directory is not the package's.
    tk.setResourcePath(os.path.join(os.path.dirname(verovio.__file__), "data"))
    tk.setOptions({
        "pageWidth": _VRV_W, "pageHeight": _VRV_H - shift, "pageMarginTop": top, "pageMarginBottom": bottom,
        "pageMarginLeft": _MARGIN_SIDE, "pageMarginRight": _MARGIN_SIDE, "scale": 40 if arr.format == "satb" else 44,
        "header": "none", "footer": "none", "adjustPageHeight": False, "breaks": "auto",
        "systemMaxPerPage": 6, "lyricSize": 4.0,
    })
    if not tk.loadData(musicxml):
        raise ValueError("The engraver could not read the arrangement.")
    pages = tk.getPageCount()
    writer = PdfWriter()
    for i in range(1, pages + 1):
        # The page number top-right on every page, page 1 too, as the guide shows it.
        extra = [_text(PAGE_W - 30, 30, str(i), 9, "end")]
        if i == 1:
            extra += _title_block(arr, credits)[0] + _footer(credits)[0]
        else:
            extra.append(_text(42, 40, credits.title, 9, style="italic"))
        page = cairosvg.svg2pdf(bytestring=_page_svg(tk.renderToSVG(i), extra, drop).encode("utf-8"))
        for p in PdfReader(io.BytesIO(page)).pages:
            writer.add_page(p)
    writer.add_metadata({"/Title": credits.title, "/Author": f"Arranged by {credits.arranger}"})
    out = io.BytesIO()
    writer.write(out)
    return out.getvalue(), pages
