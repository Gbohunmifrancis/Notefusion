"""The publishing studio's two routes (app/studio): a song's reading, and an arrangement of it.

A studio song is submitted through ``/v1/transcribe`` or ``/v1/transcribe/link`` with
``priority=studio`` (the queue's lowest lane, started only while no one else's job is waiting or
running) and no callback, so the API's user paths never hear of it. These routes read what it found
and arrange it; neither touches a user's job.
"""

from __future__ import annotations

import base64
import logging

from fastapi import APIRouter, HTTPException, Request
from pydantic import BaseModel, Field
from starlette.concurrency import run_in_threadpool

from app.jobs.queue import STATUS_DONE, STATUS_FAILED
from app.studio import arrange as studio_arrange
from app.studio import checks as studio_checks
from app.studio import engrave
from app.studio import reading as studio_reading

logger = logging.getLogger(__name__)

router = APIRouter(prefix="/v1/studio")

#: The most words an arrangement takes (a long song's lyric, hyphenated, is a few thousand characters).
MAX_WORDS = 20_000


@router.get("/jobs/{job_id}/reading")
async def studio_reading_for(request: Request, job_id: str) -> dict:
    from app.api.routes import _get_queue

    queue = _get_queue(request)
    job = queue.get(job_id)
    if job is None:
        raise HTTPException(404, "Unknown or expired job id.")
    body: dict = {"status": job.status, "stage": job.stage, "progress": job.progress,
                  "queuePosition": queue.queue_position(job_id), "error": job.error}
    if job.status == STATUS_DONE and job.result is not None:
        try:
            body["reading"] = studio_reading.from_result(job.result)
        except Exception as exc:  # noqa: BLE001 - a reading the studio cannot use is reported, not raised
            logger.warning("Studio reading of %s unusable: %r", job_id[:8], exc)
            body["status"] = STATUS_FAILED
            body["error"] = "The engine's reading of this song could not be used for an arrangement."
    return body


class ArrangeRequest(BaseModel):
    reading: dict
    format: str = Field(pattern="^(satb|easy_piano)$")
    title: str = Field(min_length=1, max_length=200)
    writers: str = Field(min_length=1, max_length=1000)
    copyright: str = Field(min_length=1, max_length=2000)
    arranger: str = Field(min_length=1, max_length=120)
    artist: str = Field(default="", max_length=200)
    subtitle: str = Field(default="", max_length=120)
    lyrics: str = Field(default="", max_length=MAX_WORDS)


def _arrange(body: ArrangeRequest) -> dict:
    reading = studio_reading.parse(body.reading)
    credits = engrave.Credits(title=body.title.strip(), writers=body.writers.strip(), copyright=body.copyright.strip(),
                              arranger=body.arranger.strip(), artist=body.artist.strip(), subtitle=body.subtitle.strip())
    arrangement = studio_arrange.arrange(reading, body.format, body.lyrics or None)
    musicxml = engrave.to_musicxml(arrangement, credits)
    pdf, pages = engrave.render_pdf(musicxml, arrangement, credits)
    from app.pipeline.chords import tonic_name

    return {
        "pdfBase64": base64.b64encode(pdf).decode("ascii"),
        "musicXml": musicxml,
        "checks": studio_checks.pdf_checks(pdf, credits) + studio_checks.music_checks(arrangement),
        "summary": {
            "key": f"{tonic_name(arrangement.tonic_pc, arrangement.mode).replace('-', 'b')} {arrangement.mode}",
            "timeSignature": arrangement.time_signature, "tempo": arrangement.tempo, "pages": pages,
            "transposedBy": arrangement.transposed_by, "bytes": len(pdf), "report": arrangement.report,
        },
    }


@router.post("/arrange")
async def studio_arrange_song(body: ArrangeRequest) -> dict:
    try:
        return await run_in_threadpool(_arrange, body)
    except ValueError as exc:
        raise HTTPException(422, str(exc)) from exc
