"""Unit tests for the voice engine (app.pipeline.vocal).

Everything here runs on synthesised audio or hand-built contours in well under a second;
the end-to-end accuracy of the engine on sung material is measured by the vocal corpus
(``python -m tests.accuracy.report --vocal``), not here.
"""

import numpy as np
import pytest

from app.pipeline import vocal

SR = vocal.SAMPLE_RATE
HOP_SEC = vocal.HOP / SR


def _midi_to_hz(m: float) -> float:
    return 440.0 * 2.0 ** ((m - 69.0) / 12.0)


def _tone(midi_contour: np.ndarray, sr: int = SR, harmonics=(1.0, 0.5, 0.25)) -> np.ndarray:
    """Phase-integrated harmonic tone following a per-sample MIDI contour (NaN = silence)."""
    voiced = ~np.isnan(midi_contour)
    f0 = np.where(voiced, _midi_to_hz(np.nan_to_num(midi_contour, nan=60.0)), 0.0)
    phase = 2.0 * np.pi * np.cumsum(f0) / sr
    y = sum(w * np.sin(k * phase) for k, w in enumerate(harmonics, start=1))
    return (y * voiced * 0.5).astype(np.float32)


def _contour(notes, sr: int = SR, glide_sec: float = 0.0, lead_sec: float = 0.2) -> np.ndarray:
    """Per-sample MIDI contour from (midi | None, seconds) pairs with optional glides."""
    total = int(sr * (lead_sec + sum(d for _, d in notes) + 0.2))
    out = np.full(total, np.nan)
    cursor = int(sr * lead_sec)
    previous = None
    for midi, dur in notes:
        n = int(sr * dur)
        if midi is not None:
            out[cursor : cursor + n] = midi
            if previous is not None and glide_sec > 0:
                g = int(sr * glide_sec)
                lo, hi = cursor - g // 2, cursor + g // 2
                ramp = 0.5 - 0.5 * np.cos(np.pi * np.arange(hi - lo) / (hi - lo))
                out[lo:hi] = previous + (midi - previous) * ramp
            previous = midi
        else:
            previous = None
        cursor += n
    return out


def _contour_obj(midi: np.ndarray, rms: np.ndarray | None = None) -> vocal.Contour:
    n = midi.size
    times = np.arange(n) * HOP_SEC
    rms = np.ones(n) if rms is None else rms
    return vocal.Contour(times=times, midi=midi, voiced_prob=np.ones(n), rms=rms, rms_fast=rms)


# ── Tuning ────────────────────────────────────────────────────────────────────


def test_tuning_offset_recovers_a_sharp_clip():
    midis = [60.4, 62.4, 64.4, 65.4, 67.4, 60.4]
    assert vocal.tuning_offset_cents(midis, [1.0] * len(midis)) == pytest.approx(40.0, abs=1.0)


def test_tuning_offset_recovers_a_flat_clip_across_the_wrap():
    # -45 cents sits next to +55 on the circle; a linear mean would read it as +5.
    midis = [59.55, 61.55, 63.55, 64.55, 66.55]
    assert vocal.tuning_offset_cents(midis, [1.0] * 5) == pytest.approx(-45.0, abs=1.0)


def test_tuning_offset_declines_when_deviations_are_scattered():
    midis = [60.0, 62.25, 64.5, 65.75, 67.0, 69.3]
    assert vocal.tuning_offset_cents(midis, [1.0] * 6) == 0.0


def test_tuning_offset_declines_on_too_few_notes():
    assert vocal.tuning_offset_cents([60.4, 62.4], [1.0, 1.0]) == 0.0


# ── Segmentation ──────────────────────────────────────────────────────────────


def test_segment_run_cuts_at_a_step_and_not_inside_a_steady_note():
    midi = np.concatenate([np.full(30, 60.0), np.full(30, 62.0), np.full(30, 67.0)])
    spans = vocal.segment_run(midi, HOP_SEC)
    assert len(spans) == 3
    # Boundaries land within a few frames of the true steps.
    assert abs(spans[0][1] - 30) <= 3 and abs(spans[1][1] - 60) <= 3


def test_segment_run_keeps_a_vibrato_note_whole():
    t = np.arange(80) * HOP_SEC
    midi = 64.0 + 0.9 * np.sin(2 * np.pi * 5.5 * t)  # ±0.9 semitone at 5.5 Hz
    assert len(vocal.segment_run(midi, HOP_SEC)) == 1


def test_segment_run_detects_a_semitone_step_under_vibrato():
    t = np.arange(40) * HOP_SEC
    wobble = 0.5 * np.sin(2 * np.pi * 5.5 * t)
    midi = np.concatenate([64.0 + wobble, 65.0 + wobble])
    spans = vocal.segment_run(midi, HOP_SEC)
    assert len(spans) == 2
    assert abs(spans[0][1] - 40) <= 4


def test_segment_run_ignores_a_single_frame_glitch():
    midi = np.full(60, 60.0)
    midi[30] = 72.0
    c = vocal.smooth(_contour_obj(midi))
    assert len(vocal.segment(c)) == 1


# ── Clean-up ──────────────────────────────────────────────────────────────────


def test_clean_splits_a_transition_sliver_between_its_neighbours():
    midi = np.concatenate([np.full(20, 60.0), np.full(3, 62.0), np.full(20, 64.0)])
    c = vocal.smooth(_contour_obj(midi))
    c = vocal.Contour(c.times, c.midi, c.voiced_prob, c.rms, c.rms_fast, np.ones(midi.size, dtype=bool))
    notes = vocal.clean(c, [(0, 20), (20, 23), (23, 43)])
    assert [round(m) for _, _, m in notes] == [60, 64]
    assert notes[0][1] == notes[1][0]  # no gap left behind


def test_clean_joins_a_same_pitch_split_without_a_restrike():
    midi = np.full(40, 60.0)
    c = vocal.smooth(_contour_obj(midi))
    notes = vocal.clean(c, [(0, 20), (20, 40)])
    assert len(notes) == 1


def test_clean_keeps_a_repeated_note_with_an_amplitude_dip():
    midi = np.full(40, 60.0)
    rms = np.ones(40)
    rms[19:22] = 0.3  # a re-articulation dip between the two strikes
    c = vocal.smooth(_contour_obj(midi, rms))
    notes = vocal.clean(c, [(0, 40)])
    assert len(notes) == 2


def _dipped(onset: np.ndarray, voiced_prob: np.ndarray | None = None) -> vocal.Contour:
    """One held pitch whose level dips at frame 20, with the given onset and voicing tracks."""
    midi = np.full(40, 60.0)
    rms = np.ones(40)
    rms[19:22] = 0.3
    c = vocal.smooth(_contour_obj(midi, rms))
    vp = np.ones(40) if voiced_prob is None else voiced_prob
    return vocal.Contour(c.times, c.midi, vp, c.rms, c.rms_fast, c.stable, onset=onset)


def test_clean_does_not_split_on_a_dip_with_no_new_attack():
    # Reverb beating against a held note, or a separated stem thinning out: the level dips,
    # but nothing starts again — no spectral-flux onset, no break in the voicing.
    notes = vocal.clean(_dipped(onset=np.ones(40)), [(0, 40)])
    assert len(notes) == 1


def test_clean_splits_a_dip_followed_by_an_attack():
    onset = np.ones(40)
    onset[22] = 3.0  # the level comes back as a new attack
    assert len(vocal.clean(_dipped(onset), [(0, 40)])) == 2


def test_clean_splits_a_dip_where_the_voicing_breaks():
    vp = np.full(40, 0.9)
    vp[19:22] = 0.1  # a glottal stop: pyin loses the voice for a moment
    assert len(vocal.clean(_dipped(np.ones(40), vp), [(0, 40)])) == 2


def _reverb(y: np.ndarray, rt60: float = 1.3) -> np.ndarray:
    """A plain exponential-noise hall, mixed in at the level a produced vocal carries."""
    from scipy import signal

    rng = np.random.default_rng(7)
    t = np.arange(int(rt60 * SR)) / SR
    ir = signal.sosfilt(signal.butter(1, 4000, fs=SR, output="sos"), rng.standard_normal(t.size) * np.exp(-6.91 * t / rt60))
    ir[: int(0.02 * SR)] = 0.0
    wet = signal.fftconvolve(y, ir)[: y.size]
    return y + wet * 0.35 * np.sqrt(np.mean(y ** 2)) / np.sqrt(np.mean(wet ** 2))


def test_analyse_keeps_a_reverberant_held_note_whole():
    from tests.accuracy import vocal_synth
    from tests.accuracy.vocal_corpus import STYLES

    y, _ = vocal_synth.render(((60, 1.0), (64, 6.0), (62, 1.0)), 90, STYLES["ah_vibrato"], sr=SR)
    assert [n.pitch for n in vocal.analyse(_reverb(y), SR).notes] == [60, 64, 62]


def test_analyse_still_splits_repeated_notes_under_reverb():
    from tests.accuracy import vocal_synth
    from tests.accuracy.vocal_corpus import STYLES

    y, _ = vocal_synth.render(((60, 1.0), (64, 2.0), (64, 2.0), (64, 2.0), (62, 1.0)), 90, STYLES["ah_vibrato"], sr=SR)
    assert [n.pitch for n in vocal.analyse(_reverb(y), SR).notes] == [60, 64, 64, 64, 62]


def _chant(attack: float, voicing_dip: float = 0.4) -> vocal.Contour:
    """One pitch re-struck five times, every dip as deep as the others, each followed by an
    attack of the given strength, the voicing falling to ``voicing_dip`` at each (1.0: no fall)."""
    midi = np.full(60, 60.0)
    rms = 0.4 + 0.6 * np.sin(np.pi * np.arange(60) / 12) ** 2  # a low every 12 frames, at 0.4
    onset = np.ones(60)
    vp = np.full(60, 0.9)
    for k in (12, 24, 36, 48):
        onset[k + 2] = attack
        vp[k] = 0.9 * voicing_dip
    c = vocal.smooth(_contour_obj(midi, rms))
    return vocal.Contour(c.times, c.midi, vp, c.rms, c.rms_fast, c.stable, onset=onset)


def test_clean_cuts_a_chant_whose_re_strikes_attack_clearly():
    # Afrobeats chants one pitch every sixteenth, a consonant before each: every dip is as deep
    # as the span's ordinary one, which the vibrato guard alone would read as ripple.
    assert len(vocal.clean(_chant(attack=15.0), [(0, 60)])) == 5


def test_clean_keeps_equal_dips_with_only_a_faint_attack_whole():
    # A held note's vibrato through a reverberant stem: dips of one depth and a faint cue.
    assert len(vocal.clean(_chant(attack=3.0, voicing_dip=1.0), [(0, 60)])) == 1


def test_clean_keeps_a_held_note_whole_under_a_leaking_drum():
    # The band's drum leaking into a separated stem: a sharp attack on every beat while the
    # voice goes straight on through it.
    assert len(vocal.clean(_chant(attack=15.0, voicing_dip=1.0), [(0, 60)])) == 1


def _step_up(flux: float = 6.0, voicing: float = 0.1, level: float = 0.5) -> vocal.Contour:
    """One pitch, a quiet syllable and then a louder one from frame 20: the level only steps up
    (from ``level`` to 1), so there is no valley; the flux peaks as it does and the voicing falls
    to ``voicing`` of its sides just before."""
    midi = np.full(40, 60.0)
    rms = np.where(np.arange(40) < 20, level, 1.0)
    onset = np.ones(40)
    onset[20] = flux
    vp = np.full(40, 0.9)
    vp[19] = 0.9 * voicing
    c = vocal.smooth(_contour_obj(midi, rms))
    return vocal.Contour(c.times, c.midi, vp, c.rms, c.rms_fast, c.stable, onset=onset)


def test_clean_cuts_before_an_attack_that_leaves_no_valley():
    # "ye YE": the second syllable louder than the first, a consonant between.  No dip between
    # two flanks, so the valley test never sees it; the attack out of a break in the voice does.
    notes = vocal.clean(_step_up(), [(0, 40)], song=True)
    assert [(a, b) for a, b, _ in notes] == [(0, 19), (19, 40)]
    # A song's rule: a voice alone is cut at its valleys only, as it was.
    assert len(vocal.clean(_step_up(), [(0, 40)])) == 1


def test_clean_keeps_a_level_step_whole_when_the_voice_goes_on_through_it():
    # The band's drum leaking into a separated stem lifts the level and the flux alike while the
    # singer holds the note: pyin hears the voice straight through.
    assert len(vocal.clean(_step_up(voicing=1.0), [(0, 40)], song=True)) == 1


def test_clean_keeps_a_level_step_whole_without_a_strong_attack_or_a_real_rise():
    assert len(vocal.clean(_step_up(flux=vocal.ONSET_CUE_STRONG_FLUX - 1.0), [(0, 40)], song=True)) == 1
    assert len(vocal.clean(_step_up(level=0.7), [(0, 40)], song=True)) == 1  # up by 1.4, under ATTACK_RISE


def test_an_attack_too_near_the_spans_end_is_the_next_notes_and_is_not_cut():
    # The segmenter ends a note a little after the next one's attack: six frames (0.14 s) of it
    # inside this span are the next note's head, not a re-strike of this one.
    c = _step_up()
    assert len(vocal.clean(c, [(0, 25)], song=True)) == 1  # the attack's low at 19, six frames left
    assert len(vocal.clean(c, [(0, 26)], song=True)) == 2  # seven


def test_one_part_off_the_pitch_does_not_refuse_a_songs_other_cuts():
    # A chant whose last syllable falls off: three re-strikes, the fourth part a semitone under.
    # Its cut is not a same-pitch re-strike and is dropped; the two before it used to go with it.
    midi = np.full(60, 60.0)
    midi[46:] = 59.0
    rms = np.ones(60)
    onset = np.ones(60)
    vp = np.full(60, 0.9)
    for k in (14, 29, 44):  # the level's low before each re-strike
        rms[k:k + 3] = 0.3
        onset[k + 3] = 3.0
    c = vocal.smooth(_contour_obj(midi, rms))
    c = vocal.Contour(c.times, c.midi, vp, c.rms, c.rms_fast, np.ones(60, dtype=bool), onset=onset)
    assert [(a, b) for a, b, _ in vocal.clean(c, [(0, 60)], song=True)] == [(0, 14), (14, 29), (29, 60)]
    assert len(vocal.clean(c, [(0, 60)])) == 1  # a voice alone: as it was


def test_drop_ghosts_leaves_a_songs_line_and_drops_what_sits_far_under_it():
    # A line around A4 and two notes pyin heard a sixth of the voice down (31 semitones):
    # the line's own low note, an octave under its median, stays.
    spans = [(0, 10, 69.0), (10, 20, 71.0), (20, 30, 72.0), (30, 40, 40.0), (40, 50, 57.0), (50, 60, 41.0)]
    assert vocal.drop_ghosts(spans) == [(0, 10, 69.0), (10, 20, 71.0), (20, 30, 72.0), (40, 50, 57.0)]
    assert vocal.drop_ghosts([]) == []


def test_fold_octaves_brings_a_jump_out_and_back_onto_the_line_and_leaves_its_leaps():
    hop = 0.1
    # A line around E4 (64): an ad-lib an octave up (78), a run an octave up (77, 75) and pyin an octave
    # low on a breathy note (52), each jumping out and straight back, come onto the line.
    spans = [(0, 5, 64.0), (5, 10, 66.0), (10, 15, 78.0), (15, 20, 62.0), (20, 25, 77.0), (25, 30, 75.0),
             (30, 35, 64.0), (35, 40, 52.0), (40, 45, 67.0), (45, 50, 64.0)]
    assert [m for _, _, m in vocal.fold_octaves(spans, hop)] == [64.0, 66.0, 66.0, 62.0, 65.0, 63.0,
                                                                 64.0, 64.0, 67.0, 64.0]
    # A reply sung lower (nine semitones down and back) and a jump of two octaves (as often the
    # neighbours' own error) are left as they are.
    reply = [(0, 5, 61.0), (5, 10, 52.0), (10, 15, 62.0), (15, 20, 64.0), (20, 25, 88.0), (25, 30, 64.0)]
    assert vocal.fold_octaves(reply, hop) == reply
    # A climb that stays up (an octave leap held, d ... d') is the tune, and so is the first or last note.
    climb = [(0, 5, 64.0), (5, 10, 67.0), (10, 15, 76.0), (15, 20, 76.0), (20, 25, 74.0), (25, 30, 72.0)]
    assert vocal.fold_octaves(climb, hop) == climb
    edges = [(0, 5, 76.0), (5, 10, 64.0), (10, 15, 65.0), (15, 20, 52.0)]
    assert vocal.fold_octaves(edges, hop) == edges
    # A jump an octave does not land near both neighbours (a tritone and an octave out) is left as it is.
    odd = [(0, 5, 64.0), (5, 10, 82.0), (10, 15, 64.0)]
    assert vocal.fold_octaves(odd, hop) == odd


def test_clean_does_not_split_on_tremolo():
    midi = np.full(60, 60.0)
    t = np.arange(60) * HOP_SEC
    rms = 1.0 - 0.25 * (1 + np.sin(2 * np.pi * 5.5 * t)) / 2  # 25% ripple at a vibrato rate
    c = vocal.smooth(_contour_obj(midi, rms))
    assert len(vocal.clean(c, [(0, 60)])) == 1


def test_clean_drops_a_fragment_too_short_to_be_a_note():
    midi = np.concatenate([np.full(20, 60.0), np.full(1, 67.0)])
    c = vocal.smooth(_contour_obj(midi))
    notes = vocal.clean(c, [(0, 20), (20, 21)])
    assert [round(m) for _, _, m in notes] == [60]


# ── A song's singer sliding onto a note ───────────────────────────────────────


def _phrase(*runs: tuple[float, int], gap: int = 8, dip_at: tuple[int, ...] = ()) -> tuple[vocal.Contour, list]:
    """A phrase after a breath: (midi, frames) runs sung on from one to the next, the level
    dipping (a re-strike, with its attack) at the given run indexes."""
    midi = [np.nan] * gap + [m for m, n in runs for _ in range(n)]
    n = len(midi)
    rms = np.ones(n)
    onset = np.ones(n)
    starts = np.cumsum([gap] + [k for _, k in runs])
    for i in dip_at:
        rms[starts[i] - 1:starts[i] + 2] = 0.3
        onset[starts[i] + 2] = 3.0
    rms[:gap] = 0.0
    c = vocal.Contour(times=np.arange(n) * HOP_SEC, midi=np.array(midi), voiced_prob=np.where(rms > 0, 1.0, 0.0),
                      rms=rms, rms_fast=rms, onset=onset)
    return c, [(int(a), int(b), float(m)) for (m, _), a, b in zip(runs, starts[:-1], starts[1:])]


def test_absorb_scoops_folds_a_slide_onto_the_note_it_reaches():
    # A phrase opened on D for a quarter second and carried, no new attack, up to a held E:
    # the singer's approach to E, which a sheet writes as E from where the slide began.
    c, spans = _phrase((62.0, 10), (64.0, 40))
    assert vocal.absorb_scoops(c, spans) == [(spans[0][0], spans[1][1], 64.0)]


def test_absorb_scoops_leaves_what_a_singer_sang_as_notes():
    # Re-struck onto E: two syllables, two notes.
    c, spans = _phrase((62.0, 10), (64.0, 40), dip_at=(1,))
    assert vocal.absorb_scoops(c, spans) == spans
    # Two halves of a slurred note, as long as each other.
    c, spans = _phrase((62.0, 12), (64.0, 12))
    assert vocal.absorb_scoops(c, spans) == spans
    # Longer than a slide (SCOOP_MAX_SEC), or further than one (SCOOP_MAX_STEP).
    c, spans = _phrase((62.0, 20), (64.0, 60))
    assert vocal.absorb_scoops(c, spans) == spans
    c, spans = _phrase((60.0, 10), (64.0, 40))
    assert vocal.absorb_scoops(c, spans) == spans
    # Down a step into a longer note: as often a dotted figure's short note re-sung (s. f m).
    c, spans = _phrase((64.0, 10), (62.0, 40))
    assert vocal.absorb_scoops(c, spans) == spans
    # Run on from a note before it: an inner note of a run, not a syllable's attack.
    c, spans = _phrase((60.0, 30), (62.0, 10), (64.0, 40))
    assert vocal.absorb_scoops(c, spans) == spans


def test_analyse_folds_slides_only_for_a_song():
    c, _spans = _phrase((62.0, 10), (64.0, 40))
    hummed = vocal.analyse(np.zeros(1, dtype=np.float32), contour=c)
    sung = vocal.analyse(np.zeros(1, dtype=np.float32), contour=c, song=True)
    assert [n.pitch for n in hummed.notes] == [62, 64]
    assert [n.pitch for n in sung.notes] == [64]
    assert sung.notes[0].start == pytest.approx(hummed.notes[0].start)


# ── Key-aware rounding ────────────────────────────────────────────────────────


def test_notate_rounds_plainly_when_unambiguous():
    midis = [60.1, 62.0, 63.9, 65.2, 67.0, 69.1]
    assert vocal.notate(midis, [1.0] * 6) == [60, 62, 64, 65, 67, 69]


def test_notate_gives_an_ambiguous_note_to_the_diatonic_neighbour():
    # A C-major line; the fourth note sits 45 cents above E — between E and F.
    midis = [60.0, 62.0, 64.0, 64.45, 67.0, 69.0, 71.0, 72.0]
    out = vocal.notate(midis, [1.0] * 8)
    assert out[3] in (64, 65)  # both diatonic in C: plain rounding wins (64)
    midis = [60.0, 62.0, 64.0, 66.45, 67.0, 69.0, 71.0, 72.0]  # between F# and G
    assert vocal.notate(midis, [1.0] * 8)[3] == 67


def test_notate_keeps_a_clearly_chromatic_note():
    midis = [60.0, 62.0, 64.0, 66.05, 67.0, 69.0, 71.0, 72.0]  # a sung F# in C
    assert vocal.notate(midis, [1.0] * 8)[3] == 66


def test_diatonic_set_reads_a_minor_key_with_its_raised_seventh():
    # A minor: A B C D E F G# A — G# (68) is the raised 7th.
    midis = [69, 71, 72, 74, 76, 77, 68, 69, 76, 72, 69]
    members, _margin = vocal.diatonic_set(midis, [1.0] * len(midis))
    assert 8 in members  # G#
    assert members >= {9, 11, 0, 2, 4, 5, 7}


# ── Scale-fit notation ───────────────────────────────────────────────────────


def test_fit_scale_finds_the_offset_and_the_scale_of_a_scattered_singer():
    # C major, sung 35 cents flat overall, each note off by up to a third of a semitone
    # more: the deviations are spread too wide for a circular mean, which gives up, and
    # rounding each note on its own then writes three of them a semitone low...
    intended = [60, 62, 64, 65, 67, 69, 71, 72, 67, 64, 60]
    scatter = [0.30, -0.33, 0.20, -0.28, 0.33, -0.30, 0.25, -0.20, 0.30, -0.33, 0.05]
    sung = [p - 0.35 + e for p, e in zip(intended, scatter)]
    assert vocal.tuning_offset_cents(sung, [1.0] * len(sung)) == 0.0
    assert vocal.notate(sung, [1.0] * len(sung)) != intended
    # ...but the seven-of-twelve pattern of the scale pins it down.
    offset, root = vocal.fit_scale(sung, [1.0] * len(sung))
    assert root == 0
    assert offset == pytest.approx(-0.35, abs=0.05)
    assert vocal.snap_to_scale([m - offset for m in sung], root) == intended


def test_fit_scale_declines_on_too_few_notes():
    assert vocal.fit_scale([60.1, 62.0, 64.2], [1.0, 1.0, 1.0]) is None


def test_fit_scale_ignores_unvoiced_notes():
    sung = [60.0, 62.0, float("nan"), 64.0, 65.0, 67.0, 69.0]
    assert vocal.fit_scale(sung, [1.0] * len(sung)) == pytest.approx((0.0, 0), abs=0.02)


def test_fit_scale_breaks_a_pentatonic_tie_on_the_tonal_profile():
    # Do-re-mi-sol-la lies in C, F and G major alike; long Cs and a final C say C.
    sung = [60, 62, 64, 67, 69, 67, 64, 62, 60]
    weights = [2.0, 1, 1, 1, 1, 1, 1, 1, 3.0]
    assert vocal.fit_scale(sung, weights)[1] == 0


def test_snap_to_scale_writes_an_off_pitch_note_as_its_scale_tone():
    # In C major a note 35 cents below F is an imprecise F, not an E-natural-plus.
    assert vocal.snap_to_scale([64.65], 0) == [65]
    # 35 cents above F# is an imprecise G, 30 cents below it an imprecise F.
    assert vocal.snap_to_scale([66.35, 65.7], 0) == [67, 65]


def test_snap_to_scale_keeps_a_clearly_chromatic_note():
    # G major with a sung C#: within SCALE_KEEP_CHROMATIC of it, so it is real music.
    assert vocal.snap_to_scale([73.1, 72.9], 7) == [73, 73]
    # 30 cents off C# toward D is past the keep band: the singer meant D.
    assert vocal.snap_to_scale([73.3], 7) == [74]


def test_snap_to_scale_keeps_a_chromatic_only_when_it_is_held():
    # The same in-tune C# in G major, held: kept...
    assert vocal.snap_to_scale([73.1], 7, durations=[0.5], stabilities=[0.95]) == [73]
    # ...but a 0.1 s flick, or a note the voice slid through, is its scale tone.
    assert vocal.snap_to_scale([73.1], 7, durations=[0.1], stabilities=[0.95]) == [74]
    assert vocal.snap_to_scale([73.1], 7, durations=[0.5], stabilities=[0.5]) == [74]
    # Scale tones need no evidence.
    assert vocal.snap_to_scale([74.1], 7, durations=[0.05], stabilities=[0.1]) == [74]


def test_snap_to_scale_keeps_a_short_chromatic_sung_right_on_it():
    # A quick passing fe in C major, 2 cents off: a keyboard's or a trained voice's, kept
    # however short.  15 cents off, or wobbling, or pinned only within the slack, it needs the
    # length the rule asks of any accidental.
    assert vocal.snap_to_scale([66.02], 0, durations=[0.1], stabilities=[1.0]) == [66]
    assert vocal.snap_to_scale([66.15], 0, durations=[0.1], stabilities=[1.0]) == [67]
    assert vocal.snap_to_scale([66.02], 0, durations=[0.1], stabilities=[0.5]) == [67]
    assert vocal.snap_to_scale([66.02], 0, durations=[0.1], stabilities=[1.0], slack=(-0.1, 0.0)) == [67]


def test_snap_to_scale_keeps_a_chromatic_only_if_every_nearly_as_good_offset_does():
    # 15 cents off C#: inside the keep band at the chosen offset...
    assert vocal.snap_to_scale([73.15], 7) == [73]
    # ...but an offset 15 cents lower fits the notes nearly as well, and there it reads 30
    # cents off: a coin flip of the offset must not make an accidental.
    assert vocal.snap_to_scale([73.15], 7, slack=(-0.15, 0.05)) == [74]
    assert vocal.snap_to_scale([73.15], 7, slack=(-0.05, 0.05)) == [73]


def test_a_minor_tunes_raised_seventh_is_spared_the_offset_slack():
    # C major's relative minor is A minor, whose raised seventh is G# (se).
    held = dict(durations=[0.5], stabilities=[0.9], slack=(-0.1, 0.1))
    assert vocal.snap_to_scale([68.2], 0, **held) == [69]
    assert vocal.snap_to_scale([68.2], 0, minor=True, **held) == [68]
    # ...it still has to be held, and fe or ta get no such pass.
    assert vocal.snap_to_scale([68.2], 0, durations=[0.1], stabilities=[0.9], minor=True) == [69]
    assert vocal.snap_to_scale([66.2], 0, minor=True, **held) == [67]


def test_minor_mode_reads_a_la_based_tune():
    greensleeves = [69, 72, 74, 76, 77, 76, 74, 71, 67, 69, 71, 72, 69, 69, 68, 69, 71, 68, 64]
    twinkle = [60, 60, 67, 67, 69, 69, 67, 65, 65, 64, 64, 62, 62, 60]
    assert vocal._minor_mode(np.array(greensleeves, float), np.ones(len(greensleeves)), 0)
    assert not vocal._minor_mode(np.array(twinkle, float), np.ones(len(twinkle)), 0)


def test_offset_slack_is_how_far_the_offset_can_move_at_almost_no_cost():
    in_tune = [60.0, 62.0, 64.0, 65.0, 67.0, 69.0, 71.0, 72.0]
    fit = vocal.fit_scale_detail(in_tune, [1.0] * 8)
    assert vocal._offset_slack(np.array(in_tune), np.ones(8), fit.root, fit.offset) == (0.0, 0.0)
    # The scattered singer of the fit test above: the offset is only pinned to a few cents.
    intended = [60, 62, 64, 65, 67, 69, 71, 72, 67, 64, 60]
    scatter = [0.30, -0.33, 0.20, -0.28, 0.33, -0.30, 0.25, -0.20, 0.30, -0.33, 0.05]
    sung = np.array([p - 0.35 + e for p, e in zip(intended, scatter)])
    fit = vocal.fit_scale_detail(sung, [1.0] * sung.size)
    low, high = vocal._offset_slack(sung, np.ones(sung.size), fit.root, fit.offset)
    assert -0.1 < low < 0.0 < high < 0.1


# ── Drift ─────────────────────────────────────────────────────────────────────

_SCALE_TUNE = [60, 62, 64, 65, 67, 69, 71, 72, 71, 69, 67, 65, 64, 62]


def _drifting_take(cents_per_min: float, start_cents: float, notes: int = 48):
    """(intended, sung, durations, starts): a scale tune, one note a second, drifting."""
    intended = [_SCALE_TUNE[i % len(_SCALE_TUNE)] for i in range(notes)]
    starts = [float(i) for i in range(notes)]
    sung = [p + (start_cents + cents_per_min * t / 60.0) / 100.0 for p, t in zip(intended, starts)]
    return intended, sung, [1.0] * notes, starts


def test_write_in_scale_takes_out_a_steady_drift_from_the_first_note_on():
    # 48 s sagging from 30 to 102 cents flat: one offset for the whole take wraps past the
    # quarter tone and reads the tune in B major, half of it written wrong.
    intended, sung, durations, starts = _drifting_take(-90.0, -30.0)
    fit = vocal.fit_scale_detail(sung, durations)
    assert fit.root == 11
    assert vocal.snap_to_scale([m - fit.offset for m in sung], fit.root) != intended
    written = vocal.write_in_scale(sung, durations, starts)
    assert written.fit.root == 0
    assert written.drift * 6000.0 == pytest.approx(-90.0, abs=5.0)
    assert written.fit.offset == pytest.approx(-0.30, abs=0.05)  # the singer's opening tuning
    assert written.pitches == intended
    # Tuned pitch plus the offset is the sung pitch with the drift taken out (contract C4).
    level = np.array(sung) - written.drift * (np.array(starts) - starts[0])
    assert np.allclose(np.array(written.midis) + written.fit.offset, level)


def test_write_in_scale_cuts_a_steeper_drift_to_the_cap():
    intended, sung, durations, starts = _drifting_take(-150.0, 0.0)
    written = vocal.write_in_scale(sung, durations, starts)
    assert written.drift == pytest.approx(-vocal.DRIFT_MAX_ST_PER_MIN / 60.0)
    assert written.pitches == intended


def test_write_in_scale_leaves_a_short_or_steady_take_alone():
    for take in (_drifting_take(-90.0, -30.0, notes=vocal.DRIFT_MIN_NOTES - 1), _drifting_take(0.0, 20.0)):
        intended, sung, durations, starts = take
        written = vocal.write_in_scale(sung, durations, starts)
        assert written.drift == 0.0
        assert written.pitches == intended


def test_write_in_scale_declines_on_too_few_notes():
    assert vocal.write_in_scale([60.1, 62.0, 64.2], [1.0] * 3, [0.0, 1.0, 2.0]) is None


def _segments_contour(segments, gap: int = 6) -> vocal.Contour:
    """A contour from (midi, frames, voiced_prob, rms) runs separated by unvoiced gaps."""
    midi, vprob, rms = [], [], []
    for m, n, vp, r in segments:
        midi += [m] * n + [np.nan] * gap
        vprob += [vp] * n + [0.0] * gap
        rms += [r] * n + [0.0] * gap
    n = len(midi)
    return vocal.Contour(times=np.arange(n) * HOP_SEC, midi=np.array(midi), voiced_prob=np.array(vprob),
                         rms=np.array(rms), rms_fast=np.array(rms))


def test_analyse_fits_the_scale_on_the_notes_it_writes():
    # A C major scale sung in tune, between longer spans of quiet, unvoiced noise that
    # happens to be periodic 45 cents off the grid.  The noise is never written, so it must
    # not pull the tuning offset either (fitted on every span it read 37 cents flat).
    sung = [(p, 20, 0.9, 1.0) for p in (60, 62, 64, 65, 67, 69, 71, 72)]
    noise = [(p + 0.45, 40, 0.05, 0.1) for p in (61, 63, 66, 68, 70, 73, 75, 78)]
    result = vocal.analyse(np.zeros(1, dtype=np.float32), contour=_segments_contour(
        [x for pair in zip(sung, noise) for x in pair]))
    assert [n.pitch for n in result.notes] == [60, 62, 64, 65, 67, 69, 71, 72]
    assert result.tuning_cents == pytest.approx(0.0, abs=2.0)


def test_analyse_reports_and_removes_a_drift():
    intended = [_SCALE_TUNE[i % len(_SCALE_TUNE)] for i in range(48)]
    note_sec = 26 * HOP_SEC  # 20 voiced frames and the gap
    segments = [(p - (40.0 + 90.0 * i * note_sec / 60.0) / 100.0, 20, 0.9, 1.0) for i, p in enumerate(intended)]
    result = vocal.analyse(np.zeros(1, dtype=np.float32), contour=_segments_contour(segments))
    assert result.scale_root == 0
    assert result.drift_cents_per_min == pytest.approx(-90.0, abs=10.0)
    assert result.tuning_cents == pytest.approx(-40.0, abs=5.0)
    assert [n.pitch for n in result.notes] == intended
    assert all(abs(n.midi - n.pitch) < 0.1 for n in result.notes)


_PASSING = [(60, 20), (62, 20), (64, 20), (65, 20), (67, 20), (66, 5), (65, 20), (64, 20), (62, 20), (61, 5),
            (62, 20), (60, 20), (64, 20), (67, 20), (72, 30)]  # s fe f and r de r, the chromatics 0.12 s


def test_analyse_keeps_a_quick_passing_note_sung_in_tune():
    def notes(off):
        segments = [(m + (off if frames == 5 else 0.0), frames, 0.9, 1.0) for m, frames in _PASSING]
        result = vocal.analyse(np.zeros(1, dtype=np.float32), contour=_segments_contour(segments))
        return [n.pitch for n in result.notes]

    assert notes(0.0) == [m for m, _ in _PASSING]
    # 15 cents sharp, as a run's quick notes are pulled by the glides either side: still a
    # passing and a neighbour tone, not the notes they lean towards repeated.
    assert notes(0.15) == [m for m, _ in _PASSING]


def test_a_quick_chromatic_that_is_no_passing_or_neighbour_tone_still_needs_its_length():
    # The same 0.12 s chromatics left by leaps (f fe r, s de r) are no passing or neighbour
    # tones: 15 cents off they are the scale tones they lean to, as any short accidental is.
    tune = [(60, 20), (65, 20), (66, 5), (62, 20), (67, 20), (61, 5), (62, 20), (60, 20), (64, 20), (65, 20),
            (67, 20), (72, 30)]
    contour = _segments_contour([(m + (0.15 if frames == 5 else 0.0), frames, 0.9, 1.0) for m, frames in tune])
    pitches = [n.pitch for n in vocal.analyse(np.zeros(1, dtype=np.float32), contour=contour).notes]
    assert 66 not in pitches and 61 not in pitches


def test_chromatic_step_reads_passing_and_neighbour_shapes():
    assert vocal._chromatic_step([67, 66, 65], 1, 66)  # s fe f
    assert vocal._chromatic_step([65, 66, 67], 1, 66)  # f fe s
    assert vocal._chromatic_step([69, 68, 69], 1, 68)  # l se l
    assert not vocal._chromatic_step([67, 66, 64], 1, 66)  # a leap out
    assert not vocal._chromatic_step([60, 66, 64], 1, 66)  # a leap in
    assert not vocal._chromatic_step([66, 64], 0, 66)  # the first note has no shape


def test_analyse_asks_each_chromatic_for_its_evidence(monkeypatch):
    # A held fe and a held de, both in tune.  Read as unsteady (a glide the segmenter kept),
    # the de is written as a scale tone; the fe, steady, stays.
    tune = [(60, 20), (62, 20), (64, 20), (66, 22), (67, 20), (65, 20), (64, 20), (62, 20), (61, 22), (62, 20),
            (60, 20), (64, 20), (67, 20), (72, 30)]
    contour = _segments_contour([(m, frames, 0.9, 1.0) for m, frames in tune])
    held = [n.pitch for n in vocal.analyse(np.zeros(1, dtype=np.float32), contour=contour).notes]
    assert held == [m for m, _ in tune]
    steady = vocal._stability
    monkeypatch.setattr(vocal, "_stability", lambda frames, midi: 0.5 if round(midi) == 61 else steady(frames, midi))
    unsteady = [n.pitch for n in vocal.analyse(np.zeros(1, dtype=np.float32), contour=contour).notes]
    assert unsteady[3] == 66 and unsteady[8] in (60, 62)


def _write(tune, scatter, stabilities=None):
    sung = [p + e for p, e in zip(tune, scatter)]
    return vocal.write_in_scale(sung, [0.5] * len(sung), [float(i) for i in range(len(sung))],
                                [0.9] * len(sung) if stabilities is None else stabilities)


# A minor (doh C) with its raised seventh sung 23.5 cents sharp, every other note within a
# quarter tone of its own: the offset is pinned only to +-3 cents, and at one end of that the
# G# reads past the keep band.
_MINOR_TUNE = [69, 71, 72, 74, 76, 74, 72, 71, 69, 68, 69, 72, 71, 69, 76, 72, 71, 69, 68, 69]
_MINOR_SCATTER = [0.2, -0.22, 0.18, -0.2, 0.22, -0.18, 0.2, -0.22, 0.05, 0.235, -0.05, 0.22, -0.2, 0.15, -0.2,
                  0.18, -0.15, 0.1, 0.235, 0.0]


def test_write_in_scale_keeps_a_minor_tunes_se_that_the_slack_would_drop():
    # In a la-based tune se is expected, so held and within the band is enough; unsteady, it
    # is not.
    written = _write(_MINOR_TUNE, _MINOR_SCATTER)
    assert written.fit.root == 0
    assert written.pitches == _MINOR_TUNE
    unsteady = _write(_MINOR_TUNE, _MINOR_SCATTER, [0.5 if p == 68 else 0.9 for p in _MINOR_TUNE])
    assert 68 not in unsteady.pitches


def test_write_in_root_takes_the_mode_from_whatever_named_the_root():
    # The same tune written in C by a key the user gave: "A minor" expects the se, "C major"
    # asks the slack of it, and with no key the tune's own profile says la-based.
    sung = [p + e for p, e in zip(_MINOR_TUNE, _MINOR_SCATTER)]
    durations, stabilities = [0.5] * len(sung), [0.9] * len(sung)
    assert vocal.write_in_root(sung, durations, stabilities, 0, True)[1] == _MINOR_TUNE
    assert 68 not in vocal.write_in_root(sung, durations, stabilities, 0, False)[1]
    assert vocal.write_in_root(sung, durations, stabilities, 0)[1] == _MINOR_TUNE
    # ...and the steadiness asked of any accidental (the se is a neighbour tone, l se l, so
    # its length is not asked).
    unsteady = [0.5 if p == 68 else 0.9 for p in _MINOR_TUNE]
    assert 68 not in vocal.write_in_root(sung, durations, unsteady, 0, True)[1]


def test_write_in_scale_drops_a_chromatic_an_equally_good_offset_moves_out_of_the_band():
    # C major with one fe 23.5 cents sharp: inside the band at the chosen offset, outside it
    # three cents away, which fits the notes as well.
    tune = [60, 64, 67, 65, 64, 62, 60, 67, 66, 67, 69, 71, 72, 71, 69, 67, 65, 64, 62, 60]
    scatter = [0.05, 0.2, -0.22, 0.18, -0.2, 0.22, -0.18, 0.2, 0.235, -0.2, 0.18, -0.22, 0.05, 0.2, -0.18,
               0.22, -0.2, 0.15, -0.2, 0.0]
    written = _write(tune, scatter)
    assert written.fit.root == 0
    assert written.pitches == [67 if p == 66 else p for p in tune]


def test_span_pitch_ignores_unvoiced_frames_inside_a_joined_note():
    # Two pieces of one note joined across a gap the bridge did not fill: the NaN frames
    # used to make the note's pitch NaN, and notate() then failed the whole transcription.
    midi = np.concatenate([np.full(20, 62.0), np.full(3, np.nan), np.full(20, 62.1)])
    pitch, _ = vocal._span_pitch(vocal.smooth(_contour_obj(midi)), 0, midi.size)
    assert pitch == pytest.approx(62.05, abs=0.06)


def test_analyse_survives_a_dropout_inside_a_note():
    notes = [(60, 0.5), (62, 0.5), (64, 0.6), (65, 0.5), (67, 0.8)]
    midi = _contour(notes, glide_sec=0.06)
    # A 55 ms dropout in the middle of the E: longer than the bridge, shorter than the join.
    start = int(SR * (0.2 + 1.0 + 0.25))
    midi[start : start + int(SR * 0.055)] = np.nan
    result = vocal.analyse(_tone(midi))
    # The sound stops for 55 ms, so the E may come back as two Es; what must not happen is
    # a wrong pitch or a failure.
    pitches = [n.pitch for n in result.notes]
    collapsed = [p for i, p in enumerate(pitches) if i == 0 or p != pitches[i - 1]]
    assert collapsed == [p for p, _ in notes]


def test_fix_octaves_handles_a_note_near_the_top_of_the_spectrum():
    # A high note whose sixth harmonic window starts on the last FFT bin used to index past
    # the spectrum.
    c = _contour_obj(np.full(40, 103.0))
    y = _tone(np.full(40 * vocal.HOP, 103.0))
    assert vocal.fix_octaves(y, SR, c, [(0, 40, 103.0)]) == [(0, 40, 103.0)]


# ── End to end on synthesised voice ───────────────────────────────────────────


def test_analyse_transcribes_a_sharp_legato_line_without_ghost_notes():
    notes = [(60, 0.5), (62, 0.5), (64, 0.5), (65, 0.5), (67, 1.0), (64, 0.5), (60, 1.0)]
    midi = _contour(notes, glide_sec=0.1) + 0.4  # sung 40 cents sharp, with 100 ms glides
    result = vocal.analyse(_tone(midi))
    assert [n.pitch for n in result.notes] == [p for p, _ in notes]
    assert result.tuning_cents == pytest.approx(40.0, abs=8.0)


def test_analyse_follows_the_tuning_rather_than_rounding_at_random():
    notes = [(60, 0.5), (62, 0.5), (64, 0.5), (65, 0.5), (67, 0.5), (69, 0.5), (71, 0.5), (72, 1.0)]
    midi = _contour(notes, glide_sec=0.08) - 0.45  # 45 cents flat
    result = vocal.analyse(_tone(midi))
    assert [n.pitch for n in result.notes] == [p for p, _ in notes]


def test_analyse_keeps_vibrato_notes_whole():
    notes = [(65, 0.8), (69, 0.8), (67, 0.8), (65, 1.0)]
    midi = _contour(notes, glide_sec=0.1)
    t = np.arange(midi.size) / SR
    midi = midi + 0.6 * np.sin(2 * np.pi * 5.8 * t)  # ±60 cents of vibrato
    result = vocal.analyse(_tone(midi))
    assert [n.pitch for n in result.notes] == [p for p, _ in notes]


def test_analyse_times_notes_where_they_were_sung():
    notes = [(60, 0.6), (64, 0.6), (67, 0.6)]
    result = vocal.analyse(_tone(_contour(notes, glide_sec=0.06, lead_sec=0.5)))
    starts = [n.start for n in result.notes]
    assert starts == pytest.approx([0.5, 1.1, 1.7], abs=0.06)


def test_analyse_fixes_a_missing_fundamental_octave_error():
    # Only even harmonics of 220 Hz: the sound is A4 (440 Hz), and a tracker that reads
    # A3 has read the harmonic pattern an octave low.
    notes = [(57, 0.6), (59, 0.6), (61, 0.6), (62, 0.6), (64, 0.6)]
    midi = _contour(notes)
    tone = _tone(midi, harmonics=(0.0, 1.0, 0.0, 0.5, 0.0, 0.25))
    result = vocal.analyse(tone)
    assert [n.pitch for n in result.notes] == [p + 12 for p, _ in notes]


def test_analyse_returns_nothing_on_silence():
    assert vocal.analyse(np.zeros(SR, dtype=np.float32)).notes == []


def test_condition_normalises_and_removes_dc():
    y = np.full(SR, 0.3, dtype=np.float32) + 0.01 * np.sin(np.arange(SR) * 2 * np.pi * 220 / SR).astype(np.float32)
    out = vocal.condition(y)
    assert abs(float(out[SR // 2 :].mean())) < 0.02
    assert float(np.max(np.abs(out))) == pytest.approx(0.9, abs=0.05)


# ── Scale fit: near-ties, margins, confidence ─────────────────────────────────


def test_fit_scale_settles_a_near_tie_on_the_tonal_profile():
    # G A B C C# D | D C# C B A G with a little scatter: C and C# are each sung twice, so
    # G major (where C# is chromatic) and D major (where C is) cost the same to within
    # the scatter.  The long G's and the final G say G.
    sung = [67.05, 69.0, 70.95, 72.1, 73.0, 74.05, 74.0, 72.9, 72.0, 71.05, 69.0, 66.95]
    weights = [1, 1, 1, 1, 1, 2, 1, 1, 1, 1, 1, 2]
    fit = vocal.fit_scale_detail(sung, weights)
    assert fit.root == 7
    assert fit.cost_margin <= vocal.SCALE_FIT_TIE_RATIO
    assert fit.tonal_margin > 0.0
    assert vocal.fit_scale(sung, weights) == (fit.offset, fit.root)


def test_a_decisive_fit_is_sure_and_a_tie_is_only_as_sure_as_its_profile():
    sure = vocal.ScaleFit(0.0, 0, cost_margin=0.3, tonal_margin=1.0)
    tie_clear = vocal.ScaleFit(0.0, 0, cost_margin=0.0, tonal_margin=0.3)
    tie_unclear = vocal.ScaleFit(0.0, 0, cost_margin=0.0, tonal_margin=0.02)
    assert sure.confidence == pytest.approx(1.0)
    assert sure.confidence > tie_clear.confidence > tie_unclear.confidence
    assert tie_unclear.confidence < 0.1


def test_a_cost_lead_wrong_dohs_still_reach_is_not_full_confidence():
    # Under room noise and from detuned singers a wrong doh can lead its runner-up by 0.12-0.24
    # of the cost; at the old 0.10 those read as certain.
    assert vocal.ScaleFit(0.0, 0, cost_margin=0.12, tonal_margin=1.0).confidence < 0.5
    assert vocal.ScaleFit(0.0, 0, cost_margin=0.24, tonal_margin=1.0).confidence < 1.0


def test_the_doh_is_at_best_one_of_the_readings_the_cost_barely_separates():
    assert vocal.ScaleFit(0.0, 0, cost_margin=1.0, tonal_margin=1.0, readings=3).confidence == pytest.approx(1 / 3)
    # G against D, settled on the profile inside the tie band: two readings in reach, so
    # however clear the profile, no better than an even chance.
    sung = [67.05, 69.0, 70.95, 72.1, 73.0, 74.05, 74.0, 72.9, 72.0, 71.05, 69.0, 66.95]
    fit = vocal.fit_scale_detail(sung, [1, 1, 1, 1, 1, 2, 1, 1, 1, 1, 1, 2])
    assert fit.readings == 2
    assert fit.confidence <= 0.5


def test_scales_the_cost_cannot_tell_apart_at_all_are_one_reading():
    # A pentatonic tune lies in C, F and G major exactly alike: the profile settles it, and
    # its margin alone says how surely.
    fit = vocal.fit_scale_detail([60, 62, 64, 67, 69, 67, 64, 62, 60], [2.0, 1, 1, 1, 1, 1, 1, 1, 3.0])
    assert fit.root == 0
    assert fit.readings == 1
    assert fit.confidence == pytest.approx(0.8 * min(1.0, fit.tonal_margin / vocal.SCALE_FIT_SURE_TONAL_MARGIN))


def test_a_singer_near_a_quarter_tone_off_is_an_even_chance_of_the_doh():
    assert vocal.ScaleFit(0.45, 0, cost_margin=1.0, tonal_margin=1.0).confidence == pytest.approx(0.5)
    assert vocal.ScaleFit(-0.45, 0, cost_margin=1.0, tonal_margin=1.0).confidence == pytest.approx(0.5)
    assert vocal.ScaleFit(0.35, 0, cost_margin=1.0, tonal_margin=1.0).confidence == pytest.approx(1.0)
    sung = [m + 0.5 for m in (70, 72, 74, 75, 77, 79, 81, 82, 81, 79, 77, 75, 74, 72, 70)]
    assert vocal.fit_scale_detail(sung, [1.0] * len(sung)).confidence == pytest.approx(0.5)


def test_the_headline_is_weighed_by_the_doh_confidence_it_always_showed():
    # The reported confidence drops where the doh is in doubt; the sheet's headline figure is
    # weighed by the cost lead alone, on its old scale, until that drop is calibrated.
    crowded = vocal.ScaleFit(0.45, 0, cost_margin=0.12, tonal_margin=1.0, readings=2)
    assert crowded.confidence <= 0.5
    assert crowded.headline_confidence == pytest.approx(1.0)
    assert vocal.ScaleFit(0.0, 0, cost_margin=0.05, tonal_margin=1.0).headline_confidence == pytest.approx(0.5)
    tie = vocal.ScaleFit(0.0, 0, cost_margin=0.0, tonal_margin=0.125, readings=2)
    assert tie.headline_confidence == pytest.approx(0.4)


def test_a_full_scale_sung_in_tune_fits_with_a_wide_margin():
    sung = [60, 62, 64, 65, 67, 69, 71, 72, 71, 69, 67, 65, 64, 62, 60]
    fit = vocal.fit_scale_detail(sung, [1.0] * len(sung))
    assert fit.root == 0
    assert fit.cost_margin > vocal.SCALE_FIT_TIE_RATIO
    assert fit.confidence >= 0.5


# ── Re-strikes with a strong attack ──────────────────────────────────────────


def _shallow_dip(onset: np.ndarray) -> vocal.Contour:
    """One held pitch whose level dips only to 0.7 at frame 20: too shallow on its own."""
    midi = np.full(40, 60.0)
    rms = np.ones(40)
    rms[19:22] = 0.7
    c = vocal.smooth(_contour_obj(midi, rms))
    return vocal.Contour(c.times, c.midi, np.ones(40), c.rms, c.rms_fast, c.stable, onset=onset)


def test_clean_splits_a_shallow_dip_that_comes_back_as_a_clear_attack():
    # A hum re-struck on the same pitch: the 23 ms frame straddles the dip and reads it at
    # 0.7 of the flanks, but the spectral flux of the new attack is unmistakable.
    onset = np.ones(40)
    onset[22] = vocal.ONSET_CUE_STRONG_FLUX + 1.0
    assert len(vocal.clean(_shallow_dip(onset), [(0, 40)])) == 2


def test_clean_keeps_a_shallow_dip_with_only_an_ordinary_attack():
    onset = np.ones(40)
    onset[22] = vocal.ONSET_CUE_FLUX + 0.5  # an attack, but not a strong one
    assert len(vocal.clean(_shallow_dip(onset), [(0, 40)])) == 1


def test_analyse_reports_how_steadily_each_note_was_held():
    y = _tone(_contour([(60, 0.6), (64, 0.6), (67, 0.6), (64, 0.6), (60, 0.6)]))
    notes = vocal.analyse(y, SR).notes
    assert [n.pitch for n in notes] == [60, 64, 67, 64, 60]
    assert all(n.stability > 0.9 for n in notes)


def test_a_quarter_tone_singer_is_written_in_the_simpler_key():
    # Every note 50 cents off: B-flat major 50 cents flat and B major 50 cents sharp are
    # the same reading.  Nothing in the audio separates them, so the simpler key wins.
    sung = [m + 0.5 for m in (70, 72, 74, 75, 77, 79, 81, 82, 81, 79, 77, 75, 74, 72, 70)]
    assert vocal.fit_scale(sung, [1.0] * len(sung))[1] == 10


def test_quarter_tone_twins_are_settled_on_the_key_signature_before_the_profile():
    # The sung corpus's amateur hum of a fast B-flat run, about 45 cents flat (the fit's own
    # input).  A major 50 cents sharp is the same reading within 1% of the cost, and the
    # profile, reading each twin's notes rounded a semitone apart, preferred it: the tune
    # came back in A at full confidence with a dozen accidentals.  The signature decides.
    sung = [57.62, 59.4, 61.41, 62.81, 65.11, 65.41, 67.06, 69.02, 69.39, 68.76, 66.41,
            64.41, 62.18, 59.91, 57.51, 61.3, 64.33, 69.81, 68.35, 66.32, 64.8]
    weights = [0.255, 0.232, 0.209, 0.232, 0.163, 0.139, 0.186, 0.209, 0.209, 0.209, 0.302,
               0.163, 0.441, 0.279, 0.697, 0.279, 0.209, 0.441, 0.232, 0.209, 0.511]
    fit = vocal.fit_scale_detail(sung, weights)
    assert fit.root == 10
    assert fit.offset == pytest.approx(-0.45, abs=0.03)
    # The audio could not choose the letter, so the confidence says so.
    assert fit.confidence == pytest.approx(0.5)


def test_only_a_true_twin_is_settled_on_the_key_signature():
    # d r f s l in E-flat resting on its doh, sung 50 cents sharp: E-flat at +0.5 and E at
    # -0.5 are one reading.  D at -0.5 is not E-flat's twin but D-flat's, a whole tone away;
    # taken for one, its simpler signature struck E-flat out, and the profile then chose A,
    # the reading a fourth up, with every syllable wrong.
    tune = [63, 65, 63, 70, 68, 65, 63, 70, 72, 70, 68, 65, 63]
    weights = [2.0, 1, 2.0, 1, 1, 1, 2.0, 1, 1, 1, 1, 1, 3.0]
    fit = vocal.fit_scale_detail([p + 0.5 for p in tune], weights)
    assert (fit.root, fit.offset) == (3, pytest.approx(0.5))
    # Sung 50 cents flat it is D major's +0.5 reading, the same syllables.
    fit = vocal.fit_scale_detail([p - 0.5 for p in tune], weights)
    assert (fit.root, fit.offset) == (2, pytest.approx(0.5))


# ── Writing in a root decided elsewhere ──────────────────────────────────────

# A G major tune whose every F# is sung 55 cents flat, nearer F than F#, and the rest within
# 15 cents: the voice alone fits C major, where those notes are F.
FLAT_TI_TUNE = [67, 69, 71, 72, 74, 76, 78, 79, 78, 76, 74, 72, 71, 69, 78, 67]
FLAT_TI_SUNG = [
    p - 0.55 if p % 12 == 6 else p + wobble
    for p, wobble in zip(
        FLAT_TI_TUNE, [0.12, -0.1, 0.15, -0.12, 0.1, -0.15, 0, 0.12, 0, -0.1, 0.15, -0.12, 0.1, -0.15, 0, 0.1])
]


def test_root_costs_are_the_fits_own_costs():
    weights = [1.0] * len(FLAT_TI_SUNG)
    fit = vocal.fit_scale_detail(FLAT_TI_SUNG, weights)
    costs, offsets = vocal.root_costs(FLAT_TI_SUNG, weights)
    assert fit.root == 0 and int(np.argmin(costs)) == 0
    assert offsets[0] == pytest.approx(fit.offset)
    assert costs[7] / costs[0] == pytest.approx(1.0 + fit.cost_margin)


def test_write_in_root_writes_the_fits_fifth_with_no_accidental():
    # The user says G major.  Written in G, the flat F#s are F#s; the fit's own scale wrote
    # them as F, which relabelled in G is three accidentals.
    weights = [1.0] * len(FLAT_TI_SUNG)
    fit = vocal.fit_scale_detail(FLAT_TI_SUNG, weights)
    in_fit = vocal.snap_to_scale([m - fit.offset for m in FLAT_TI_SUNG], fit.root)
    assert sum(p % 12 == 5 for p in in_fit) == 3
    _offset, pitches = vocal.write_in_root(FLAT_TI_SUNG, weights, weights, 7)
    assert pitches == FLAT_TI_TUNE


def test_write_in_root_refits_the_offset_for_the_fits_twin():
    # Every note 50 cents off: the fit writes B-flat major at +0.5.  A user who says B major
    # gets B major at -0.5, every note a semitone up and none of them an accidental.
    flat = [70, 72, 74, 75, 77, 79, 81, 82, 81, 79, 77, 75, 74, 72, 70]
    sung = [m + 0.5 for m in flat]
    weights = [1.0] * len(sung)
    assert vocal.fit_scale(sung, weights) == (pytest.approx(0.5), 10)
    offset, pitches = vocal.write_in_root(sung, weights, weights, 11)
    assert offset == pytest.approx(-0.5)
    assert pitches == [m + 1 for m in flat]


def test_fit_scale_offers_the_other_dohs_the_voice_fits_nearly_as_well():
    # The near-tie above: G won, D was nearly as good, and is the doh offered.
    sung = [67.05, 69.0, 70.95, 72.1, 73.0, 74.05, 74.0, 72.9, 72.0, 71.05, 69.0, 66.95]
    weights = [1, 1, 1, 1, 1, 2, 1, 1, 1, 1, 1, 2]
    fit = vocal.fit_scale_detail(sung, weights)
    assert fit.root == 7
    assert 2 in fit.alternatives and fit.root not in fit.alternatives


def test_a_plain_major_scale_offers_no_other_doh():
    sung = [60, 62, 64, 65, 67, 69, 71, 72, 71, 69, 67, 65, 64, 62, 60]
    assert vocal.fit_scale_detail(sung, [1.0] * len(sung)).alternatives == ()


def test_a_tie_with_the_winner_is_offered_and_a_twin_is_not():
    # Do-re-mi-sol-la reads alike in C, F and G: the doh is the profile's guess, so the
    # other two are offered (the notes are the same in each, only the doh moves).
    sung = [60, 62, 64, 67, 69, 67, 64, 62, 60]
    fit = vocal.fit_scale_detail(sung, [2.0, 1, 1, 1, 1, 1, 1, 1, 3.0])
    assert fit.root == 0
    assert {5, 7} <= set(fit.alternatives)
    # The same tune a quarter-tone sharp reads in C and in D-flat a semitone over: the
    # same doh twice, so D-flat is never offered beside C.
    sharp = vocal.fit_scale_detail([m + 0.48 for m in sung], [2.0, 1, 1, 1, 1, 1, 1, 1, 3.0])
    assert not any((sharp.root - r) % 12 in (1, 11) for r in sharp.alternatives)


# ── A lone accidental (settle_lone) ─────────────────────────────────────────────────────────────

_C_TUNE = [60, 62, 64, 65, 67, 69, 67, 65, 64, 62, 60, 62, 64, 62]  # fourteen notes in the scale of C


def _lone(pitches, tuned=None, durations=None, stabilities=None, minor=False):
    tuned = [float(p) for p in pitches] if tuned is None else tuned
    durations = [0.3] * len(pitches) if durations is None else durations
    return vocal.settle_lone(pitches, tuned, 0, durations, stabilities, minor)


def test_an_accidental_sung_once_in_a_take_is_written_as_the_scale_tone_it_is_nearer():
    pitches = _C_TUNE[:6] + [66] + _C_TUNE[6:]  # one fe, sung a shade under: nearer fah than soh
    tuned = [float(p) for p in pitches]
    tuned[6] = 65.9
    assert _lone(pitches, tuned) == _C_TUNE[:6] + [65] + _C_TUNE[6:]
    tuned[6] = 66.1
    assert _lone(pitches, tuned)[6] == 67


def test_an_accidental_the_take_sings_twice_is_kept():
    pitches = _C_TUNE[:4] + [66] + _C_TUNE[4:10] + [66] + _C_TUNE[10:]
    assert _lone(pitches) == pitches


def test_two_different_accidentals_sung_once_each_are_both_settled():
    pitches = _C_TUNE[:3] + [66] + _C_TUNE[3:10] + [70] + _C_TUNE[10:]  # a fe and a ta, each reached by a leap
    settled = _lone(pitches)
    assert 66 not in settled and 70 not in settled and len(settled) == len(pitches)


def test_one_sung_long_steady_and_right_on_it_is_kept():
    pitches = _C_TUNE[:6] + [66] + _C_TUNE[6:]
    durations = [0.3] * len(pitches)
    durations[6] = vocal.LONE_KEEP_SEC
    steady = [1.0] * len(pitches)
    assert _lone(pitches, durations=durations, stabilities=steady) == pitches
    unsteady = list(steady)
    unsteady[6] = 0.8
    assert _lone(pitches, durations=durations, stabilities=unsteady)[6] != 66
    off = [float(p) for p in pitches]
    off[6] = 66.0 + vocal.LONE_KEEP_IN_TUNE + 0.02
    assert _lone(pitches, tuned=off, durations=durations, stabilities=steady)[6] != 66


def test_a_minor_tunes_one_se_or_ba_is_kept():
    for raised in (68, 66):  # se, and the melodic minor's ba (Aberystwyth)
        pitches = _C_TUNE[:3] + [raised] + _C_TUNE[3:]
        assert _lone(pitches, minor=True) == pitches
        assert _lone(pitches, minor=False)[3] != raised


def test_a_passing_or_neighbour_tone_sung_once_is_kept():
    passing = _C_TUNE[:5] + [66] + [65] + _C_TUNE[7:]  # s fe f: as a scale tone it would repeat its neighbour
    assert _lone(passing) == passing
    neighbour = _C_TUNE[:2] + [61, 62] + _C_TUNE[2:]  # r de r
    assert _lone(neighbour) == neighbour


def test_a_chromatic_reached_by_step_and_leading_a_semitone_on_is_kept():
    # m fe s and d' ta l, as hymn tunes write them (St Thomas, Eden, Die güldne Sonne): short, and not always steady
    rising = _C_TUNE[:2] + [64, 66, 67] + _C_TUNE[2:]
    assert _lone(rising, stabilities=[0.85] * len(rising)) == rising
    falling = _C_TUNE[:2] + [72, 70, 69] + _C_TUNE[2:]
    assert _lone(falling) == falling
    unsure = [float(p) for p in falling]
    unsure[2] = 72.55  # the d' before it sung sharp: the step is read off the notes as written
    assert _lone(falling, tuned=unsure) == falling
    turned_back = _C_TUNE[:2] + [64, 66, 65] + _C_TUNE[2:]  # up a tone to it, then back down: no lead, settled
    assert _lone(turned_back)[3] != 66


def test_a_take_too_short_to_say_once_means_anything_is_left_alone():
    pitches = [60, 62, 66, 67, 64, 62, 60]
    assert len(pitches) < vocal.LONE_MIN_NOTES and _lone(pitches) == pitches


def test_write_in_scale_settles_a_lone_accidental_only_when_asked():
    # A plain tune in C with one note sung right on F sharp for a quarter of a second.
    midis = [float(p) for p in _C_TUNE[:6] + [66] + _C_TUNE[6:]] + [60.0, 64.0, 67.0, 72.0]
    durations = [0.4] * len(midis)
    durations[6] = 0.25
    starts = [0.5 * i for i in range(len(midis))]
    steady = [1.0] * len(midis)
    plain = vocal.write_in_scale(midis, durations, starts, steady)
    settled = vocal.write_in_scale(midis, durations, starts, steady, lone=True)
    assert plain.fit.root == 0 and plain.pitches[6] == 66 and not plain.fit.lone
    assert settled.pitches[6] in (65, 67) and settled.fit.lone
    assert [p for i, p in enumerate(settled.pitches) if i != 6] == [p for i, p in enumerate(plain.pitches) if i != 6]


def test_write_in_root_settles_them_the_same_way():
    midis = [float(p) for p in _C_TUNE[:6] + [66] + _C_TUNE[6:]] + [60.0, 64.0, 67.0, 72.0]
    durations = [0.4] * len(midis)
    durations[6] = 0.25
    steady = [1.0] * len(midis)
    assert vocal.write_in_root(midis, durations, steady, 0)[1][6] == 66
    assert vocal.write_in_root(midis, durations, steady, 0, lone=True)[1][6] in (65, 67)


# ── The learned cut model (NF_SONG_CUT_MODEL) ─────────────────────────────────


def _dipped_span(n: int = 200, at: int = 100) -> vocal.Contour:
    """One held pitch whose level dips 12% once, at frame ``at`` (a re-strike the rules call too shallow)."""
    rms = np.ones(n)
    rms[at - 5 : at + 6] = 1.0 - 0.12 * np.hanning(11)
    return vocal.Contour(times=np.arange(n) * HOP_SEC, midi=np.full(n, 60.0), voiced_prob=np.ones(n), rms=rms,
                         rms_fast=rms)


@pytest.fixture
def cut_model(monkeypatch):
    def use(model):
        monkeypatch.setattr(vocal, "_CUT_MODEL_READ", True)
        monkeypatch.setattr(vocal, "_CUT_MODEL", model)
    return use


def test_cut_model_off_adds_no_cut(cut_model):
    cut_model(None)
    c = _dipped_span()
    assert vocal._split_on_valleys(c, 0, 200, song=True) == [(0, 200)]


def test_cut_model_cuts_a_song_span_where_it_says_re_strike(cut_model):
    # A model that only looks at how deep the dip is: the 0.88 dip is a re-strike, the flat level's 1.0 is not.
    weights = np.zeros(len(vocal.CUT_FEATURES))
    weights[vocal.CUT_FEATURES.index("ratio")] = -50.0
    cut_model({"mean": np.zeros(weights.size), "scale": np.ones(weights.size), "weights": weights, "bias": 46.0,
               "threshold": 0.5})
    c = _dipped_span()
    assert vocal._split_on_valleys(c, 0, 200, song=True) == [(0, 100), (100, 200)]
    assert vocal._split_on_valleys(c, 0, 200, song=False) == [(0, 200)]  # a voice alone keeps the rules alone


def test_cut_features_are_finite_and_named():
    c = _dipped_span()
    valleys = vocal._valleys(c.rms_fast)
    k, ratio = next(v for v in valleys if v[0] == 100)
    x = vocal._cut_features(c, 0, 200, k, ratio, vocal._typical_valley(valleys), valleys)
    assert x.shape == (len(vocal.CUT_FEATURES),) and np.all(np.isfinite(x))


def test_shipped_cut_model_matches_the_features():
    import json
    from pathlib import Path

    path = Path(vocal.__file__).resolve().parent.parent / "data" / "cut_model.json"
    m = json.loads(path.read_text(encoding="utf-8"))
    assert m["features"] == list(vocal.CUT_FEATURES)
    assert len(m["weights"]) == len(m["mean"]) == len(m["scale"]) == len(vocal.CUT_FEATURES)
    assert 0.0 < m["threshold"] < 1.0


def test_shipped_cut_model_loads_when_switched_on(monkeypatch):
    monkeypatch.setenv("NF_SONG_CUT_MODEL", "1")
    monkeypatch.setattr(vocal, "_CUT_MODEL_READ", False)
    monkeypatch.setattr(vocal, "_CUT_MODEL", None)
    m = vocal._cut_model()
    assert m is not None and m["weights"].shape == (len(vocal.CUT_FEATURES),)


# ── A written song's known word starts ─────────────────────────────────────────


def _flat_span(n: int = 200) -> vocal.Contour:
    """One held pitch at an even level: nothing in the sound says it was sung twice."""
    return vocal.Contour(times=np.arange(n) * HOP_SEC, midi=np.full(n, 60.0), voiced_prob=np.ones(n), rms=np.ones(n),
                         rms_fast=np.ones(n))


def test_a_held_note_is_cut_where_a_known_word_starts():
    c = _flat_span()
    assert vocal._split_on_valleys(c, 0, 200, song=True) == [(0, 200)]  # no word starts known: one note
    with vocal.known_word_starts([c.times[0], c.times[100]]):
        assert vocal._split_on_valleys(c, 0, 200, song=True) == [(0, 100), (100, 200)]
        assert vocal._split_on_valleys(c, 0, 200, song=False) == [(0, 100), (100, 200)]
    assert vocal._split_on_valleys(c, 0, 200, song=True) == [(0, 200)]  # and none once the block is left


def test_a_known_word_start_snaps_to_the_dip_beside_it():
    c = _dipped_span()  # dips at frame 100
    with vocal.known_word_starts([c.times[100] - 0.03]):
        assert vocal._split_on_valleys(c, 0, 200, song=True) == [(0, 100), (100, 200)]


def test_a_known_word_start_at_the_edge_or_off_pitch_cuts_nothing():
    c = _flat_span()
    with vocal.known_word_starts([c.times[2], c.times[198]]):  # within MIN_NOTE_SEC of the ends
        assert vocal._split_on_valleys(c, 0, 200, song=True) == [(0, 200)]
    midi = np.full(200, 60.0)
    midi[100:] = 62.0  # a span that changes pitch is not cut into a part off its pitch
    c = vocal.Contour(times=np.arange(200) * HOP_SEC, midi=midi, voiced_prob=np.ones(200), rms=np.ones(200),
                      rms_fast=np.ones(200))
    with vocal.known_word_starts([c.times[150]]):
        parts = vocal._split_on_valleys(c, 0, 200, song=False)
        assert parts == [(0, 200)]


def test_clean_keeps_a_word_cut_apart():
    # 5e re-joins what notates to the same pitch, but never across a cut 5d made on purpose.
    c = vocal.smooth(_flat_span(300))
    with vocal.known_word_starts([c.times[150]]):
        notes = vocal.clean(c, [(0, 300)], song=True)
    assert len(notes) == 2 and notes[0][1] == notes[1][0]


def test_a_known_word_start_too_near_the_end_is_the_next_notes_own():
    c = _flat_span()
    room = int(vocal.ATTACK_ROOM_SEC / HOP_SEC)
    with vocal.known_word_starts([c.times[200 - room + 1]]):
        assert vocal._split_on_valleys(c, 0, 200, song=True) == [(0, 200)]
    with vocal.known_word_starts([c.times[200 - room - 1]]):
        assert len(vocal._split_on_valleys(c, 0, 200, song=True)) == 2


# ── A song's heard word starts ─────────────────────────────────────────────────


def _dip_with(onset_at: int | None, n: int = 200, at: int = 100) -> vocal.Contour:
    """``_dipped_span`` with an onset strength track: a fresh attack at ``onset_at``, else none."""
    c = _dipped_span(n, at)
    onset = np.zeros(n)
    if onset_at is not None:
        onset[onset_at] = 2.5  # past ONSET_CUE_FLUX, short of the strong attack that cuts on its own
    return vocal.Contour(c.times, c.midi, c.voiced_prob, c.rms, c.rms_fast, c.stable, onset=onset)


def test_a_heard_word_start_cuts_at_the_dip_with_an_attack_near_it():
    c = _dip_with(100)
    assert vocal._split_on_valleys(c, 0, 200, song=True) == [(0, 200)]  # the rules alone leave it one note
    early = c.times[100] - vocal.HEARD_WORD_LATE_SEC - 0.1  # Whisper's start, a tenth of a second out
    with vocal.heard_word_starts(lambda: [early]):
        assert vocal._split_on_valleys(c, 0, 200, song=True) == [(0, 100), (100, 200)]


def test_a_heard_word_start_without_a_dip_or_an_attack_cuts_nothing():
    flat = _flat_span()
    near_dip = _dip_with(None)  # a dip, but nothing starts there: a vibrato's ripple
    for c in (flat, near_dip):
        with vocal.heard_word_starts(lambda: [c.times[100] - vocal.HEARD_WORD_LATE_SEC]):
            assert vocal._split_on_valleys(c, 0, 200, song=True) == [(0, 200)]
    far = _dip_with(100)
    with vocal.heard_word_starts(lambda: [far.times[100] - vocal.HEARD_WORD_LATE_SEC - 0.3]):  # too far from it
        assert vocal._split_on_valleys(far, 0, 200, song=True) == [(0, 200)]


def test_heard_word_starts_are_asked_for_once_and_only_when_needed():
    asked = []

    def provider():
        asked.append(1)
        return [1.0]

    with vocal.heard_word_starts(provider):
        assert asked == []  # nothing waits for the words until a held note needs them
        c = _dip_with(100)
        vocal._split_on_valleys(c, 0, 200, song=True)
        vocal._split_on_valleys(c, 0, 200, song=True)
    assert asked == [1]
    with vocal.heard_word_starts(lambda: (_ for _ in ()).throw(RuntimeError("Whisper failed"))):
        assert vocal._split_on_valleys(_dip_with(100), 0, 200, song=True) == [(0, 200)]
