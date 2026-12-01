"""A song's published, line-timed lyrics from LRCLIB (https://lrclib.net: free, no key), by its title and artist.

Whisper hears a sung Pidgin line weakly and writes no Yoruba at all, so where a song's words are published they are
the better text: ``lyrics.from_published`` lays them on the clip's clock and keeps them only when they clearly
belong to the recording.  Only the song's title, artist and length are ever sent, never anything of the user's.

``find`` asks ``/api/get`` (title, artist and, when known, the track's length: LRCLIB takes it within 2 s) and then
``/api/search``, and picks among the results the one whose title and artist name the song, with synced lyrics, its
length nearest.  The whole lookup has ``BUDGET_SECONDS``; an answer (a miss too) is kept in memory per title and
artist.  It never raises: any error or a timeout is None.  ``NF_LYRICS_LOOKUP=0`` turns it off.
"""

from __future__ import annotations

import json
import logging
import re
import time
import unicodedata
import urllib.error
import urllib.parse
import urllib.request
from collections import OrderedDict
from dataclasses import dataclass
from threading import Lock

from app.config import settings

logger = logging.getLogger(__name__)

API = "https://lrclib.net/api"
USER_AGENT = "NoteFusion (https://notefusion.studio)"
# The whole lookup, every call in it: a song's sheet waits on it.
BUDGET_SECONDS = 4.0
# A result's length counts as the track's within this; LRCLIB's own /api/get allows 2 s.
DURATION_TOLERANCE = 3.0
CACHE_SIZE = 512
_MAX_RESPONSE_BYTES = 2_000_000
_STDLIB_URLOPEN = urllib.request.urlopen


class _LrclibRedirects(urllib.request.HTTPRedirectHandler):
    """Refuses redirects off HTTPS or away from lrclib.net."""

    def redirect_request(self, req, fp, code, msg, headers, newurl):
        resolved = urllib.parse.urlsplit(urllib.parse.urljoin(req.full_url, newurl))
        if resolved.scheme.lower() != "https" or (resolved.hostname or "").lower() != "lrclib.net":
            return None
        return super().redirect_request(req, fp, code, msg, headers, newurl)

_CACHE: OrderedDict[tuple[str, str], "Published | None"] = OrderedDict()
_LOCK = Lock()


@dataclass(frozen=True)
class LrcLine:
    start: float
    end: float | None  # the next line's start (an empty line, LRC's mark of a gap, ends one); None for the last
    text: str


@dataclass(frozen=True)
class Published:
    track: str
    artist: str
    duration: float | None
    lines: tuple[LrcLine, ...]


# ── LRC ──────────────────────────────────────────────────────────────────────────────────────────

_STAMP = re.compile(r"\[(\d+):(\d{1,2}(?:[.:]\d{1,3})?)\]")


def parse_lrc(text: str) -> list[LrcLine]:
    """``[mm:ss.xx] words`` lines in time order, each ending where the next begins.  A line with several stamps is
    each of them; tags (``[ar:…]``) and empty lines are no lines, but an empty one still ends the line before it."""
    stamped: list[tuple[float, str]] = []
    for raw in (text or "").splitlines():
        stamps = list(_STAMP.finditer(raw))
        if not stamps or stamps[0].start() != 0:
            continue
        # Zero-width spaces and the like (LRCLIB's texts carry some) are no part of a word.
        words = "".join(c for c in raw[stamps[-1].end():] if unicodedata.category(c) != "Cf").strip()
        for m in stamps:
            stamped.append((int(m.group(1)) * 60 + float(m.group(2).replace(":", ".")), words))
    stamped.sort(key=lambda s: s[0])
    out = []
    for i, (start, words) in enumerate(stamped):
        if words:
            out.append(LrcLine(start, stamped[i + 1][0] if i + 1 < len(stamped) else None, words))
    return out


# ── Names ────────────────────────────────────────────────────────────────────────────────────────

# What a video or store title wraps a song's own name in.
_EXTRAS = re.compile(r"\s*[(\[][^)\]]*[)\]]|\s+(?:feat\.?|ft\.?|featuring)\s.*$|\s*\|.*$", re.I)
_CHANNEL = re.compile(r"\s*(?:-\s*topic|vevo|official)\s*$", re.I)


def fold(text: str) -> str:
    """Lowercase letters and digits only, accents and tone marks dropped (Ọlọ́run → olorun)."""
    plain = "".join(c for c in unicodedata.normalize("NFKD", text or "") if not unicodedata.combining(c))
    return " ".join(re.sub(r"[^a-z0-9]+", " ", plain.lower().replace("’", "'").replace("'", "")).split())


def song_name(title: str) -> str:
    return fold(_EXTRAS.sub("", title or "")) or fold(title)


def lead_artist(artist: str) -> str:
    first = re.split(r",|&| x | and |\s(?:feat\.?|ft\.?)\s", _CHANNEL.sub("", artist or ""), maxsplit=1, flags=re.I)[0]
    return fold(first)


def queries(title: str, artist: str) -> list[tuple[str, str]]:
    """(title, artist) to ask for: as given, tidied; and for a video titled "Artist - Song", that split."""
    out = []
    name, who = _EXTRAS.sub("", title or "").strip(), _CHANNEL.sub("", artist or "").strip()
    if " - " in name:
        left, right = (p.strip() for p in name.split(" - ", 1))
        if not who or fold(who) in fold(left) or fold(left) in fold(who):
            out.append((right, left))
    if name and who:
        out.append((name, who))
        lead = re.split(r",|&| x | and |\s(?:feat\.?|ft\.?)\s", who, maxsplit=1, flags=re.I)[0].strip()
        if lead and lead != who:
            out.append((name, lead))  # "Davido, FOLA & Mayorkun": LRCLIB files it under Davido
    return out


def _names_match(result: dict, title: str, artist: str) -> bool:
    want, got = song_name(title), song_name(result.get("trackName") or "")
    if not want or not got or not (want == got or want in got or got in want):
        return False
    who, theirs = lead_artist(artist), fold(result.get("artistName") or "")
    return bool(who) and (who in theirs or lead_artist(result.get("artistName") or "") in fold(artist))


def pick(results: list[dict], title: str, artist: str, duration: float | None) -> dict | None:
    """The result that names the song and has synced lyrics, its length nearest ``duration``."""
    fits = [r for r in results if r.get("syncedLyrics") and not r.get("instrumental") and _names_match(r, title, artist)]
    if not fits:
        return None
    if duration:
        return min(fits, key=lambda r: abs(float(r.get("duration") or 1e9) - duration))
    return fits[0]


# ── Lookup ───────────────────────────────────────────────────────────────────────────────────────


def _fetch(path: str, params: dict, deadline: float):
    left = deadline - time.monotonic()
    if left <= 0.2:
        raise TimeoutError("lyrics lookup out of time")
    request = urllib.request.Request(f"{API}/{path}?{urllib.parse.urlencode(params)}",
                                     headers={"User-Agent": USER_AGENT, "Accept": "application/json"})
    try:
        if urllib.request.urlopen is not _STDLIB_URLOPEN:
            ctx_mgr = urllib.request.urlopen(request, timeout=left)  # noqa: S310 - fixed https host / test hook
        else:
            ctx_mgr = urllib.request.build_opener(_LrclibRedirects()).open(request, timeout=left)
        with ctx_mgr as response:
            data = response.read(_MAX_RESPONSE_BYTES + 1)
            if len(data) > _MAX_RESPONSE_BYTES:
                raise ValueError("lyrics response exceeded byte limit")
            return json.loads(data)
    except urllib.error.HTTPError as err:
        if err.code == 404:
            return None
        raise


def _lookup(title: str, artist: str, duration: float | None) -> Published | None:
    deadline = time.monotonic() + BUDGET_SECONDS
    asks = queries(title, artist)
    for name, who in asks:
        params = {"track_name": name, "artist_name": who}
        if duration:
            params["duration"] = round(duration)
        found = _fetch("get", params, deadline)
        if found and (chosen := pick([found], name, who, duration)):
            return _published(chosen)
    for name, who in asks:
        found = _fetch("search", {"track_name": name, "artist_name": who}, deadline) or []
        if chosen := pick(found, name, who, duration):
            return _published(chosen)
    return None


def _published(r: dict) -> Published | None:
    lines = parse_lrc(r.get("syncedLyrics") or "")
    if not lines:
        return None
    return Published(r.get("trackName") or "", r.get("artistName") or "",
                     float(r["duration"]) if r.get("duration") else None, tuple(lines))


def find(title: str | None, artist: str | None, duration: float | None = None) -> Published | None:
    """The song's synced lyrics, or None (off, nothing found, or any error)."""
    if not settings.lyrics_lookup or not (title or "").strip() or not (artist or "").strip():
        return None
    key = (song_name(title), lead_artist(artist))
    with _LOCK:
        if key in _CACHE:
            _CACHE.move_to_end(key)
            return _CACHE[key]
    started = time.monotonic()
    try:
        found = _lookup(title, artist, duration)
        outcome = "hit" if found else "miss"
    except Exception as exc:  # noqa: BLE001 - the words fall back to what was heard
        logger.info("lyrics_lookup error %s in %.1fs", type(exc).__name__, time.monotonic() - started)
        return None  # an error is not remembered: the next song asks again
    logger.info("lyrics_lookup %s in %.1fs%s", outcome, time.monotonic() - started,
                f" lines={len(found.lines)} duration={found.duration}" if found else "")
    with _LOCK:
        _CACHE[key] = found
        while len(_CACHE) > CACHE_SIZE:
            _CACHE.popitem(last=False)
    return found
