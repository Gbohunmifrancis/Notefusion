"""Listen from anywhere bench: songs as a phone's microphone hears them off a loudspeaker.

    python -m tests.accuracy.listen_takes --split dev                 # every way of hearing, the dev half
    python -m tests.accuracy.listen_takes --ways clean phone --limit 8
    python -m tests.accuracy.listen_takes --split test --write-baseline

A Listen take (mobile ``modules/notefusion-listen``) is not an upload of the song: it is the song played by a loudspeaker
and caught by the phone's microphone, written as 22.05 kHz mono AAC at 128 kbps (32 on data saver) and sent as a melody
take.  The queue hears its band and isolates the voice (``queue._run``), so what the engine is given is the separation
model's stem of a recording that has lost its bass to a small speaker, gained a room and some noise, and been through
a lossy codec.  The studio-song bench (``report --songs``) gives the model the clean mix; this one gives it the take.

The songs are the Children's Song Dataset's real takes under a rendered band (``studio_songs``, the ``csd`` set: one
studio singer, every note annotated), each heard four ways (``WAYS``):

  clean   the mix itself, as an upload has it: the control
  phone   the same phone's own loudspeaker, a hand's width from its microphone (the floating button over another app):
          no bass under ~450 Hz, a peak near 3 kHz, the speaker driven into soft clipping, a little room, 128 kbps
  room    another device's speaker a metre or two away: bass from ~160 Hz, a living room's reverb (RT60 0.5 s) and its
          noise 22 dB under the music, 128 kbps
  saver   ``phone`` at data saver's 32 kbps
  mid     ``phone`` begun part-way through the song and stopped a minute later, as a take is: the button is tapped
          while the song is already playing, on no bar line, and a free take ends at a minute (``window``)

Each take then goes the way ``queue._run`` sends it (``read_take``): the accompaniment check, the separation, the voice
check, the stem read with the beat from the take and the chords from the instrumental, the mixture when the stem has
too few notes; the normal lane, as the Listen tile is everyone's.  Scored as the song bench scores
(``studio_songs.score``).  Baseline ``listen_baseline.json``; nothing here is in pytest (every case is a separation).
"""

from __future__ import annotations

import argparse
import json
import shutil
import subprocess
import time
from pathlib import Path

import numpy as np

from tests.accuracy import studio_songs as ss

SR = 44_100
WAYS = ("clean", "phone", "room", "saver", "mid")
MID_SECONDS = 60.0
BASELINE = Path(__file__).with_name("listen_baseline.json")
COLUMNS = ("notes.f1", "key.doh", "solfa.read_error_rate", "seq.syllable_error_rate", "tempo.level_right",
           "meter.exact", "bars.in_right_bar")


# ── The loudspeaker, the room and the microphone ─────────────────────────────


def _butter(x: np.ndarray, kind: str, hz, order: int = 2) -> np.ndarray:
    from scipy.signal import butter, sosfilt

    return sosfilt(butter(order, hz, btype=kind, fs=SR, output="sos"), x)


def _peak(x: np.ndarray, hz: float, gain_db: float, q: float = 1.2) -> np.ndarray:
    """A resonance: the band around ``hz`` added back ``gain_db`` up."""
    band = _butter(x, "bandpass", (hz / (1 + 0.5 / q), hz * (1 + 0.5 / q)), order=1)
    return x + band * (10 ** (gain_db / 20.0) - 1.0)


def _room(x: np.ndarray, rt60: float, wet_db: float, seed: int) -> np.ndarray:
    """A small room: exponentially decaying noise as the impulse response, ``wet_db`` against the direct sound."""
    from scipy.signal import fftconvolve

    rng = np.random.default_rng(seed)
    n = int(rt60 * SR)
    ir = rng.standard_normal(n) * np.exp(-6.9 * np.arange(n) / n)
    ir[: int(0.004 * SR)] = 0.0  # the first reflection comes after the direct sound
    ir /= np.sqrt(np.sum(ir**2))
    wet = fftconvolve(x, ir)[: len(x)]
    return x + wet * 10 ** (wet_db / 20.0)


def _noise(x: np.ndarray, snr_db: float, seed: int) -> np.ndarray:
    """Room tone: pink-ish noise and a little mains hum, ``snr_db`` under the music's level."""
    rng = np.random.default_rng(seed)
    white = rng.standard_normal(len(x))
    tone = _butter(white, "lowpass", 1200.0, order=1) + 0.25 * white
    t = np.arange(len(x)) / SR
    tone = tone / np.sqrt(np.mean(tone**2)) + 0.3 * np.sin(2 * np.pi * 50.0 * t)
    level = np.sqrt(np.mean(x**2)) * 10 ** (-snr_db / 20.0)
    return x + tone / np.sqrt(np.mean(tone**2)) * level


def heard(mix: np.ndarray, way: str, seed: int) -> np.ndarray:
    """``mix`` (mono, 44.1 kHz) as the microphone has it, before the codec."""
    x = np.asarray(mix, dtype=np.float64)
    x = x / max(1e-9, float(np.max(np.abs(x))))
    if way == "clean":
        return x
    if way in ("phone", "saver", "mid"):
        x = _butter(x, "highpass", 450.0, order=2)        # a phone's speaker has no bass
        x = _peak(x, 3000.0, 6.0)                         # ...and a resonance where it is loudest
        x = np.tanh(2.2 * x) / np.tanh(2.2)               # turned up, it clips softly
        x = _room(x, 0.25, -14.0, seed)                   # the hand, the table, the wall
        x = _noise(x, 34.0, seed + 1)
    elif way == "room":
        x = _butter(x, "highpass", 160.0, order=2)        # a laptop or a small Bluetooth speaker
        x = _peak(x, 2200.0, 3.0)
        x = _room(x, 0.5, -4.0, seed)                     # a metre or two away: as much room as speaker
        x = _noise(x, 22.0, seed + 1)
    else:
        raise ValueError(way)
    x = _butter(x, "highpass", 110.0, order=1)            # the microphone's own high-pass
    x = _butter(x, "lowpass", 9000.0, order=2)
    return 0.7 * x / max(1e-9, float(np.max(np.abs(x))))


def window(case: ss.SongCase, way: str) -> tuple[float, float] | None:
    """Where a ``mid`` take starts and how long it runs, in the song's seconds; None for a whole-song take.  It
    starts 25-40% of the way in (drawn from the song's name), wherever that falls in a bar or a note."""
    if way != "mid":
        return None
    end = case.ref[-1][2]
    start = end * (0.25 + 0.15 * (ss._h(case.name, "mid") % 1000) / 1000.0)
    return round(start, 3), min(MID_SECONDS, end + 1.0 - start)


def windowed(case: ss.SongCase, way: str) -> ss.SongCase:
    """``case`` as the take holds it: the notes that start inside the window, on the take's clock."""
    from dataclasses import replace

    span = window(case, way)
    if span is None:
        return case
    start, seconds = span
    keep = [i for i, n in enumerate(case.ref) if n[1] >= start + 0.05 and n[1] < start + seconds - 0.1]
    first = case.ref[0][3]
    ref = tuple((p, on - start, off - start, beat, written) for p, on, off, beat, written in (case.ref[i] for i in keep))
    return replace(case, ref=ref, written=tuple(case.written[i] for i in keep),
                   bar_offset=(case.bar_offset + ref[0][3] - first) % case.bpb)


def take_path(data: Path, case: ss.SongCase, way: str) -> Path:
    return ss.case_dir(data, case) / f"listen-{way}.m4a"


def ensure_take(data: Path, case: ss.SongCase, way: str) -> Path:
    """The take as the phone sends it: 22.05 kHz mono AAC, 128 kbps (32 on data saver)."""
    import soundfile as sf

    out = take_path(data, case, way)
    if out.exists():
        return out
    out.parent.mkdir(parents=True, exist_ok=True)
    source = out.parent / "listen-source.wav"
    if not source.exists():
        # The mix as rendered, before the song bench keeps only the transcriber's rate of it.
        mix = ss.render(case, data).mix
        sf.write(source, np.asarray(mix.mean(axis=0) if mix.ndim == 2 else mix, dtype=np.float32), SR,
                 subtype="PCM_16")
    mix, _ = sf.read(source, dtype="float64")
    wav = out.with_suffix(".wav")
    take = heard(mix, way, seed=ss._h(case.name, way) % 2**31)
    span = window(case, way)
    if span is not None:
        take = take[int(span[0] * SR): int((span[0] + span[1]) * SR)]
    sf.write(wav, take.astype(np.float32), SR, subtype="PCM_16")
    rate = "32k" if way == "saver" else "128k"
    subprocess.run([shutil.which("ffmpeg") or "ffmpeg", "-v", "error", "-y", "-i", str(wav), "-ar", "22050", "-ac", "1",
                    "-c:a", "aac", "-b:a", rate, str(out)], check=True)
    wav.unlink()
    return out


# ── The way the queue reads it ───────────────────────────────────────────────


def read_take(take: Path, work: Path, fast: bool = False, song_start: bool = True) -> tuple[object, dict]:
    """``queue._run`` on a melody take with ``no_voice_as_chords``.  Returns (result, what happened on the way)."""
    from app.jobs.queue import _stem_min_notes
    from app.pipeline import separate
    from app.pipeline.transcriber import LowConfidenceError, transcribe

    trail: dict = {}
    peaks = separate.accompaniment(take)
    trail["peaks"] = round(float(peaks), 2)
    if peaks < separate.ACCOMPANIMENT_UNSURE_PEAKS:
        trail["read"] = "solo"
        return transcribe(take, mode="melody", fast=fast, audio_preview=False), trail

    work.mkdir(parents=True, exist_ok=True)
    vocals, backing = work / "vocals.wav", work / "backing.wav"
    if not backing.exists():
        separate.separate_file(take, vocals, backing_path=backing)
    if peaks < separate.ACCOMPANIMENT_MIN_PEAKS:
        # Too near the line to call: what is left in the backing says whether a band played.
        trail["backing_db"] = round(float(separate.backing_share_db(vocals, backing)), 1)
        if trail["backing_db"] < separate.BAND_MIN_BACKING_DB:
            trail["read"] = "solo"
            return transcribe(take, mode="melody", fast=fast, audio_preview=False), trail
    share = separate.voice_share_db(vocals, backing)
    trail["share_db"] = round(float(share), 1)

    def read(path: Path, stem: bool, mode: str = "melody"):
        return transcribe(path, mode=mode, fast=fast and stem, tempo_source=take if stem else None,
                          audio_preview=False, song_start=song_start,
                          chord_source=(backing if stem else take) if mode == "melody" else None)

    if share < separate.VOICE_MIN_SHARE_DB:
        trail["read"] = "chords"
        return read(take, False, "chords"), trail
    try:
        result = read(vocals, True)
    except LowConfidenceError:
        result = None
    found = 0 if result is None else len(result.notes)
    trail["stem_notes"] = found
    if result is None or found < _stem_min_notes(take):
        try:
            mixture = read(take, False, "chords")
        except LowConfidenceError:
            if result is None:
                raise
            mixture = None
        if mixture is not None and (result is None or len(mixture.notes) > found):
            trail["read"] = "mix"
            return mixture, trail
    trail["read"] = "stem"
    return result, trail


def run_case(args: tuple[ss.SongCase, Path, str, bool]) -> dict:
    case, data, way, fast = args
    started = time.time()
    row: dict = {"name": case.name, "way": way, "split": case.tags[1], "ref_key": case.key,
                 "ref_tempo": case.tempo_bpm, "n_ref": len(ss.reference(case))}
    try:
        take = ensure_take(data, case, way)
        result, trail = read_take(take, ss.case_dir(data, case) / f"listen-{way}", fast=fast)
        row.update(trail)
        case = windowed(case, way)
        row["n_ref"] = len(ss.reference(case))
        row.update(ok=True, est_key=result.key, est_tempo=result.tempo, est_time=result.time_signature,
                   n_est=len(result.notes), key_confidence=round(float(result.key_confidence), 2),
                   metrics={k: (float(v) if isinstance(v, (int, float, bool, np.floating, np.bool_)) else v)
                            for k, v in ss.score(case, result).items()})
    except Exception as exc:  # noqa: BLE001 - a failed take is a datum
        row.update(ok=False, error=f"{type(exc).__name__}: {exc}", metrics={})
    row["seconds"] = round(time.time() - started, 1)
    return row


def means(rows: list[dict]) -> dict[str, dict[str, float]]:
    out: dict[str, dict[str, float]] = {}
    for way in WAYS:
        mine = [r for r in rows if r["way"] == way]
        if not mine:
            continue
        ok = [r for r in mine if r.get("ok")]
        cell = {"songs": len(mine), "failed": len(mine) - len(ok)}
        for col in COLUMNS:
            vals = [float(r["metrics"][col]) for r in ok if col in r["metrics"]]
            # A take that failed gave the user no sheet: it counts as the worst score, not as absent.
            worst = 1.0 if col.endswith("error_rate") else 0.0
            vals += [worst] * (len(mine) - len(ok))
            cell[col] = round(float(np.mean(vals)), 3) if vals else float("nan")
        for read in ("stem", "mix", "chords", "solo"):
            cell[f"read.{read}"] = sum(1 for r in ok if r.get("read") == read)
        out[way] = cell
    return out


def table(summary: dict[str, dict[str, float]]) -> str:
    short = {"notes.f1": "notes.f1", "key.doh": "doh", "solfa.read_error_rate": "read_err",
             "seq.syllable_error_rate": "syl_err", "tempo.level_right": "level", "meter.exact": "meter",
             "bars.in_right_bar": "in_bar"}
    head = f"{'way':<7}{'songs':>6}{'fail':>5}" + "".join(f"{short[c]:>10}" for c in COLUMNS) + "   stem/mix/chords/solo"
    lines = [head]
    for way, cell in summary.items():
        lines.append(f"{way:<7}{cell['songs']:>6}{cell['failed']:>5}" + "".join(f"{cell[c]:>10.3f}" for c in COLUMNS)
                     + f"   {cell['read.stem']}/{cell['read.mix']}/{cell['read.chords']}/{cell['read.solo']}")
    return "\n".join(lines)


def main(argv: list[str] | None = None) -> int:
    p = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    p.add_argument("--data", type=Path, default=ss.DEFAULT_DATA)
    p.add_argument("--split", choices=("dev", "test", ""), default="")
    p.add_argument("--ways", nargs="+", choices=WAYS, default=list(WAYS))
    p.add_argument("--limit", type=int, default=0)
    p.add_argument("--filter", default="")
    p.add_argument("--lane", choices=("normal", "pro"), default="normal")
    p.add_argument("--jobs", type=int, default=1)
    p.add_argument("--out", type=Path)
    p.add_argument("--write-baseline", action="store_true")
    args = p.parse_args(argv)

    cases = [c for c in ss.csd_cases(args.data) if (not args.split or c.tags[1] == args.split)
             and args.filter in c.name]
    if args.limit:
        cases = cases[: args.limit]
    work = [(case, args.data, way, args.lane == "pro") for case in cases for way in args.ways]
    # Renders, takes and separations first, one at a time (the model takes every core).
    for case, data, way, _ in work:
        take = ensure_take(data, case, way)
        from app.pipeline import separate

        folder = ss.case_dir(data, case) / f"listen-{way}"
        if separate.accompaniment(take) >= separate.ACCOMPANIMENT_MIN_PEAKS and not (folder / "backing.wav").exists():
            folder.mkdir(parents=True, exist_ok=True)
            started = time.time()
            separate.separate_file(take, folder / "vocals.wav", backing_path=folder / "backing.wav")
            print(f"separated {case.name} [{way}] in {time.time() - started:.0f}s", flush=True)
    if args.jobs > 1:
        from concurrent.futures import ProcessPoolExecutor

        with ProcessPoolExecutor(max_workers=args.jobs) as pool:
            rows = list(pool.map(run_case, work, chunksize=1))
    else:
        rows = [run_case(w) for w in work]
    summary = means(rows)
    print(table(summary))
    if args.out:
        args.out.write_text(json.dumps({"summary": summary, "rows": rows}, indent=1))
    if args.write_baseline:
        BASELINE.write_text(json.dumps({"lane": args.lane, "split": args.split or "all", "summary": summary}, indent=1)
                            + "\n")
    return 0


if __name__ == "__main__":  # pragma: no cover
    raise SystemExit(main())
