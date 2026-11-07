"""The publishing studio (app/studio): its lane never delays a user's job, and its sheets meet
ArrangeMe's rules (US Letter, embedded standard fonts, no encryption, the copyright notice on page 1,
the bottom 3/8 inch clear) with rhythms, keys and ranges written for their readers."""

import tempfile
import threading
import time
from pathlib import Path

import pytest

from app.jobs.queue import PRIORITY_HIGH, PRIORITY_STUDIO, STATUS_DONE, STATUS_PROCESSING, JobQueue
from app.pipeline.transcriber import TranscribedNote, TranscriptionResult
from app.studio import arrange, checks, engrave, lyrics, reading, rhythm
from app.studio.reading import ChordSpan, Note

pytest.importorskip("verovio")
try:  # cairosvg needs the cairo library itself (the Dockerfile's libcairo2); a machine without it skips these
    import cairosvg  # noqa: F401
except (ImportError, OSError):
    pytest.skip("cairo is not installed here", allow_module_level=True)


# ── The lane ──────────────────────────────────────────────────────────────────


def _result() -> TranscriptionResult:
    return TranscriptionResult(key="C major", key_confidence=1.0, tempo=100, time_signature="4/4",
                               musicxml="<score/>", midi_base64="bWk=",
                               notes=[TranscribedNote(60, 0.0, 1.0, 1, "d", "", 1.0)], solfa_lines=[],
                               overall_confidence=1.0)


def _audio(tag: str = "") -> Path:
    with tempfile.NamedTemporaryFile(suffix=f"{tag}.wav", delete=False) as tmp:
        tmp.write(b"RIFF")
        return Path(tmp.name)


def _wait(queue, jid, status, timeout=5.0):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if queue.get(jid).status == status:
            return
        time.sleep(0.02)
    raise AssertionError(f"{jid} at {queue.get(jid).status}, wanted {status}")


def test_a_studio_song_waits_until_no_one_else_is_being_transcribed(monkeypatch):
    """Submitted before a user's job, a studio song still starts after it: it never takes a worker while
    anyone's job is waiting or running, so a free worker goes to the user."""
    release = threading.Event()
    started: list[str] = []

    def work(audio_path, **_kw):
        started.append("studio" if "studio" in audio_path.name else "user")
        if "user" in audio_path.name:
            release.wait(5.0)
        return _result()

    monkeypatch.setattr("app.jobs.queue.transcribe", work)
    queue = JobQueue(workers=2, pro_lane_workers=0)
    try:
        first = queue.submit(_audio("-user"), mode="melody", key=None, tempo=100)
        _wait(queue, first, STATUS_PROCESSING)
        studio = queue.submit(_audio("-studio"), mode="melody", key=None, tempo=100, priority=PRIORITY_STUDIO)
        time.sleep(0.2)
        # A worker is free, but someone is being transcribed: the studio waits.
        assert queue.get(studio).status != STATUS_PROCESSING
        second = queue.submit(_audio("-user"), mode="melody", key=None, tempo=100)
        _wait(queue, second, STATUS_PROCESSING)
        assert queue.get(studio).status != STATUS_PROCESSING
        release.set()
        _wait(queue, studio, STATUS_DONE)
        assert started == ["user", "user", "studio"]
    finally:
        release.set()
        queue.shutdown(wait=True, timeout=5.0)


def test_the_pro_lane_never_takes_a_studio_song(monkeypatch):
    monkeypatch.setattr("app.jobs.queue.transcribe", lambda audio_path, **_kw: _result())
    queue = JobQueue(workers=1, pro_lane_workers=1)
    try:
        pro = queue.submit(_audio(), mode="melody", key=None, tempo=100, priority=PRIORITY_HIGH)
        studio = queue.submit(_audio("-studio"), mode="melody", key=None, tempo=100, priority=PRIORITY_STUDIO)
        _wait(queue, pro, STATUS_DONE)
        _wait(queue, studio, STATUS_DONE)
    finally:
        queue.shutdown(wait=True, timeout=5.0)


def test_a_studio_song_never_counts_in_a_users_place_in_line(monkeypatch):
    release = threading.Event()

    def work(audio_path, **_kw):
        release.wait(5.0)
        return _result()

    monkeypatch.setattr("app.jobs.queue.transcribe", work)
    queue = JobQueue(workers=1, pro_lane_workers=0)
    try:
        running = queue.submit(_audio(), mode="melody", key=None, tempo=100)
        _wait(queue, running, STATUS_PROCESSING)
        queue.submit(_audio(), mode="melody", key=None, tempo=100, priority=PRIORITY_STUDIO)
        user = queue.submit(_audio(), mode="melody", key=None, tempo=100)
        assert queue.queue_position(user) == 0
    finally:
        release.set()
        queue.shutdown(wait=True, timeout=5.0)


# ── Lyrics, rhythm and keys ──────────────────────────────────────────────────


def test_typed_lyrics_are_syllables_in_order_with_holds():
    syl = lyrics.parse("Ba-by ca-lm down _ yeah")
    assert [(s.text, s.syllabic) if s else None for s in syl] == [
        ("Ba", "begin"), ("by", "end"), ("ca", "begin"), ("lm", "end"), ("down", "single"), None, ("yeah", "single")]
    fit = lyrics.fit(5, syl)
    assert fit.unsung == 1 and fit.wordless == 0
    assert lyrics.fit(9, syl).wordless == 2


def test_print_rhythm_is_on_eighths_and_closes_breaths_inside_a_phrase():
    notes = [Note(60, 0.0, 0.2), Note(62, 0.26, 0.7), Note(64, 1.0, 0.75), Note(65, 2.13, 0.1), Note(63, 2.2, 0.1),
             Note(67, 3.0, 1.0)]
    out, dropped = rhythm.for_print(notes)
    assert all(abs(n.start * 2 - round(n.start * 2)) < 1e-9 and n.dur >= 0.5 for n in out)
    assert (out[0].start, out[0].dur, out[1].start) == (0.0, 0.5, 0.5)  # a sixteenth stretched to an eighth
    assert dropped == 1  # two notes on one eighth: the higher stays
    assert [n.pitch for n in out] == [60, 62, 64, 65, 67]
    assert out[3].start + out[3].dur == 3.0  # the breath before the last note closed
    assert all(a.start + a.dur <= b.start + 1e-9 for a, b in zip(out, out[1:]))


def test_easy_piano_goes_to_a_key_with_at_most_one_accidental():
    for tonic in range(12):
        s = rhythm.transpose_into(tonic, "major", rhythm.EASY_MAJOR, rhythm.EASY_MINOR)
        assert (tonic + s) % 12 in rhythm.EASY_MAJOR and abs(s) <= 6
        s = rhythm.transpose_into(tonic, "minor", rhythm.EASY_MAJOR, rhythm.EASY_MINOR)
        assert (tonic + s) % 12 in rhythm.EASY_MINOR


def test_chords_change_on_whole_beats_and_repeats_join():
    spans = rhythm.chords_for_print([ChordSpan(0.0, 2.0, 0, "maj"), ChordSpan(2.0, 2.0, 0, "maj"),
                                     ChordSpan(4.1, 0.4, 7, "maj"), ChordSpan(4.5, 3.5, 9, "min")], 4.0)
    assert spans[0] == ChordSpan(0.0, 4.0, 0, "maj")
    assert all(float(s.start_beat).is_integer() and s.dur_beats >= 1.0 for s in spans)


# ── Arrangements and the PDF ─────────────────────────────────────────────────


def _reading(pickup: float = 0.0) -> reading.Reading:
    tune = [72, 74, 76, 74, 72, 71, 72, 74, 76, 77, 79, 77, 76, 74, 72, 72]
    notes = []
    t = pickup
    for i, p in enumerate(tune):
        d = 1.0 if i % 4 else 0.75
        notes.append({"pitch": p - 2, "start": t, "dur": d})
        t += 1.0
    chords = [{"start": float(b * 4), "dur": 4.0, "root": r, "quality": q, "bass": None}
              for b, (r, q) in enumerate([(10, "maj"), (3, "maj"), (5, "7"), (10, "maj"), (10, "maj")])]
    return reading.parse({"notes": notes, "chords": chords, "key": {"tonic_pc": 10, "mode": "major"},
                          "time_signature": "4/4", "tempo": 104, "pickup_beats": pickup})


CREDITS = engrave.Credits(
    title="Test Song", writers="Words and Music by Ada Obi and Tunde Bello",
    copyright="Copyright © 2024 Example Music Publishing. All Rights Reserved. Used by Permission.",
    artist="Example Artist")


def _sheet(fmt: str, words: str | None = None, pickup: float = 0.0):
    arr = arrange.arrange(_reading(pickup), fmt, words)
    xml = engrave.to_musicxml(arr, CREDITS)
    pdf, pages = engrave.render_pdf(xml, arr, CREDITS)
    return arr, xml, pdf, pages


@pytest.mark.parametrize("fmt", ["satb", "easy_piano"])
def test_every_arrangeme_pdf_rule_passes(fmt):
    arr, xml, pdf, pages = _sheet(fmt, "la " * 16)
    assert pages >= 1 and pdf.startswith(b"%PDF")
    failed = [c for c in checks.pdf_checks(pdf, CREDITS) if not c["ok"]]
    assert failed == []
    assert "Test Song" in xml and "Ada Obi" in xml


def test_the_head_is_laid_out_as_arrangemes_guide_shows_it():
    from pypdf import PdfReader
    import io

    _arr, _xml, pdf, _pages = _sheet("easy_piano")
    page = PdfReader(io.BytesIO(pdf)).pages[0]
    placed: list[tuple[str, float, float]] = []
    page.extract_text(visitor_text=lambda t, cm, tm, _f, _s: t.strip() and placed.append((t.strip(), tm[4], tm[5])))
    text = " ".join(t for t, _x, _y in placed)
    assert "TEST SONG" in text
    assert "Words and Music by" in text and "ADA OBI and TUNDE BELLO" in text
    arranged = next(x for t, x, _y in placed if t.startswith("Arranged by"))
    words = next(x for t, x, _y in placed if t.startswith("Words and Music by"))
    assert arranged < engrave.PAGE_W / 3 < words  # the arranger top-left, the song credit top-right
    assert engrave._credit_lines("By Olamide Gbenga Adedeji, Kareem Temitayo", 9, 250) == [
        "By", "OLAMIDE GBENGA ADEDEJI, KAREEM TEMITAYO"]


LONG_CREDIT = ("By Ikechukwu C Nnaemeka, Tobechukwu Okoh, Temitayo Kareem, Olamilekan Emek Taiwo, Olamilekan Emeka Taiwo, "
               "Ikechukwu Clinton Nnaemeka, Patrick Nnaemeka Okorie, Sean Paul Henriques, David Adeleke, Kemar Christopher "
               "Dwaine Ottey, Kazeem Olasunkanmi Temitayo, Kareem Temitayo, Musa Makamu, Victor Tobechukwu, Olalekan Taiwo, "
               "Nnaemeka Ikechukwu Clinton, Sean Paul")


def test_a_long_writer_credit_never_runs_into_the_music():
    """"Unavailable"'s catalogue credit names seventeen writers: the head grows and the music starts below its last line."""
    from pypdf import PdfReader
    import io

    credits = engrave.Credits(title="Unavailable", writers=LONG_CREDIT, copyright=CREDITS.copyright)
    arr = arrange.arrange(_reading(), "easy_piano")
    pdf, _pages = engrave.render_pdf(engrave.to_musicxml(arr, credits), arr, credits)
    heights: dict[str, float] = {}

    def seen(text, cm, tm, _font, _size):
        if text.strip():
            heights.setdefault(text.strip(), tm[5] * cm[3] + cm[5] if cm else tm[5])

    PdfReader(io.BytesIO(pdf)).pages[0].extract_text(visitor_text=seen)
    last_credit = min(y for t, y in heights.items() if "SEAN PAUL" in t or "CLINTON" in t)
    music_top = max(y for t, y in heights.items() if t in ("C", "F", "G7", "Piano"))  # chord symbols above the first staff
    assert last_credit > music_top + 8  # PDF heights grow upward: every credit line sits above the music
    assert all(c["ok"] for c in checks.pdf_checks(pdf, credits) if c["level"] == "must")
    top, _bottom = engrave.margins_for(arr, credits)
    assert top > engrave._MARGIN_TOP  # the music was moved down for it


def test_lines_are_measured_in_the_credit_font():
    assert engrave._width("Arranged by", 10) == pytest.approx(54.47, abs=0.01)
    assert all(engrave._width(line, 9) <= 300 for line in engrave._wrap(LONG_CREDIT.upper(), 9, 300))


def test_a_notice_left_off_the_first_page_is_caught():
    _arr, _xml, pdf, _pages = _sheet("easy_piano")
    other = engrave.Credits(title=CREDITS.title, writers=CREDITS.writers,
                            copyright="Copyright © 1999 Someone Else Entirely. All Rights Reserved.")
    assert not next(c for c in checks.pdf_checks(pdf, other) if c["id"] == "copyright_first_page")["ok"]


def test_text_in_the_watermark_strip_is_caught(monkeypatch):
    footer = engrave._footer
    monkeypatch.setattr(engrave, "_footer",
                        lambda c: ([engrave._text(306, 785, "in the strip", 7, "middle")] + footer(c)[0], footer(c)[1]))
    _arr, _xml, pdf, _pages = _sheet("easy_piano")
    strip = next(c for c in checks.pdf_checks(pdf, CREDITS) if c["id"] == "watermark_strip")
    assert not strip["ok"] and strip["detail"] == "1 text items in it"


def test_easy_piano_is_in_c_or_g_or_f_with_the_hands_in_their_ranges():
    arr, xml, _pdf, _pages = _sheet("easy_piano")
    assert arr.tonic_pc in rhythm.EASY_MAJOR
    rh = [p for e in arr.staves[0].events for p in e.pitches]
    lh = [p for e in arr.staves[1].events for p in e.pitches]
    assert min(rh) >= 60 and max(rh) <= 84
    assert max(lh) < min(rh) + 12 and all(len(e.pitches) == 2 for e in arr.staves[1].events)
    assert "<harmony" in xml  # the song's chords above the right hand
    assert all(c["ok"] for c in checks.music_checks(arr))


def test_satb_writes_four_voices_in_range_with_the_words_under_each():
    words = " ".join(["Ba-by", "ca-lm", "down"] * 6)
    arr, xml, _pdf, _pages = _sheet("satb", words)
    assert [s.name for s in arr.staves] == ["Soprano", "Alto", "Tenor", "Bass"]
    assert arr.report["out_of_range"] == {"Soprano": 0, "Alto": 0, "Tenor": 0, "Bass": 0}
    assert xml.count("<lyric") >= 4 * 16
    assert all(st.events[-1].fermata for st in arr.staves)
    lyric_check = next(c for c in checks.music_checks(arr) if c["id"] == "lyrics")
    assert not lyric_check["ok"] and "left over" in lyric_check["detail"]


def test_an_upbeat_is_written_as_a_pickup_bar():
    _arr, xml, _pdf, _pages = _sheet("easy_piano", pickup=3.0)
    assert '<measure implicit="yes" number="0">' in xml and 'number="1"' in xml


def test_a_reading_with_no_tune_is_refused():
    with pytest.raises(ValueError):
        reading.parse({"notes": [], "key": {"tonic_pc": 0, "mode": "major"}})


# ── The routes ───────────────────────────────────────────────────────────────


def test_the_arrange_route_returns_the_pdf_and_its_checks():
    from fastapi.testclient import TestClient

    from app.main import app

    body = {"reading": {"notes": [{"pitch": 67 + (i % 5), "start": float(i), "dur": 1.0} for i in range(16)],
                        "chords": [], "key": {"tonic_pc": 7, "mode": "major"}, "time_signature": "4/4", "tempo": 96},
            "format": "easy_piano", "title": "Route Song", "writers": "By Somebody",
            "copyright": "Copyright © 2025 Somebody Music. All Rights Reserved.", "arranger": "NoteFusion Editions"}
    with TestClient(app) as client:
        res = client.post("/v1/studio/arrange", json=body)
        assert res.status_code == 200, res.text
        data = res.json()
        assert data["pdfBase64"] and data["musicXml"]
        assert all(c["ok"] for c in data["checks"] if c["level"] == "must")
        assert data["summary"]["pages"] >= 1
        bad = client.post("/v1/studio/arrange", json={**body, "format": "string_quartet"})
        assert bad.status_code == 422


def test_a_finished_job_reads_back_for_the_studio():
    res = TranscriptionResult(key="Bb major", key_confidence=0.9, tempo=104, time_signature="4/4", musicxml="",
                              midi_base64="", notes=[TranscribedNote(70, 3.0, 1.0, 1, "d", "", 0.9)], solfa_lines=[],
                              pickup_beats=3.0)
    data = reading.from_result(res)
    assert data["key"] == {"tonic_pc": 10, "mode": "major"} and data["pickup_beats"] == 3.0
    assert reading.parse(data).notes == [Note(70, 3.0, 1.0)]
