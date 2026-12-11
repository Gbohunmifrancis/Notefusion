# Song-path accuracy on CPU: what to try next (research, 11 Dec 2026)

## What the worker already has (read before choosing)
- Separation: UVR-MDX-NET-Voc_FT ONNX in a child process (`app/pipeline/separate.py`).
- f0: songs already use `NF_SONG_F0_BACKEND=hybrid` (SwiftF0 for register and octave + pYIN for detail, `app/pipeline/f0.py`, `vocal.track`). pYIN stays the default for a voice alone (Vocadito doh 30/34 with pYIN, 26/34 with hybrid, commit ff0fba62).
- Adapters that exist but are off: `neural_beats.py` (beat_this, `NF_BEAT_THIS`) and `neural_key.py` (Deezer S-KEY, `NF_NEURAL_KEY`).
- **Bench caveat:** `report.py --songs --stem auto` sends only the CSD real takes through MDX. The Afrobeats and hymn sets use *simulated* stems, so a better separator can only move the CSD numbers. Measure afro changes with `--stem mdx` too.
- **Licence warning:** S-KEY's README says "The MIT license does not apply to the model weights in skey.pt. You may use the model weights only for non-commercial research purposes" (https://github.com/deezer/skey). So `NF_NEURAL_KEY=1` with the default `skey.pt` must not run in production.

## Candidates

### 1. Mel-Band RoFormer vocal separation (Kim's model) in place of MDX Voc_FT
- **Numbers:** Kim's Mel-Band RoFormer scores 12.08 dB vocal SDR on the MUSDB18 test previews (SiSEC median). The int8 CPU ONNX scores 11.92 (https://huggingface.co/redbaty/ytm-vocal-separator). On MVSep Multisong, MDX-class vocal models score about 9.3 to 9.4 dB (Kim_Vocal_1 9.36, MDX_Main_427 9.32; https://arxiv.org/html/2305.07489v2). The RoFormer ensembles there reach 11.5 to 11.9 (https://mvsep.com/algorithms/10). I found no Voc_FT single-model figure on the same set, so expect roughly +1.5 to 2.5 dB SDR, with less bleed. The repo already traces chromatic ghosts and early intro notes to bleed.
- **Licence:** commercial use allowed. Weights are MIT per the HF card KimberleyJSN/melbandroformer (the GitHub repo has no LICENSE file; rely on the HF card). Code is MIT (ZFTurbo MSST, lucidrains). The ONNX conversion is MIT. The karaoke "lead vocal" weights (aufr33/viperx) have no stated licence, so avoid them.
- **ONNX/CPU:** ready-made graphs exist: `sep-all-int8.onnx` for CPU and fp16 for GPU, 720 MB for the whole repo. Each call takes an 8 s stereo 44.1 kHz chunk; the STFT and iSTFT run outside the graph, like our MDX code. CPU time is not published. A RoFormer is several times heavier per second than MDX, so measure the real-time factor on 4 vCPU before committing. Int8 needs AVX-VNNI for exact results; the card warns that older x86 may saturate. Check Railway's CPU flags first.
- **How it slots in:** replace `separate.py`'s model call. The STFT contract is n_fft 2048, hop 441 (not MDX's), and accompaniment = mix − vocals, as today. Keep MDX as the fallback (`NF_SEPARATOR=mdx|roformer`). python-audio-separator (MIT) runs the same checkpoints on CPU torch, but it adds torch to the worker, which the repo has avoided.
- **HTDemucs ft:** about 8.2 dB vocals on Multisong (same arXiv table), worse than MDX, and torch-only. Skip it.

### 2. RMVPE (or FCPE) as the song-stem f0, replacing or extending SwiftF0 in `hybrid`
- **Numbers:** RMVPE reaches RPA 95.4 on the MIR-1K *mixture* against 88.6 for HarmoF0 (MIR-ST500 89.3; clean vocals 97.3). It was trained to ignore accompaniment (Interspeech 2023, https://www.isca-archive.org/interspeech_2023/wei23b_interspeech.pdf). FCPE reaches RPA 96.79 on MIR-1K (https://arxiv.org/abs/2509.15140). An independent PTDB-TUG comparison by frame error, lower is better: pYIN 7.7 (17.2 at 0 dB pink noise), CREPE 6.4, PESTO 5.6, RMVPE 3.1 (4.5), FCPE 2.8 (4.8) (https://huggingface.co/Scicom-intl/rmvpe-onnx). SwiftF0 is not in that table. Its paper uses its own benchmark (https://arxiv.org/abs/2508.18440), so test it ourselves.
- **Licence:** RMVPE weights are MIT (RVC's rmvpe.pt) and the original code is Apache-2.0. FCPE's ONNX is MIT. Both are fine for commercial use.
- **ONNX/CPU:** RMVPE ONNX is 186 MB, 90 M parameters, with the mel front end inside the graph. It runs at RTF 0.017 on 4 threads (about 1 s per minute of audio) and about 1 GB RSS (whole process). FCPE ONNX is about 48 MB and much cheaper.
- **How it slots in:** add `NF_SONG_F0_BACKEND=rmvpe|fcpe` in `f0.py`, on the same 10 ms grid that `vocal.track` resamples to. Run it on the separated stem, not the mix: the mix would also catch a lead instrument. Its voicing (threshold 0.35, tuned on speech) replaces pYIN's vprob gate, so retune `VOICED_PROB` on the CSD dev half. Expected effect: fewer octave and ghost notes and better recall where bleed masks the voice. This targets CSD recall of 0.75 and 1.34 ghosts per song. Effort is low because the adapter already exists for SwiftF0.

### 3. Note-level singing transcription models (a second segmenter, not a replacement)
- **GAME** (openvpi, successor of SOME; https://github.com/openvpi/GAME): the code is MIT and the repo says it "works on dirty or separated voice … even accompaniments". It ships an official ONNX export (encoder, segmenter and estimator; 44.1 kHz; 10 ms frames; float MIDI pitch) and supports known boundaries and adjustable thresholds. I found no published COnPOff numbers. Released weights appear to be MIT with the repo, but confirm per release. It is aimed at singing-synthesis datasets, mostly Chinese and Japanese.
- **SOME** (MIT, https://github.com/openvpi/some): older; the same family.
- **ROSVOT** (ACL 2024, https://arxiv.org/abs/2405.09940; code MIT, https://github.com/RickyL-2000/ROSVOT) claims the best transcription on clean and noisy input. It is PyTorch only, with no ONNX, and the checkpoint licence is unstated.
- **YourMT3+** (https://arxiv.org/abs/2407.04822) transcribes vocals from the mix without separation, but its own authors note "limitations of current models" on pop music. It is a large transformer, so CPU cost is high.
- **SheetSage2**: already integrated; CC BY-NC, used under written permission. Keep it as the ceiling reference.
- **How it slots in:** the onset and segmentation part of `vocal.py` is where CSD loses points: durations exact 41%, repeats merged (Afro 181 of 660 merged per `repeats.py`). Run GAME's segmenter on the stem as a third boundary witness beside hysteresis and `_attacks`. Accept a boundary GAME and our flux both see; keep our pitch and scale fit. Effort is medium and the gain uncertain (no published numbers). Prototype on the CSD dev half only.

### 4. Key/doh: relative-minor and fifth confusions (Afro key exact 42.5%)
- **Published:** S-KEY/STONE (https://arxiv.org/abs/2501.12907) addresses relative-key ambiguity explicitly, but its weights are non-commercial (see above). "key lime" (https://arxiv.org/abs/2611.02408) is a 115 KB ONNX transformer that reranks DSP key scores: FMAKv2 exact 52.3 → 67.1, about madmom KeyCNN level. Its licence was not checked, and it is not trained on African music. madmom's key CNN weights are CC BY-NC-SA, so they are not usable either. Masked-contrastive features beat S-KEY (https://arxiv.org/abs/2604.10021), but there are no CPU-friendly released weights.
- **Practical fix (no new model):** the confusions are what a scale-fit alone cannot settle; both readings use the same notes. Add tonal evidence the repo has but does not weigh for the doh: (a) the pitch class of phrase-final and long notes (the voice cadences on doh or lah); (b) the bass pitch class on band downbeats (`downbeats.py` already finds them; `chords.py` already reads bass); (c) the first and last chord's root. Feed these as a reranker over the fit's own `alternatives`, the same structure as key lime but hand-weighted. Tune it on the hymn and CSD dev halves. The Afro set is composed, so check it there but do not fit to it. Effort is low to medium. On the Afro set, 27.5 + 17.5 = 45% of keys are those two confusions, so even half fixed would move key exact by about 20 points.

### 5. Beat/downbeat: beat_this
- **Numbers:** ISMIR 2024 (https://github.com/CPJKU/beat_this). It is state of the art without a DBN, and its downbeats help pickups and bars (CSD bars all right 19%, Afro pickup right 25%).
- **Licence:** "The code and the published model weights are released under the MIT license" (the training data has mixed licences; the README leaves that to the user).
- **CPU:** `small0` is 8.1 MB and `final0` 78 MB. It needs torch today; no ONNX is published. It is a convnet plus transformer with rotary embeddings, so ONNX export should be feasible but needs a parity test. The adapter already exists (`NF_BEAT_THIS`), so A/B it at once in a scratch venv with CPU torch.
- madmom alternatives: madmom's own models are CC BY-NC-SA, so avoid them.

## Ranking (expected gain per unit of effort and risk)
1. **beat_this downbeats (A/B the existing adapter):** almost no code, MIT, targets bars and pickup, the weakest metrics. Risk: torch in the image. Export to ONNX if it wins.
2. **RMVPE/FCPE f0 on the stem:** one backend in `f0.py`, MIT, CPU cheap (FCPE) to moderate (RMVPE about 1 GB RSS). Targets recall, ghosts and octaves.
3. **Mel-Band RoFormer int8 separation:** the largest likely gain on real records (+2 dB SDR, less bleed), MIT. Risk: CPU time and VNNI. Measure the RTF first.
4. **Doh reranker from cadence and bass evidence:** in-house, no licence risk, big headroom on the relative-minor and fifth confusions. Risk: overfitting to a 40-song composed set.
5. **GAME segmenter as a boundary witness:** the only route at durations and merged repeats, but no published numbers and an unknown domain fit.

Not recommended: S-KEY weights or madmom models (non-commercial), HTDemucs (worse than MDX), YourMT3+ on CPU (cost).

## A/B plan (existing benches, dev halves to tune, test halves to report)
0. **Ceiling first:** `python -m tests.accuracy.report --songs --set csd --stem sim` vs `--stem mdx`. The gap bounds what any separator (candidate 1) can buy. If it is small, drop 1 down the list.
1. **Per candidate, behind an env flag**, run `report --songs --set csd --split dev`, then `--set afro` (with `--stem mdx` for anything touching separation), then `python -m tests.accuracy.vocadito` and `report --vocal` as guards, since a voice alone must not move.
2. **Compare** with `tests/accuracy/compare_arms.py` (per case notes.f1 and semitone ghosts), plus doh, key exact, pickup, bars.all_right and durations from the reports. Run `python -m tests.accuracy.repeats` for candidate 5 and `doh_trace` for candidate 4.
3. **Ship rule:** win on the dev half, then confirm on `--split test` once. Flip a default only if no guard set regresses by more than noise (Vocadito doh must stay at 30/34 or better). Record the worker's `stage_timings_ms` per song on 4 vCPU and the peak RSS.
4. **Order:** beat_this → RMVPE/FCPE → RoFormer (after the ceiling run) → doh reranker → GAME. Each is independent, so arms can run in parallel. Re-baseline (`song_baseline.json`, `afro_baseline.json`) only on the PR that flips a default.

Not verified here: the CPU real-time factor of the RoFormer int8 graph, GAME's accuracy, and ROSVOT's and key lime's weight licences. Each needs a scratch-venv check before an image change.

## Measured, 11 Dec 2026 (Children's Song Dataset, dev half: 23 real studio takes under the rendered band, through MDX)

`python -m tests.accuracy.report --songs --set csd --split dev --stem mdx --jobs 2`, one arm at a time, everything else
as the code stands. Only the pitch tracker on the separated vocal was changed (a scratch backend in `f0.py`, not kept).

| arm | notes.f1 | precision | recall | syllables wrong | semitone ghosts / song | bars all right |
|---|---|---|---|---|---|---|
| today (`NF_SONG_F0_BACKEND=hybrid`: SwiftF0 + pYIN) | 0.786 | 0.838 | 0.749 | 24.1% | 1.43 | 0.13 |
| RMVPE as the hybrid's octave check | 0.786 | 0.839 | 0.749 | 24.2% | 1.39 | 0.13 |
| FCPE as the hybrid's octave check | 0.786 | 0.838 | 0.749 | 24.2% | 1.43 | 0.17 |
| RMVPE alone (its pitch and confidence) | 0.734 | 0.764 | 0.720 | 28.9% | 3.87 | 0.17 |
| FCPE alone | 0.776 | 0.834 | 0.738 | 25.2% | 1.13 | 0.26 |

So the pitch tracker is not what the song path loses notes to: as the octave check the two models change nothing
(octave errors were already 1.6%), and alone they move the pitch across semitone boundaries more than pYIN, which the
segmenter splits on (RMVPE) or loses notes with (FCPE). Candidate 2 is closed.

Where the notes go: `python -m tests.accuracy.repeats --set csd --split dev --stem mdx` — of 744 repeats (two
reference notes running on one pitch), **349 (46.9%) are written as one note**, about half of every note missed. The
segmenter merged 320 of them; the test that refused the cut was the ripple guard (`TREMOLO_REL`) for 178, no attack 53,
no level dip 53, dip too shallow 17. The refused dips look like the span's own ripple: depth equal to the span's typical
dip (median ratio/typical 1.00), weak attacks (flux median 2.0, `RESTRIKE_CLEAR_FLUX` is 12), voicing barely dipping
(median 0.87 of its sides), dips about 0.19 s apart — a run of re-struck notes whose median dip *is* a re-strike, the
chant case on a slower song. Loosening the guard is not the answer: `TREMOLO_REL` 0.95 gives notes.f1 0.783, 1.05 gives
0.791 (syllables wrong 23.1%), within the noise of 23 songs and known to cost the hymn songs. What would separate a
re-strike from vibrato is a learned cut/no-cut decision on each valley (depth against typical, flux, voicing, the pitch
contour's shape across the dip, distance to the beat grid), trained on the dev halves' reference repeats and judged on the
test halves — or a note-boundary model (GAME, candidate 5) as a second witness at exactly these dips. That, not the pitch
tracker or the separator, is where the next point of recall is.

Not tried here: beat_this (installing torch was not allowed in this session), the RoFormer separator, the doh reranker.

## The learned cut model, built and measured (11 Dec 2026)

Built as proposed above: `vocal._cut_features` measures 14 things at each level dip of a song span (depth, depth against
the span's typical dip, attack flux, voicing dip and against its sides, time to the dips either side, spacing regularity,
pitch step across the dip, unvoiced share, pitch wobble, how fast the level comes back, loudness, dip density), and
`vocal._model_cuts` adds the cuts a logistic regression over them calls re-strikes (`app/data/cut_model.json`,
`NF_SONG_CUT_MODEL=1`; **off**). Fitted by `python -m tests.accuracy.cut_model` on the `repeats --dump` traces: a dip is a
re-strike when a reference note starts within -60/+100 ms of it, not one when none starts within -150/+200 ms.

On the dips the rules leave uncut it ranks well and holds out: AUC 0.768 on the three dev halves, **0.793 on the three
test halves**. At the threshold 0.7, held out: CSD +48 right cuts / 9 wrong, Afrobeats +26 / 3, hymn songs +20 / 21 (the
synthetic singer's dips are a coin toss).

End to end it does not move the sheets, on the very halves it was fitted on (switch off → on):

| dev half | notes.f1 | precision | recall | syllables wrong | in the right bar |
|---|---|---|---|---|---|
| CSD (fitted on CSD dev) | 0.786 → 0.785 | 0.838 → 0.829 | 0.749 → 0.755 | 24.1% → 23.8% | 0.746 → 0.753 |
| Afrobeats (fitted on all three) | 0.786 → 0.791 | – | – | 28.7% → 28.0% | 0.652 → 0.656 |
| hymn songs (fitted on all three) | 0.801 → 0.800 | 0.795 → 0.791 | 0.811 → 0.813 | 23.1% → 23.5% | 0.799 → 0.802 |

Why: on CSD dev it keeps 15 more repeats of 744 (merged 349 → 334; the ripple guard's share 178 → 169), not the 49 its
dip-level count promised. Most dips it labels right sit where a note of another pitch begins, which the segmenter's
pitch tests split already; the repeats it is meant for are the dips that look exactly like the span's ripple, and the 14
measurements do not tell those apart well enough at a threshold that keeps wrong cuts down. So it stays off: test halves
were not run end to end, as the dev halves gave nothing to confirm. The cue it lacks is one the contour does not hold —
the consonant between two syllables (a "ye ye"'s y), which the separated stem's spectrum shows and pyin's f0 and RMS do
not. A next attempt would add spectral features at the dip (spectral flux in 2–8 kHz, a zero-crossing rise) or the
note-boundary model as a second witness, and be labelled on repeats only (two reference notes on one pitch), not on
every onset.
