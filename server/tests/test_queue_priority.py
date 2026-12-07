"""The queue's lanes: ``locked`` (a free account's whole-take read that waits behind paying work) ranks after normal and
before a visitor's preview; an unknown priority is an ordinary job."""

import time
from pathlib import Path

import pytest

from app.jobs import queue as queue_mod
from app.jobs.queue import JobQueue
from app.pipeline import separate
from app.pipeline.transcriber import TranscribedNote, TranscriptionResult


def test_locked_ranks_after_normal_and_before_preview():
    rank = queue_mod._PRIORITY_RANK
    assert (rank["high"], rank["normal"], rank["locked"], rank["preview"], rank["studio"]) == (0, 1, 2, 3, 4)
    assert queue_mod.PRIORITY_LOCKED == "locked"
    assert (separate.RANK_NORMAL, separate.RANK_LOCKED, separate.RANK_PREVIEW, separate.RANK_STUDIO) == (1, 2, 3, 4)


def test_unknown_priority_still_reads_as_normal():
    queue = JobQueue(workers=1)
    try:
        job = queue._new_job(None, None, "something-new")
        assert job.priority == queue_mod.PRIORITY_NORMAL
        assert queue_mod._PRIORITY_RANK[job.priority] == 1
    finally:
        queue.shutdown(wait=True)


@pytest.mark.parametrize("value", ["locked", "LOCKED", " locked "])
def test_the_route_accepts_locked(value):
    from app.api.routes import _priority

    assert _priority(value) == "locked"
