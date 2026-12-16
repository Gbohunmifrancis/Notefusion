# Instrument samples for the rehearsal tracks (`app/pipeline/part_audio.py`)

The same 17 notes the web and phone players use (C2 to C6, every three semitones, mono, 22 050 Hz), with the
`tuning.json` each pack came with (`centsSharp`: each note's measured pitch; `loop`: a held instrument's seamless loop,
in seconds from its onset).

- `piano/`: Salamander Grand Piano V3, soft layer, CC BY 3.0 (`piano/LICENSE.txt`). The phone's lossless WAVs
  (`mobile/assets/piano/`) stored here as FLAC, sample for sample.
- `sax/`, `trumpet/`, `violin/`, `cello/`, `guitar/`: rendered from MuseScore_General.sf3, MIT
  (`LICENSE-instruments.txt`); the web's MP3s (`web-site/assets/instruments/`), copied as they are.

Rebuilt packs are copied here again when `tools/build-piano-samples.py` or `tools/build-instrument-samples.py` changes them.
