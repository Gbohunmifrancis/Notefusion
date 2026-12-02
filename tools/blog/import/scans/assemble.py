# Part of tools/blog/import/scans (docs/BLOG.md, "Importing tunes from scanned hymn books"). Needs music21, defusedxml.
"""Groups a book's read pages into pieces: python -I assemble.py BOOK_DIR HEADING OUT.json

HEADING: 'roman' (Christmas Carols New and Old: "IV. Come ye lofty.") or 'number' (Sankey: "123" at a page's top).
Each piece: number, heading as read, pages, the tune (top staff's top note at each moment, as the server's
sheet_reader reads it), key, time, how many inner bars add up, the first verse as sung under the music (OCR,
hyphenated) and the numbered verses printed below.
"""
import json, os, re, sys
import xml.etree.ElementTree as et

import defusedxml.ElementTree as defused
from music21 import clef as m21clef, converter, key as m21key, meter, stream

BOOK, HEADING, OUT = sys.argv[1], sys.argv[2], sys.argv[3]
P = os.path.join(BOOK, "p")
_SHARPS, _FLATS = "FCGDAEB", "BEADGCF"


def keep_key_signature(xml):  # server/app/pipeline/sheet_reader.py
    root = defused.fromstring(xml.encode("utf-8"))
    first = next((int(f.text) for f in root.iter("fifths") if (f.text or "").strip().lstrip("-").isdigit()), 0)
    if first == 0:
        return xml
    letters = _SHARPS[:first] if first > 0 else _FLATS[:-first]
    alter = 1 if first > 0 else -1
    dropped = False
    for measure in root.iter("measure"):
        for fifths in measure.iter("fifths"):
            dropped = int(fifths.text or 0) == 0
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


def fmt(q):
    q = round(q * 4) / 4
    t = ("%g" % q)
    return t[1:] if t.startswith("0.") else t


def bars_of(xml):
    """The top staff's tune bar by bar, as the tune format writes it: ["G4:1 Bb4:1.5", ...], with the bar lengths."""
    score = converter.parseData(xml, format="musicxml")
    if not score.parts:
        return []
    part = score.parts[0]
    out = []
    for m in part.getElementsByClass(stream.Measure):
        flat = m.flatten()
        if any(isinstance(c, m21clef.BassClef) for c in flat.getElementsByClass(m21clef.Clef)):
            return out  # the tune staff lost (sheet_reader's note): stop here
        by_onset = {}
        for el in flat.notesAndRests:
            by_onset.setdefault(round(float(el.offset), 4), []).append(el)
        toks, t = [], 0.0
        for onset in sorted(by_onset):
            els = by_onset[onset]
            sounding = [e for e in els if not e.isRest]
            if onset > t + 1e-6:
                toks.append(f"r:{fmt(onset - t)}")
            if sounding:
                best = max(sounding, key=lambda e: max(p.midi for p in e.pitches))
                p = max(best.pitches, key=lambda p: p.midi)
                name = p.name.replace("-", "b") + str(p.octave)
                tie = "~" if best.tie is not None and best.tie.type in ("start", "continue") else ""
                ql = float(best.quarterLength)
            else:
                name, tie, ql = "r", "", float(els[0].quarterLength)
            if ql <= 0:
                continue
            toks.append(f"{name}:{fmt(ql)}{tie}")
            t = onset + ql
        if toks:
            out.append((" ".join(toks), t, float(m.barDuration.quarterLength)))
    return out


def reading(xml):  # sheet_reader._reading
    score = converter.parseData(xml, format="musicxml")
    if not score.parts:
        return None
    top = score.parts[0].flatten()
    ks = next(iter(top.getElementsByClass(m21key.KeySignature)), None)
    ts = next(iter(top.getElementsByClass(meter.TimeSignature)), None)
    clefs = list(top.getElementsByClass(m21clef.Clef))
    treble = bool(clefs) and isinstance(clefs[0], m21clef.TrebleClef)
    by_onset, lost = {}, 0
    for el in top.notesAndRests:
        if treble and isinstance(el.getContextByClass(m21clef.Clef), m21clef.BassClef):
            lost += not el.isRest
            continue
        by_onset.setdefault(round(float(el.offset), 4), []).append(el)
    line = []
    for onset in sorted(by_onset):
        sounding = [el for el in by_onset[onset] if not el.isRest]
        if sounding:
            best = max(sounding, key=lambda el: max(p.midi for p in el.pitches))
            line.append([max(p.midi for p in best.pitches), float(best.quarterLength)])
        else:
            line.append([None, float(by_onset[onset][0].quarterLength)])
    inner = list(score.parts[0].getElementsByClass(stream.Measure))[1:-1]
    full = 0
    for m in inner:
        try:
            full += abs(float(m.duration.quarterLength) - float(m.barDuration.quarterLength)) < 0.01
        except Exception:  # noqa: BLE001
            pass
    return {"line": line, "sharps": ks.sharps if ks is not None else 0,
            "time": ts.ratioString if ts is not None else None, "bars": len(inner), "full": full, "lost": lost,
            "treble": treble}


ROMAN = r"(?:X{0,3}(?:IX|IV|V?I{0,3})|L?X{0,3}(?:IX|IV|V?I{0,3}))"


def roman(s):
    vals = {"I": 1, "V": 5, "X": 10, "L": 50, "C": 100}
    n = 0
    for i, c in enumerate(s):
        v = vals[c]
        n += -v if i + 1 < len(s) and vals[s[i + 1]] > v else v
    return n


def heading(text, last):
    """The piece that starts on this page: a heading anywhere on it whose number is the next in sequence
    (one or two after the last; OCR misses a numeral now and then), its title mostly letters."""
    for l in [l.strip() for l in text.splitlines() if l.strip()]:
        if HEADING == "roman":
            m = re.match(rf"^({ROMAN})[.,]\s+([A-Z][A-Za-z’',;!? -]{{3,60}})[.,]?$", l)
            n = roman(m.group(1)) if m and m.group(1) else None
            title = m.group(2).strip(" .,") if m else None
        elif HEADING == "numtitle":
            m = re.match(r"^(\d{1,3})[.,]?\s+([A-Z][A-Za-z’',;!? -]{3,60})[.,]?$", l)
            n, title = (int(m.group(1)), m.group(2).strip(" .,")) if m else (None, None)
        else:
            m = re.match(r"^(\d{1,3})[.,]?\s*$", l) or re.match(r"^No\.?\s*(\d{1,3})\b", l)
            n, title = (int(m.group(1)), None) if m else (None, None)
        if n is not None and 1 <= n - last <= 6:
            if title is None or len(title.split()) >= 2 or last == 0:
                return n, title
    return None


def sung_lines(text):
    """The words under the music: lines mostly of word-like tokens, with hyphenated syllables."""
    out = []
    for l in text.splitlines():
        toks = l.split()
        if len(toks) < 4:
            continue
        wordy = sum(bool(re.fullmatch(r"[A-Za-z’'][A-Za-z’'.,;:!?-]*", t)) or t == "-" for t in toks)
        if wordy / len(toks) >= 0.75 and ("-" in l):
            out.append(re.sub(r"\s+", " ", l))
    return out


def verses(text):
    """Numbered stanzas printed as text: '2. Sleep! Holy Babe ...' or '2.' on a line of its own."""
    out, cur = [], None
    for l in [l.strip() for l in text.splitlines()]:
        m = re.match(r"^(\d{1,2})[.,·]\s*(?:\(.*?\))?\s*(.*)$", l)
        if m and int(m.group(1)) <= 20:
            if cur:
                out.append(cur)
            cur = {"n": int(m.group(1)), "lines": [m.group(2)] if m.group(2) else []}
        elif cur is not None and l:
            if sum(c.isalpha() for c in l) / max(1, len(l)) > 0.6:
                cur["lines"].append(l)
        elif cur is not None and not l and cur["lines"]:
            out.append(cur)
            cur = None
    if cur and cur["lines"]:
        out.append(cur)
    return [v for v in out if len(v["lines"]) >= 2]


DARK = json.load(open(sys.argv[4])) if len(sys.argv) > 4 else {}

if HEADING == "segments":
    # Sankey: scans/segment.py cut the pages at the hymns' headings; each cut was read on its own.
    import html as _html
    SEG = os.path.join(BOOK, "seg")
    hocr_cache = {}

    def page_lines(base):
        if base not in hocr_cache:
            t = open(os.path.join(P, base + ".hocr"), errors="replace").read()
            out = []
            for m in re.finditer(r"<span class='ocr_line'[^>]*title=\"bbox (\d+) (\d+) (\d+) (\d+)[^\"]*\">(.*?)</span>\s*</span>", t, re.S):
                words = re.findall(r"<span class='ocrx_word'[^>]*>(.*?)</span>", m.group(5), re.S)
                out.append((int(m.group(2)), " ".join(_html.unescape(re.sub(r"<[^>]+>", "", w)) for w in words)))
            hocr_cache[base] = sorted(out)
        return hocr_cache[base]

    pieces = []
    for sg in json.load(open(os.path.join(BOOK, "segments.json"))):
        if not pieces or pieces[-1]["number"] != sg["number"]:
            pieces.append({"number": sg["number"], "heading": sg["heading"], "credits": sg["credits"], "pages": [],
                           "line": [], "sharps": None, "time": None, "bars": 0, "full": 0, "lost": 0, "sung": [], "verses": []})
        cur = pieces[-1]
        if sg["page"] not in cur["pages"]:
            cur["pages"].append(sg["page"])
        text = "\n".join(t for y, t in page_lines(sg["page"]) if sg["y0"] <= y < sg["y1"])
        cur["sung"] += sung_lines(text)
        cur["verses"] += verses(text)
        xml_f = os.path.join(SEG, sg["file"][:-4] + ".musicxml")
        if not os.path.exists(xml_f):
            continue
        try:
            xml = keep_key_signature(open(xml_f).read())
            r = reading(xml)
            cur.setdefault("bars_text", []).extend(bars_of(xml))
        except Exception as e:  # noqa: BLE001
            cur.setdefault("errors", []).append(f"{sg['file']}: {e}"[:200]); continue
        if r and r["line"]:
            cur["line"] += r["line"]
            cur["sharps"] = r["sharps"] if cur["sharps"] is None else cur["sharps"]
            cur["time"] = cur["time"] or r["time"]
            for k in ("bars", "full", "lost"):
                cur[k] += r[k]
    for i, p in enumerate(pieces):
        p["notes"] = sum(1 for n in p["line"] if n[0] is not None)
        # The next hymn found: when numbers are skipped, a heading OCR missed may have run its hymn into this one.
        p["next"] = pieces[i + 1]["number"] if i + 1 < len(pieces) else None
    json.dump(pieces, open(OUT, "w"), indent=1)
    print(len(pieces), "pieces;", sum(1 for p in pieces if p["notes"] >= 16), "with 16+ notes")
    sys.exit(0)

pages = sorted(f[:-4] for f in os.listdir(P) if f.endswith(".png"))
pieces, cur = [], None
for base in pages:
    txt_f = os.path.join(P, base + ".txt")
    if not os.path.exists(os.path.join(P, base + ".hocr")):
        break  # not read yet: stop at the first unread page
    text = open(txt_f, errors="replace").read()
    xml_f = os.path.join(P, base + ".musicxml")
    if HEADING == "starts":
        # A piece starts on a page whose first bar carries a time signature, or with a picture at its top.
        first = re.search(r"<measure[^>]*>(.*?)</measure>", open(xml_f).read(), re.S) if os.path.exists(xml_f) else None
        starts = bool(first and "<time" in first.group(1)) or DARK.get(base, 0) >= 0.25
        h = ((cur["number"] + 1) if cur else 1, None) if starts and os.path.exists(xml_f) else None
    else:
        h = heading(text, cur["number"] if cur else 0)
    if h:
        cur = {"number": h[0], "heading": h[1], "pages": [], "line": [], "sharps": None, "time": None,
               "bars": 0, "full": 0, "lost": 0, "sung": [], "verses": [], "text": ""}
        pieces.append(cur)
    if cur is None:
        continue
    cur["pages"].append(base)
    cur["text"] += "\n" + text
    if os.path.exists(xml_f):
        try:
            r = reading(keep_key_signature(open(xml_f).read()))
        except Exception as e:  # noqa: BLE001
            r = None
            cur.setdefault("errors", []).append(f"{base}: {e}"[:200])
        try:
            cur.setdefault("bars_text", []).extend(bars_of(keep_key_signature(open(xml_f).read())))
        except Exception as e:  # noqa: BLE001
            cur.setdefault("errors", []).append(f"{base} bars: {e}"[:200])
        if r and r["line"]:
            cur["line"] += r["line"]
            cur["sharps"] = r["sharps"] if cur["sharps"] is None else cur["sharps"]
            cur["time"] = cur["time"] or r["time"]
            for k in ("bars", "full", "lost"):
                cur[k] += r[k]
    cur["sung"] += sung_lines(text)
    cur["verses"] += verses(text)

for p in pieces:
    p["notes"] = sum(1 for n in p["line"] if n[0] is not None)
    del p["text"]
json.dump(pieces, open(OUT, "w"), indent=1)
print(len(pieces), "pieces;", sum(1 for p in pieces if p["notes"] >= 16), "with 16+ notes")
