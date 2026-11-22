"""Repeated notes on the song path: is a note sung again on the same pitch written again?

    python -m tests.accuracy.repeats --set afro --jobs 4        # the Afrobeats set
    python -m tests.accuracy.repeats --set hymns --jobs 4       # the studio hymn songs
    python -m tests.accuracy.repeats --set csd --jobs 2         # the real takes (needs the model)
    python -m tests.accuracy.repeats --set afro --dump DIR      # also keep each song's trace

A chant ("ye ye ye") is one pitch struck again and again, and the sheet's commonest fault on it is
one long note where several were sung.  ``notes.f1`` counts that as a missed note among every
other kind; this counts it by itself.  A *repeat* is a pair of consecutive reference notes on one
pitch.  Each note of the pair is given the note of the sheet that covers most of it, and at least
half of it: two different notes and the repeat is *kept*, the same note for both and it is
*merged*, no note for one of them and it is *missing* (a note dropped or written elsewhere).

The song is read exactly as ``studio_songs.transcribe_song`` reads it, with the voice engine's
stages and the quantizer watched on the way through (nothing is changed), so a merged repeat is
laid at the stage that lost it:

  segmenter   the voice engine never wrote two notes (``vocal.clean``: no cut at the dip)
  song steps  two notes after ``clean``, one after ``absorb_scoops``/``drop_ghosts``/``fold_octaves``
              or the noise test
  slot        two notes off the voice engine, both rounded onto one grid slot and folded
              (``transcriber._one_note_per_slot``)

and a repeat the segmenter merged is laid at the test that refused the cut at the level dip nearest
it (``_why_not_cut``, the valley tests of ``vocal._split_on_valleys`` replayed one by one; "no_dip"
when the level has no valley there at all).
"""

from __future__ import annotations

import argparse
import json
import pickle
import time
from collections import Counter
from dataclasses import replace
from pathlib import Path

import numpy as np

from tests.accuracy import studio_songs as ss

# ── What the singer did at each reference note ───────────────────────────────


def sung_as(case: ss.SongCase) -> list[dict]:
    """Per reference note: onset and end in seconds, pitch, and how the synthetic singer struck it
    ("onset" from silence, "legato", "voiced", "stop", "fricative"; "real" for a real take)."""
    ref = ss.reference(case)
    rows = [{"pitch": r.pitch_midi, "on": r.onset_sec, "off": r.onset_sec + r.dur_sec, "art": "real", "group": False}
            for r in ref]
    if case.kind == "csd":
        return rows
    spb, origin = ss._grid(case)
    tune = ss._tune(case)
    line = [(x.pitch, x.beat, x.dur, x.phrase_start, x.phrase_end, x.legato) for x in tune]
    group = [False] * len(tune)
    if case.kind == "afro":
        from tests.accuracy import afro_songs

        group = [n[4] for n in afro_songs.compose(case.slug).notes]
    lead = iter(ss._sung_line(case, [x for x, g in zip(line, group) if not g], spb, origin, "lead"))
    reply = iter(ss._sung_line(case, [x for x, g in zip(line, group) if g], spb, origin, "group0", timing_sd=0.018))
    for row, g in zip(rows, group):
        row["art"] = next(reply if g else lead).articulation
        row["group"] = g
    return rows


# ── Watching one transcription ───────────────────────────────────────────────


def _watch():
    """Wrap the voice engine's stages and the slot rule so each leaves what it saw in ``seen``."""
    from app.pipeline import transcriber, vocal

    if getattr(vocal, "_repeats_seen", None) is not None:
        return vocal._repeats_seen
    seen: dict = {}
    vocal._repeats_seen = seen

    def keep(name, fn, contour_at=None):
        def wrapped(*args, **kwargs):
            out = fn(*args, **kwargs)
            seen[name] = list(out)
            if contour_at is not None:
                seen["contour"] = args[contour_at]
                seen["segments"] = list(args[contour_at + 1])
            return out
        return wrapped

    vocal.clean = keep("clean", vocal.clean, contour_at=0)
    split = vocal._split_on_valleys

    def splitting(c, a, b, *rest):
        seen.setdefault("joined", []).append((a, b))  # a span as 5c left it, before the valleys cut it
        return split(c, a, b, *rest)

    vocal._split_on_valleys = splitting
    vocal.absorb_scoops = keep("scoops", vocal.absorb_scoops)
    vocal.drop_ghosts = keep("ghosts", vocal.drop_ghosts)
    vocal.fold_octaves = keep("octaves", vocal.fold_octaves)
    analyse = vocal.analyse

    def analysed(*args, **kwargs):
        for name in ("clean", "scoops", "ghosts", "octaves", "contour", "segments", "slots", "joined"):
            seen.pop(name, None)
        out = analyse(*args, **kwargs)
        seen["notes"] = [(n.start, n.end, n.pitch) for n in out.notes]
        return out

    vocal.analyse = analysed
    slot = transcriber._one_note_per_slot

    def slotted(s, step, heard_at):
        order = sorted(s.notes, key=lambda n: heard_at.get(id(n), 0.0))
        before = [(heard_at.get(id(n), 0.0), float(n.offset), float(n.quarterLength), int(n.pitch.midi)) for n in order]
        slot(s, step, heard_at)
        alive = {id(n) for n in s.notes}
        seen["slots"] = {"step": step, "before": before, "alive": [id(n) in alive for n in order],
                         "after": [float(n.offset) if id(n) in alive else None for n in order]}

    transcriber._one_note_per_slot = slotted
    return seen


def trace_case(args: tuple[ss.SongCase, Path, str]) -> dict:
    case, data, stem = args
    seen = _watch()
    seen.clear()
    started = time.time()
    try:
        mix, vocals, backing = ss.ensure_stems(data, case, stem)
        result, read = ss.transcribe_song(mix, vocals, backing)
    except Exception as exc:  # noqa: BLE001 - a failed case is a datum
        return {"name": case.name, "ok": False, "error": f"{type(exc).__name__}: {exc}"}
    c = seen.get("contour")
    hop = float(c.times[1] - c.times[0]) if c is not None and c.times.size > 1 else 512 / 22050

    def in_seconds(spans):
        return [(float(c.times[a]), float(c.times[b - 1]) + hop, float(m)) for a, b, m in spans]

    stages = {name: in_seconds(seen[name]) for name in ("clean", "scoops", "ghosts", "octaves") if name in seen}
    spb = 60.0 / result.tempo
    return {
        "name": case.name, "ok": True, "tags": case.tags, "kind": case.kind, "read": read,
        "ref": sung_as(case), "ref_tempo": case.tempo_bpm, "tempo": result.tempo,
        "stages": stages, "notes": seen.get("notes", []), "slots": seen.get("slots"),
        "final": [(result.beat_origin_sec + n.start_beat * spb, result.beat_origin_sec + (n.start_beat + n.dur_beats) * spb,
                   n.pitch_midi) for n in result.notes],
        "spans": {"segments": seen.get("segments", []), "joined": seen.get("joined", []),
                  "clean": seen.get("clean", [])},
        "contour": None if c is None else {
            "times": c.times, "midi": c.midi, "voiced_prob": c.voiced_prob, "rms": c.rms, "rms_fast": c.rms_fast,
            "stable": c.stable, "onset": c.onset},
        "metrics": ss.score(case, result), "seconds": round(time.time() - started, 1),
    }


# ── Reading a trace ──────────────────────────────────────────────────────────


def _covering(notes: list[tuple[float, float, float]], on: float, off: float) -> int | None:
    """Index of the note that covers most of ``[on, off)``, if it covers half of it; else None."""
    best, most = None, 0.0
    for i, (a, b, _m) in enumerate(notes):
        shared = min(b, off) - max(a, on)
        if shared > most:
            best, most = i, shared
    return best if most >= 0.5 * (off - on) else None


def _outcome(notes, first: dict, second: dict) -> str:
    a = _covering(notes, first["on"], first["off"])
    b = _covering(notes, second["on"], second["off"])
    if a is None or b is None:
        return "missing"
    return "merged" if a == b else "kept"


def _contour(trace: dict):
    from app.pipeline import vocal

    c = trace["contour"]
    return vocal.Contour(times=c["times"], midi=c["midi"], voiced_prob=c["voiced_prob"], rms=c["rms"],
                         rms_fast=c["rms_fast"], stable=c["stable"], onset=c["onset"])


def _why_not_cut(c, a: int, b: int, at: float, reach: float) -> dict:
    """Why ``vocal._split_on_valleys`` put no cut near ``at`` seconds in the span ``[a, b)`` (as
    ``clean`` handed it over): the level dip nearest it within ``reach`` seconds, what was measured
    there, and the first test it failed (``reason``).  The function is replayed test by test."""
    from app.pipeline import vocal

    hop = float(c.times[1] - c.times[0])
    min_frames = max(int(round(vocal.MIN_NOTE_SEC / hop)), 2)
    window = c.rms_fast[a:b]
    if window.size < 2 * min_frames + 1:
        return {"reason": "span_too_short", "frames": b - a}
    valleys = vocal._valleys(window)
    typical = vocal._typical_valley(valleys)
    near = [(abs(float(c.times[a + k]) - at), k, ratio) for k, ratio in valleys
            if abs(float(c.times[a + k]) - at) <= reach]
    if not near:
        return {"reason": "no_dip", "frames": b - a}
    _d, mine, ratio = min(near)
    w = vocal.VALLEY_WIDTH_FRAMES
    flux = vocal._attack_flux(c, a + mine, a, b)
    dip = float(np.min(c.voiced_prob[max(a, a + mine - w): min(b, a + mine + w + 1)], initial=1.0))
    sides = np.concatenate((c.voiced_prob[max(a, a + mine - 4 * w): max(a, a + mine - w - 1)],
                            c.voiced_prob[min(b, a + mine + w + 2): min(b, a + mine + 4 * w + 1)]))
    out = {"ratio": ratio, "typical": typical, "flux": flux, "voicing_dip": dip,
           "voicing_sides": float(np.median(sides)) if sides.size else float("nan"),
           "clear": vocal._clear_attack(c, a + mine, a, b), "frames": b - a, "from_start": mine,
           "from_end": (b - a) - mine, "valleys": len(valleys)}
    cuts: list[int] = []
    last = 0
    for k, r in valleys:
        clear = vocal._clear_attack(c, a + k, a, b)
        strong = vocal._attack_flux(c, a + k, a, b) >= vocal.ONSET_CUE_STRONG_FLUX
        reason = ""
        if k < min_frames or k > window.size - min_frames:
            reason = "near_the_edge"
        elif r > vocal.TREMOLO_REL * typical and not clear:
            reason = "ripple_guard"
        elif not vocal._is_restrike(r, typical, strong, clear):
            reason = "dip_too_shallow"
        elif not vocal._onset_cue(c, a + k, a, b):
            reason = "no_attack"
        elif k - last < min_frames:
            reason = "too_near_the_last_cut"
        else:
            cuts.append(k)
            last = k
        if k == mine and reason:
            out["reason"] = reason
            return out
    bounds = [0, *cuts, window.size]
    parts = [(a + lo, a + hi) for lo, hi in zip(bounds, bounds[1:]) if hi - lo >= min_frames]
    pitch, _ = vocal._span_pitch(c, a, b)
    # A song's cut stands when the parts either side of it are at the span's pitch.
    kept = [parts[0]]
    for lo, hi in parts[1:]:
        if any(abs(vocal._span_pitch(c, x, y)[0] - pitch) > vocal.DELTA_SEMITONES for x, y in (kept[-1], (lo, hi))):
            kept[-1] = (kept[-1][0], hi)
        else:
            kept.append((lo, hi))
    if len(parts) < 2:
        out["reason"] = "part_too_short"
    elif a + mine not in {lo for lo, _hi in kept[1:]}:
        out["reason"] = "pitch_veto"  # a part beside the cut is off the span's pitch
    else:
        out["reason"] = "cut_but_lost_after"  # cut here; a part was dropped or joined on the way out of clean
    return out


def repeats(trace: dict) -> list[dict]:
    """One row per repeat of the song: where it stands at each stage and, merged by the segmenter,
    why (``_why_not_cut``)."""
    ref = trace["ref"]
    rows = []
    c = _contour(trace) if trace["contour"] is not None else None
    stages = trace["stages"]
    slots = trace["slots"]
    for first, second in zip(ref, ref[1:]):
        if first["pitch"] != second["pitch"]:
            continue
        row = {"song": trace["name"], "pitch": first["pitch"], "at": second["on"], "art": second["art"],
               "group": second["group"], "ioi": second["on"] - first["on"], "gap": second["on"] - first["off"],
               "ioi_sixteenths": (second["on"] - first["on"]) * trace["ref_tempo"] / 15.0,
               "second_len": second["off"] - second["on"]}
        for name in ("clean", "scoops", "ghosts", "octaves"):
            if name in stages:
                row[name] = _outcome(stages[name], first, second)
        # The voice engine's notes are on the audio's own clock; from there a note is followed by
        # identity through the quantizer (the sheet's clock is the rounded tempo's, and a sixteenth
        # is too short to be found again on it).
        row["engine"] = row["final"] = _outcome(trace["notes"], first, second)
        row["lost_at"] = ""
        followed = slots is not None and len(slots["before"]) == len(trace["notes"])
        if not followed:
            row["final"] = _outcome(trace["final"], first, second)  # read off the mixture: the sheet as it is
        if row.get("clean") == "merged":
            row["lost_at"] = "segmenter"
            if c is not None:
                k = int(np.searchsorted(c.times, second["on"]))
                joined = [(a, b) for a, b in trace["spans"]["joined"] if a <= k < b]
                if joined:
                    row["why"] = _why_not_cut(c, *joined[0], second["on"], min(0.1, 0.5 * row["ioi"]))
        elif row["engine"] == "merged":
            row["lost_at"] = "song_steps"
        elif row["engine"] == "kept" and followed:
            i = _covering(trace["notes"], first["on"], first["off"])
            j = _covering(trace["notes"], second["on"], second["off"])
            row["same_slot"] = slots["before"][i][1] == slots["before"][j][1]
            row["grid_step"] = slots["step"]
            if not (slots["alive"][i] and slots["alive"][j]):
                row["lost_at"] = "slot"
                row["final"] = "merged"
        elif row["final"] == "merged":
            row["lost_at"] = "unfollowed"
        rows.append(row)
    return rows


def summary(rows: list[dict]) -> dict:
    total = len(rows)
    final = Counter(r["final"] for r in rows)
    lost = Counter(r["lost_at"] for r in rows if r["final"] == "merged")
    why = Counter(r["why"]["reason"] for r in rows if r["final"] == "merged" and "why" in r)
    return {"repeats": total, "kept": final["kept"], "merged": final["merged"], "missing": final["missing"],
            "merged_share": round(final["merged"] / total, 4) if total else 0.0,
            "lost_at": dict(lost.most_common()), "segmenter_why": dict(why.most_common())}


def run(cases: tuple[ss.SongCase, ...], data: Path, stem: str, jobs: int) -> list[dict]:
    for case in cases:
        ss.ensure_stems(data, case, stem)
    work = [(case, data, stem) for case in cases]
    if jobs <= 1:
        return [trace_case(w) for w in work]
    from concurrent.futures import ProcessPoolExecutor

    with ProcessPoolExecutor(max_workers=jobs) as pool:
        return list(pool.map(trace_case, work, chunksize=1))


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.split("\n", 1)[0])
    parser.add_argument("--set", default="afro", choices=("afro", "hymns", "csd"), dest="song_set")
    parser.add_argument("--split", default="", choices=("", "dev", "test"))
    parser.add_argument("--filter", default="", metavar="SUBSTR")
    parser.add_argument("--stem", default="auto", choices=("auto", "mdx", "sim"))
    parser.add_argument("--jobs", type=int, default=1)
    parser.add_argument("--data", type=Path, default=None)
    parser.add_argument("--dump", type=Path, default=None, help="keep each song's trace (a pickle) in this folder")
    parser.add_argument("--json", type=Path, default=None, help="write the rows and the summary here")
    args = parser.parse_args(argv)
    data = args.data or ss.DEFAULT_DATA
    cases = ss.select(args.split, args.filter, sets=(args.song_set,), data=data)
    if not cases:
        parser.error("no song case matches")
    traces = run(cases, data, args.stem, max(1, args.jobs))
    rows: list[dict] = []
    for t in traces:
        if not t["ok"]:
            print(f"FAILED {t['name']}: {t['error']}")
            continue
        if args.dump is not None:
            args.dump.mkdir(parents=True, exist_ok=True)
            (args.dump / f"{t['name']}.pkl").write_bytes(pickle.dumps(t))
        mine = repeats(t)
        rows += mine
        s = summary(mine)
        print(f"{t['name']:<34} read={t['read']:<4} f1={t['metrics']['notes.f1']:.3f} repeats={s['repeats']:>3} "
              f"merged={s['merged']:>3} missing={s['missing']:>2} {s['lost_at']}")
    total = summary(rows)
    print()
    print(f"repeats {total['repeats']}: kept {total['kept']}, merged {total['merged']} "
          f"({100 * total['merged_share']:.1f}%), missing {total['missing']}")
    print(f"merged, by the stage that lost them: {total['lost_at']}")
    print(f"merged by the segmenter, by the test that refused the cut: {total['segmenter_why']}")
    by_art: dict[str, Counter] = {}
    for r in rows:
        by_art.setdefault(r["art"], Counter())[r["final"]] += 1
    print("by how the note was struck: " + ", ".join(
        f"{art} {n['merged']}/{sum(n.values())}" for art, n in sorted(by_art.items())))
    if args.json is not None:
        args.json.write_text(json.dumps({"summary": total, "rows": rows}, indent=1, default=float) + "\n",
                             encoding="utf-8")
    return 0


if __name__ == "__main__":  # pragma: no cover
    raise SystemExit(main())
