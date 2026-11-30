"""Where a song's doh came from: the voice's fit, the band's key and which step-7c rule fired.

    python -m tests.accuracy.doh_trace --set afro --jobs 2               # the 40 Afrobeats songs
    python -m tests.accuracy.doh_trace --set both --stem sim --out t.json

Runs each song case as ``report --songs`` does (``studio_songs.transcribe_song``) and prints one
row a case: the listed doh; the voice's own fit (its doh, its cost margin over the runner-up,
its confidence, and the dohs tied with it within ``vocal.SCALE_FIT_TIE_RATIO``); the doh of the
band's key (``chords.read_chords``); the rule that moved or doubted the doh (``dfb``
``_doh_from_band``, ``dfbn`` ``_doh_from_band_notes``, ``bd`` ``_band_doubt``, ``vamp``
``_doh_from_vamp``); and the sheet's doh and key confidence.  Nothing in the pipeline changes:
the rules are wrapped to see what they returned.
"""

from __future__ import annotations

import argparse
import contextlib
import io
import json
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

NAMES = "C Db D Eb E F F# G Ab A Bb B".split()
_SEEN: dict = {}


def _watch() -> None:
    from app.pipeline import chords, transcriber as t, vocal

    def wrap(name: str, record):
        original = getattr(t, name, None)
        if original is None:  # a rule this checkout does not have
            return

        def watched(*args, **kwargs):
            out = original(*args, **kwargs)
            record(out, *args)
            return out

        setattr(t, name, watched)

    def on_alternatives(_out, events, fit, *_):
        if "fit" in _SEEN:
            return
        _SEEN["fit"] = (fit.root, round(fit.cost_margin, 3), round(fit.confidence, 3))
        if all(e.pyin_midi is not None for e in events):
            costs, _ = vocal.root_costs([float(e.pyin_midi) + fit.offset for e in events],
                                        [e.end - e.start for e in events])
            low = float(costs.min())
            _SEEN["tied"] = [r for r in range(12)
                             if float(costs[r]) <= low * (1 + vocal.SCALE_FIT_TIE_RATIO) + vocal.SCALE_FIT_TIE]

    wrap("_key_alternatives", on_alternatives)
    for name, tag in (("_doh_from_band", "dfb"), ("_doh_from_band_notes", "dfbn"), ("_doh_from_vamp", "vamp")):
        wrap(name, lambda out, *_, tag=tag: out is not None and _SEEN.setdefault("rules", []).append(tag))
    wrap("_band_doubt", lambda out, *_: out is not None and _SEEN.setdefault("rules", []).append("bd"))
    original_read = chords.read_chords

    def read(*args, **kwargs):
        out = original_read(*args, **kwargs)
        if out[1] is not None:
            from app.pipeline import solfa

            _SEEN["band"] = solfa.doh_pitch_class(*out[1])
        return out

    t.chords.read_chords = read


def trace(args) -> dict:
    case, data, stem = args
    from tests.accuracy import studio_songs as ss

    _SEEN.clear()
    mix, vocals, backing = ss.ensure_stems(data, case, stem)
    with contextlib.redirect_stdout(io.StringIO()):
        result, _read = ss.transcribe_song(mix, vocals, backing)
    ref, est = ss._doh_of(case.key), ss._doh_of(result.key)
    return {"name": case.name, "ref": ref, "est": est, "confidence": round(float(result.key_confidence), 3),
            "offered": [ss._doh_of(a.key) for a in (result.key_alternatives or [])], **_SEEN}


def row(t: dict) -> str:
    root, margin, conf = t.get("fit", (None, 0.0, 0.0))
    tied = "/".join(NAMES[r] for r in t.get("tied", [])) if len(t.get("tied", [])) > 1 else "-"
    band = NAMES[t["band"]] if "band" in t else "-"
    voice = NAMES[root] if root is not None else "-"
    off = "" if t["est"] == t["ref"] else f" +{(t['est'] - t['ref']) % 12}"
    return (f"{t['name']:<22} {NAMES[t['ref']]:>2} | {voice:>2} {margin:4.2f} {conf:4.2f} {tied:<9} | {band:>2} | "
            f"{','.join(t.get('rules', [])) or '-':<6} | {NAMES[t['est']]:>2} {t['confidence']:4.2f}"
            f" {'ok' if t['est'] == t['ref'] else 'XX'}{off}")


def main(argv: list[str] | None = None) -> int:
    from tests.accuracy import studio_songs as ss

    parser = argparse.ArgumentParser(prog="python -m tests.accuracy.doh_trace", description=__doc__)
    parser.add_argument("--set", default="afro", choices=("both", "csd", "hymns", "afro"))
    parser.add_argument("--stem", default="auto", choices=("auto", "mdx", "sim"))
    parser.add_argument("--split", default="", choices=("", "dev", "test"))
    parser.add_argument("--filter", default="")
    parser.add_argument("--jobs", type=int, default=1)
    parser.add_argument("--out", type=Path, default=None, help="also write the rows as JSON")
    args = parser.parse_args(argv)
    sets = ss.SETS if args.set == "both" else (args.set,)
    cases = ss.select(args.split, args.filter, sets=sets, data=ss.DEFAULT_DATA)
    for case in cases:
        ss.ensure_stems(ss.DEFAULT_DATA, case, args.stem)
    work = [(case, ss.DEFAULT_DATA, args.stem) for case in cases]
    with ProcessPoolExecutor(max_workers=max(1, args.jobs), initializer=_watch) as pool:
        rows = list(pool.map(trace, work, chunksize=1))
    print(f"{'case':<22} ref | voice margin conf tied    | band | rule   | sheet conf")
    for t in rows:
        print(row(t))
    right = sum(t["est"] == t["ref"] for t in rows)
    print(f"\ndoh right {right} of {len(rows)}")
    if args.out:
        args.out.write_text(json.dumps(rows, indent=1) + "\n", encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
