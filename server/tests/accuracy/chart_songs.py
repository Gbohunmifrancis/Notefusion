"""The songs Nigeria is playing now: how the song path reads real Afrobeats and Nigerian hip hop.

The composed Afrobeats set (``afro_songs``) knows every note but is not a real record. This bench takes the real ones:
the songs at the top of Apple Music Nigeria's most-played chart, frozen by ``--freeze`` into ``chart_frozen.json``
(rank, artist, title and Apple's track id only: never audio, never words), and their 30-second store previews,
fetched on a run and cached under ``~/.cache/notefusion/chart`` (never committed). Each preview goes the way a linked
song goes: its vocal separated (``separate``), read for how much is sung (``singing``), its notes written
(``transcriber``) and its words heard (``lyrics``), and the report says what came out of each: the score and label, the
seconds sung and rapped, the notes, doh, tempo and meter, the words, and the time each step took.

How right it is can only be said against what a musician heard. A reference (``NF_CHART_REFS``, a folder outside
the repository: song melodies and words are copyright, so they are never committed) is one JSON file a song, named
by its Apple id, written from the same 30-second preview:

    {"doh": "A", "time": "4/4", "bpm": 104, "from": 3.5, "to": 18.0,
     "solfa": "| d : r . m : - : s | l : - : s : m |",           <- the sung line in that window, Curwen
     "words": "If you like, I could lie ...",                     <- the words in that window, as sung
     "rapped": [[18.0, 29.0]]}                                     <- stretches that are rapped, seconds

and the run scores the doh, the tempo (within 4%), the syllables of the notes that start in the window against the reference's (edit
distance, octave marks left out), the words heard in it against the reference's (word error rate), and the seconds
read as rapped against the reference's.

    python -m tests.accuracy.chart_songs --freeze --top 30         # today's chart into chart_frozen.json
    python -m tests.accuracy.chart_songs --limit 10                # read the first ten (needs the MDX model)
    NF_CHART_REFS=~/chart-refs python -m tests.accuracy.chart_songs --out chart_report.json
"""

from __future__ import annotations

import argparse
import json
import os
import re
import subprocess
import tempfile
import time
import urllib.request
from pathlib import Path

FROZEN = Path(__file__).with_name("chart_frozen.json")
CACHE = Path.home() / ".cache" / "notefusion" / "chart"
CHART_URL = "https://rss.applemarketingtools.com/api/v2/ng/music/most-played/{n}/songs.json"
LOOKUP_URL = "https://itunes.apple.com/lookup?id={ids}&country=ng&entity=song"
UA = {"User-Agent": "Mozilla/5.0 (NoteFusion accuracy bench)"}


def _get(url: str) -> bytes:
    with urllib.request.urlopen(urllib.request.Request(url, headers=UA), timeout=60) as r:  # noqa: S310 - fixed hosts
        return r.read()


def freeze(top: int) -> list[dict]:
    feed = json.loads(_get(CHART_URL.format(n=max(10, min(100, top)))))["feed"]
    songs = [{"rank": i + 1, "id": r["id"], "artist": r["artistName"], "title": r["name"]}
             for i, r in enumerate(feed["results"][:top])]
    FROZEN.write_text(json.dumps({"chart": "Apple Music Nigeria, most played", "updated": feed["updated"],
                                  "songs": songs}, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    return songs


def songs(limit: int | None = None) -> list[dict]:
    data = json.loads(FROZEN.read_text(encoding="utf-8"))["songs"]
    return data[:limit] if limit else data


def preview(song: dict) -> Path | None:
    """The song's 30-second store preview, from the cache or Apple; None when Apple has none."""
    CACHE.mkdir(parents=True, exist_ok=True)
    path = CACHE / f"{song['id']}.m4a"
    if not path.exists():
        found = json.loads(_get(LOOKUP_URL.format(ids=song["id"]))).get("results", [])
        url = next((r.get("previewUrl") for r in found if r.get("previewUrl")), None)
        if not url:
            return None
        path.write_bytes(_get(url))
        time.sleep(1)
    return path


def read(song: dict, path: Path, work: Path) -> dict:
    """The preview read the way a linked song is, and the time each step took."""
    from app.pipeline import lyrics, separate, transcriber

    timings = {}
    mix = work / "mix.wav"
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", str(path), "-ac", "1", "-ar", "44100", str(mix)], check=True)
    t = time.time()
    vocals, backing = work / "vocals.wav", work / "backing.wav"
    separate.separate_file(mix, vocals, backing_path=backing)
    timings["separation"] = time.time() - t
    t = time.time()
    result = transcriber.transcribe(vocals, mode="melody", tempo_source=mix, chord_source=backing,
                                    song_start=False, audio_preview=False)
    timings["transcription"] = time.time() - t
    if lyrics.available():
        t = time.time()
        result.words = lyrics.build(lyrics.hear(vocals), result, (result.singing or {}).get("sections"))
        timings["words"] = time.time() - t
    return {"result": result, "timings": {k: round(v, 1) for k, v in timings.items()}}


def _syllables(solfa: str) -> list[str]:
    return [re.sub(r"[',₁₂¹²]", "", t) for t in re.findall(r"(?:de|ra|re|ma|fe|sa|se|la|le|ta|[drmfslt])[',₁₂¹²]*", solfa)]


def _distance(a: list, b: list) -> int:
    prev = list(range(len(b) + 1))
    for i, x in enumerate(a, 1):
        cur = [i] + [0] * len(b)
        for j, y in enumerate(b, 1):
            cur[j] = min(prev[j] + 1, cur[j - 1] + 1, prev[j - 1] + (x != y))
        prev = cur
    return prev[-1]


def _words(text: str) -> list[str]:
    return re.findall(r"[a-z0-9']+", text.lower().replace("’", "'"))


def score(song: dict, out: dict, ref: dict) -> dict:
    """The run against a musician's reference: doh, syllables and words in its window, rapped seconds."""
    from app.pipeline import lyrics
    from tests.accuracy.solfa_pages import doh_of

    r = out["result"]
    a, b = float(ref.get("from", 0)), float(ref.get("to", 30))
    starts = lyrics.note_seconds(r)
    heard = [n.solfa for n, s in zip(r.notes, starts) if a <= s < b]
    truth = _syllables(ref.get("solfa", ""))
    marks = {"doh": float(doh_of(ref.get("doh", "")) == doh_of(r.key.split()[0]) if ref.get("doh") else 0.0)}
    if ref.get("bpm"):
        marks["tempo"] = float(abs(r.tempo / float(ref["bpm"]) - 1.0) <= 0.04)
    if truth:
        marks["syllables"] = max(0.0, 1 - _distance(truth, [re.sub(r"[',]", "", h) for h in heard]) / len(truth))
    if ref.get("words") and r.words:
        said = " ".join(l["text"] for l in r.words["lines"] if l["end"] > a and l["start"] < b)
        tw = _words(ref["words"])
        marks["word_error"] = _distance(tw, _words(said)) / max(1, len(tw))
    if "rapped" in ref:
        mine = [(s["start"], s["end"]) for s in (r.singing or {}).get("sections", []) if s["kind"] == "rapped"]

        def overlap(x, y):
            return sum(max(0.0, min(p[1], q[1]) - max(p[0], q[0])) for p in x for q in y)
        truth_s = sum(e - s for s, e in ref["rapped"])
        mine_s = sum(e - s for s, e in mine)
        hit = overlap(ref["rapped"], mine)
        marks["rapped_found"] = hit / truth_s if truth_s else float(mine_s < 3)
        marks["rapped_false"] = (mine_s - hit) / max(1.0, 30 - truth_s)
    return marks


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--freeze", action="store_true", help="write today's chart into chart_frozen.json first")
    ap.add_argument("--top", type=int, default=30)
    ap.add_argument("--limit", type=int)
    ap.add_argument("--out", type=Path)
    args = ap.parse_args(argv)
    if args.freeze:
        freeze(args.top)
    refs = Path(os.environ["NF_CHART_REFS"]).expanduser() if os.environ.get("NF_CHART_REFS") else None
    rows = []
    for song in songs(args.limit):
        path = preview(song)
        if path is None:
            print(f"{song['rank']:3} {song['artist']} - {song['title']}: no preview", flush=True)
            continue
        with tempfile.TemporaryDirectory(prefix="nf-chart-") as work:
            out = read(song, path, Path(work))
        r = out["result"]
        sing = r.singing or {}
        row = {"rank": song["rank"], "id": song["id"], "artist": song["artist"], "title": song["title"],
               "score": sing.get("score"), "label": sing.get("label"), "sung_seconds": sing.get("sung_seconds"),
               "rapped_seconds": sing.get("rapped_seconds"), "notes": len(r.notes), "key": r.key,
               "key_confidence": r.key_confidence, "tempo": r.tempo, "time": r.time_signature,
               "lines": len((r.words or {}).get("lines", [])), "timings": out["timings"]}
        ref = refs / f"{song['id']}.json" if refs else None
        if ref and ref.exists():
            row["marks"] = score(song, out, json.loads(ref.read_text(encoding="utf-8")))
        rows.append(row)
        print(f"{song['rank']:3} {row['score'] if row['score'] is not None else '-':>3} {str(row['label']):17} "
              f"{song['artist'][:22]:22} {song['title'][:24]:24} notes {row['notes']:3} {r.key:9} {r.tempo:3} bpm "
              f"{r.time_signature} words {row['lines']:2} {out['timings']}" + (f" marks {row['marks']}" if "marks" in row else ""),
              flush=True)
    if args.out:
        args.out.write_text(json.dumps(rows, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    scored = [r["marks"] for r in rows if "marks" in r]
    if scored:
        for k in sorted({k for m in scored for k in m}):
            vals = [m[k] for m in scored if k in m]
            print(f"{k}: {sum(vals) / len(vals):.3f} over {len(vals)} songs")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
