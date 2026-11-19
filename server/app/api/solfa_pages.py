"""``POST /v1/solfa/read``: a photo, scan or PDF of a page of Tonic Solfa read by our own reader
(``app/pipeline/solfa_page.py``), answered as the API's ``ISolfaPageReader`` answers, with a ``confidence`` beside it.

Synchronous, like ``/identify``: a page is read in a second or two of one core, in the threadpool and never in the job
queue, at most ``identify_concurrency`` at once (the same slots, so the two together never take more), and a read that
cannot get a slot within ``identify_wait_seconds`` is a 503. The file is deleted before the answer is sent.
"""

from __future__ import annotations

import logging
import tempfile
import time
from pathlib import Path

from fastapi import APIRouter, File, HTTPException, UploadFile
from starlette.concurrency import run_in_threadpool

from app.api.routes import _identify_slots as _slots
from app.config import TEMP_PREFIX, settings

logger = logging.getLogger(__name__)

router = APIRouter(prefix="/v1/solfa")

PAGE_SUFFIXES = {".jpg", ".jpeg", ".png", ".webp", ".pdf"}
#: The API's own cap for a page (a phone photo is 2 to 8 MB).
MAX_PAGE_BYTES = 25 * 1024 * 1024
BUSY_MESSAGE = "The page reader is busy right now. Please try again in a few seconds."



class _Busy(Exception):
    pass


@router.post("/read", summary="Read a page of Tonic Solfa (a photo, scan or PDF) into its tune")
async def read_solfa_page(page: UploadFile = File(...)) -> dict:
    from app.pipeline import solfa_page

    suffix = Path(page.filename or "page.jpg").suffix.lower()
    if suffix not in PAGE_SUFFIXES:
        raise HTTPException(415, f"Unsupported page format '{suffix}'.")
    if not solfa_page.LineReader.available():
        raise HTTPException(503, "The page reader's model is not installed.")
    with tempfile.NamedTemporaryFile(prefix=TEMP_PREFIX, suffix=suffix, delete=False) as tmp:
        path = Path(tmp.name)
        written = 0
        while chunk := await page.read(1024 * 1024):
            written += len(chunk)
            if written > MAX_PAGE_BYTES:
                tmp.close()
                path.unlink(missing_ok=True)
                raise HTTPException(413, "That page is too large.")
            tmp.write(chunk)
    if written == 0:
        path.unlink(missing_ok=True)
        raise HTTPException(422, "Empty page upload.")
    try:
        return await run_in_threadpool(_read, path)
    except _Busy:
        raise HTTPException(503, BUSY_MESSAGE, headers={"Retry-After": "5"})
    finally:
        path.unlink(missing_ok=True)


def _read(path: Path) -> dict:
    from app.pipeline import solfa_page

    if not _slots.acquire(timeout=settings.identify_wait_seconds):
        logger.warning("solfa_read outcome=busy")
        raise _Busy()
    started = time.perf_counter()
    try:
        try:
            read = solfa_page.read_page(path)
        except Exception as ex:  # noqa: BLE001 - a picture we cannot open is the sender's, not ours
            logger.info("solfa_read unreadable: %s: %s", type(ex).__name__, ex)
            raise HTTPException(422, "This page could not be opened. Send a JPEG, PNG, WebP or PDF.")
        logger.info("solfa_read outcome=%s notes=%d confidence=%.2f elapsed=%.2f", read["notation"], len(read["notes"]),
                    read["confidence"], time.perf_counter() - started)
        return read
    finally:
        _slots.release()
