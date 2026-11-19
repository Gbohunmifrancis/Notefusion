"""An uploaded audio file's own title and artist tags (ID3 in an MP3, the iTunes atoms in an M4A, Vorbis comments...).

A song downloaded or bought as a file usually says what it is, and its filed sheet is named by that instead of
"Recording · Sun 17:10" (the API's ``LibraryFiling`` tidies the words and decides). Read with ffprobe under the same
guard as every other read of an outside file; anything it will not say is simply absent.
"""

from __future__ import annotations

import json
import shutil
import subprocess
from pathlib import Path

from app.pipeline.ffmpeg_input import INPUT_GUARD

MAX_LENGTH = 200
_KEYS = ("title", "artist")


def _clean(value: object) -> str | None:
    text = " ".join("".join(ch for ch in str(value) if ch.isprintable()).split())
    return text[:MAX_LENGTH] or None


def read(path: Path) -> dict | None:
    """``{"title": ..., "artist": ...}`` with whichever the file carries, or None when it names neither."""
    ffprobe = shutil.which("ffprobe")
    if not ffprobe:
        return None
    try:
        out = subprocess.run(
            [ffprobe, "-v", "error", *INPUT_GUARD, "-show_entries", "format_tags:stream_tags", "-of", "json", str(path)],
            capture_output=True, timeout=20, check=True).stdout
        data = json.loads(out or b"{}")
    except (OSError, subprocess.SubprocessError, ValueError):
        return None
    found: dict[str, str] = {}
    # The container's own tags first; a stream's only where the container has none (Ogg keeps them on the stream).
    for tags in [(data.get("format") or {}).get("tags") or {}] + [s.get("tags") or {} for s in data.get("streams") or []]:
        lower = {str(k).lower(): v for k, v in tags.items()}
        for key in _KEYS:
            if key not in found and (value := _clean(lower.get(key, ""))):
                found[key] = value
    return found or None
