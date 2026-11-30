"""Settings the API tunes from what users correct (``EngineTuning`` in the C# API), carried per job.

The API sends a job's ``tuning`` as JSON with the submit (``POST /v1/transcribe`` and ``…/link``); the queue runs the
job inside :func:`applied`, and the pipeline reads a setting with :func:`value`, falling back to its own constant.
Only the names in :data:`LIMITS` are taken, each clamped to its range, so a bad or hostile value can move the engine
only as far as the tests allow. Nothing set (no tuning sent, a recovered job from before it) is the constants as
they are.
"""

from __future__ import annotations

import contextvars
import json
import math
from collections.abc import Callable, Iterator
from contextlib import contextmanager
from typing import Any

#: name -> (lowest, highest) a tuned value may take.
LIMITS: dict[str, tuple[float, float]] = {
    # Below this doh confidence the clients ask "which doh is it?" (transcriber.KEY_ALTERNATIVES_BELOW, 0.5).
    "key_ask_below": (0.35, 0.75),
    # A three-beat bar must carry this much more of the held length on its downbeats than four (transcriber.TRIPLE_LIFT, 1.05).
    "triple_lift": (1.05, 1.4),
}

_current: contextvars.ContextVar[dict[str, float]] = contextvars.ContextVar("nf_tuning", default={})


def clean(raw: Any) -> dict[str, float]:
    """The known settings in ``raw`` (a dict or its JSON), each clamped to its limits; anything else dropped."""
    if isinstance(raw, str):
        try:
            raw = json.loads(raw) if raw.strip() else {}
        except ValueError:
            return {}
    if not isinstance(raw, dict):
        return {}
    out: dict[str, float] = {}
    for name, (low, high) in LIMITS.items():
        v = raw.get(name)
        if isinstance(v, bool) or not isinstance(v, (int, float)) or not math.isfinite(v):
            continue
        out[name] = min(high, max(low, float(v)))
    return out


def value(name: str, default: float) -> float:
    """The job's tuned ``name``, else ``default`` (the module's own constant)."""
    return _current.get().get(name, default)


@contextmanager
def applied(settings: dict[str, float] | None) -> Iterator[None]:
    """Runs the block with these settings (already :func:`clean`); the pool thread's context is reset after."""
    token = _current.set(clean(settings or {}))
    try:
        yield
    finally:
        _current.reset(token)


def bound(settings: dict[str, float] | None, fn: Callable[[], None]) -> Callable[[], None]:
    """``fn`` to be run under these settings (the queue's job bodies run later, on a worker thread)."""
    if not settings:
        return fn

    def run() -> None:
        with applied(settings):
            fn()

    return run
