# Part of tools/blog/import/scans (docs/BLOG.md, "Importing tunes from scanned hymn books"). Needs pillow.
"""Cuts Sankey's pages at the hymns' "No. NN" headings: python -I segment.py BOOK_DIR

For each page, the hOCR lines that start "No. NN" (NN the next number in sequence, give or take OCR's misses) start a
hymn; the page is cut just above each, the part above the first heading continuing the hymn before. Writes
BOOK_DIR/seg/<page>-<k>.png for each part and BOOK_DIR/segments.json:
[{"number", "page", "k", "file", "y0", "y1", "heading", "credits": [left, right]}] in reading order.
"""
import html, json, os, re, sys
from PIL import Image

BOOK = sys.argv[1]
P, SEG = os.path.join(BOOK, "p"), os.path.join(BOOK, "seg")
os.makedirs(SEG, exist_ok=True)


def lines(hocr):
    out = []
    for m in re.finditer(r"<span class='ocr_line'[^>]*title=\"bbox (\d+) (\d+) (\d+) (\d+)[^\"]*\">(.*?)</span>\s*</span>\s*(?=<span class='ocr_line'|</p>)", hocr, re.S):
        words = re.findall(r"<span class='ocrx_word'[^>]*title='bbox (\d+) (\d+) (\d+) (\d+)[^']*'[^>]*>(.*?)</span>", m.group(5), re.S)
        ws = [(int(a), html.unescape(re.sub(r"<[^>]+>", "", w))) for a, b, c, d, w in words]
        out.append({"x0": int(m.group(1)), "y0": int(m.group(2)), "x1": int(m.group(3)), "y1": int(m.group(4)),
                    "text": " ".join(w for _, w in ws).strip(), "words": ws})
    return sorted(out, key=lambda l: (l["y0"], l["x0"]))


pages = sorted(f[:-5] for f in os.listdir(P) if f.endswith(".hocr"))
# Every "No. NN" line at a line's start, in reading order; then the longest strictly increasing run of their
# numbers, so the contents page's numbers and OCR's misreadings drop out and one missed heading costs nothing.
cands, page_lines = [], {}
for base in pages:
    ls = lines(open(os.path.join(P, base + ".hocr"), errors="replace").read())
    page_lines[base] = ls
    for i, l in enumerate(ls):
        m = re.match(r"^N[o0][.,]?\s*(\d{1,3})\b[.,]?\s*(.*)$", l["text"])
        if m and 1 <= int(m.group(1)) <= 800:
            cands.append((base, i, int(m.group(1)), m.group(2).strip()))
import bisect
tails, tails_i, prev = [], [], [None] * len(cands)
for j, c in enumerate(cands):
    k = bisect.bisect_left(tails, c[2])
    prev[j] = tails_i[k - 1] if k else None
    if k == len(tails):
        tails.append(c[2]); tails_i.append(j)
    else:
        tails[k] = c[2]; tails_i[k] = j
keep, j = set(), tails_i[-1] if tails_i else None
while j is not None:
    keep.add(j); j = prev[j]
heads_by_page = {}
for j in sorted(keep):
    base, i, n, rest = cands[j]
    heads_by_page.setdefault(base, []).append((i, n, rest))

segs, last = [], 0
for base in pages:
    ls = page_lines[base]
    im = Image.open(os.path.join(P, base + ".png"))
    w, h = im.size
    heads = []
    for i, n, rest in heads_by_page.get(base, []):
        l = ls[i]
        credits = None
        for c in ls[i + 1:i + 4]:
            t = c["text"]
            if c["y0"] - l["y1"] > h * 0.06:
                break
            caps = re.findall(r"\b[A-Z][A-Za-z.]*\b", t)
            if len(caps) >= 2 and not t.startswith(("\u201c", '"', "\u2018")):
                left = " ".join(x for x0, x in c["words"] if x0 < w * 0.5).strip()
                right = " ".join(x for x0, x in c["words"] if x0 >= w * 0.5).strip()
                credits = [left, right]
                break
        heads.append({"number": n, "y": max(0, l["y0"] - 12), "heading": rest, "credits": credits})
        last = n
    cuts = [0] + [hd["y"] for hd in heads] + [h]
    owners = [None] + heads  # part 0 continues the hymn before
    for k in range(len(cuts) - 1):
        y0, y1 = cuts[k], cuts[k + 1]
        if y1 - y0 < h * 0.08:
            continue  # a sliver: the margin above a heading at the top of the page
        owner = owners[k]
        number = owner["number"] if owner else (segs[-1]["number"] if segs else None)
        if number is None:
            continue
        f = f"{base}-{k}.png"
        im.crop((0, y0, w, y1)).save(os.path.join(SEG, f))
        segs.append({"number": number, "page": base, "k": k, "file": f, "y0": y0, "y1": y1,
                     "heading": owner["heading"] if owner else None, "credits": owner["credits"] if owner else None})
json.dump(segs, open(os.path.join(BOOK, "segments.json"), "w"), indent=1)
print(len(segs), "parts of", len({s["number"] for s in segs}), "hymns; last number", last)
