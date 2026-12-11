"""In-process job queue (TRD par. 3.3: in-process for MVP, Redis + workers at scale).

A 30 s clip transcribes in seconds on CPU; a small pool of worker threads serialises
inference so concurrent uploads queue instead of thrashing one VPS core.  Audio files
are deleted the moment processing ends (TRD par. 9); only the structured result lives
in memory, and it expires after a TTL.

Two lanes.  Every job carries a priority, and the general workers always take the
highest priority waiting job first: a Pro user's clip never waits behind a free user's
four-minute song that is still *queued*.  Within a lane, first come first served.

That ordering says nothing about a job that is already *running*, and with one general
worker that is where the Pro lane used to stall: a free three-minute upload, or a linked
song in its vocal-separation stage (minutes on CPU), held the only worker and a Pro
upload sat behind it however high its priority.  So the Pro lane has a worker of its own
(``settings.pro_lane_workers``) that only ever takes high-priority jobs.  It idles while
there are none; when one arrives it starts at once, beside whatever the general workers
are doing.  Two jobs then share the CPU, which slows both a little — the Pro one is
never stopped dead, which is the promise the lane makes.

A linked song is fetched before it costs a worker anything.  Downloading it is waiting on
the network (minutes, when YouTube is slow or refuses), and on an inference worker that wait
held up every hum behind it.  So link jobs wait in a line of their own for the fetch threads
(the same two lanes), and a song whose audio is on disk joins the workers' line at the place
its submit gave it: ``queued`` → ``fetching`` → ``queued`` again, with its place → the work.

Nothing is lost to a restart.  With ``NF_JOB_DIR`` set the submit is journaled
(``app.jobs.journal``) before it is queued and ``recover()`` re-queues the journal after a
restart under the same job ids; a job that has already been started ``job_max_attempts``
times is failed with a plain message instead, and the API is told through the webhook.  A job
that had ended stays journaled as it ended until the API has its result (the webhook answered
2xx, or the result's time is up), and ``recover()`` puts it back and sends the webhook again.
"""

import contextvars
import heapq
import itertools
import logging
import shutil
import tempfile
import threading
import time
import urllib.parse
import uuid
from contextlib import contextmanager
from dataclasses import asdict, dataclass, field, fields
from pathlib import Path
from typing import Callable

import httpx

from app.config import settings
from app.jobs.journal import JobJournal
from app.jobs.progress import ProgressReporter
from app.pipeline.transcriber import (KeyAlternative, LowConfidenceError, StageClock, TranscribedNote,
                                      TranscriptionResult, transcribe)
from app.pipeline import vocal
from app.pipeline.tuning import bound as tuned

logger = logging.getLogger(__name__)

STATUS_PENDING = "pending"
STATUS_PROCESSING = "processing"
STATUS_DONE = "done"
STATUS_FAILED = "failed"

PRIORITY_HIGH = "high"
PRIORITY_NORMAL = "normal"
#: A free account's read of a whole take that is shown only in part until it is paid for (``free_part``): behind
#: every job that is paid for or free to read in part, ahead of a visitor's preview.
PRIORITY_LOCKED = "locked"
#: A website visitor's preview (no account): behind every account's job, Pro or free, so a wave of
#: visitors never makes a signed-in user wait.  The API caps how many wait at once.
PRIORITY_PREVIEW = "preview"
#: The publishing studio's songs (app/studio, admin only): behind every user's job, and started only
#: while no other job is waiting or running (``_take``), so a user's transcription never queues behind one.
PRIORITY_STUDIO = "studio"
_PRIORITY_RANK = {PRIORITY_HIGH: 0, PRIORITY_NORMAL: 1, PRIORITY_LOCKED: 2, PRIORITY_PREVIEW: 3, PRIORITY_STUDIO: 4}

STAGE_QUEUED = "queued"
STAGE_FETCHING = "fetching"
STAGE_SEPARATING = "separating"
STAGE_TRANSCRIBING = "transcribing"

_GENERIC_ERROR = "An unexpected error occurred during transcription. Please try recording again."
#: A journaled job the worker could not finish across its restarts, or whose audio is gone.
_LOST_ERROR = ("The transcription service had to restart while working on this and could not finish it. "
               "Nothing was charged — please submit it again.")


class QueueFull(Exception):
    """More jobs are waiting than ``settings.max_pending_jobs``; the route answers 503."""


@dataclass
class Job:
    id: str
    status: str = STATUS_PENDING
    progress: float = 0.0
    result: TranscriptionResult | None = None
    error: str | None = None
    finished_at: float | None = None
    #: The C# API's id for the request that created this job, so the two services'
    #: logs describe one transcription under one name. Carried on the Job rather
    #: than in a contextvar because inference runs on a pool thread, and a
    #: contextvar set in the request does not propagate across executor.submit().
    correlation_id: str | None = None
    callback_url: str | None = None
    priority: str = PRIORITY_NORMAL
    #: Which part of the job is running: ``queued`` while it waits for a worker, then
    #: ``fetching`` / ``separating`` / ``transcribing``; None once it has ended.  A link job is
    #: ``queued`` twice: for a fetch thread, and with its song fetched for a worker.
    stage: str | None = None
    #: Where the job sits in the heap while it waits, so its place in line can be counted.
    rank: int = 0
    seq: int = 0
    #: Where a failed job stopped (``links.STAGES``: resolve … decode for a link's way in, then
    #: separation, transcription) and why, as one word (``links.failure_code``): for the API's log and
    #: the console, never shown as they are.
    failure_stage: str | None = None
    failure_code: str | None = None
    #: Title/artist of a linked song, known as soon as the link resolves — before the
    #: result exists — so a client can show what is being transcribed while it waits.
    source: dict | None = None
    #: Read the instruments, not the singer: the song is separated and its instrumental (the voice
    #: taken out) is transcribed in the job's mode — the band's lead line in melody mode, every note in
    #: poly, its chords in chords mode.  Asked for at submit (a sax intro, a guitar solo, a live band).
    instruments: bool = False
    #: Asked at submit: the sheet also comes back cut to the notes that start before this many seconds of the
    #: recording (``result.free_part``, ``app.pipeline.free_part``); None for a job that is shown whole.
    free_part_seconds: float | None = None
    #: Words known exactly (a written song sung by a model that reported each word's time): a list of
    #: ``{"word", "start_ms", "end_ms"}``.  The job lays them under the notes (``lyrics.from_known``) and never
    #: starts Whisper or looks the song up; ``words.source`` is "written".
    known_words: list[dict] | None = None
    #: An upload's own title and artist tags (``file_tags``) and, when the route kept only its head, the whole
    #: file's length: what its published lyrics are looked up by (``_song_for_words``).
    file_tags: dict | None = None
    upload_seconds: float | None = None
    #: When the completion webhook was answered 2xx: the API has banked the result by then,
    #: so this job's audio fields are the first to go when results outgrow their budget.
    delivered_at: float | None = None
    #: For the job's last log line only: when it was made and when it last joined a line
    #: (``time.monotonic``), and the seconds each part of it took, its waits in line as ``wait``.
    created: float = field(default_factory=time.monotonic)
    waiting_since: float = field(default_factory=time.monotonic)
    timings: dict[str, float] = field(default_factory=dict)
    #: Told whenever a field a watching client sees changes (``_REPORTED``): the queue's
    #: progress reporter, which posts it on to the API. Set once the job is built.
    on_change: Callable[["Job"], None] | None = field(default=None, repr=False, compare=False)

    def __setattr__(self, name, value) -> None:
        object.__setattr__(self, name, value)
        if name in _REPORTED:
            hook = self.__dict__.get("on_change")
            if hook is not None:
                hook(self)


#: The fields of a job that a client watching it is shown while it runs.
_REPORTED = frozenset({"status", "stage", "progress", "source"})


#: Rank of the shutdown sentinel: below every real job, so a draining worker of either
#: lane picks it up ahead of anything still queued.
_RANK_STOP = -1

#: Seconds before each delivery attempt of the completion webhook: at once, then after
#: five and twenty seconds, which covers the API's own restart in a deploy.
_WEBHOOK_DELAYS = (0.0, 5.0, 20.0)

#: A delivered result keeps its audio at least this long whatever the budget says: the
#: client that was pushed "done" fetches it within seconds.
_RESULT_AUDIO_GRACE_SECONDS = 120.0
#: The result fields that hold audio as base64: the bulk of a finished job's memory.
_AUDIO_FIELDS = ("audio_preview_base64", "backing_audio_base64")

#: A journal entry's ``kind`` once its job has ended (``JobQueue._journal_finished``).
_KIND_FINISHED = "finished"

#: Fetched songs of one lane that may wait for an inference worker before the fetch threads stop
#: taking that lane's links: each is a WAV on disk (60 MB for six minutes), and a line of fifty
#: links fetched at once would be three gigabytes of them.
_FETCHED_AHEAD = 2


def _webhook_headers() -> dict:
    """The key the API sends this service, so the API can tell a webhook came from here."""
    return {"X-Api-Key": settings.api_key} if settings.api_key else {}


def _progress_url(job: "Job") -> str | None:
    """Where a job's progress goes: beside its completion webhook, on an allowed host only."""
    if not job.callback_url or not _callback_allowed(job.callback_url):
        return None
    return job.callback_url.rstrip("/") + "/progress"


def _callback_allowed(url: str) -> bool:
    """Only http(s) to a host in ``settings.callback_hosts``, with no userinfo or fragment: the URL
    comes in on the submit, and the worker must not be made to POST results (or its API key) anywhere else."""
    try:
        parsed = urllib.parse.urlsplit(url)
        host = (parsed.hostname or "").lower()
    except ValueError:
        return False
    return (
        parsed.scheme in ("http", "https")
        and not parsed.username
        and not parsed.password
        and not parsed.fragment
        and host in settings.callback_hosts
    )


class JobQueue:
    def __init__(self, workers: int = settings.inference_workers,
                 pro_lane_workers: int = settings.pro_lane_workers,
                 job_dir: str | None = None) -> None:
        self._jobs: dict[str, Job] = {}
        # The journal every submit is written to, or None (tests, the module-level fallback
        # queue): jobs then live in memory only. Only ``recover()`` reads it back.
        self._journal = JobJournal(job_dir) if job_dir else None
        self._lock = threading.Lock()
        # (rank, seq, fn) heap guarded by a condition: a worker waits until an entry it
        # may take is at the top. A high job always sorts above a normal one, so "is the
        # top entry high?" is the whole of the Pro-lane worker's test.
        self._pending: list[tuple[int, int, object]] = []
        # Link jobs whose song is still to be fetched, in the same order, for the fetch threads;
        # a fetched one joins ``_pending`` under the (rank, seq) its submit gave it.
        self._fetches: list[tuple[int, int, object]] = []
        # Fetched songs waiting in ``_pending``, per rank (``_FETCHED_AHEAD``).
        self._fetched_waiting: dict[int, int] = {}
        #: The fetched songs counted in ``_fetched_waiting``, so a promoted one moves its lane's count with it.
        self._fetched_ids: set[str] = set()
        self._cv = threading.Condition()
        self._seq = itertools.count()
        # Live progress for the API (app.jobs.progress); NF_PROGRESS_PUSH=0 turns it off.
        self._progress = ProgressReporter(self._progress_body, _progress_url, _webhook_headers)
        self._threads = [
            threading.Thread(target=self._worker, args=(False,), name=f"nf-inference-{i}", daemon=True)
            for i in range(max(1, workers))
        ] + [
            threading.Thread(target=self._worker, args=(True,), name=f"nf-pro-lane-{i}", daemon=True)
            for i in range(max(0, pro_lane_workers))
        ]
        # The fetch threads, in the same two lanes: a Pro link's download never waits behind a
        # free one's, and no more downloads run at once than when the workers did them.
        self._fetch_threads = [
            threading.Thread(target=self._worker, args=(False, True), name=f"nf-fetch-{i}", daemon=True)
            for i in range(max(1, workers))
        ] + [
            threading.Thread(target=self._worker, args=(True, True), name=f"nf-pro-fetch-{i}", daemon=True)
            for i in range(max(0, pro_lane_workers))
        ]
        for t in self._threads + self._fetch_threads:
            t.start()

    # ── Submission ────────────────────────────────────────────────────────────

    def submit(self, audio_path: Path, mode: str,
               key: str | None, tempo: int | None,
               time_signature: str | None = None,
               correlation_id: str | None = None,
               callback_url: str | None = None,
               priority: str = PRIORITY_NORMAL,
               song_seconds: float | None = None,
               separate: bool = False,
               audio_preview: bool = True,
               harmony: bool = False,
               keyboard_transpose: int = 0,
               no_voice_as_chords: bool = False,
               tuning: dict[str, float] | None = None,
               file_tags: dict | None = None,
               instruments: bool = False,
               free_part_seconds: float | None = None,
               known_words: list[dict] | None = None) -> str:
        job = self._new_job(correlation_id, callback_url, priority)
        job.instruments = instruments
        job.free_part_seconds = free_part_seconds
        job.known_words = known_words or None
        if self._journal is not None:
            audio_path = self._journal.keep(job.id, audio_path)
        self._journal_write(job, kind="upload", audio=str(audio_path), mode=mode, key=key, tempo=tempo,
                            time_signature=time_signature, song_seconds=song_seconds, separate=separate,
                            audio_preview=audio_preview, harmony=harmony, keyboard_transpose=keyboard_transpose,
                            no_voice_as_chords=no_voice_as_chords, tuning=tuning or None, file_tags=file_tags,
                            instruments=instruments, free_part_seconds=free_part_seconds,
                            known_words=known_words or None)
        logger.info("Job %s queued: mode=%s key=%s tempo=%s meter=%s priority=%s separate=%s harmony=%s transpose=%d%s%s",
                    job.id[:8], mode, key or "auto", tempo or "auto", time_signature or "auto",
                    job.priority, separate, harmony, keyboard_transpose,
                    " no-voice-as-chords" if no_voice_as_chords else "", self._trail(job))
        self._enqueue(job, tuned(tuning, lambda: self._run(job, audio_path, mode, key, tempo, time_signature, song_seconds,
                                                           separate, audio_preview, harmony, keyboard_transpose,
                                                           no_voice_as_chords, file_tags)))
        return job.id

    def submit_link(self, url: str, mode: str,
                    key: str | None, tempo: int | None,
                    time_signature: str | None = None,
                    correlation_id: str | None = None,
                    callback_url: str | None = None,
                    priority: str = PRIORITY_NORMAL,
                    max_seconds: float | None = None,
                    audio_preview: bool = True,
                    harmony: bool = False,
                    keyboard_transpose: int = 0,
                    start_seconds: float = 0.0,
                    end_seconds: float | None = None,
                    tuning: dict[str, float] | None = None,
                    instruments: bool = False,
                    free_part_seconds: float | None = None) -> str:
        job = self._new_job(correlation_id, callback_url, priority)
        job.instruments = instruments
        job.free_part_seconds = free_part_seconds
        cap = float(max_seconds or settings.link_max_seconds)
        self._journal_write(job, kind="link", url=url, mode=mode, key=key, tempo=tempo, time_signature=time_signature,
                            max_seconds=cap, audio_preview=audio_preview, harmony=harmony,
                            keyboard_transpose=keyboard_transpose, start_seconds=start_seconds, end_seconds=end_seconds,
                            tuning=tuning or None, instruments=instruments, free_part_seconds=free_part_seconds)
        logger.info("Link job %s queued: mode=%s cap=%.0fs section=%.0f-%s priority=%s harmony=%s%s%s",
                    job.id[:8], mode, cap, start_seconds, "end" if end_seconds is None else f"{end_seconds:.0f}",
                    job.priority, harmony, " instruments" if instruments else "", self._trail(job))
        self._enqueue(job, tuned(tuning, lambda: self._run_link(job, url, mode, key, tempo, time_signature, cap,
                                                                audio_preview, harmony, keyboard_transpose,
                                                                start_seconds, end_seconds)), fetch=True)
        return job.id

    def submit_score(self, score_path: Path,
                     key: str | None = None, tempo: int | None = None,
                     time_signature: str | None = None,
                     correlation_id: str | None = None,
                     callback_url: str | None = None,
                     priority: str = PRIORITY_NORMAL,
                     from_page: bool = False,
                     page_words: str = "",
                     page_confidence: float | None = None,
                     free_part_seconds: float | None = None) -> str:
        """``from_page``: the score was read off a page by the API (a photo of tonic solfa), so it is checked and
        offered as a page this worker read is, ``page_words`` (the page's title and verse) naming its hymn and
        ``page_confidence`` how sure the page's reader was of it (0 to 1; None when it did not say)."""
        job = self._new_job(correlation_id, callback_url, priority)
        job.free_part_seconds = free_part_seconds
        if self._journal is not None:
            score_path = self._journal.keep(job.id, score_path)
        self._journal_write(job, kind="score", score=str(score_path), key=key, tempo=tempo, time_signature=time_signature,
                            from_page=from_page, page_words=page_words, page_confidence=page_confidence,
                            free_part_seconds=free_part_seconds)
        logger.info("Score job %s queued: key=%s tempo=%s meter=%s%s%s",
                    job.id[:8], key or "auto", tempo or "auto", time_signature or "auto",
                    " from a page" if from_page else "", self._trail(job))
        self._enqueue(job, lambda: self._run_score(job, score_path, key, tempo, time_signature, from_page, page_words,
                                                   page_confidence))
        return job.id

    def get(self, job_id: str) -> Job | None:
        with self._lock:
            self._purge_expired()
            return self._jobs.get(job_id)

    # ── Internals ─────────────────────────────────────────────────────────────

    def is_full(self) -> bool:
        """Whether ``settings.max_pending_jobs`` jobs are already waiting for a worker."""
        with self._lock:
            return self._pending_count() >= settings.max_pending_jobs

    def _pending_count(self) -> int:
        return sum(1 for j in self._jobs.values() if j.status == STATUS_PENDING)

    def _new_job(self, correlation_id: str | None, callback_url: str | None, priority: str,
                 job_id: str | None = None, recovered: bool = False) -> Job:
        """A new pending job; raises ``QueueFull`` when the line is full, except for a job the
        journal hands back after a restart, which was accepted once already."""
        job_id = job_id or uuid.uuid4().hex
        if callback_url:
            callback_url = callback_url.replace("{job_id}", job_id)
        if priority not in _PRIORITY_RANK:
            priority = PRIORITY_NORMAL
        job = Job(id=job_id, correlation_id=correlation_id, callback_url=callback_url, priority=priority)
        if settings.progress_push and callback_url:
            job.on_change = self._progress.mark
        with self._lock:
            self._purge_expired()
            if not recovered and self._pending_count() >= settings.max_pending_jobs:
                raise QueueFull()
            self._jobs[job.id] = job
        return job

    def _enqueue(self, job: Job, fn, fetch: bool = False) -> None:
        """Into the workers' line, or (``fetch``, a link job) the fetch threads'."""
        job.stage = STAGE_QUEUED
        job.waiting_since = time.monotonic()
        with self._cv:  # its place is on the job before anyone can take it from the line
            job.rank, job.seq = self._push(_PRIORITY_RANK[job.priority], fn, fetch)
        self._line_moved()

    def _fetched(self, job: Job, fn) -> None:
        """A link job whose song is on disk joins the workers' line, at the place its submit gave it."""
        with self._cv:
            job.status = STATUS_PENDING
            job.stage = STAGE_QUEUED
            job.waiting_since = time.monotonic()
            self._fetched_waiting[job.rank] = self._fetched_waiting.get(job.rank, 0) + 1
            self._fetched_ids.add(job.id)
            self._push(job.rank, fn, seq=job.seq)
        self._line_moved()

    def _left_line(self, job: Job) -> None:
        """A thread has taken the job: the time it waited is added to its timings."""
        job.timings["wait"] = job.timings.get("wait", 0.0) + time.monotonic() - job.waiting_since

    # ── The journal ───────────────────────────────────────────────────────────

    def _journal_write(self, job: Job, **spec) -> None:
        if self._journal is not None:
            self._journal.write(job.id, {"id": job.id, "created": time.time(), "attempts": 0, "priority": job.priority,
                                         "correlation_id": job.correlation_id, "callback_url": job.callback_url, **spec})

    def _journal_started(self, job: Job) -> None:
        if self._journal is not None:
            self._journal.started(job.id)

    def _journal_delete(self, job: Job) -> None:
        if self._journal is not None:
            self._journal.delete(job.id)

    def _journal_finished(self, job: Job) -> None:
        """The job has ended: what it ended with takes its submit's place in the journal, until the
        API has it (the webhook answered 2xx, ``_trigger_webhook``) or its time in memory is up
        (``_purge_expired``).  No audio goes in: the piano preview and a song's backing are left
        out, and the backing's beat map with it, as for a sheet that never had one."""
        if self._journal is None:
            return
        if job.status not in (STATUS_DONE, STATUS_FAILED):
            self._journal.delete(job.id)
            return
        try:
            result = None
            if job.result is not None:
                result = asdict(job.result)
                if result.get("backing_audio_base64"):
                    result["beat_times_sec"] = None
                for name in _AUDIO_FIELDS:
                    result[name] = ""
            self._journal.finish(job.id, {
                "id": job.id, "kind": _KIND_FINISHED, "created": time.time(), "finished": time.time(),
                "priority": job.priority, "correlation_id": job.correlation_id, "callback_url": job.callback_url,
                "status": job.status, "progress": job.progress, "error": job.error,
                "failure_stage": job.failure_stage, "failure_code": job.failure_code, "source": job.source,
                "result": result})
        except Exception as exc:  # noqa: BLE001 - the journal is a net under the job, never its failure
            logger.warning("Job %s: its result was not journaled (%r)", job.id[:8], exc)
            self._journal.delete(job.id)

    def recover(self) -> int:
        """Re-queue the jobs the journal holds from before a restart, under their own ids;
        the number re-queued.  A job started ``settings.job_max_attempts`` times already, or
        whose audio is gone, is failed with a plain message instead, and the API is told.
        Called once, from the application's startup — never from a second queue."""
        if self._journal is None:
            return 0
        requeued = failed = restored = 0
        entries = self._journal.entries()
        # Audio whose entry never got written (a crash between the two), and half-written entries.
        self._journal.sweep({str(r["id"]) for r in entries})
        for record in entries:
            if record.get("kind") == _KIND_FINISHED:
                restored += self._restore(record)
                continue
            job = self._new_job(record.get("correlation_id"), record.get("callback_url"),
                                record.get("priority") or PRIORITY_NORMAL, job_id=str(record["id"]), recovered=True)
            attempts = int(record.get("attempts") or 0)
            fn = self._replay(job, record)
            if fn is not None:
                fn = tuned(record.get("tuning"), fn)
            if fn is None or attempts >= settings.job_max_attempts:
                reason = f"started {attempts} times without finishing" if fn is not None else "its audio is gone"
                logger.warning("Job %s from the journal failed: %s%s", job.id[:8], reason, self._trail(job))
                job.status, job.error, job.stage = STATUS_FAILED, _LOST_ERROR, None
                job.finished_at = time.monotonic()
                self._journal.delete(job.id)
                self._trigger_webhook(job)
                failed += 1
                continue
            logger.info("Job %s from the journal re-queued (%s, started %d times before)%s",
                        job.id[:8], record.get("kind"), attempts, self._trail(job))
            self._enqueue(job, fn, fetch=record.get("kind") == "link")
            requeued += 1
        if requeued or failed or restored:
            logger.info("Journal: %d jobs re-queued, %d failed, %d finished ones restored", requeued, failed, restored)
        return requeued

    def _restore(self, record: dict) -> bool:
        """A job that had ended before the restart, back as it ended: in memory for the rest of its
        time, and its webhook sent again.  False for an entry whose time is up or that this version
        cannot read, which is dropped (the API then finds the job gone, as it always did)."""
        job_id = str(record["id"])
        age = max(0.0, time.time() - float(record.get("finished") or 0.0))
        try:
            if age > settings.job_ttl_seconds:
                raise ValueError("its time is up")
            if record.get("status") not in (STATUS_DONE, STATUS_FAILED):
                raise ValueError("it had not ended")
            result = None if record.get("result") is None else _result_from_record(record["result"])
        except (TypeError, ValueError) as exc:
            logger.warning("Finished job %s from the journal dropped: %s", job_id[:8], exc)
            self._journal.delete(job_id)
            return False
        job = self._new_job(record.get("correlation_id"), record.get("callback_url"),
                            record.get("priority") or PRIORITY_NORMAL, job_id=job_id, recovered=True)
        job.result, job.error = result, record.get("error")
        job.failure_stage, job.failure_code = record.get("failure_stage"), record.get("failure_code")
        job.finished_at = time.monotonic() - age
        # Ended before anything a watcher is told of changes: an ended job's progress is never posted.
        job.status, job.stage = str(record["status"]), None
        job.source, job.progress = record.get("source"), float(record.get("progress") or 0.0)
        logger.info("Job %s from the journal restored as it ended (%s, %.0fs ago)%s",
                    job.id[:8], job.status, age, self._trail(job))
        self._trigger_webhook(job)
        return True

    def _replay(self, job: Job, record: dict):
        """The job's body from its journal entry, or None when the entry cannot be run."""
        kind = record.get("kind")
        job.instruments = bool(record.get("instruments", False))
        job.free_part_seconds = record.get("free_part_seconds")
        job.known_words = record.get("known_words") or None
        if kind == "link":
            return lambda: self._run_link(
                job, str(record.get("url") or ""), record.get("mode") or "melody", record.get("key"), record.get("tempo"),
                record.get("time_signature") or None, float(record.get("max_seconds") or settings.link_max_seconds),
                bool(record.get("audio_preview", True)), bool(record.get("harmony", False)),
                int(record.get("keyboard_transpose") or 0), float(record.get("start_seconds") or 0.0),
                record.get("end_seconds"))
        if kind == "upload":
            audio = Path(str(record.get("audio") or ""))
            if not audio.is_file():
                return None
            return lambda: self._run(
                job, audio, record.get("mode") or "melody", record.get("key"), record.get("tempo"),
                record.get("time_signature") or None, record.get("song_seconds"), bool(record.get("separate", False)),
                bool(record.get("audio_preview", True)), bool(record.get("harmony", False)),
                int(record.get("keyboard_transpose") or 0), bool(record.get("no_voice_as_chords", False)),
                record.get("file_tags") or None)
        if kind == "score":
            score = Path(str(record.get("score") or ""))
            if not score.is_file():
                return None
            return lambda: self._run_score(job, score, record.get("key"), record.get("tempo"), record.get("time_signature"),
                                           bool(record.get("from_page", False)), str(record.get("page_words") or ""),
                                           record.get("page_confidence"))
        return None

    def _push(self, rank: int, fn, fetch: bool = False, seq: int | None = None) -> tuple[int, int]:
        with self._cv:
            seq = next(self._seq) if seq is None else seq
            heapq.heappush(self._fetches if fetch else self._pending, (rank, seq, fn))
            self._cv.notify_all()
            return rank, seq

    def queue_position(self, job_id: str) -> int | None:
        """How many jobs run before this one; None once it has started or ended.

        Counted from the heaps, so a Pro job that jumped the line is reflected at once: the jobs
        ahead in the workers' line and the links ahead that are still to be fetched or being
        fetched, since a fetched song joins the workers' line at its own place.
        """
        with self._cv:
            job = self._jobs.get(job_id)
            if job is None or job.status != STATUS_PENDING:
                return None
            place = (job.rank, job.seq)
            waiting = sum(1 for rank, seq, _fn in (*self._pending, *self._fetches) if (rank, seq) < place)
            fetching = sum(1 for j in list(self._jobs.values())
                           if j.stage == STAGE_FETCHING and (j.rank, j.seq) < place)
            return waiting + fetching

    def promote(self, job_id: str) -> bool:
        """Move a waiting job into the fast lane (``PRIORITY_HIGH``), as a rewarded ad buys a free job.

        Only a job still waiting (in the workers' line, the links' line, or being fetched) and not already
        in the fast lane; it keeps its submit's order among the fast lane's jobs, and runs as a Pro job does
        from here on (the fast read in melody mode, the separation's first turn). A job the journal hands
        back after a restart comes back in its own lane. False when there was nothing to move.
        """
        high = _PRIORITY_RANK[PRIORITY_HIGH]
        with self._cv:
            job = self._jobs.get(job_id)
            if job is None or job.status != STATUS_PENDING or job.priority == PRIORITY_HIGH:
                return False
            old = (job.rank, job.seq)
            for heap in (self._pending, self._fetches):
                for i, (rank, seq, fn) in enumerate(heap):
                    if (rank, seq) == old:
                        heap[i] = (high, seq, fn)
                        heapq.heapify(heap)
                        if job.id in self._fetched_ids:
                            # A fetched song waiting for a worker: its lane's count moves with it.
                            self._fetched_waiting[rank] -= 1
                            self._fetched_waiting[high] = self._fetched_waiting.get(high, 0) + 1
                        break
                else:
                    continue
                break
            # Being fetched, the job is in neither line: it joins the workers' line at its new place.
            job.priority = PRIORITY_HIGH
            job.rank = high
            self._cv.notify_all()
        self._line_moved()
        return True

    def _take(self, pro_lane: bool, fetch: bool = False):
        """Block until there is an entry this worker may run, and pop it.

        A general worker takes whatever is on top. The Pro-lane worker takes the top
        entry only when it is a high-priority job (or the stop sentinel), and otherwise
        keeps waiting — a normal job is never its business, however long it has queued.

        A fetch thread (``fetch``) takes from the links' line by the same rules, and two more:
        a studio link also waits for the workers' line to empty, and no link is taken while
        ``_FETCHED_AHEAD`` fetched songs of its lane still wait for a worker.
        """
        heap = self._fetches if fetch else self._pending
        with self._cv:
            while True:
                if heap:
                    rank = heap[0][0]
                    studio_waits = rank == _PRIORITY_RANK[PRIORITY_STUDIO] and (
                        self._anyone_running() or (fetch and bool(self._pending)))
                    enough = fetch and self._fetched_waiting.get(rank, 0) >= _FETCHED_AHEAD
                    if (not pro_lane or rank <= _PRIORITY_RANK[PRIORITY_HIGH]) and not studio_waits and not enough:
                        taken = heapq.heappop(heap)
                        self._line_moved()
                        return taken
                self._cv.wait()

    def _anyone_running(self) -> bool:
        """Whether any job is being worked on now (a studio job waits for the queue to fall quiet)."""
        return any(j.status == STATUS_PROCESSING for j in list(self._jobs.values()))

    def _line_moved(self) -> None:
        """Everyone still waiting has a new place in line (one left it, or one jumped it)."""
        for job in list(self._jobs.values()):
            if job.status == STATUS_PENDING and job.on_change is not None:
                job.on_change(job)

    def _progress_body(self, job: Job) -> dict | None:
        """What a client watching the job is shown while it runs; None once it has ended."""
        if job.status not in (STATUS_PENDING, STATUS_PROCESSING):
            return None
        from app.api.schemas import JobResponse

        return JobResponse(status=job.status, progress=job.progress, stage=job.stage,
                           queue_position=self.queue_position(job.id),
                           source=job.source).model_dump(by_alias=True, exclude_none=True)

    def _worker(self, pro_lane: bool = False, fetch: bool = False) -> None:
        while True:
            _rank, _seq, fn = self._take(pro_lane, fetch)
            if fn is None:
                return
            try:
                fn()
            except Exception:  # noqa: BLE001 - a job body already reports; never kill the worker
                logger.exception("Unhandled error in queue worker")
            with self._cv:
                self._cv.notify_all()  # a studio job waiting for the queue to fall quiet may start now

    def _run(self, job: Job, audio_path: Path, mode: str,
             key: str | None, tempo: int | None,
             time_signature: str | None = None, song_seconds: float | None = None,
             separate_vocals: bool = False, audio_preview: bool = True,
             harmony: bool = False, keyboard_transpose: int = 0, no_voice_as_chords: bool = False,
             file_tags: dict | None = None) -> None:
        self._left_line(job)
        # The attempt is on disk before the job is seen as processing, so anyone who sees it running
        # (a poll, a test) also sees the attempt counted.
        self._journal_started(job)
        job.status = STATUS_PROCESSING
        job.stage = STAGE_TRANSCRIBING  # listening for a band is part of the work, not the wait
        job.file_tags, job.upload_seconds = file_tags or None, song_seconds
        work_dir: Path | None = None
        try:
            try:
                # Not asked to isolate, but a band can be heard: a song uploaded as a
                # tune is isolated all the same (the account is not charged a song for it).
                with _clocked(job, "band_check"):
                    heard = BAND_NONE if separate_vocals or job.instruments else _sounds_like_a_song(job, audio_path, mode)
                result = None
                if separate_vocals or job.instruments or heard != BAND_NONE:
                    # A song with a band behind the voice, uploaded as a file: the same
                    # road a linked song takes — isolate the vocal, read the beat from the
                    # mix, keep the instrumental for rehearsal.  A take the band check was
                    # unsure of comes back None when its backing holds no band.
                    work_dir = Path(tempfile.mkdtemp(prefix="nf-upload-"))
                    result = self._separate_and_transcribe(
                        job, audio_path, work_dir, mode, key, tempo, time_signature, progress_from=0.0,
                        audio_preview=audio_preview, harmony=harmony, keyboard_transpose=keyboard_transpose,
                        no_voice_as_chords=no_voice_as_chords, band_unsure=heard == BAND_UNSURE)
                if result is None:
                    job.stage = STAGE_TRANSCRIBING
                    done = job.progress  # where a separation made for nothing left the bar
                    result = _timed_transcribe(
                        job, audio_path, mode=mode, key_override=key, tempo_override=tempo,
                        time_signature=time_signature,
                        progress=lambda fraction: setattr(job, "progress", done + (1.0 - done) * fraction),
                        fast=job.priority == PRIORITY_HIGH,
                        audio_preview=audio_preview, harmony=harmony, keyboard_transpose=keyboard_transpose)
                if job.known_words and not job.instruments and result.words is None:
                    # Words we wrote come from what was sung, not from hearing: laid whatever road the read took
                    # (the voice alone, a stem given up for the mixture), as a separated song's are.
                    _hear_words(job, audio_path, result)
                job.result = result
                # The file's own title and artist, to name the sheet by (and as words that may name its hymn).
                job.result.file_tags = file_tags or None
                if song_seconds is not None:
                    # The route kept only the head of a longer clip (a preview).
                    job.result.song_duration_sec = round(song_seconds, 1)
                    job.result.truncated = True
                _offer_hymn(job, "chords" if job.result.read_as_chords else mode, _link_words(file_tags))
            finally:
                # Stamped on every path out of transcribe() and before any terminal
                # status is written. _purge_expired ignores a job whose finished_at is
                # None, so a job that reports "done" while still unstamped can never be
                # purged in that window - which is exactly what a caller that polls for
                # a terminal status and then relies on the TTL observes. The window is
                # not theoretical: the logging call below writes to a stream handler,
                # which releases the GIL.
                job.finished_at = time.monotonic()
            self._done(job, "Job")
        except LowConfidenceError as ex:
            self._failed(job, str(ex), "Job", ex)
        except Exception as ex:  # noqa: BLE001 - job boundary; error goes to the client
            self._crashed(job, "Job", ex)
        finally:
            # How it ended is on disk before its audio goes: a restart between the two would
            # otherwise find a submit with no audio and call a finished job lost.
            self._journal_finished(job)
            # Privacy by default: the recording never outlives its job (TRD par. 9)
            audio_path.unlink(missing_ok=True)
            if work_dir is not None:
                shutil.rmtree(work_dir, ignore_errors=True)
            self._trigger_webhook(job)

    def _separate_and_transcribe(self, job: Job, wav: Path, work_dir: Path, mode: str,
                                 key: str | None, tempo: int | None, time_signature: str | None,
                                 progress_from: float, audio_preview: bool = True,
                                 harmony: bool = False, keyboard_transpose: int = 0,
                                 song_start: bool = True, no_voice_as_chords: bool = False,
                                 band_unsure: bool = False) -> TranscriptionResult | None:
        """A song read (``_separate_and_read``) with its second reading (``_SecondReading``), which is stopped
        however the read ends."""
        second = _SecondReading(job, wav)
        try:
            return self._separate_and_read(job, wav, work_dir, mode, key, tempo, time_signature, progress_from,
                                           audio_preview, harmony, keyboard_transpose, song_start,
                                           no_voice_as_chords, band_unsure, second)
        finally:
            second.stop()

    def _separate_and_read(self, job: Job, wav: Path, work_dir: Path, mode: str,
                           key: str | None, tempo: int | None, time_signature: str | None,
                           progress_from: float, audio_preview: bool, harmony: bool, keyboard_transpose: int,
                           song_start: bool, no_voice_as_chords: bool, band_unsure: bool,
                           second: "_SecondReading") -> TranscriptionResult | None:
        """Isolate the vocal, transcribe it with the beat read from the mix, keep the backing.

        ``band_unsure`` (an upload the band check could not call, ``BAND_UNSURE``): once separated,
        a backing that holds no band (``separate.BAND_MIN_BACKING_DB``) means a voice alone, and
        None is returned for the caller to read the take as one.  Never set for a song its sender
        called a song.

        Shared by uploaded songs and linked ones. ``progress_from`` is where the job's
        progress bar already stands (a link job has spent some of it fetching); separation
        takes the bar to 0.55 and transcription the rest. Without a separation model the
        mixture is transcribed as it is, which is what the old upload path always did.
        So is a vocal stem with no voice in it (``separate.voice_share_db``): instruments
        recorded on their own, whether the queue heard them as a band or the user called
        them "a song with instruments" — their tune is in the mixture, and the empty stem
        used to come back as one or two notes. The mixture is then read on the normal lane,
        whose Basic Pitch melody floor keeps the tune above the chords. In melody mode the
        chords are read from the instrumental, or from the mix when there is no instrumental.

        ``no_voice_as_chords`` (a Listen from anywhere take, caught with no idea what it is): when
        the take holds no voice, the mixture is read in chords mode instead (chords per beat, the
        top line as the tune), since a melody read of strummed or comped chords is only the
        highest note of each chord. ``result.read_as_chords`` then says so.

        Polyphonic and chords mode want the instruments, so they are read from the mixture and the
        vocals are never isolated: the vocal stem kept only the singer, so a saxophone or a piano
        went out with the backing, and a section the singer was silent in came back with notes
        only where the voice was.
        """
        from app.pipeline import separate

        span = 0.55 - progress_from
        if job.instruments and mode != "melody":
            # An instrument's line in melody mode is read as a song's voice is, below; chords and every note are not.
            return self._read_instruments(job, wav, work_dir, mode, key, tempo, time_signature, progress_from,
                                          audio_preview, harmony, keyboard_transpose, song_start)
        # What the mixture is read as when the vocal stem is not used: the job's own mode, or chords
        # for a melody take that asked for it (see ``no_voice_as_chords`` above).
        mixture_mode = "chords" if no_voice_as_chords and mode == "melody" else mode
        if mode in _MIXTURE_MODES:
            vocals, separated = wav, False
        elif separate.available():
            job.stage = STAGE_SEPARATING
            try:
                # One separation runs at a time; this job waits for its turn by its lane.
                with _clocked(job, "separation"), separate.ranked(_PRIORITY_RANK[job.priority]):
                    vocals = separate.separate_file(
                        wav, work_dir / "vocals.wav",
                        progress=lambda f: setattr(job, "progress", progress_from + span * f),
                        backing_path=work_dir / "backing.wav")
                separated = True
                if band_unsure:
                    share, backing_share = separate.stem_shares_db(vocals, work_dir / "backing.wav")
                    if backing_share < separate.BAND_MIN_BACKING_DB:
                        logger.info("Job %s: no band in the backing (%.0f dB); reading the voice alone",
                                    job.id[:8], backing_share)
                        return None
                    logger.info("Job %s: a band in the backing (%.0f dB); reading the vocal stem",
                                job.id[:8], backing_share)
                else:
                    share = separate.voice_share_db(vocals, work_dir / "backing.wav")
                if share < separate.VOICE_MIN_SHARE_DB:
                    logger.info("Job %s: no voice in the vocal stem (%.0f dB); transcribing the mixture%s",
                                job.id[:8], share, " as chords" if mixture_mode != mode else "")
                    vocals, separated = wav, False
            except (MemoryError, separate.SeparationFailed) as ex:
                # Better a sheet read from the mixture than no sheet: the worker stays up
                # and the job finishes, with ``separated`` false so the client can say so.
                logger.warning("Job %s: %s; transcribing the mixture", job.id[:8],
                               "out of memory separating vocals" if isinstance(ex, MemoryError) else ex)
                vocals, separated = wav, False
        else:
            logger.warning("Job %s: no separation model at %s; transcribing the mixture",
                           job.id[:8], separate.model_path())
            vocals, separated = wav, False

        job.stage = STAGE_TRANSCRIBING
        backing = work_dir / "backing.wav"
        # The words need only the stem: Whisper listens while the notes are read (``NF_LYRICS_OVERLAP``), and is
        # stopped unheard if the stem is then given up for the mixture, as the old order never started it.
        # The second reading hears the mix from here, beside our own reading of the stem: a voice was found over
        # a band, which is what it is for, and the separation is done (the two at once starve each other).
        if separated and _wants_second_sheet(job, mode, tempo, harmony, keyboard_transpose):
            second.start()
        hearing = (_start_hearing(job, vocals, beside=second.threads)
                   if separated and not job.instruments and not job.known_words else None)
        try:
            return self._read_separated(job, wav, vocals, separated, backing, mode, mixture_mode, key, tempo,
                                        time_signature, audio_preview, harmony, keyboard_transpose, song_start,
                                        hearing, second)
        finally:
            if hearing is not None:
                hearing.stop()  # nothing when its words were taken; else the child is killed and its words dropped

    def _read_separated(self, job: Job, wav: Path, vocals: Path, separated: bool, backing: Path, mode: str,
                        mixture_mode: str, key: str | None, tempo: int | None, time_signature: str | None,
                        audio_preview: bool, harmony: bool, keyboard_transpose: int, song_start: bool,
                        hearing, second: "_SecondReading") -> TranscriptionResult:
        """The notes of a separated song's stem (or of its mixture), its backing and its words:
        ``_separate_and_transcribe``'s second half."""

        def read(path: Path, stem: bool) -> TranscriptionResult:
            read_mode = mode if stem else mixture_mode
            chord_source = None
            if read_mode == "melody":
                chord_source = backing if stem and backing.is_file() else wav
            with vocal.heard_word_starts(_heard_starts(hearing) if read_mode == "melody" else None):
                result = _timed_transcribe(
                    job, path, mode=read_mode, key_override=key, tempo_override=tempo,
                    time_signature=time_signature,
                    progress=lambda fraction: setattr(job, "progress", 0.55 + 0.45 * fraction),
                    # The fast lane drops the mixture guard, which a mixture with a band in it needs.
                    fast=job.priority == PRIORITY_HIGH and stem,
                    tempo_source=wav if stem else None,
                    audio_preview=audio_preview, harmony=harmony,
                    keyboard_transpose=keyboard_transpose, chord_source=chord_source, song_start=song_start,
                    lead_instrument=job.instruments and stem, lead_from_mix=job.instruments and not stem)
            result.read_as_chords = read_mode == "chords" and mode != "chords"
            return result

        def read_song() -> TranscriptionResult:
            nonlocal separated
            if not separated:
                return read(wav, False)
            # A stem can pass the voice check on a burst the model took for a voice (a
            # strummed chord) and still hold no tune: one or two notes, which is the sheet
            # an instrument recording used to get. Then the mixture is read as well, and the
            # sheet with more notes kept.
            try:
                result = read(vocals, True)
            except LowConfidenceError:
                result = None
            if result is None or len(result.notes) < _stem_min_notes(wav):
                found = 0 if result is None else len(result.notes)
                logger.info("Job %s: %d notes from the vocal stem; reading the mixture as well", job.id[:8], found)
                try:
                    mixture = read(wav, False)
                except LowConfidenceError:
                    if result is None:
                        raise
                    mixture = None
                if mixture is not None and (result is None or len(mixture.notes) > found):
                    result, separated = mixture, False
            return result

        theirs = False
        try:
            result = read_song()
        except LowConfidenceError:
            # Our own reading made no sheet of the song; the second reading's line stands in when it has one.
            result = _second_sheet(job, second, None, audio_preview, key, time_signature)
            if result is None:
                raise
            theirs = True
        else:
            # The stem's sheet only: a song given up for its mixture is not the voice the second line is checked on.
            if separated and not result.read_as_chords:
                fused = _second_sheet(job, second, result, audio_preview, key, time_signature)
                if fused is not None:
                    result, theirs = fused, True
        if theirs and harmony:
            # Parts were asked for (a written song): ours were written under our own line, so they are written again
            # under the line the sheet now carries.
            _parts_under(job, result)
        result.separated = separated
        if separated:
            result.backing_audio_base64 = _encode_backing(backing)
            if not job.instruments:
                _hear_words(job, vocals, result, hearing)
        if job.instruments:
            # The lead instrument the separation lifted out with the voices (``Job.instruments``): no words to hear,
            # and how much of it is sung says nothing of a saxophone.
            result.instruments, result.singing = True, None
        if not result.backing_audio_base64:
            # The beat map is for playing the sheet over the backing (``_beat_map``); a sheet
            # read from the mixture, or a backing ffmpeg could not encode, has none to play.
            result.beat_times_sec = None
        return result

    def _read_instruments(self, job: Job, wav: Path, work_dir: Path, mode: str, key: str | None, tempo: int | None,
                          time_signature: str | None, progress_from: float, audio_preview: bool, harmony: bool,
                          keyboard_transpose: int, song_start: bool) -> TranscriptionResult:
        """The instruments, not the singer (``Job.instruments``), in chords or polyphonic mode.  Chords are read from
        the song's instrumental, the voice taken out, which then plays under the sheet; every note is read from the
        mixture, as a lead instrument (a sax, a trumpet) goes with the voice in the separation.  A melody (an
        instrument's lead line) is read off the lead stem by ``_separate_and_transcribe`` itself."""
        from app.pipeline import separate

        span = 0.55 - progress_from
        source, separated = wav, False
        if mode == "chords" and separate.available():
            job.stage = STAGE_SEPARATING
            try:
                with _clocked(job, "separation"), separate.ranked(_PRIORITY_RANK[job.priority]):
                    separate.separate_file(
                        wav, work_dir / "vocals.wav",
                        progress=lambda f: setattr(job, "progress", progress_from + span * f),
                        backing_path=work_dir / "backing.wav")
                if (work_dir / "backing.wav").is_file():
                    source, separated = work_dir / "backing.wav", True
            except (MemoryError, separate.SeparationFailed) as ex:
                logger.warning("Job %s: %s; reading the instruments from the mixture", job.id[:8],
                               "out of memory separating vocals" if isinstance(ex, MemoryError) else ex)
        logger.info("Job %s: reading the instruments (%s) in %s mode", job.id[:8],
                    "the instrumental" if separated else "the mixture", mode)
        job.stage = STAGE_TRANSCRIBING
        result = _timed_transcribe(
            job, source, mode=mode, key_override=key, tempo_override=tempo, time_signature=time_signature,
            progress=lambda fraction: setattr(job, "progress", 0.55 + 0.45 * fraction),
            fast=False, audio_preview=audio_preview, harmony=harmony, keyboard_transpose=keyboard_transpose,
            song_start=song_start, backing_clock=separated)
        result.separated = False
        result.instruments = True
        # The band plays under the sheet, as under any song's: its instrumental, on the beat map read off it.
        result.backing_audio_base64 = _encode_backing(source) if separated else None
        if not result.backing_audio_base64:
            result.beat_times_sec = None
        return result

    def _run_link(self, job: Job, url: str, mode: str,
                  key: str | None, tempo: int | None,
                  time_signature: str | None, max_seconds: float, audio_preview: bool = True,
                  harmony: bool = False, keyboard_transpose: int = 0,
                  start_seconds: float = 0.0, end_seconds: float | None = None) -> None:
        """A link job's way in, on a fetch thread: the link resolved and the song downloaded and
        decoded to a file.  The job then joins the workers' line (``_fetched``) for ``_read_link``,
        which runs under this call's settings (the engine's tuning is a contextvar); a link that
        cannot be fetched ends here, with the step it stopped at."""
        from app.ingest.links import PREVIEW_NOTICE, LinkError, fetch_audio, resolve_source

        self._left_line(job)
        self._journal_started(job)
        job.status = STATUS_PROCESSING
        fetched = None
        try:
            job.stage = STAGE_FETCHING
            job.progress = 0.02
            with _clocked(job, "fetch"):
                source = resolve_source(url)
                job.source = _source_dict(source)
                fetched = fetch_audio(source, max_seconds, start_seconds=start_seconds, end_seconds=end_seconds)
            # The section that was kept, and the whole song's length now that it is known.
            job.source = {**job.source, "duration_seconds": fetched.song_seconds or job.source.get("duration_seconds"),
                          "start_seconds": fetched.start_seconds, "end_seconds": fetched.end_seconds}
            if fetched.preview:
                # YouTube refused the song; the store's 30-second preview stood in.
                job.source = {**job.source, "preview": True, "notice": PREVIEW_NOTICE}
            job.progress = 0.10
        except Exception as ex:  # noqa: BLE001 - job boundary; error goes to the client
            if fetched is not None:
                shutil.rmtree(fetched.path.parent, ignore_errors=True)
            job.finished_at = time.monotonic()
            if isinstance(ex, LinkError):
                self._failed(job, str(ex), "Link job", ex)
            else:
                self._crashed(job, "Link job", ex)
            self._journal_finished(job)
            self._trigger_webhook(job)
            return
        context = contextvars.copy_context()
        self._fetched(job, lambda: context.run(
            self._read_link, job, fetched, mode, key, tempo, time_signature, audio_preview, harmony,
            keyboard_transpose))

    def _read_link(self, job: Job, fetched, mode: str, key: str | None, tempo: int | None,
                   time_signature: str | None, audio_preview: bool, harmony: bool, keyboard_transpose: int) -> None:
        """A fetched song (``links.FetchedAudio``), on an inference worker: isolated and transcribed."""
        with self._cv:
            self._fetched_waiting[job.rank] -= 1
            self._fetched_ids.discard(job.id)
            self._cv.notify_all()  # the fetch threads may take the lane's next link
        self._left_line(job)
        job.status = STATUS_PROCESSING
        wav, song_seconds = fetched.path, fetched.song_seconds
        work_dir = wav.parent
        try:
            try:
                job.result = self._separate_and_transcribe(
                    job, wav, work_dir, mode, key, tempo, time_signature, progress_from=0.10,
                    audio_preview=audio_preview, harmony=harmony, keyboard_transpose=keyboard_transpose,
                    # A section from inside the song, or the store's preview, starts mid-bar.
                    song_start=not fetched.preview and not fetched.start_seconds)
                job.result.source = job.source
                job.result.song_duration_sec = round(song_seconds, 1)
                job.result.truncated = fetched.truncated
                # The song's own title and artist name its hymn, as a page's printed words do ("Hymn 34 | Great Is Thy
                # Faithfulness – CAC Choir Lagos"): the notes must still follow the tune they name.
                _offer_hymn(job, mode, _link_words(job.source))
            finally:
                # The fetched audio goes before the job reports done, not after: a client that
                # sees "done" and looks must find nothing of the song left on disk.
                shutil.rmtree(work_dir, ignore_errors=True)
                job.finished_at = time.monotonic()
            self._done(job, "Link job")
        except LowConfidenceError as ex:
            self._failed(job, str(ex), "Link job", ex)
        except Exception as ex:  # noqa: BLE001
            self._crashed(job, "Link job", ex)
        finally:
            self._journal_finished(job)
            self._trigger_webhook(job)

    def _run_score(self, job: Job, score_path: Path,
                   key: str | None, tempo: int | None,
                   time_signature: str | None,
                   from_page: bool = False, page_words: str = "", page_confidence: float | None = None) -> None:
        self._left_line(job)
        self._journal_started(job)
        job.status = STATUS_PROCESSING
        job.stage = STAGE_TRANSCRIBING
        work: Path | None = None
        try:
            try:
                from app.pipeline.score_transcriber import transcribe_score
                from app.pipeline.sheet_reader import (PAGE_WORDS, SHEET_SUFFIXES, page_read, read_sheet,
                                                       page_confidence as measured)
                score = score_path
                if score_path.suffix.lower() in SHEET_SUFFIXES:
                    # A photo or PDF of printed music: its tune is read into a score first.
                    work = Path(tempfile.mkdtemp(prefix="nf_sheet_"))
                    score = read_sheet(score_path, work)
                job.result = transcribe_score(
                    score, key_override=key, tempo_override=tempo,
                    time_signature_override=time_signature,
                )
                if work is not None:
                    # A photographed hymn page is offered its hymnbook version, as a sung one is: homr writes no
                    # ties and misreads lengths on old scans, which the published score has right. The words
                    # printed on it name which hymn sung to that tune it is: the title and verse the API read off it
                    # (Claude, when the page was sent as "Tonic solfa" and turned out to be staff) beside this
                    # worker's own reading of them.
                    words = work / PAGE_WORDS
                    own = words.read_text(encoding="utf-8") if words.exists() else ""
                    _offer_hymn(job, "melody", "\n".join(w for w in (page_words.strip(), own.strip()) if w))
                    # Not the exact score a notation file is: how well this page was read, so a good one is not
                    # undersold and a poor one still asks for a check (sheet_reader.page_confidence).
                    _page_confidence(job, measured(page_read(work), job.result.hymn_match))
                elif from_page:
                    # A page of tonic solfa the API read and sent as a score: a page reading all the same, as sure as
                    # its reader was.
                    _offer_hymn(job, "melody", page_words)
                    _page_confidence(job, measured(None, job.result.hymn_match, reader=page_confidence))
            finally:
                score_path.unlink(missing_ok=True)
                if work is not None:
                    shutil.rmtree(work, ignore_errors=True)
                job.finished_at = time.monotonic()
            self._done(job, "Score job")
        except LowConfidenceError as ex:
            self._failed(job, str(ex), "Score job", ex)
        except Exception as ex:  # noqa: BLE001
            self._note_failure(job, ex)
            job.status = STATUS_FAILED
            job.error = "An unexpected error occurred during score transcription. Please try uploading again."
            logger.exception("Score job %s EXCEPTION: %s%s%s",
                             job.id[:8], type(ex).__name__, self._clock(job), self._trail(job))
        finally:
            self._journal_finished(job)
            score_path.unlink(missing_ok=True)
            self._trigger_webhook(job)

    def _done(self, job: Job, label: str) -> None:
        _attach_free_part(job)
        job.status = STATUS_DONE
        job.progress = 1.0
        job.stage = None
        note_count = len(job.result.notes) if job.result else 0
        conf = job.result.overall_confidence if job.result else 0.0
        logger.info("%s %s DONE: %d notes, confidence=%.3f%s%s",
                    label, job.id[:8], note_count, conf, self._clock(job), self._trail(job))

    def _failed(self, job: Job, message: str, label: str, ex: Exception) -> None:
        self._note_failure(job, ex)
        job.status = STATUS_FAILED
        job.error = message
        job.stage = None
        # Expected outcome, not a defect: the clip was too noisy, or the link unusable.
        logger.warning("%s %s FAILED: %s%s%s", label, job.id[:8], ex, self._clock(job), self._trail(job))

    @staticmethod
    def _note_failure(job: Job, ex: Exception) -> None:
        """Where the job stopped and why (``Job.failure_stage``/``failure_code``), read before ``stage`` is cleared:
        a link's refusal names its own step; otherwise the part that was running."""
        from app.ingest.links import LinkError, failure_code

        if isinstance(ex, LinkError):
            job.failure_stage = ex.stage or "download"
            job.failure_code = failure_code(ex)
            return
        job.failure_stage = {STAGE_FETCHING: "download", STAGE_SEPARATING: "separation"}.get(job.stage, "transcription")
        job.failure_code = "low_confidence" if isinstance(ex, LowConfidenceError) else "internal"

    def _crashed(self, job: Job, label: str, ex: Exception) -> None:
        self._note_failure(job, ex)
        job.status = STATUS_FAILED
        job.error = _GENERIC_ERROR
        job.stage = None
        # exception(), so the traceback reaches the log drain: this is the line that
        # used to say only the exception type, leaving nothing to debug from.
        logger.exception("%s %s EXCEPTION: %s%s%s", label, job.id[:8], type(ex).__name__, self._clock(job),
                         self._trail(job))

    def _trigger_webhook(self, job: Job) -> None:
        if not job.callback_url:
            return
        if not _callback_allowed(job.callback_url):
            logger.warning("Webhook for job %s not sent: callback host is not in NF_CALLBACK_HOSTS%s",
                           job.id[:8], self._trail(job))
            return

        from dataclasses import asdict

        from app.api.schemas import JobResponse, ResultDto

        result_payload = None
        if job.result is not None:
            p = asdict(job.result)
            p["notes"] = p.pop("notes")  # match get_job behavior if any
            result_payload = ResultDto.model_validate(p)

        jr = JobResponse(status=job.status, progress=job.progress, stage=job.stage,
                         source=job.source, result=result_payload, error=job.error,
                         failure_stage=job.failure_stage, failure_code=job.failure_code)

        payload = jr.model_dump(by_alias=True, exclude_none=True)
        headers = _webhook_headers()

        def fire():
            # An API that is restarting (a deploy swaps it after the worker) is tried again
            # twice; one that answered 4xx has made up its mind and is not.
            for attempt, delay in enumerate(_WEBHOOK_DELAYS, 1):
                if delay:
                    time.sleep(delay)
                try:
                    with httpx.Client(timeout=10.0, follow_redirects=False) as client:
                        resp = client.post(job.callback_url, json=payload, headers=headers)
                        resp.raise_for_status()
                    job.delivered_at = time.monotonic()
                    self._journal_delete(job)  # the API has the result: the journal's copy has done its work
                    logger.info("Webhook for job %s delivered to %s", job.id[:8], job.callback_url)
                    return
                except Exception as e:  # noqa: BLE001 - delivery is best effort; the API's sweep is the net
                    answered = isinstance(e, httpx.HTTPStatusError) and e.response.status_code < 500
                    if answered or attempt == len(_WEBHOOK_DELAYS):
                        logger.warning("Failed to deliver webhook for job %s to %s: %s", job.id[:8], job.callback_url, e)
                        return
                    logger.info("Webhook for job %s not delivered (%s); trying again in %.0fs",
                                job.id[:8], e, _WEBHOOK_DELAYS[attempt])

        # Fire in a separate thread so we don't block the executor pool if the webhook is slow
        threading.Thread(target=fire, name=f"webhook-{job.id[:8]}", daemon=True).start()

    @staticmethod
    def _clock(job: Job) -> str:
        """Where the job's time went, as a log suffix: its wait in line, each part it reached
        (``Job.timings``) and the whole since its submit, in seconds."""
        parts = [f"{name}={seconds:.1f}s" for name, seconds in job.timings.items()]
        return " " + " ".join([*parts, f"total={time.monotonic() - job.created:.1f}s"])

    @staticmethod
    def _trail(job: Job) -> str:
        """The API's correlation id as a log suffix, or nothing when there is none."""
        return f" correlationId={job.correlation_id}" if job.correlation_id else ""

    def shutdown(self, wait: bool = True, timeout: float | None = None) -> None:
        """Drain the workers and drop all job state."""
        for _ in self._threads:
            self._push(_RANK_STOP, None)
        for _ in self._fetch_threads:
            self._push(_RANK_STOP, None, fetch=True)
        if wait:
            for t in self._threads + self._fetch_threads:
                t.join(timeout)

    def _purge_expired(self) -> None:
        now = time.monotonic()
        expired = [jid for jid, j in self._jobs.items()
                   if j.finished_at and now - j.finished_at > settings.job_ttl_seconds]
        for jid in expired:
            del self._jobs[jid]
            if self._journal is not None:
                self._journal.delete(jid)  # a result the API never answered for: its time is up on disk too
        self._shed_result_audio(now)

    def _shed_result_audio(self, now: float) -> None:
        """Keep the audio held by finished results within ``settings.result_audio_budget_mb``.

        Over budget, the oldest results whose webhook the API answered (it banks the result
        then) more than ``_RESULT_AUDIO_GRACE_SECONDS`` ago lose their audio fields, one at a
        time until the rest fit; their notes, scores and key stay until the TTL. A result the
        API has not banked — a website preview, a webhook that failed — is never touched, so a
        poll can still fetch everything. The API never banked the audio anyway
        (``TranscriptionResultCache`` drops both fields), and clients synthesise their own
        playback from the notes.
        """
        held = [j for j in self._jobs.values() if j.result is not None]
        total = sum(len(getattr(j.result, f, "") or "") for j in held for f in _AUDIO_FIELDS)
        budget = settings.result_audio_budget_mb * 1024 * 1024
        if total <= budget:
            return
        sheddable = sorted((j for j in held if j.delivered_at is not None
                            and now - j.delivered_at > _RESULT_AUDIO_GRACE_SECONDS),
                           key=lambda j: j.delivered_at)
        for job in sheddable:
            for f in _AUDIO_FIELDS:
                value = getattr(job.result, f, "") or ""
                if value:
                    total -= len(value)
                    setattr(job.result, f, "")
            logger.info("Job %s: audio dropped from its delivered result to keep memory in budget", job.id[:8])
            if total <= budget:
                return


# Fewer notes than this from a vocal stem is no tune: at least four, and one per three seconds of
# the clip (a sung line runs at one to three a second). Measured on instruments recorded alone
# as a browser sends them: a strummed guitar's stem passed the voice check on a two-second
# burst and gave one note, where the mixture gives 14 of 16. An orchestra caught from a video
# (a Listen from anywhere take) passes it too: MDX takes a flute or the strings for a voice, and
# the stem gave 9 and 11 notes in a minute (0.15-0.18 a second), the rest gated away as bleed,
# where the mixture reads hundreds. The sparsest stem a real voice left across the whole song
# bench (127 songs) gave 0.70 notes a second, so one per three seconds (0.33) parts them with
# room on both sides; under it the mixture is read as well and the fuller sheet kept.
_STEM_MIN_NOTES = 4
_STEM_SECONDS_PER_NOTE = 3.0


@contextmanager
def _clocked(job: Job, name: str):
    """Adds the wall-clock of its body to the job's timings, however the body ends."""
    started = time.monotonic()
    try:
        yield
    finally:
        job.timings[name] = job.timings.get(name, 0.0) + time.monotonic() - started


def _wants_second_sheet(job: Job, mode: str, tempo: int | None, harmony: bool, keyboard_transpose: int) -> bool:
    """Whether a song's sheet may be made with its second reading (``_second_sheet``): a voice's tune written as it
    was heard.  Not the chords and every-note modes (they read the mixture their own way), an instrument's line, a
    sheet for a transposed keyboard, a tempo that was given (only our own reading writes to one), or a visitor's
    preview (its minute of four cores is an account's).  A sheet asked for with parts (``harmony``, a written song)
    may: its parts are written again under the line the sheet ends with (``_parts_under``)."""
    return (mode == "melody" and not job.instruments and keyboard_transpose == 0 and tempo is None
            and job.priority != PRIORITY_PREVIEW)


def _parts_under(job: Job, result: TranscriptionResult) -> None:
    """Alto, tenor and bass written under ``result``'s own tune (``transcriber.harmonise_sheet``, as the harmonise
    endpoint writes them), in place of parts written under another reading's line.  A failure leaves the sheet with
    no parts, never the old ones under the wrong tune: the parts are an extra, the job is the tune."""
    from dataclasses import asdict

    from app.pipeline.transcriber import harmonise_sheet

    result.parts, result.parts_musicxml, result.parts_source = None, "", None
    try:
        parts, parts_musicxml = harmonise_sheet(
            result.key, int(result.tempo), result.time_signature, [asdict(n) for n in result.notes])
    except Exception as exc:  # noqa: BLE001 - the parts are an extra
        logger.warning("Job %s: parts under the second reading's line failed: %r", job.id[:8], exc)
        return
    if parts:
        result.parts, result.parts_musicxml, result.parts_source = parts, parts_musicxml, "written"


class _SecondReading:
    """A song job's second reading (``app.pipeline.sheetsage``): SheetSage2 hearing the mix in its child from
    ``start()`` until the sheet is made (``reading()``, waited for at most ``NF_SHEETSAGE_WAIT_SECONDS`` and then
    in hand) or the job ends (``stop()``).  Nothing at all unless it is switched on and installed
    (``sheetsage.available``)."""

    def __init__(self, job: Job, mix: Path) -> None:
        self._job, self._mix = job, mix
        self._listening = None
        self._asked = False
        self._reading = None

    def start(self) -> None:
        from app.pipeline import sheetsage

        if self._listening is not None or not sheetsage.available():
            return
        try:
            self._listening = sheetsage.Listening(self._mix)
        except Exception as exc:  # noqa: BLE001 - the song is read without it, as before
            logger.warning("Job %s: the second reading could not start: %r", self._job.id[:8], exc)

    @property
    def threads(self) -> int:
        """The CPUs it is working on, which the words' Whisper then leaves alone; none when it is not listening, or
        listens on a host of its own (``sheetsage.remote``)."""
        from app.pipeline import sheetsage

        return settings.sheetsage_threads if self._listening is not None and not sheetsage.remote() else 0

    def reading(self):
        if self._listening is None:
            return None
        if not self._asked:
            self._asked = True
            with _clocked(self._job, "second_wait"):
                self._reading = self._listening.reading(settings.sheetsage_wait_seconds)
            if self._reading is None:
                logger.info("Job %s: no second reading; the sheet is our own", self._job.id[:8])
            else:
                logger.info("Job %s: second reading in %.1fs: key %s, %d beats in %s, %d sung notes",
                            self._job.id[:8], self._listening.seconds, self._reading.key, len(self._reading.beats),
                            self._reading.meter, len(self._reading.vocal))
        return self._reading

    def stop(self) -> None:
        if self._listening is not None:
            self._listening.stop()


def _second_sheet(job: Job, second: _SecondReading, ours: TranscriptionResult | None, audio_preview: bool,
                  key: str | None, time_signature: str | None) -> TranscriptionResult | None:
    """The song's sheet made of its second reading's line (``app.pipeline.sheetsage_sheet``): their notes and
    bars with our octave, tempo level, key and chords, when their line is the singer our own reading (``ours``)
    heard; their line alone when ours made no sheet (``ours`` None).  None, and the sheet stays ours (or the job
    fails as it would have): no second reading, no sung line in it, a line that does not agree with ours, bars
    other than the time signature that was asked for, or anything going wrong in the making."""
    from app.pipeline import sheetsage_sheet

    try:
        reading = second.reading()
        if reading is None or (time_signature and time_signature != reading.meter):
            return None
        their = sheetsage_sheet.fuse(reading, ours) if ours is not None else sheetsage_sheet.alone(reading)
        how = sheetsage_sheet.compared(reading, ours) if ours is not None else "ours made no sheet"
        led = False
        if their is None and ours is not None and settings.sheetsage_lead:
            their, led = sheetsage_sheet.lead(reading, ours), True
        if their is None:
            if ours is not None:
                logger.info("Job %s: the second reading's line is not used (%s); the sheet is our own",
                            job.id[:8], how)
            return None
        if key and ours is None:
            return None  # a key was given, and only our own reading writes notes in a given key
        their = sheetsage_sheet.split_at_words(their, _word_starts(job))
        result = sheetsage_sheet.sheet(their, ours, audio_preview=audio_preview, keep_key=bool(key))
    except Exception as exc:  # noqa: BLE001 - the sheet stays our own
        logger.warning("Job %s: the second reading's sheet failed: %r", job.id[:8], exc)
        return None
    if led:
        logger.info("Job %s: the second reading's line leads (%s); the sheet is theirs (%d notes)", job.id[:8],
                    how, len(result.notes))
        return result
    logger.info("Job %s: the sheet is the second reading's line (%d notes; %s; %s)", job.id[:8],
                len(result.notes), how, "checked against ours" if their.checked else "ours too thin to check it")
    return result


def _start_hearing(job: Job, vocals: Path, beside: int = 0):
    """Whisper started on a separated song's stem while its notes are read (``lyrics.Hearing``), or None: the
    overlap off, Whisper off or missing, or one CPU (the reading would only wait on it).  Whisper gets the CPUs the
    reading leaves, one, at most ``NF_WHISPER_THREADS``, so the two never ask for more than the container has;
    ``beside`` more are left to the song's second reading when that is listening (never fewer than one for Whisper)."""
    from app import cpus
    from app.pipeline import lyrics

    available = cpus.available()
    if not settings.lyrics_overlap or available < 2 or not lyrics.available():
        return None
    try:
        return lyrics.Hearing(vocals, threads=max(1, min(settings.whisper_threads, available - 1 - beside)))
    except Exception as exc:  # noqa: BLE001 - the words are heard afterwards, as before
        logger.warning("Job %s: lyrics could not start beside the notes: %r", job.id[:8], exc)
        return None


def _hear_words(job: Job, vocals: Path, result: TranscriptionResult, hearing=None) -> None:
    """A separated song's words (``app.pipeline.lyrics``): every line heard, and the sung ones laid
    under the notes, on ``result.words``.  Nothing when Whisper is off, missing or hears none.  ``hearing``:
    Whisper already listening (``_start_hearing``); the job's ``lyrics`` time is then only its wait for it.

    The words are also written into the staff's MusicXML (``lyrics.attach_to_musicxml``), so the staff,
    the PDF and the downloaded MusicXML carry them: the clients engrave ``result.musicxml`` as it stands,
    and a doh the worker was unsure of keeps them too (its alternative engravings are the same notes,
    respelled).  The attach refuses a score whose heads do not number the notes, so a sheet is never
    filed with a word under the wrong note.
    """
    from app.pipeline import lyrics

    if not job.known_words and hearing is None and not lyrics.available():
        return
    with _clocked(job, "lyrics"):
        try:
            if job.known_words:
                # Words we wrote ourselves: nothing is heard or looked up.
                lines, source = lyrics.from_known(job.known_words), "written"
            else:
                heard = hearing.lines() if hearing is not None else lyrics.hear(vocals)
                if hearing is not None:
                    logger.info("Job %s: words heard beside the notes in %.1fs", job.id[:8], hearing.seconds)
                clip_seconds = _seconds_of(vocals)
                lines, source = lyrics.published_or_heard(
                    heard, _song_for_words(job, clip_seconds), clip_seconds,
                    log=lambda line: logger.info("Job %s: %s", job.id[:8], line))
            result.words = lyrics.build(lines, result, (result.singing or {}).get("sections"), source=source)
            if result.words and result.words.get("underlay"):
                underlay = result.words["underlay"]
                before = result.musicxml
                # All or nothing: every engraving is written before any is kept, so a failure leaves the sheet and
                # its alternatives alike, and choosing another doh never drops the words.
                laid = lyrics.attach_to_musicxml(before, underlay)
                alternatives = result.key_alternatives or []
                laid_alternatives = [lyrics.attach_to_musicxml(alt.musicxml, underlay) for alt in alternatives]
                result.musicxml = laid
                for alt, musicxml in zip(alternatives, laid_alternatives):
                    alt.musicxml = musicxml
                if result.musicxml != before:
                    laid = sum(1 for s in lyrics.per_note_syllables(underlay) if s and s != "_")
                    logger.info("Job %s: %d syllables under the staff", job.id[:8], laid)
        except Exception as exc:  # noqa: BLE001 - the sheet stands without its words
            logger.warning("Job %s: lyrics failed: %r", job.id[:8], exc)
    if result.words:
        logger.info("Job %s: words, %d lines (%s)", job.id[:8], len(result.words["lines"]), result.words["source"])


def _attach_free_part(job: Job) -> None:
    """The sheet's free part (``app.pipeline.free_part``) on the result, when the submit asked for one: made once the
    words are under the staff and the chords are in it, so the cut carries them.  Never a reason to fail the job: a
    cut that cannot be made leaves the sheet whole, and the API (which holds back the paid part) is then told so by
    the absence of ``free_part``."""
    if job.free_part_seconds is None or job.result is None:
        return
    from app.pipeline import free_part

    try:
        job.result.free_part = free_part.cut(job.result, job.free_part_seconds)
    except Exception as exc:  # noqa: BLE001 - the sheet stands without its cut
        logger.warning("Job %s: the free part was not cut: %r", job.id[:8], exc)


def _song_for_words(job: Job, clip_seconds: float) -> dict | None:
    """What a song's published lyrics are looked up by (``lyrics.published_or_heard``): a link's title and artist,
    the whole song's length and where the clip starts in it (a store preview's start is not known), else an
    upload's own title and artist tags, the file's length and its start."""
    source = job.source
    if source and source.get("title") and source.get("artist"):
        return {"title": source["title"], "artist": source["artist"], "duration": source.get("duration_seconds"),
                "start": None if source.get("preview") else float(source.get("start_seconds") or 0.0)}
    tags = job.file_tags or {}
    if tags.get("title") and tags.get("artist"):
        return {"title": tags["title"], "artist": tags["artist"], "duration": job.upload_seconds or clip_seconds,
                "start": 0.0}
    return None


def _seconds_of(path: Path) -> float:
    import soundfile

    return float(soundfile.info(str(path)).duration)


def _word_starts(job: Job) -> list[float]:
    """When each of a written song's words starts (seconds), so a note held across two of them on one pitch is
    written twice (``vocal.known_word_starts``); none for any other job, or an instrument's line."""
    if not job.known_words or job.instruments:
        return []
    from app.pipeline import lyrics

    return [word.start for line in lyrics.from_known(job.known_words) for word in line.words]


def _heard_starts(hearing):
    """When each word Whisper is hearing on a song's stem starts, for the notes to be cut at (``vocal.heard_word_starts``);
    asked only once a held note needs them, so the notes wait for the words there and nowhere else.  None without a
    hearing, or with ``NF_SONG_HEARD_CUTS=0``."""
    if hearing is None or not settings.song_heard_cuts:
        return None
    return lambda: [word.start for line in hearing.lines() for word in line.words]


def _timed_transcribe(job: Job, path: Path, progress, **options) -> TranscriptionResult:
    """``transcribe``, with the time each of its stages took (``StageClock``) added to the job's timings."""
    clock = StageClock(progress)
    try:
        with vocal.known_word_starts(_word_starts(job)):
            return transcribe(path, progress=clock, **options)
    finally:
        for name, ms in clock.ms().items():
            job.timings[name] = job.timings.get(name, 0.0) + ms / 1000.0


def _result_from_record(record: dict) -> TranscriptionResult:
    """A journaled result (``JobQueue._journal_finished``: ``asdict`` of the pipeline's own) back as
    one; a field this version does not have is left out, and one it cannot build raises."""
    known = {f.name for f in fields(TranscriptionResult)}
    kept = {name: value for name, value in record.items() if name in known}
    kept["notes"] = [TranscribedNote(**note) for note in kept.get("notes") or []]
    if kept.get("key_alternatives"):
        kept["key_alternatives"] = [KeyAlternative(**alt) for alt in kept["key_alternatives"]]
    return TranscriptionResult(**kept)


def _link_words(source: dict | None) -> str:
    """A linked song's title and artist, as words that may name its hymn ("" for a store's preview: its title is the
    store's song, and only 30 seconds of it were heard)."""
    if not source or source.get("preview"):
        return ""
    return "\n".join(str(source.get(k) or "").strip() for k in ("title", "artist") if source.get(k))


def _page_confidence(job: Job, confidence: float) -> None:
    """A page reading's confidence on the sheet and on each note (read off a page, every note is as sure as the page)."""
    job.result.overall_confidence = confidence
    for n in job.result.notes:
        n.conf = confidence


def _offer_hymn(job: Job, mode: str, page_words: str = "") -> None:
    """Attach ``hymn_match`` when a melody's tune clearly matches a hymn we hold.

    Once, at the end of a melody (or song) transcription, or of a photo or PDF of printed music: a choir's parts, chords mode and an
    arrangement written under the tune are read against their own beats, which the hymnbook
    version would not keep, so they are never offered one. Recognition is an extra on top of the
    sheet: any failure leaves the result as it was.
    """
    if mode != "melody" or job.result is None or job.result.parts or not settings.hymn_match:
        return
    from app.pipeline import hymn_match

    try:
        found = hymn_match.offer(job.result, page_words=page_words)
    except Exception as ex:  # noqa: BLE001 - the offer is optional; the sheet is not
        logger.warning("Job %s: hymn matching skipped: %r", job.id[:8], ex)
        return
    job.result.hymn_match = found
    if found:
        # One line per offer, for counting how often it fires; the hymn is public, the take is not named.
        logger.info("hymn_match job=%s hymn=%s kind=%s confidence=%.3f chosen=%s",
                    job.id[:8], found["slug"], found["kind"], found["confidence"], found.get("chosen") or "-")


#: Modes that transcribe every instrument, so a song in them is read whole, never its vocal stem.
_MIXTURE_MODES = ("poly", "chords")


def _stem_min_notes(wav: Path) -> int:
    import soundfile as sf

    try:
        seconds = float(sf.info(str(wav)).duration)
    except Exception:  # noqa: BLE001 - our own WAV; the floor still holds
        seconds = 0.0
    return max(_STEM_MIN_NOTES, int(seconds / _STEM_SECONDS_PER_NOTE))


# What the band check heard behind a melody upload's voice.
BAND_NONE, BAND_UNSURE, BAND_HEARD = "none", "unsure", "heard"


def _sounds_like_a_song(job: Job, audio_path: Path, mode: str) -> str:
    """Whether a melody upload has a band behind the voice (``separate.accompaniment``): heard,
    none, or too near the line to call, which its backing settles once it is separated."""
    from app.pipeline import separate

    if mode != "melody" or not separate.available():
        return BAND_NONE
    try:
        peaks = separate.accompaniment(audio_path)
    except Exception as exc:  # noqa: BLE001 - an unreadable clip fails in transcribe(), with its own message
        logger.warning("Job %s: accompaniment check failed (%s); not isolating", job.id[:8], exc)
        return BAND_NONE
    if peaks >= separate.ACCOMPANIMENT_MIN_PEAKS:
        heard, said = BAND_HEARD, "band heard, isolating the vocal"
    elif peaks >= separate.ACCOMPANIMENT_UNSURE_PEAKS:
        heard, said = BAND_UNSURE, "unsure, isolating to see what the backing holds"
    else:
        heard, said = BAND_NONE, "solo, no isolation"
    logger.info("Job %s: accompaniment check %.1f tonal peaks per frame -> %s", job.id[:8], peaks, said)
    return heard


# The instrumental is sent to the client as a mono MP3 at this bit rate: a six-minute song
# is about 2 MB, against 24 MB as the 16-bit WAV. Rehearsal playback does not need more.
_BACKING_BITRATE = "48k"


def _encode_backing(wav_path: Path) -> str:
    """The instrumental WAV as a base64 mono MP3, or "" when ffmpeg is not available.

    An empty string is a feature quietly missing rather than a failed job: the sheet and
    the piano playback are still there, and a client that sees no backing simply does not
    offer to play over the song.

    Written to a file, not a pipe: ffmpeg writes the MP3's Xing/LAME header, which says how
    many samples of encoder delay lead the audio (1105, 50 ms at 22.05 kHz) and pad its end,
    only when it can seek back to the start.  Piped, the header was missing, and every player
    started the instrumental 52 ms late against the notes it is played under; with it, a
    decoder that reads the header (ffmpeg does) cuts the delay and the clicks of a test track
    decode where they were (``tests/test_queue.py``).  One that ignores it is no worse off.
    """
    import base64
    import subprocess

    ffmpeg = shutil.which("ffmpeg")
    if not ffmpeg or not wav_path.is_file():
        return ""
    mp3 = wav_path.with_name(wav_path.stem + "-backing.mp3")
    try:
        subprocess.run(
            [ffmpeg, "-v", "error", "-nostdin", "-y", "-i", str(wav_path), "-ac", "1", "-ar", "22050",
             "-codec:a", "libmp3lame", "-b:a", _BACKING_BITRATE, "-f", "mp3", str(mp3)],
            capture_output=True, timeout=120, check=True)
        data = mp3.read_bytes()
    except Exception as exc:  # noqa: BLE001 - the backing is a nicety; the sheet is the job
        logger.warning("Backing track not encoded: %s", exc)
        return ""
    finally:
        mp3.unlink(missing_ok=True)
    return base64.b64encode(data).decode("ascii")


def _source_dict(source) -> dict:
    return {
        "provider": source.provider,
        "url": source.url,
        "title": source.title,
        "artist": source.artist,
        "thumbnail_url": source.thumbnail_url,
        "duration_seconds": source.duration,
    }


def _default_queue() -> JobQueue:
    return JobQueue(workers=settings.inference_workers, pro_lane_workers=settings.pro_lane_workers)


job_queue = _default_queue()
