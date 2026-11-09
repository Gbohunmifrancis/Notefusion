"""The job journal: every submitted job written to disk, replayed after a restart.

The queue is in memory (``app.jobs.queue``): a deploy, a crash or an out-of-memory kill
used to drop every queued and running job, and the API could only tell the user "the
service restarted, submit it again".  With ``NF_JOB_DIR`` set, a submit is journaled before
it is queued — the options, the audio file (moved into the journal directory, for an
upload) and how many times the job has been started — and ``JobQueue.recover`` re-queues
what it finds under the same job ids, so the API's rows, the clients' polling and the one
song charge stay as they were.  A job started ``settings.job_max_attempts`` times without
ending is failed instead of replayed: one that kills the worker would otherwise kill it
forever.

A job that has ended stays in the journal too, as what it ended with (``finish``: its status,
error and result, in place of its submit), until the API has it: the completion webhook
answered 2xx, or the result's time in memory is up (``settings.job_ttl_seconds``).  A restart
in that gap used to end as a lost job and the whole transcription again; ``recover`` puts the
job back as it ended and sends its webhook again.

Audio never outlives its job here either: the file is deleted when the job ends, as it
always was, and a kept result holds none (the queue leaves its audio fields out).  A journal
that cannot be written is logged and the job runs anyway — without durability, never without
service.
"""

import glob
import json
import logging
import os
import re
import shutil
import tempfile
from pathlib import Path

logger = logging.getLogger(__name__)

#: A job id as the queue makes them (``uuid4().hex``).
_JOB_ID = re.compile(r"[0-9a-f]{32}")


def _plain(value):
    """A numpy number or array a result may carry, as JSON writes it."""
    if hasattr(value, "tolist"):
        return value.tolist()
    raise TypeError(f"{type(value).__name__} cannot be journaled")


class JobJournal:
    def __init__(self, directory: str | os.PathLike) -> None:
        self.dir = Path(directory)
        self.dir.mkdir(parents=True, exist_ok=True)

    def _path(self, job_id: str) -> Path:
        return self.dir / f"{job_id}.json"

    def write(self, job_id: str, record: dict) -> bool:
        """Write the entry whole: a temporary file renamed over the old one, so a crash
        mid-write leaves the previous entry or none, never half of one.  Whether it was written."""
        tmp = None
        try:
            fd, tmp = tempfile.mkstemp(prefix=f".{job_id}.", suffix=".tmp", dir=self.dir)
            with os.fdopen(fd, "w", encoding="utf-8") as out:
                json.dump(record, out, default=_plain)
            os.replace(tmp, self._path(job_id))
        except (OSError, TypeError, ValueError) as exc:
            logger.warning("Job %s not journaled (%s): it runs, but would not survive a restart", job_id[:8], exc)
            if tmp is not None:
                Path(tmp).unlink(missing_ok=True)
            return False
        return True

    def read(self, job_id: str) -> dict | None:
        try:
            record = json.loads(self._path(job_id).read_text(encoding="utf-8"))
        except (OSError, ValueError):
            return None
        return record if isinstance(record, dict) else None

    def keep(self, job_id: str, audio: Path) -> Path:
        """Move an upload into the journal directory, where it survives a restart; the path
        it now has (the old one when the move failed)."""
        target = self.dir / f"{job_id}{audio.suffix.lower() or '.bin'}"
        try:
            shutil.move(str(audio), str(target))
        except OSError as exc:
            logger.warning("Job %s: audio left in place (%s); it would not survive a restart", job_id[:8], exc)
            return audio
        return target

    def started(self, job_id: str) -> None:
        """One more start of the job, on disk before the work begins."""
        record = self.read(job_id)
        if record is None:
            return
        record["attempts"] = int(record.get("attempts") or 0) + 1
        self.write(job_id, record)

    def finish(self, job_id: str, record: dict) -> None:
        """The job has ended: ``record`` (what it ended with) takes the place of its submit, and
        its audio goes.  An ending that cannot be written leaves nothing, as before results
        were kept: the submit must not be replayed for a job that has finished."""
        if not self.write(job_id, record):
            self._path(job_id).unlink(missing_ok=True)
        for path in self.dir.glob(f"{glob.escape(job_id)}.*"):
            if path != self._path(job_id):
                path.unlink(missing_ok=True)

    def delete(self, job_id: str) -> None:
        """The entry and every file kept under the job's id (its audio or score): a job whose
        audio was kept in the journal but never run (failed on replay) would leave it here."""
        self._path(job_id).unlink(missing_ok=True)
        for path in self.dir.glob(f"{glob.escape(job_id)}.*"):
            path.unlink(missing_ok=True)

    def sweep(self, known_ids: set[str]) -> int:
        """Remove what belongs to no entry: audio moved in for a submit whose entry was never
        written (a crash between the two), and ``.tmp`` files from a write cut short.  Called
        once at startup, before any job runs; the number of files removed."""
        removed = 0
        for path in self.dir.iterdir():
            if not path.is_file():
                continue
            # Only names this journal writes: ``<job id>.<ext>`` and ``.<job id>.<random>.tmp``.
            # Anything else in the directory is not ours to judge.
            owner = path.name.split(".", 1)[0]
            half_written = path.name.startswith(".") and path.name.endswith(".tmp")
            if half_written or (_JOB_ID.fullmatch(owner) and owner not in known_ids):
                path.unlink(missing_ok=True)
                removed += 1
        if removed:
            logger.info("Journal: %d stray files removed", removed)
        return removed

    def entries(self) -> list[dict]:
        """Every journaled job, oldest first.  An entry that cannot be read is logged and dropped."""
        found = []
        for path in sorted(self.dir.glob("*.json")):
            try:
                record = json.loads(path.read_text(encoding="utf-8"))
                if not isinstance(record, dict) or not record.get("id"):
                    raise ValueError("not a job record")
            except (OSError, ValueError) as exc:
                logger.warning("Journal entry %s dropped: %s", path.name, exc)
                path.unlink(missing_ok=True)
                continue
            found.append(record)
        found.sort(key=lambda r: float(r.get("created") or 0.0))
        return found
