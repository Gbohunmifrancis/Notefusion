"""Pages of tonic solfa read by Claude: how well NoteFusion's solfa page reader reads them.

A photo of a solfa hymn book's page is read by the API with Claude (``src/NoteFusion.Application/Transcriptions/
SolfaPages``: the rules ``solfa-reader.md`` and the answer's schema ``solfa-reader.schema.json``) and written as a
score the worker labels again.  This bench measures the reading, the one step that can go wrong:

* the pages are the website's published hymn tunes (the hymn corpus's, ``hymn_corpus.load_tunes``), written in
  Curwen's notation by the worker's own renderer (``solfa_render.render_curwen_lines``: ``|`` bars, ``:`` beats,
  ``.`` and ``,`` halves and quarters, ``-`` held) under the tune's name and "Doh is G", with octave marks printed
  small as a hymn book does (``s₁``, ``d¹``) and, on half of them, the first verse under the music;
* each is drawn as a clean scan or as a phone photo of one (turned a little, blurred, lit unevenly, small, as a JPEG),
  picked by the tune's name, so nothing is random at run time;
* each is sent to Claude exactly as the API sends it (``ClaudeClient.Body``: the same model, effort, schema, cached
  system prompt and refusal fallback) and the answer is scored against the tune: the doh, the bar's length, the
  pickup, the title, the notes' syllables (with and without their octave marks, by edit distance) and their lengths.

    ANTHROPIC_API_KEY=… python -m tests.accuracy.solfa_pages --split dev --limit 20
    python -m tests.accuracy.solfa_pages --reader own --split test --limit 400   # our own reader, no Claude
    python -m tests.accuracy.solfa_pages --dry --save-pages /tmp/pages    # draw the pages only, no Claude

Tune on ``--split dev``; report the held-out ``--split test``.  Each page is one Claude call (an image and a few
thousand tokens out): about 20 US cents a page at Opus 5.5's prices; ``--limit`` keeps a run small.  ``--reader own``
reads the same pages with NoteFusion's own reader (``app/pipeline/solfa_page.py``), on this machine and free; it
learnt only from the dev half's tunes (``tools/solfa_ocr``), so the test half is new to it.
"""

from __future__ import annotations

import argparse
import base64
import io
import json
import os
import re
import sys
import time
import urllib.error
import urllib.request
from dataclasses import dataclass
from pathlib import Path

from PIL import Image, ImageDraw, ImageEnhance, ImageFilter, ImageFont

from app.pipeline import solfa, solfa_render
from tests.accuracy.hymn_corpus import _hash, _parse_key, load_tunes, split_of

ROOT = Path(__file__).resolve().parents[3]
PROMPT = ROOT / "src/NoteFusion.Application/Transcriptions/SolfaPages/solfa-reader.md"
SCHEMA = ROOT / "src/NoteFusion.Application/Transcriptions/SolfaPages/solfa-reader.schema.json"
HYMNS = ROOT / "content/hymns"

ENDPOINT = "https://api.anthropic.com/v1/messages"
API_VERSION = "2026-10-21"
FALLBACK_BETA = "server-side-fallback-2026-07-01"
#: As the API asks (SolfaReaderPrompt.Effort, ClaudeSolfaPageReader.MaxTokens and LongestSide).
EFFORT = "medium"
MAX_TOKENS = 16000
LONGEST_SIDE = 2000

FONT = "/usr/share/fonts/truetype/dejavu/DejaVuSerif.ttf"
FONT_BOLD = "/usr/share/fonts/truetype/dejavu/DejaVuSerif-Bold.ttf"
LOOKS = ("scan", "photo", "phone", "small")
_UP = {1: "¹", 2: "²"}
_DOWN = {1: "₁", 2: "₂"}


@dataclass(frozen=True)
class Note:
    pitch_midi: int
    start_beat: float
    dur_beats: float
    solfa: str
    octave: int
    octave_mark: str  # as printed: ¹ ² ₁ ₂


@dataclass(frozen=True)
class Page:
    slug: str
    name: str
    split: str
    look: str
    doh_pc: int
    doh_header: str
    bpb: int
    pickup: float
    time: str
    notes: tuple[Note, ...]
    lines: tuple[str, ...]
    words: str


def _words(slug: str) -> str:
    """The first verse of the first hymn sung to the tune, as printed: the underlay without its syllable marks."""
    for f in sorted(HYMNS.glob("*.json")):
        h = json.loads(f.read_text(encoding="utf-8"))
        if h.get("tune") == slug and not h.get("draft") and h.get("underlay"):
            return re.sub(r"\s+", " ", h["underlay"].replace("-", "").replace("_", "")).strip()
    return ""


def pages(split: str = "dev", limit: int = 20) -> list[Page]:
    """The bench's pages: the split's tunes in a fixed order (by a hash of the name), at most ``limit``."""
    tunes = [t for t in load_tunes() if split == "all" or split_of(t[0]) == split]
    tunes.sort(key=lambda t: _hash("solfa-page:" + t[0]))
    out = []
    for slug, tune, melody, _underlay in tunes[:limit]:
        tonic, mode = _parse_key(tune["key"])
        doh_pc = solfa.doh_pitch_class(tonic, mode)
        pitches = [n.pitch_midi for n in melody.notes]
        ref = solfa.reference_doh(pitches, doh_pc, mode)
        flags = solfa.ascending_flags(pitches, doh_pc)
        notes = []
        for n, up in zip(melody.notes, flags):
            syl, mark, _ = solfa.syllable(n.pitch_midi, doh_pc, ref, up)
            octave = mark.count("'") - mark.count(",")
            printed = _UP.get(octave, "") if octave > 0 else _DOWN.get(-octave, "")
            notes.append(Note(n.pitch_midi, n.start_beat, n.dur_beats, syl, octave, printed))
        bpb = int(round(melody.bpb))
        lines = solfa_render.render_curwen_lines(notes, "", tune["time"], bars_per_line=_line_bars(tune))[1:]
        h = _hash("look:" + slug)
        out.append(Page(
            slug=slug, name=tune.get("name") or slug, split=split_of(slug), look=LOOKS[h % len(LOOKS)],
            doh_pc=doh_pc, doh_header=("Doh is {}", "KEY {}.", "Key {}")[h // 7 % 3].format(solfa.DOH_NAMES[doh_pc].replace("b", "♭").replace("#", "♯")),
            bpb=bpb, pickup=float(melody.pickup or 0), time=tune["time"], notes=tuple(notes), lines=tuple(lines),
            words=_words(slug) if h // 3 % 2 else "",
        ))
    return out


# ── Drawing a page ────────────────────────────────────────────────────────────


def _font(path: str, size: int) -> ImageFont.FreeTypeFont:
    """DejaVu Serif (GitHub's runners and most Linux machines have it), else Pillow's own font at that size."""
    try:
        return ImageFont.truetype(path, size)
    except OSError:
        return ImageFont.load_default(size)


def _line_bars(tune: dict) -> int:
    """Bars a printed line: ``lineBars`` is a number, or a list of line lengths (the first one taken here)."""
    bars = tune.get("lineBars") or 4
    return int(bars[0] if isinstance(bars, list) and bars else bars if not isinstance(bars, list) else 4)


def draw(page: Page) -> bytes:
    """The page as a JPEG: a hymn book's page, then made a scan or a phone photo of one by its look."""
    width, margin = 1700, 110
    title_font = _font(FONT_BOLD, 50)
    head_font = _font(FONT, 34)
    size = 42
    music_font = _font(FONT, size)
    while size > 22 and max(music_font.getlength(line) for line in page.lines) > width - 2 * margin:
        size -= 2
        music_font = _font(FONT, size)
    word_font = _font(FONT, 30)
    words = _wrap(page.words, word_font, width - 2 * margin) if page.words else []
    height = 360 + len(page.lines) * int(size * 2.1) + len(words) * 44 + 160
    img = Image.new("RGB", (width, height), (250, 247, 238))
    d = ImageDraw.Draw(img)
    d.text((width / 2, 110), page.name.upper(), font=title_font, fill=(20, 20, 20), anchor="mm")
    d.text((margin, 220), page.doh_header, font=head_font, fill=(25, 25, 25))
    y = 300
    for line in page.lines:
        d.text((margin, y), line, font=music_font, fill=(15, 15, 15))
        y += int(size * 2.1)
    y += 30
    for i, line in enumerate(words):
        d.text((margin, y), ("1. " if i == 0 else "    ") + line, font=word_font, fill=(30, 30, 30))
        y += 44
    return _look(img, page.look, _hash("photo:" + page.slug))


def _wrap(text: str, font: ImageFont.FreeTypeFont, width: int) -> list[str]:
    lines, line = [], ""
    for word in text.split():
        trial = f"{line} {word}".strip()
        if font.getlength(trial) > width - 60 and line:
            lines.append(line)
            line = word
        else:
            line = trial
    return lines + ([line] if line else [])


def _look(img: Image.Image, look: str, h: int) -> bytes:
    if look != "scan":
        img = img.rotate(((h % 61) - 30) / 10.0 * (2 if look == "phone" else 1), expand=True, fillcolor=(90, 84, 76))
        img = img.filter(ImageFilter.GaussianBlur(1.4 if look == "phone" else 0.9))
        # Light falling off across the page, as from a window or a lamp to one side.
        shade = Image.linear_gradient("L").rotate((h % 4) * 90).resize(img.size)
        img = Image.composite(img, ImageEnhance.Brightness(img).enhance(0.62), shade)
    target = {"scan": 1700, "photo": 1500, "phone": 1300, "small": 950}[look]
    if img.width > target:
        img = img.resize((target, round(img.height * target / img.width)), Image.LANCZOS)
    out = io.BytesIO()
    img.save(out, "JPEG", quality={"scan": 90, "photo": 72, "phone": 62, "small": 75}[look])
    return out.getvalue()


# ── Asking Claude, as the API does ────────────────────────────────────────────


def ask_own(image: bytes) -> tuple[dict, dict, float]:
    """Our own reader's reading of one page, as ``POST /v1/solfa/read`` gives it (no usage: it costs nothing)."""
    import tempfile

    from app.pipeline import solfa_page

    with tempfile.TemporaryDirectory(prefix="nf-solfa-bench-") as work:
        path = Path(work) / "page.jpg"
        path.write_bytes(image)
        started = time.time()
        read = solfa_page.read_page(path)
    return read, {}, time.time() - started


def ask(image: bytes, api_key: str, model: str) -> tuple[dict, dict, float]:
    """Claude's reading of one page (its JSON), the usage, and the seconds it took; the request is ClaudeClient.Body's."""
    img = Image.open(io.BytesIO(image))
    if max(img.size) > LONGEST_SIDE:
        scale = LONGEST_SIDE / max(img.size)
        img = img.convert("RGB").resize((round(img.width * scale), round(img.height * scale)), Image.LANCZOS)
        buf = io.BytesIO()
        img.save(buf, "JPEG", quality=88)
        image = buf.getvalue()
    body = {
        "model": model,
        "max_tokens": MAX_TOKENS,
        "system": [{"type": "text", "text": PROMPT.read_text(encoding="utf-8"), "cache_control": {"type": "ephemeral"}}],
        "messages": [{"role": "user", "content": [
            {"type": "image", "source": {"type": "base64", "media_type": "image/jpeg", "data": base64.b64encode(image).decode()}},
            {"type": "text", "text": "Read this page."},
        ]}],
        "output_config": {"effort": EFFORT, "format": {"type": "json_schema", "schema": json.loads(SCHEMA.read_text(encoding="utf-8"))}},
        "fallbacks": "default",
    }
    data = json.dumps(body).encode()
    for attempt in range(3):
        req = urllib.request.Request(ENDPOINT, data=data, method="POST", headers={
            "content-type": "application/json", "x-api-key": api_key,
            "anthropic-version": API_VERSION, "anthropic-beta": FALLBACK_BETA,
        })
        started = time.monotonic()
        try:
            with urllib.request.urlopen(req, timeout=240) as res:
                answer = json.loads(res.read())
            seconds = time.monotonic() - started
            if answer.get("stop_reason") in ("refusal", "max_tokens"):
                return {"notation": "none", "notes": [], "unclear": answer["stop_reason"]}, answer.get("usage", {}), seconds
            text = [c["text"] for c in answer.get("content", []) if c.get("type") == "text"][-1]
            return json.loads(text), answer.get("usage", {}), seconds
        except urllib.error.HTTPError as e:
            if e.code in (429, 500, 502, 503, 529) and attempt < 2:
                time.sleep(int(e.headers.get("retry-after") or 10))
                continue
            raise SystemExit(f"Claude refused the request: HTTP {e.code} {e.read()[:300]!r}")
    raise SystemExit("Claude stayed busy.")


# ── Scoring ───────────────────────────────────────────────────────────────────

_LETTER = {"C": 0, "D": 2, "E": 4, "F": 5, "G": 7, "A": 9, "B": 11}


def doh_of(text: str) -> int | None:
    """As SolfaScore.DohKey: "G", "Bb", "F♯", "E flat", "Doh is D" to a pitch class."""
    t = (text or "").replace("♭", "b").replace("♯", "#").replace(" ", "")
    t = re.sub("flat", "b", t, flags=re.I)
    t = re.sub("sharp", "#", t, flags=re.I)
    t = re.sub(r"^(dohis|key)", "", t, flags=re.I)
    if not t or t[0].upper() not in _LETTER:
        return None
    pc = _LETTER[t[0].upper()] + (1 if t[1:2] == "#" else -1 if t[1:2] == "b" else 0)
    return pc % 12


def _align(truth: list, read: list) -> tuple[int, list[tuple[int, int]]]:
    """Edit distance between two sequences, and the pairs it matches (equal items aligned)."""
    n, m = len(truth), len(read)
    dp = [[0] * (m + 1) for _ in range(n + 1)]
    for i in range(n + 1):
        dp[i][0] = i
    for j in range(m + 1):
        dp[0][j] = j
    for i in range(1, n + 1):
        for j in range(1, m + 1):
            dp[i][j] = min(dp[i - 1][j] + 1, dp[i][j - 1] + 1, dp[i - 1][j - 1] + (truth[i - 1] != read[j - 1]))
    pairs, i, j = [], n, m
    while i > 0 and j > 0:
        if truth[i - 1] == read[j - 1] and dp[i][j] == dp[i - 1][j - 1]:
            pairs.append((i - 1, j - 1))
            i, j = i - 1, j - 1
        elif dp[i][j] == dp[i - 1][j - 1] + 1:
            i, j = i - 1, j - 1
        elif dp[i][j] == dp[i - 1][j] + 1:
            i -= 1
        else:
            j -= 1
    return dp[n][m], pairs[::-1]


def pickup_from_blanks(read: dict) -> dict:
    """The API's own tidy-up of a reading (C# ``SolfaPageRead.PickupFromBlanks``): rests before the first note are a
    full-width first bar's blank beats, so they go and the pickup is what is left of their bar; rests after the last note
    go too. A reading with no rests at either end is left as it is."""
    notes = list(read.get("notes") or [])
    lead = 0
    while lead < len(notes) and notes[lead].get("syllable") == "rest":
        lead += 1
    trail = 0
    while trail < len(notes) - lead and notes[len(notes) - 1 - trail].get("syllable") == "rest":
        trail += 1
    if (lead == 0 and trail == 0) or lead == len(notes):
        return read
    pickup = float(read.get("pickupBeats") or 0)
    if lead:
        bar = int(read.get("beatsPerBar") or 0)
        bar = bar if 1 <= bar <= 12 else 4
        blank = sum(float(n.get("beats") or 0) for n in notes[:lead]) % bar
        pickup = bar - blank if blank > 0.001 and bar - blank > 0.001 else 0.0
    return {**read, "pickupBeats": pickup, "notes": notes[lead:len(notes) - trail]}


def score(page: Page, read: dict) -> dict:
    """One page's marks: each 0-1, the notes by edit distance against the tune's own. Scored as the API uses the
    reading (after ``pickup_from_blanks``); what Claude wrote for the pickup is kept beside it."""
    raw_pickup = read.get("pickupBeats")
    raw_notes = read.get("notes") or []
    lead_rests = next((i for i, n in enumerate(raw_notes) if n.get("syllable") != "rest"), len(raw_notes))
    read = pickup_from_blanks(read)
    notes = [n for n in (read.get("notes") or []) if n.get("syllable") != "rest"]
    is_solfa = read.get("notation") == "solfa"
    truth_syl = [n.solfa for n in page.notes]
    truth_full = [(n.solfa, n.octave) for n in page.notes]
    got_syl = [n.get("syllable") for n in notes] if is_solfa else []
    got_full = [(n.get("syllable"), int(n.get("octave") or 0)) for n in notes] if is_solfa else []
    syl_dist, _ = _align(truth_syl, got_syl)
    full_dist, pairs = _align(truth_full, got_full)
    lengths = sum(1 for i, j in pairs if abs(float(notes[j].get("beats") or 0) - page.notes[i].dur_beats) < 0.01)
    total = max(1, len(page.notes))
    title = re.sub(r"[^a-z]", "", (read.get("title") or "").lower())
    return {
        "slug": page.slug, "split": page.split, "look": page.look, "notes": len(page.notes), "read": len(notes),
        "solfa": float(is_solfa),
        "doh": float(doh_of(read.get("doh") or "") == page.doh_pc),
        "bar": float(int(read.get("beatsPerBar") or 0) == page.bpb),
        "pickup": float(abs(float(read.get("pickupBeats") or 0) - page.pickup) < 0.01),
        "title": float(bool(title) and title == re.sub(r"[^a-z]", "", page.name.lower())),
        "syllables": max(0.0, 1 - syl_dist / total),
        "syllables_octaves": max(0.0, 1 - full_dist / total),
        "lengths": lengths / total,
        "exact": float(full_dist == 0 and lengths == len(page.notes)),
        "unclear": read.get("unclear") or "",
        "confidence": read.get("confidence"),  # our own reader's (sheet_reader.page_confidence takes it); Claude gives none
        "pickup_expected": page.pickup,
        "pickup_written": raw_pickup,
        "rests_before_first_note": lead_rests,
    }


MEASURES = ("solfa", "doh", "bar", "pickup", "title", "syllables", "syllables_octaves", "lengths", "exact")


def summary(rows: list[dict]) -> dict:
    out = {k: round(sum(r[k] for r in rows) / max(1, len(rows)), 3) for k in MEASURES}
    out["pages"] = len(rows)
    for look in LOOKS:
        some = [r for r in rows if r["look"] == look]
        if some:
            out[f"syllables_octaves_{look}"] = round(sum(r["syllables_octaves"] for r in some) / len(some), 3)
    return out


def markdown(rows: list[dict], totals: dict, model: str, cost: float, seconds: float) -> str:
    lines = [
        f"## Tonic solfa pages read by {model}",
        "",
        f"{totals['pages']} pages, {seconds:.0f} s a page on average, about ${cost:.2f} in all.",
        "",
        "| Measure | Score |",
        "|---|---|",
    ]
    names = {"solfa": "Seen as solfa", "doh": "Doh right", "bar": "Beats in a bar right", "pickup": "Pickup right",
             "title": "Title read", "syllables": "Syllables (no octave marks)", "syllables_octaves": "Syllables with octave marks",
             "lengths": "Note lengths", "exact": "Pages read note-perfect"}
    lines += [f"| {names[k]} | {totals[k] * 100:.1f}% |" for k in MEASURES]
    lines += ["", "| Look | Syllables with octave marks |", "|---|---|"]
    lines += [f"| {look} | {totals[f'syllables_octaves_{look}'] * 100:.1f}% |" for look in LOOKS if f"syllables_octaves_{look}" in totals]
    lines += ["", "| Page | Look | Notes | Doh | Bar | Syllables+oct | Lengths | Unclear |", "|---|---|---|---|---|---|---|---|"]
    for r in rows:
        lines.append(f"| {r['slug']} | {r['look']} | {r['read']}/{r['notes']} | {'✓' if r['doh'] else '✗'} | {'✓' if r['bar'] else '✗'} "
                     f"| {r['syllables_octaves'] * 100:.0f}% | {r['lengths'] * 100:.0f}% | {r['unclear'][:80]} |")
    return "\n".join(lines) + "\n"


def main(argv: list[str] | None = None) -> int:
    p = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    p.add_argument("--split", default="dev", choices=["dev", "test", "all"])
    p.add_argument("--limit", type=int, default=20)
    p.add_argument("--dry", action="store_true", help="draw the pages only; no Claude call")
    p.add_argument("--reader", default="claude", choices=["claude", "own"], help="who reads the pages")
    p.add_argument("--save-pages", type=Path, help="write each page's image here")
    p.add_argument("--out", type=Path, help="write the report's JSON here")
    args = p.parse_args(argv)

    chosen = pages(args.split, args.limit)
    if args.save_pages:
        args.save_pages.mkdir(parents=True, exist_ok=True)
    api_key, model = os.environ.get("ANTHROPIC_API_KEY", ""), os.environ.get("ANTHROPIC_MODEL") or "claude-opus-5-5"
    if args.reader == "own":
        model = "NoteFusion's own reader"
    if not args.dry and args.reader == "claude" and not api_key:
        print("ANTHROPIC_API_KEY is not set (use --dry to draw the pages only).", file=sys.stderr)
        return 2
    rows, cost, seconds = [], 0.0, 0.0
    for page in chosen:
        image = draw(page)
        if args.save_pages:
            (args.save_pages / f"{page.slug}-{page.look}.jpg").write_bytes(image)
        if args.dry:
            print(f"{page.slug} ({page.look}): {len(page.notes)} notes, {page.doh_header}, {page.time}")
            continue
        read, usage, took = ask(image, api_key, model) if args.reader == "claude" else ask_own(image)
        row = score(page, read)
        rows.append(row)
        seconds += took
        # Opus 5.5: $4 / $20 a million tokens in / out (cached reads at a tenth).
        cost += (usage.get("input_tokens", 0) + usage.get("cache_creation_input_tokens", 0) * 1.25
                 + usage.get("cache_read_input_tokens", 0) * 0.1) * 4e-6 + usage.get("output_tokens", 0) * 20e-6
        print(f"{page.slug:32} {page.look:6} syllables+oct {row['syllables_octaves']:.2f} lengths {row['lengths']:.2f} "
              f"doh {row['doh']:.0f} bar {row['bar']:.0f} ({took:.0f} s)", flush=True)
    if args.dry:
        return 0
    totals = summary(rows)
    report = markdown(rows, totals, model, cost, seconds / max(1, len(rows)))
    print(report)
    if args.out:
        args.out.write_text(json.dumps({"model": model, "effort": EFFORT, "totals": totals, "pages": rows}, indent=2) + "\n")
    if os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as f:
            f.write(report)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
