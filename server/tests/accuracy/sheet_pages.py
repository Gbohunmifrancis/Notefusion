"""Pages of staff notation read by homr: how well each page is read, against the confidence the job reports for it.

A photo or PDF of printed music is read by the worker (``app/pipeline/sheet_reader.py``, homr in its own process) and
its sheet carries ``sheet_reader.page_confidence``, measured off the reading.  This bench draws pages whose notes are
known and reads each as a job does, so that confidence can be held against how right the reading was:

* the tunes are the website's published hymn tunes (``hymn_corpus.load_tunes``) and famous pieces
  (``content/pieces``), both held by the hymn index, and tunes made up here, which nothing holds (each a seeded walk
  on a major scale), so a page with no hymn to recognise is measured too; at most their first ``MAX_BARS`` bars;
* each is engraved by Verovio (the studio's engraver) in one of three layouts: the tune alone with its words, a hymn
  book's four parts on two staves (soprano and alto on the top one, written by ``harmony.harmonise``), or a songbook's
  tune over a piano part (three staves, the tune doubled in the piano's chords);
* and drawn as a clean scan, a photo, a phone photo, a small photo (``solfa_pages._look``'s damage), a small, blurred
  photo half in shadow, or a tiny soft one taken across a room, picked by the tune's name, so nothing is random at run
  time;
* each is read by ``read_sheet`` and ``transcribe_score``, offered its hymn as ``queue._offer_hymn`` does, and scored:
  ``found``, the share of the printed tune's pitches read in order (repeats joined, as ``sheet_check`` does: homr
  writes no ties), ``f1``, which also counts the pitches read that are not there, and ``notes``, that F1 counting only
  the notes read with their lengths too.

    NF_OMR_BIN=/opt/homr/bin/homr python -m tests.accuracy.sheet_pages --limit 30 --out /tmp/sheet_pages.json
    python -m tests.accuracy.sheet_pages --rescore /tmp/sheet_pages.json   # the confidence again, no homr

``--rescore`` recomputes the confidence from the signals a run kept, for tuning ``page_confidence`` without reading
the pages again.  About 10 to 30 seconds a page (homr, and a page read poorly is read again).
"""

from __future__ import annotations

import argparse
import difflib
import io
import json
import os
import random
import shutil
import sys
import tempfile
import time
from concurrent.futures import ProcessPoolExecutor
from dataclasses import dataclass
from pathlib import Path

from PIL import Image, ImageEnhance, ImageFilter

from tests.accuracy.hymn_corpus import _hash, _parse_key, load_tunes, syllabify
from tests.accuracy.solfa_pages import _look

ROOT = Path(__file__).resolve().parents[3]
PIECES = ROOT / "content/pieces"
MAX_BARS = 16
LAYOUTS = ("plain", "hymn", "songbook")
LOOKS = ("scan", "photo", "phone", "small", "shadow", "tiny")
#: ``worn`` pages: their width in pixels and their blur, picked by the tune's name.
WORN_WIDTHS = (260, 300, 340, 400, 480, 600, 800, 1100)
WORN_BLURS = (0.5, 1.0, 1.5, 2.0, 3.0, 4.0, 5.0)
#: Confidence bands the table is cut into.
BANDS = (0.0, 0.5, 0.75, 0.9, 1.01)


@dataclass(frozen=True)
class Case:
    slug: str
    title: str
    source: str              # hymn | piece | unheld
    key: str                 # "G major"
    time: str
    pickup: float
    notes: tuple[tuple[int, float, float], ...]  # (midi, start beat from the first bar line, beats)
    words: tuple[str, ...]   # a syllable a note, or none
    layout: str
    look: str


def _cut(notes, bpb: float, pickup: float, bars: int = MAX_BARS):
    end = pickup + bars * bpb if pickup else bars * bpb
    return tuple(n for n in notes if n[1] - (bpb - pickup if pickup else 0) < end - 1e-9)


def _piece_notes(text: str) -> list[tuple[int | None, float]]:
    from tests.accuracy.hymn_corpus import parse_pitch

    out = []
    for tok in text.split():
        name, dur = tok.rsplit(":", 1)
        out.append((None if name.lower() == "r" else parse_pitch(name), float(dur)))
    return out


def _unheld(i: int) -> tuple[str, str, list[tuple[int, float, float]]]:
    """A tune nothing holds: a seeded stepwise walk on a major scale, in crotchets, minims and paired quavers."""
    rng = random.Random(1000 + i)
    tonic = rng.choice([60, 62, 65, 67, 55, 57])
    key = {60: "C", 62: "D", 65: "F", 67: "G", 55: "G", 57: "A"}[tonic] + " major"
    time_sig = rng.choice(["4/4", "3/4"])
    bpb = 4.0 if time_sig == "4/4" else 3.0
    scale = [0, 2, 4, 5, 7, 9, 11]
    degree, t, notes = 7, 0.0, []
    while t < 12 * bpb - 1e-9:
        degree = max(3, min(13, degree + rng.choice([-2, -1, -1, 1, 1, 2, 0, 3, -3])))
        pitch = tonic + 12 * (degree // 7) + scale[degree % 7] - 12
        left = bpb - (t % bpb)
        dur = rng.choice([1.0, 1.0, 2.0, 0.5])
        if dur == 0.5:
            nxt = tonic + 12 * ((degree + 1) // 7) + scale[(degree + 1) % 7] - 12
            notes += [(pitch, t, 0.5), (nxt, t + 0.5, 0.5)]
            t += 1.0
            continue
        dur = min(dur, left)
        notes.append((pitch, t, dur))
        t += dur
    notes[-1] = (notes[-1][0], notes[-1][1], bpb - (notes[-1][1] % bpb))
    return key, time_sig, notes


def cases(limit: int = 30, look: str = "") -> list[Case]:
    """The bench's pages: hymn tunes, pieces and made-up tunes in a fixed order, about half, a quarter and a quarter."""
    out: list[Case] = []
    tunes = sorted(load_tunes(), key=lambda t: _hash("sheet-page:" + t[0]))
    for slug, tune, melody, underlay in tunes[: max(1, limit // 2)]:
        bpb = melody.bpb
        notes = [(n.pitch_midi, n.start_beat, n.dur_beats) for n in melody.notes]
        cut = _cut(notes, bpb, melody.pickup)
        words = tuple(syllabify(underlay))
        out.append(Case(slug, tune.get("name") or slug, "hymn", tune["key"], tune["time"], float(melody.pickup or 0),
                        cut, words[: len(cut)] if len(words) >= len(cut) else (), "", ""))
    pieces = sorted(PIECES.glob("*.json"), key=lambda p: _hash("sheet-piece:" + p.stem))
    for p in pieces[: max(1, limit // 4)]:
        d = json.loads(p.read_text(encoding="utf-8"))
        bpb = float(d["time"].split("/")[0]) * 4 / float(d["time"].split("/")[1])
        pickup = float(d.get("pickup") or 0)
        t = bpb - pickup if pickup else 0.0
        notes = []
        for midi, dur in _piece_notes(d["notes"]):
            if midi is not None:
                notes.append((midi, t, dur))
            t += dur
        out.append(Case("piece-" + p.stem, d["title"], "piece", d["key"], d["time"], pickup,
                        _cut(notes, bpb, pickup), (), "", ""))
    for i in range(max(1, limit - len(out))):
        key, time_sig, notes = _unheld(i)
        out.append(Case(f"unheld-{i}", f"Study No. {i + 1}", "unheld", key, time_sig, 0.0, tuple(notes), (), "", ""))
    return [Case(**{**c.__dict__, "layout": LAYOUTS[_hash("layout:" + c.slug) % 3],
                    "look": look or LOOKS[_hash("look:" + c.slug) % len(LOOKS)]}) for c in out[:limit]]


# ── Engraving ─────────────────────────────────────────────────────────────────


def _parts(case: Case) -> dict[str, list[tuple[int, float, float]]]:
    """The four parts under the tune, by the worker's own harmoniser (its soprano is the tune at a soprano's octave)."""
    from app.pipeline import harmony, solfa
    from app.pipeline.transcriber import TranscribedNote

    tonic, mode = _parse_key(case.key)
    doh = solfa.doh_pitch_class(tonic, mode)
    ref = solfa.reference_doh([n[0] for n in case.notes], doh, mode)
    tune = [TranscribedNote(pitch_midi=m, start_beat=s, dur_beats=d, degree=0, solfa="", octave_mark="", conf=1.0)
            for m, s, d in case.notes]
    h = harmony.harmonise(tune, tonic, mode, doh, ref, time_signature=case.time)
    return {name: [(n.pitch_midi, n.start_beat, n.dur_beats) for n in notes] for name, notes in h.parts.items()}


def _staff(lines: list[list[tuple[int, float, float]]], case: Case, clef, words: tuple[str, ...] = ()):
    """One staff: the voices' notes sounding together as chords (the parts move together), the first voice's rhythm."""
    from music21 import chord, key as m21key, meter, note as m21note, stream

    s = stream.Part()
    s.insert(0, clef)
    tonic, mode = _parse_key(case.key)
    s.insert(0, m21key.Key(m21key.Key(["C", "C#", "D", "E-", "E", "F", "F#", "G", "A-", "A", "B-", "B"][tonic]).tonic,
                           mode))
    s.insert(0, meter.TimeSignature(case.time))
    top = lines[0]
    k = m21key.Key(m21key.Key(["C", "C#", "D", "E-", "E", "F", "F#", "G", "A-", "A", "B-", "B"][tonic]).tonic, mode)
    names = {p.pitchClass: p.name for p in k.getScale("major" if mode != "minor" else "minor").getPitches("C4", "B4")}
    if mode == "minor":
        names.setdefault((k.tonic.pitchClass + 11) % 12, k.tonic.transpose(-1).name)

    def spelt(midi: int):
        from music21 import pitch

        p = pitch.Pitch(midi=midi)
        if midi % 12 in names:
            p = pitch.Pitch(names[midi % 12] + str((midi - pitch.Pitch(names[midi % 12] + "4").midi) // 12 + 4))
        return p

    for i, (m, start, dur) in enumerate(top):
        others = [n[0] for line in lines[1:] for n in line if abs(n[1] - start) < 1e-6]
        el = m21note.Note(spelt(m)) if not others else chord.Chord([spelt(x) for x in sorted({m, *others})])
        el.quarterLength = dur
        if words and i < len(words) and isinstance(el, m21note.Note) and words[i].strip("_-"):
            el.lyric = words[i].strip("_")
        s.insert(start, el)
    s.makeRests(fillGaps=True, inPlace=True)
    s = s.makeMeasures()
    s.makeTies(inPlace=True)
    s.makeAccidentals(inPlace=True, alteredPitches=k.alteredPitches, overrideStatus=True)
    return s


def musicxml(case: Case) -> tuple[str, list[int]]:
    """The page's MusicXML and the tune as printed (the top line, at the octave it is printed, with its lengths)."""
    from music21 import clef, layout, metadata, stream

    score = stream.Score()
    score.metadata = metadata.Metadata(title=case.title)
    if case.layout == "plain":
        tune = list(case.notes)
        score.insert(0, _staff([tune], case, clef.TrebleClef(), case.words))
    else:
        parts = _parts(case)
        tune = parts["soprano"]
        if case.layout == "hymn":
            score.insert(0, _staff([tune, parts["alto"]], case, clef.TrebleClef()))
            score.insert(0, _staff([parts["tenor"], parts["bass"]], case, clef.BassClef()))
        else:
            score.insert(0, _staff([tune], case, clef.TrebleClef(), case.words))
            rh = _staff([tune, parts["alto"], parts["tenor"]], case, clef.TrebleClef())
            lh = _staff([parts["bass"]], case, clef.BassClef())
            score.insert(0, rh)
            score.insert(0, lh)
            score.insert(0, layout.StaffGroup([rh, lh], symbol="brace"))
    out = Path(tempfile.mkdtemp(prefix="nf_bench_xml_")) / "page.musicxml"
    score.write("musicxml", fp=str(out))
    text = out.read_text(encoding="utf-8")
    shutil.rmtree(out.parent, ignore_errors=True)
    return text, [(m, d) for m, _, d in tune]


def draw(case: Case, xml: str) -> bytes:
    """The engraved page as the look's photo (JPEG bytes)."""
    import cairosvg
    import verovio

    tk = verovio.toolkit()
    tk.setResourcePath(os.path.join(os.path.dirname(verovio.__file__), "data"))
    tk.setOptions({"pageWidth": 2100, "pageHeight": 2970, "scale": 45, "adjustPageHeight": False,
                   "breaks": "auto", "header": "auto", "footer": "none", "pageMarginTop": 100})
    if not tk.loadData(xml):
        raise ValueError("Verovio could not read the page")
    png = cairosvg.svg2png(bytestring=tk.renderToSVG(1).encode("utf-8"), output_width=1700, background_color="white")
    img = Image.open(io.BytesIO(png)).convert("RGB")
    h = _hash("look:" + case.slug)
    if case.look == "worn":
        # A page photographed anywhere from fairly small to far too small and blurred, the width and blur picked by
        # the tune's name: the range homr goes from reading every note to misreading most (``--look worn``).
        width = WORN_WIDTHS[h % len(WORN_WIDTHS)]
        blur = WORN_BLURS[h // len(WORN_WIDTHS) % len(WORN_BLURS)]
        img = img.filter(ImageFilter.GaussianBlur(blur)).resize((width, round(img.height * width / img.width)), Image.LANCZOS)
        out = io.BytesIO()
        img.save(out, "JPEG", quality=60)
        return out.getvalue()
    if case.look == "tiny":
        # A photo of a page across a room: small, soft and squeezed, past what homr reads whole.
        img = img.rotate(((h % 31) - 15) / 10.0, expand=True, fillcolor=(90, 84, 76)).filter(ImageFilter.GaussianBlur(2.2))
        img = img.resize((760, round(img.height * 760 / img.width)), Image.LANCZOS)
        out = io.BytesIO()
        img.save(out, "JPEG", quality=55)
        return out.getvalue()
    if case.look != "shadow":
        return _look(img, case.look, h)
    # Small, blurred and half in shadow: a hand or a lamp across a songbook photographed from a pew.
    img = img.rotate(((h % 41) - 20) / 10.0, expand=True, fillcolor=(90, 84, 76))
    img = img.filter(ImageFilter.GaussianBlur(1.6))
    half = Image.new("L", img.size, 255)
    half.paste(0, (img.width // 2 if h % 2 else 0, 0, img.width if h % 2 else img.width // 2, img.height))
    half = half.filter(ImageFilter.GaussianBlur(img.width // 12))
    img = Image.composite(img, ImageEnhance.Brightness(img).enhance(0.45), half)
    img = img.resize((1000, round(img.height * 1000 / img.width)), Image.LANCZOS)
    out = io.BytesIO()
    img.save(out, "JPEG", quality=70)
    return out.getvalue()


# ── Reading, as a job does ────────────────────────────────────────────────────


def _runs(notes: list[tuple[int, float]]) -> list[tuple[int, float]]:
    """Each run of one pitch as one note of their summed length (a tied note and a repeated one alike: homr writes no
    ties, so a held note comes back as the same note again)."""
    out: list[tuple[int, float]] = []
    for m, d in notes:
        if out and out[-1][0] == m:
            out[-1] = (m, out[-1][1] + d)
        else:
            out.append((m, d))
    return out


def scores(printed: list[tuple[int, float]], read: list[tuple[int, float]]) -> tuple[float, float, float]:
    """(found, f1, notes): the share of the printed tune's pitches read in order, the F1 that also counts pitches read
    that are not there, and the same F1 counting only notes read with their length too; repeats joined on both sides."""
    want, got = _runs(printed), _runs(read)
    if not want or not got:
        return 0.0, 0.0, 0.0
    blocks = difflib.SequenceMatcher(None, [m for m, _ in want], [m for m, _ in got], autojunk=False).get_matching_blocks()
    m = sum(b.size for b in blocks)
    timed = sum(1 for b in blocks for k in range(b.size) if abs(want[b.a + k][1] - got[b.b + k][1]) < 0.01)
    return m / len(want), 2 * m / (len(want) + len(got)), 2 * timed / (len(want) + len(got))


def read_case(case: Case) -> dict:
    from app.pipeline import hymn_match
    from app.pipeline.score_transcriber import transcribe_score
    from app.pipeline.sheet_reader import PAGE_WORDS, page_confidence, page_read, read_sheet
    from app.pipeline.transcriber import LowConfidenceError

    from app.pipeline import sheet_reader

    # The bench measures how well a page is read, not this machine's speed: homr is given all the time it needs.
    sheet_reader.PAGE_TIMEOUT_SECONDS = 900
    row = {"slug": case.slug, "source": case.source, "layout": case.layout, "look": case.look}
    work = Path(tempfile.mkdtemp(prefix="nf_sheet_bench_"))
    started = time.monotonic()
    try:
        xml, printed = musicxml(case)
        photo = work / "page.jpg"
        photo.write_bytes(draw(case, xml))
        row["printed"] = len(printed)
        try:
            result = transcribe_score(read_sheet(photo, work))
        except LowConfidenceError:
            row.update(read=0, found=0.0, f1=0.0, notes=0.0, signals=None, hymn=None, confidence=0.0)
            return row
        read = [(n.pitch_midi, n.dur_beats) for n in result.notes]
        row["found"], row["f1"], row["notes"] = (round(v, 3) for v in scores(printed, read))
        words = (work / PAGE_WORDS).read_text(encoding="utf-8") if (work / PAGE_WORDS).exists() else ""
        offer = hymn_match.offer(result, page_words=words)
        signals = page_read(work)
        row.update(read=len(read), key=result.key, time=result.time_signature, signals=signals.__dict__ if signals else None,
                   hymn=None if offer is None else {"slug": offer["slug"], "kind": offer["kind"],
                                                     "confidence": offer["confidence"], "chosen": bool(offer.get("chosen")),
                                                     "right": offer["slug"] == case.slug or case.slug.endswith(offer["slug"])})
        row["confidence"] = page_confidence(signals, offer)
    except Exception as exc:  # noqa: BLE001 - a page the bench could not draw is reported, not fatal
        row["error"] = f"{type(exc).__name__}: {exc}"[:200]
    finally:
        shutil.rmtree(work, ignore_errors=True)
        row["seconds"] = round(time.monotonic() - started, 1)
    return row


def rescore(rows: list[dict]) -> list[dict]:
    """The confidence recomputed from each row's kept signals (``page_confidence`` as it is now), with and without its
    hymn: ``unmatched`` is what the page would say were its tune not held."""
    from app.pipeline.sheet_reader import PageRead, page_confidence

    for r in rows:
        if r.get("error"):
            continue
        sig = PageRead(**r["signals"]) if r.get("signals") else None
        r["confidence"] = 0.0 if sig is None else page_confidence(sig, r.get("hymn"))
        r["unmatched"] = 0.0 if sig is None else page_confidence(sig, None)
    return rows


def table(rows: list[dict], field: str = "confidence") -> str:
    ok = [r for r in rows if not r.get("error")]
    lines = [f"| {field} band | pages | pitches found | pitch F1 | notes F1 (with lengths) | lowest notes F1 |",
             "|---|---|---|---|---|---|"]
    for lo, hi in zip(BANDS, BANDS[1:]):
        band = [r for r in ok if lo <= r[field] < hi]
        if band:
            def mean(k):
                return sum(r.get(k, r["f1"]) for r in band) / len(band)
            lines.append(f"| {lo:.2f}–{min(hi, 1):.2f} | {len(band)} | {mean('found'):.3f} | {mean('f1'):.3f} "
                         f"| {mean('notes'):.3f} | {min(r.get('notes', r['f1']) for r in band):.3f} |")
    return "\n".join(lines)


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--limit", type=int, default=30)
    ap.add_argument("--jobs", type=int, default=2)
    ap.add_argument("--look", default="", choices=("",) + LOOKS + ("worn",), help="every page drawn so")
    ap.add_argument("--out", type=Path)
    ap.add_argument("--rescore", type=Path, help="a run's JSON: the confidence again from its signals, no reading")
    ap.add_argument("--save-pages", type=Path, help="write the drawn pages here and read nothing")
    args = ap.parse_args(argv)
    if args.rescore:
        rows = rescore(json.loads(args.rescore.read_text(encoding="utf-8")))
    elif args.save_pages:
        args.save_pages.mkdir(parents=True, exist_ok=True)
        for c in cases(args.limit, args.look):
            xml, _ = musicxml(c)
            (args.save_pages / f"{c.slug}-{c.layout}-{c.look}.jpg").write_bytes(draw(c, xml))
        return 0
    else:
        with ProcessPoolExecutor(max_workers=args.jobs) as pool:
            rows = []
            for r in pool.map(read_case, cases(args.limit, args.look)):
                rows.append(r)
                if args.out:  # kept as it goes: a long run stopped part way still has its pages
                    args.out.write_text(json.dumps(rows, indent=1), encoding="utf-8")
                print(json.dumps({k: r.get(k) for k in ("slug", "layout", "look", "printed", "read", "found", "f1", "notes",
                                                       "confidence", "seconds", "error")}), flush=True)
    for r in rows:
        if r.get("error"):
            print("error:", r["slug"], r["error"], file=sys.stderr)
    print(table(rows))
    if "unmatched" in (rows[0] if rows else {}):
        print("\nWere the tunes not held:\n" + table(rows, "unmatched"))
    if args.out:
        args.out.write_text(json.dumps(rows, indent=1), encoding="utf-8")
    return 0


if __name__ == "__main__":
    sys.exit(main())
