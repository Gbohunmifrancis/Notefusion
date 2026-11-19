"""Trains the line reader of NoteFusion's own Tonic Solfa page reader and exports it for the worker.

A small CRNN: a convolutional stack reads the line image (``synth.HEIGHT`` high) into one column every 4 pixels, two
bidirectional LSTM layers read the columns in order, and CTC turns them into text in ``synth.ALPHABET``. Trained on
CPU (PyTorch, kept out of the worker's image) on lines from ``synth``; the worker runs the ONNX export with
onnxruntime (``app/pipeline/solfa_page.py``).

    python -m tools.solfa_ocr.train --steps 30000 --out app/data/solfa_ocr
"""

from __future__ import annotations

import argparse
import json
import math
import multiprocessing as mp
import random
import time
from pathlib import Path

import numpy as np

from tools.solfa_ocr import synth

MAX_WIDTH = 1600


def _make(args: tuple[int, int]) -> list[tuple[np.ndarray, str]]:
    seed, count = args
    rng = random.Random(seed)
    np.random.seed(seed % (1 << 31))
    out = []
    while len(out) < count:
        img, text = synth.sample(rng)
        if img.shape[1] <= MAX_WIDTH and len(text) * 1.5 <= img.shape[1] // 4:
            out.append((img, text))
    return out


def make_lines(count: int, seed: int, workers: int) -> list[tuple[np.ndarray, str]]:
    chunk = 500
    jobs = [(seed * 1_000_003 + i, min(chunk, count - i * chunk)) for i in range(math.ceil(count / chunk))]
    with mp.get_context("fork").Pool(workers) as pool:
        lines = [x for part in pool.imap_unordered(_make, jobs) for x in part]
    return lines


def stream(seed: int, batch_size: int):
    """Endless batches of fresh lines (each seen once), made in a worker process: lines of like width together."""
    import torch

    class Lines(torch.utils.data.IterableDataset):
        def __iter__(self):
            rng = random.Random(seed)
            while True:
                pool = _make((rng.randrange(1 << 40), batch_size * 8))
                order = sorted(range(len(pool)), key=lambda i: pool[i][0].shape[1])
                groups = [order[i : i + batch_size] for i in range(0, len(order), batch_size)]
                rng.shuffle(groups)
                for g in groups:
                    yield collate(pool, g)

    return iter(torch.utils.data.DataLoader(Lines(), batch_size=None, num_workers=1, prefetch_factor=6,
                                            persistent_workers=True))


def build_model(classes: int):
    import torch.nn as nn

    def block(cin, cout, pool):
        return [nn.Conv2d(cin, cout, 3, padding=1, bias=False), nn.BatchNorm2d(cout), nn.ReLU(inplace=True)] + (
            [nn.MaxPool2d(pool)] if pool else []
        )

    class CRNN(nn.Module):
        def __init__(self):
            super().__init__()
            self.cnn = nn.Sequential(
                *block(1, 16, (2, 2)),  # 24 x W/2
                *block(16, 48, (2, 2)),  # 12 x W/4
                *block(48, 64, None),
                *block(64, 64, (2, 1)),  # 6
                *block(64, 96, None),
                *block(96, 96, (2, 1)),  # 3
                nn.Conv2d(96, 160, (3, 1), bias=False),  # 1
                nn.BatchNorm2d(160),
                nn.ReLU(inplace=True),
            )
            self.rnn = nn.LSTM(160, 128, num_layers=2, bidirectional=True, batch_first=True, dropout=0.1)
            self.out = nn.Linear(256, classes)

        def forward(self, x):  # x: (B, 1, 48, W), ink 1 on paper 0
            f = self.cnn(x).squeeze(2).permute(0, 2, 1)  # (B, W/4, 160)
            f, _ = self.rnn(f)
            return self.out(f).log_softmax(-1)  # (B, T, C)

    return CRNN()


def to_input(gray: np.ndarray) -> np.ndarray:
    """A line image as the model reads it: ink 1, paper 0, each line stretched to its own darkest and lightest."""
    g = gray.astype(np.float32)
    lo, hi = np.percentile(g, 2), np.percentile(g, 98)
    return np.clip((hi - g) / max(hi - lo, 16.0), 0.0, 1.0)


def encode(text: str) -> list[int]:
    return [synth.ALPHABET.index(c) + 1 for c in text]


def decode(ids) -> str:
    out, prev = [], 0
    for i in ids:
        if i != prev and i != 0:
            out.append(synth.ALPHABET[i - 1])
        prev = i
    return "".join(out)


def cer(pred: str, truth: str) -> float:
    a, b = pred, truth
    prev = list(range(len(b) + 1))
    for i, ca in enumerate(a, 1):
        cur = [i] + [0] * len(b)
        for j, cb in enumerate(b, 1):
            cur[j] = min(prev[j] + 1, cur[j - 1] + 1, prev[j - 1] + (ca != cb))
        prev = cur
    return prev[-1] / max(1, len(b))


def batches(lines, batch_size: int, rng: random.Random):
    """Batches of lines of like width (less padding), in random order."""
    order = sorted(range(len(lines)), key=lambda i: lines[i][0].shape[1] + rng.random() * 40)
    groups = [order[i : i + batch_size] for i in range(0, len(order), batch_size)]
    rng.shuffle(groups)
    return groups


def collate(lines, idx):
    import torch

    width = max(lines[i][0].shape[1] for i in idx)
    width = (width + 3) // 4 * 4
    x = np.zeros((len(idx), 1, synth.HEIGHT, width), np.float32)
    targets, lengths, texts = [], [], []
    for k, i in enumerate(idx):
        img, text = lines[i]
        x[k, 0, :, : img.shape[1]] = to_input(img)
        ids = encode(text)
        targets += ids
        lengths.append(len(ids))
        texts.append(text)
    return torch.from_numpy(x), torch.tensor(targets), torch.tensor(lengths), texts


def evaluate(model, lines, batch_size=32) -> float:
    import torch

    model.eval()
    total, n = 0.0, 0
    with torch.no_grad():
        for start in range(0, len(lines), batch_size):
            idx = list(range(start, min(len(lines), start + batch_size)))
            x, _, _, texts = collate(lines, idx)
            ids = model(x).argmax(-1).numpy()
            for row, text in zip(ids, texts):
                total += cer(decode(row), text)
                n += 1
    model.train()
    return total / max(1, n)


def export(model, out: Path) -> None:
    import torch

    out.mkdir(parents=True, exist_ok=True)
    model.eval()
    dummy = torch.zeros(1, 1, synth.HEIGHT, 400)
    torch.onnx.export(
        model, dummy, out / "line_reader.onnx", input_names=["image"], output_names=["log_probs"],
        dynamic_axes={"image": {0: "batch", 3: "width"}, "log_probs": {0: "batch", 1: "steps"}}, opset_version=17,
        dynamo=False,
    )
    (out / "alphabet.json").write_text(
        json.dumps({"alphabet": synth.ALPHABET, "height": synth.HEIGHT, "stride": 4}, ensure_ascii=False),
        encoding="utf-8",
    )


def main(argv: list[str] | None = None) -> int:
    import torch

    ap = argparse.ArgumentParser()
    ap.add_argument("--val", type=int, default=2_000)
    ap.add_argument("--steps", type=int, default=30_000)
    ap.add_argument("--batch", type=int, default=32)
    ap.add_argument("--lr", type=float, default=2e-3)
    ap.add_argument("--workers", type=int, default=3)
    ap.add_argument("--seed", type=int, default=7)
    ap.add_argument("--resume", type=Path, help="start from these weights (a fine-tune)")
    ap.add_argument("--every", type=int, default=500, help="steps between saves of the run's state")
    ap.add_argument("--out", type=Path, required=True)
    args = ap.parse_args(argv)

    torch.set_num_threads(args.workers)
    torch.manual_seed(args.seed)
    val = make_lines(args.val, args.seed + 1, args.workers)
    model = build_model(len(synth.ALPHABET) + 1)
    if args.resume:
        model.load_state_dict(torch.load(args.resume))
    opt = torch.optim.AdamW(model.parameters(), lr=args.lr, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.OneCycleLR(opt, max_lr=args.lr, total_steps=args.steps, pct_start=0.05)
    ctc = torch.nn.CTCLoss(blank=0, zero_infinity=True)
    step, best, t0 = 0, 1.0, time.time()
    args.out.mkdir(parents=True, exist_ok=True)
    # A run stopped part way (the machine restarted) carries on where its last saved state left it.
    state_path = args.out / "state.pt"
    if state_path.exists():
        state = torch.load(state_path)
        model.load_state_dict(state["model"])
        opt.load_state_dict(state["opt"])
        sched.load_state_dict(state["sched"])
        step, best = state["step"], state["best"]
        print(f"carrying on from step {step} (best character error {best:.4f})", flush=True)
    lines = stream(args.seed + step, args.batch)
    while step < args.steps:
        x, targets, lengths, _ = next(lines)
        logp = model(x)
        steps_len = torch.full((x.shape[0],), logp.shape[1], dtype=torch.long)
        loss = ctc(logp.permute(1, 0, 2), targets, steps_len, lengths)
        opt.zero_grad()
        loss.backward()
        torch.nn.utils.clip_grad_norm_(model.parameters(), 5.0)
        opt.step()
        sched.step()
        step += 1
        if step % 200 == 0:
            print(f"step {step} loss {loss.item():.3f} lr {sched.get_last_lr()[0]:.2e} {time.time() - t0:.0f}s", flush=True)
        if step % 2000 == 0 or step == args.steps:
            err = evaluate(model, val)
            print(f"step {step} character error {err:.4f}", flush=True)
            torch.save(model.state_dict(), args.out / "last.pt")
            if err < best:
                best = err
                torch.save(model.state_dict(), args.out / "best.pt")
        if step % args.every == 0 or step == args.steps:
            torch.save({"model": model.state_dict(), "opt": opt.state_dict(), "sched": sched.state_dict(),
                        "step": step, "best": best}, args.out / "state.tmp")
            (args.out / "state.tmp").replace(state_path)
    model.load_state_dict(torch.load(args.out / "best.pt"))
    export(model, args.out)
    print(f"best character error {best:.4f}; exported to {args.out}", flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
