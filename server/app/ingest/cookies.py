"""Whether YouTube still takes the sign-in cookies, so the console can say so before a user does.

The cookies (``NF_YTDLP_COOKIES_FILE``, from the ``YTDLP_COOKIES`` secret) are what gets the videos
YouTube refuses to a data-centre address past its sign-in check, and they stop working without
warning: YouTube rotates them when the account is used in a browser, and they expire.  Every yt-dlp
call says which it was (``links._check_cookies``): rejected when yt-dlp warns that they are no longer
valid or YouTube asks for a sign-in although they were sent, accepted when a call with them succeeds
without that warning.  A check of its own runs at startup and every
``settings.ytdlp_cookie_check_hours``, so an expiry is noticed on a day nobody pastes a link.

The state is in memory, one worker process: ``state()`` is what ``GET /v1/links/health`` answers and
what the API turns into the console's alert.  It never holds or returns a cookie.
"""

from __future__ import annotations

import logging
import os
import threading
import time
from datetime import datetime, timezone
from pathlib import Path

from app.config import settings

logger = logging.getLogger(__name__)

#: A public video that needs no sign-in: the check reads its details only, never its audio.
CHECK_URL = "https://www.youtube.com/watch?v=dQw4w9WgXcQ"
CHECK_TIMEOUT_SECONDS = 60.0
#: The first check waits for the worker to come up (and for yt-dlp's own update to start).
FIRST_CHECK_AFTER_SECONDS = 90.0

_lock = threading.Lock()
_state: dict = {"state": "unknown", "since": None, "reason": None}


def configured() -> bool:
    """Whether a cookies file with something in it is mounted (compose mounts /dev/null with no secret)."""
    path = os.getenv("NF_YTDLP_COOKIES_FILE", "").strip()
    try:
        return bool(path) and Path(path).is_file() and Path(path).stat().st_size > 0
    except OSError:
        return False


def _set(state: str, reason: str | None) -> None:
    with _lock:
        if _state["state"] != state:
            _state.update(state=state, since=datetime.now(timezone.utc).isoformat(timespec="seconds"))
        _state["reason"] = reason


def rejected(reason: str) -> None:
    """YouTube turned the cookies down on a call that sent them."""
    _set("rejected", reason)


def accepted() -> None:
    """A call that sent the cookies went through with no complaint about them."""
    _set("ok", None)


def state() -> dict:
    """``{"configured", "state", "since", "reason"}``: state is "ok", "rejected", or "unknown" until a
    call with the cookies has been made (and always without cookies); ``since`` is when it last changed."""
    with _lock:
        if not configured():
            return {"configured": False, "state": "unknown", "since": None, "reason": None}
        return {"configured": True, **_state}


def reset() -> None:
    """Forget what was seen (tests)."""
    with _lock:
        _state.update(state="unknown", since=None, reason=None)


def check_now() -> str:
    """Ask YouTube for one public video's details with the cookies, and return the state after it.

    A call that fails for another reason (YouTube unreachable, the video gone) leaves the state as it
    was: only YouTube's word about the cookies moves it.
    """
    if not configured():
        return "unknown"
    from app.ingest import links

    try:
        with links._ytdlp_args() as base:
            links._run_ytdlp([*base, "--skip-download", "--print", "id", CHECK_URL], CHECK_TIMEOUT_SECONDS, "youtube")
    except links._YtdlpFailed:
        pass
    except (OSError, ValueError) as exc:
        logger.warning("cookie check could not run: %r", exc)
    return state()["state"]


def start_background() -> threading.Thread | None:
    """Check shortly after startup and then every ``settings.ytdlp_cookie_check_hours``, in a daemon
    thread.  Nothing starts without cookies or with the hours at 0."""
    if settings.ytdlp_cookie_check_hours <= 0 or not configured():
        return None

    def loop() -> None:
        time.sleep(FIRST_CHECK_AFTER_SECONDS)
        while True:
            try:
                found = check_now()
                logger.info("youtube cookies: %s", found)
            except Exception:  # noqa: BLE001 - a check must never take the worker down
                logger.exception("cookie check crashed")
            time.sleep(settings.ytdlp_cookie_check_hours * 3600)

    thread = threading.Thread(target=loop, name="ytdlp-cookie-check", daemon=True)
    thread.start()
    return thread
