"""What the studio keeps of a song the engine read: the tune, the chords, the key, the bars.

``from_result`` takes a finished job's ``TranscriptionResult`` (the engine's own reading, untouched)
to plain JSON the API stores on the project; ``parse`` reads that JSON back for an arrangement, so a
song is read once and arranged as often as the admin likes.
"""

from __future__ import annotations

from dataclasses import dataclass, field


@dataclass(frozen=True)
class Note:
    pitch: int
    start: float  # beats from the first bar line of a full first bar
    dur: float


@dataclass(frozen=True)
class ChordSpan:
    """A chord over beats; the fields ``chords.label`` reads."""

    start_beat: float
    dur_beats: float
    root: int
    quality: str
    bass: int | None = None


@dataclass
class Reading:
    notes: list[Note]
    chords: list[ChordSpan]
    tonic_pc: int
    mode: str  # "major" | "minor"
    time_signature: str
    tempo: int
    pickup_beats: float = 0.0
    duration_sec: float = 0.0
    source: dict = field(default_factory=dict)


def _key_identity(key_name: str) -> tuple[int, str]:
    from app.pipeline.transcriber import _parse_key_override

    k = _parse_key_override(key_name)
    return k.tonic.pitchClass, ("minor" if k.mode == "minor" else "major")


def from_result(result) -> dict:
    """The JSON the API keeps for a finished studio read."""
    tonic_pc, mode = _key_identity(result.key)
    chords = []
    for c in result.chords or []:
        get = (lambda name: c.get(name)) if isinstance(c, dict) else (lambda name: getattr(c, name))
        chords.append({"start": float(get("start_beat")), "dur": float(get("dur_beats")), "root": int(get("root")),
                       "quality": str(get("quality")), "bass": get("bass")})
    source = result.source if isinstance(result.source, dict) else {}
    return {
        "notes": [{"pitch": int(n.pitch_midi), "start": float(n.start_beat), "dur": float(n.dur_beats)}
                  for n in result.notes if float(n.dur_beats) > 0],
        "chords": chords,
        "key": {"tonic_pc": tonic_pc, "mode": mode},
        "key_name": result.key,
        "time_signature": result.time_signature or "4/4",
        "tempo": int(result.tempo or 100),
        "pickup_beats": float(getattr(result, "pickup_beats", 0.0) or 0.0),
        "duration_sec": float(getattr(result, "song_duration_sec", 0.0) or 0.0),
        "source": {k: source.get(k) for k in ("title", "artist") if source.get(k)},
    }


def parse(data: dict) -> Reading:
    """A stored reading back; raises ValueError for one that cannot be arranged."""
    try:
        notes = sorted((Note(int(n["pitch"]), float(n["start"]), float(n["dur"])) for n in data["notes"]
                        if float(n["dur"]) > 0), key=lambda n: (n.start, n.pitch))
        chords = sorted((ChordSpan(float(c["start"]), float(c["dur"]), int(c["root"]) % 12, str(c["quality"]),
                                   None if c.get("bass") is None else int(c["bass"]) % 12)
                         for c in data.get("chords") or [] if float(c["dur"]) > 0), key=lambda c: c.start_beat)
        key = data["key"]
        reading = Reading(
            notes=notes, chords=chords, tonic_pc=int(key["tonic_pc"]) % 12,
            mode="minor" if key.get("mode") == "minor" else "major",
            time_signature=str(data.get("time_signature") or "4/4"), tempo=int(data.get("tempo") or 100),
            pickup_beats=max(0.0, float(data.get("pickup_beats") or 0.0)),
            duration_sec=float(data.get("duration_sec") or 0.0), source=dict(data.get("source") or {}))
    except (KeyError, TypeError, ValueError) as exc:
        raise ValueError(f"The song's reading is incomplete: {exc}") from exc
    if not reading.notes:
        raise ValueError("The engine found no tune in this song to arrange.")
    return reading
