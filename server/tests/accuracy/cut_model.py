"""Fit the song path's cut model: which level dips inside a sung span are re-struck notes.

    python -m tests.accuracy.repeats --set csd --split dev --stem mdx --dump DIR/csd-dev   # traces first
    python -m tests.accuracy.cut_model --train DIR/csd-dev DIR/afro-dev DIR/hymns-dev \\
        --eval DIR/csd-test DIR/afro-test DIR/hymns-test --threshold 0.7 --write

Every span ``vocal._split_on_valleys`` was handed on a song's stem (the trace's ``joined``) is replayed: each level
dip it would weigh, measured by ``vocal._cut_features`` exactly as the worker measures it, labelled from the reference
notes. A dip is a re-strike when a reference note starts within -60/+100 ms of it, and not one when no note starts
within -150/+200 ms; anything between is left out. A logistic regression (L2, iteratively reweighted least squares,
numpy only) is fitted on the dev halves and judged on the test halves, on the dips the rules do not already cut,
since the model only adds cuts. ``--write`` keeps the weights, the scaling and ``--threshold`` in
``app/data/cut_model.json``, which ``NF_SONG_CUT_MODEL=1`` reads. The end-to-end check is the song report with the
switch on and off (``report --songs``).
"""

from __future__ import annotations

import argparse
import json
import pickle
from pathlib import Path

import numpy as np

MODEL_PATH = Path(__file__).resolve().parents[2] / "app" / "data" / "cut_model.json"
HIT = (-0.06, 0.10)
MISS = (-0.15, 0.20)


def _contour(t: dict):
    from app.pipeline import vocal

    c = t["contour"]
    return vocal.Contour(times=c["times"], midi=c["midi"], voiced_prob=c["voiced_prob"], rms=c["rms"],
                         rms_fast=c["rms_fast"], stable=c["stable"], onset=c["onset"])


def dips(trace: dict) -> list[tuple[np.ndarray, int, bool]]:
    """(features, label 1/0, cut by the rules) per dip of the trace's spans; unlabelled dips left out."""
    from app.pipeline import vocal

    if trace.get("contour") is None:
        return []
    c = _contour(trace)
    onsets = np.array(sorted(r["on"] for r in trace["ref"]))
    hop = vocal._hop_sec(c)
    min_frames = max(int(round(vocal.MIN_NOTE_SEC / hop)), 2)
    out = []
    for a, b in dict.fromkeys(tuple(x) for x in trace["spans"]["joined"]):
        window = c.rms_fast[a:b]
        if window.size < 2 * min_frames + 1:
            continue
        valleys = vocal._valleys(window)
        typical = vocal._typical_valley(valleys)
        attacks = set(vocal._attacks(c, a, b))
        for k, ratio in valleys:
            if k < min_frames or k > window.size - min_frames:
                continue
            t = float(c.times[a + k])
            d = onsets - t
            if np.any((d >= HIT[0]) & (d <= HIT[1])):
                label = 1
            elif not np.any((d >= MISS[0]) & (d <= MISS[1])):
                label = 0
            else:
                continue
            strong = vocal._attack_flux(c, a + k, a, b) >= vocal.ONSET_CUE_STRONG_FLUX
            ruled = k in attacks or (vocal._is_restrike(ratio, typical, strong, vocal._clear_attack(c, a + k, a, b))
                                     and vocal._onset_cue(c, a + k, a, b))
            out.append((vocal._cut_features(c, a, b, k, ratio, typical, valleys), label, ruled))
    return out


def load(dirs: list[Path]) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    xs, ys, ruled, group = [], [], [], []
    for gi, d in enumerate(dirs):
        for f in sorted(d.glob("*.pkl")):
            for x, y, r in dips(pickle.loads(f.read_bytes())):
                xs.append(x), ys.append(y), ruled.append(r), group.append(gi)
    return np.array(xs), np.array(ys, dtype=float), np.array(ruled, dtype=bool), np.array(group)


def fit(x: np.ndarray, y: np.ndarray, l2: float = 1.0, iters: int = 50) -> tuple[np.ndarray, float]:
    """Logistic regression by IRLS with an L2 penalty on the weights (not the bias)."""
    n, k = x.shape
    a = np.hstack([np.ones((n, 1)), x])
    w = np.zeros(k + 1)
    pen = np.full(k + 1, l2)
    pen[0] = 0.0
    for _ in range(iters):
        p = 1.0 / (1.0 + np.exp(-(a @ w)))
        r = np.maximum(p * (1 - p), 1e-9)
        h = a.T @ (a * r[:, None]) + np.diag(pen)
        g = a.T @ (y - p) - pen * w
        step = np.linalg.solve(h, g)
        w += step
        if np.max(np.abs(step)) < 1e-8:
            break
    return w[1:], float(w[0])


def auc(score: np.ndarray, y: np.ndarray) -> float:
    pos, neg = score[y == 1], score[y == 0]
    if not pos.size or not neg.size:
        return float("nan")
    order = np.argsort(np.concatenate([pos, neg]))
    ranks = np.empty(order.size)
    ranks[order] = np.arange(1, order.size + 1)
    return float((ranks[: pos.size].sum() - pos.size * (pos.size + 1) / 2) / (pos.size * neg.size))


def main(argv: list[str] | None = None) -> int:
    from app.pipeline import vocal

    ap = argparse.ArgumentParser(description=__doc__.split("\n", 1)[0])
    ap.add_argument("--train", type=Path, nargs="+", required=True)
    ap.add_argument("--eval", type=Path, nargs="*", default=[])
    ap.add_argument("--l2", type=float, default=1.0)
    ap.add_argument("--threshold", type=float, default=0.7)
    ap.add_argument("--write", action="store_true")
    args = ap.parse_args(argv)

    x, y, ruled, _g = load(args.train)
    mean, scale = x.mean(0), np.maximum(x.std(0), 1e-6)
    w, b = fit((x - mean) / scale, y, args.l2)
    print(f"train: {len(y)} dips, {int(y.sum())} re-strikes, {int(ruled.sum())} cut by the rules "
          f"({int((ruled & (y == 1)).sum())} right)")
    for name, wi in sorted(zip(vocal.CUT_FEATURES, w), key=lambda t: -abs(t[1])):
        print(f"  {name:<14} {wi:+.3f}")

    def report(label: str, xs, ys, rs, groups, names):
        p = 1.0 / (1.0 + np.exp(-(b + ((xs - mean) / scale) @ w)))
        print(f"{label}: AUC all {auc(p, ys):.3f}, on dips the rules leave {auc(p[~rs], ys[~rs]):.3f}")
        for th in (0.5, 0.6, 0.7, 0.8, 0.9):
            add = (~rs) & (p >= th)
            tp, fp = int((add & (ys == 1)).sum()), int((add & (ys == 0)).sum())
            missed = int(((~rs) & (ys == 1)).sum())
            per = "  ".join(f"{nm}: +{int((add & (ys == 1) & (groups == gi)).sum())}/-{int((add & (ys == 0) & (groups == gi)).sum())}"
                            for gi, nm in enumerate(names))
            print(f"  >= {th:.1f}: adds {tp} right cuts of {missed} the rules miss, {fp} wrong   [{per}]")

    report("dev", x, y, ruled, _g, [d.name for d in args.train])
    if args.eval:
        xe, ye, re_, ge = load(args.eval)
        report("test", xe, ye, re_, ge, [d.name for d in args.eval])
    if args.write:
        MODEL_PATH.write_text(json.dumps({
            "features": list(vocal.CUT_FEATURES), "mean": mean.round(6).tolist(), "scale": scale.round(6).tolist(),
            "weights": w.round(6).tolist(), "bias": round(b, 6), "threshold": args.threshold,
            "trained_on": [d.name for d in args.train],
        }, indent=1) + "\n", encoding="utf-8")
        print(f"wrote {MODEL_PATH}")
    return 0


if __name__ == "__main__":  # pragma: no cover
    raise SystemExit(main())
