"""The key vote's shortcut through music21 (``transcriber._profile_scores``) against music21's own ``getSolution``.

``_detect_key`` reads each of its five profiles by calling the profile's ``_likelyKeys`` and sorting the way
``KeyWeightKeyAnalysis.process`` does, rather than through ``getSolution``, which builds 24 Key objects and flattens
the stream again for every profile (ten times the time).  That leans on music21's internals, so here it is held
equal, number for number and in the same order, to the full road on a few hundred seeded random streams under every
profile the vote uses.  A music21 upgrade that changes either side fails here, loudly, before any sheet moves."""

import random

import numpy as np
import pytest

from app.pipeline import transcriber


def _random_stream(rng: random.Random):
    from music21 import chord, note, stream

    s = stream.Stream()
    for _ in range(rng.randint(1, 40)):
        roll = rng.random()
        length = rng.choice([0.25, 0.5, 1.0, 1.5, 2.0, 3.0])
        if roll < 0.1:
            el = note.Rest(quarterLength=length)
        elif roll < 0.15:
            el = chord.Chord([rng.randint(48, 84) for _ in range(3)], quarterLength=length)
        else:
            el = note.Note(rng.randint(40, 90), quarterLength=length)
        s.append(el)
    return s


def _full_road(profile, s):
    solution = profile.getSolution(s)
    return [((k.tonic.pitchClass, k.mode), k.correlationCoefficient)
            for k in [solution, *(solution.alternateInterpretations or [])]]


@pytest.mark.parametrize("name", transcriber.KEY_PROFILE_NAMES)
def test_the_shortcut_is_music21s_own_reading(name):
    from music21.analysis import discrete

    profile_cls = getattr(discrete, name)
    rng = random.Random(f"key-profiles-{name}")
    for _ in range(300):
        s = _random_stream(rng)
        try:
            expected = _full_road(profile_cls(), s)
        except discrete.DiscreteAnalysisException:
            with pytest.raises(discrete.DiscreteAnalysisException):
                transcriber._profile_scores(profile_cls(), transcriber._key_analysis_stream(s))
            continue
        got = transcriber._profile_scores(profile_cls(), transcriber._key_analysis_stream(s))
        assert len(got) == len(expected) == 24
        for (ident, cc), (want_ident, want_cc) in zip(got, expected):
            assert ident == want_ident
            assert (np.isnan(cc) and np.isnan(want_cc)) or cc == want_cc  # bit for bit, not approximately


def test_the_z_scores_are_those_of_the_full_road():
    """The standardised opinion each profile gives the vote, exactly as it was through ``getSolution``."""
    from music21.analysis import discrete

    rng = random.Random("z-scores")
    for _ in range(100):
        s = _random_stream(rng)
        flat = transcriber._key_analysis_stream(s)
        for name in transcriber.KEY_PROFILE_NAMES:
            profile_cls = getattr(discrete, name)
            try:
                full = _full_road(profile_cls(), s)
            except discrete.DiscreteAnalysisException:
                continue
            values = np.array([float(cc) for _i, cc in full if not np.isnan(float(cc))], dtype=float)
            if values.size == 0 or float(values.std()) <= 0.0:
                assert transcriber._profile_z_scores(profile_cls(), s, flat) == {}
                continue
            want = {i: (float(cc) - float(values.mean())) / float(values.std())
                    for i, cc in full if not np.isnan(float(cc))}
            assert transcriber._profile_z_scores(profile_cls(), s, flat) == want
