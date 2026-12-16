"""``POST /v1/render/part``: a choir part's rehearsal track as audio, on the piano or another instrument
(``app/pipeline/part_audio.py``), for the API to send on WhatsApp as a voice note. Synchronous, like ``/identify``: a
carol's track is a second or two of one core, in the threadpool, sharing ``/identify``'s slots so the two together never
take more; one that cannot get a slot within ``identify_wait_seconds`` is a 503. Behind the same ``X-Api-Key`` as every
``/v1`` route (``ApiKeyAuthMiddleware``).
"""

from __future__ import annotations

import logging
import time

from fastapi import APIRouter, HTTPException
from fastapi.responses import Response
from typing import Literal

from pydantic import BaseModel, Field
from starlette.concurrency import run_in_threadpool

from app.api.routes import _identify_slots as _slots
from app.config import settings

logger = logging.getLogger(__name__)

router = APIRouter(prefix="/v1/render")

BUSY_MESSAGE = "The track maker is busy right now. Please try again in a few seconds."


Instrument = Literal["piano", "sax", "trumpet", "violin", "cello", "guitar"]


class RenderPartRequest(BaseModel):
    tempo: float = Field(gt=0, le=400)
    time_signature: str = Field("4/4", max_length=8)
    pickup_beats: float = Field(0.0, ge=0, le=16)
    #: Each voice's notes as ``[pitchMidi, startBeat, durBeats]`` rows.
    parts: dict[str, list[list[float]]] = Field(max_length=8)
    #: Each voice's level, 0 to 1; a voice left out is not played.
    gains: dict[str, float] = Field(max_length=8)
    count_in: bool = True
    speed: float = Field(1.0, ge=0.5, le=1.5)
    #: What every part is played on (``part_audio.INSTRUMENTS``); the piano unless asked.
    instrument: Instrument = "piano"
    #: A voice played on another instrument than ``instrument`` (an ensemble: violin on the tune, cello on the bass).
    instruments: dict[str, Instrument] = Field(default_factory=dict, max_length=8)


class _Busy(Exception):
    pass


@router.post("/part", summary="A choir part's rehearsal track (Ogg Opus, or MP3 without an Opus encoder)")
async def render_part(request: RenderPartRequest) -> Response:
    if any(not 0 <= g <= 1 for g in request.gains.values()):
        raise HTTPException(422, "A part's level is between 0 and 1.")
    try:
        encoded = await run_in_threadpool(_render, request)
    except _Busy:
        raise HTTPException(503, BUSY_MESSAGE, headers={"Retry-After": "5"})
    return Response(content=encoded.data, media_type=encoded.content_type)


def _render(request: RenderPartRequest):
    from app.pipeline import part_audio

    if not _slots.acquire(timeout=settings.identify_wait_seconds):
        logger.warning("render_part outcome=busy")
        raise _Busy()
    started = time.perf_counter()
    try:
        try:
            samples = part_audio.render(request.parts, request.gains, request.tempo, request.time_signature,
                                        request.pickup_beats, request.count_in, request.speed,
                                        request.instrument, request.instruments)
        except part_audio.RenderError as ex:
            raise HTTPException(422, str(ex))
        encoded = part_audio.encode(samples)
        logger.info("render_part seconds=%.1f bytes=%d type=%s instrument=%s elapsed=%.2f",
                    len(samples) / part_audio.SAMPLE_RATE, len(encoded.data), encoded.content_type,
                    ",".join(sorted({request.instrument, *request.instruments.values()})), time.perf_counter() - started)
        return encoded
    finally:
        _slots.release()
